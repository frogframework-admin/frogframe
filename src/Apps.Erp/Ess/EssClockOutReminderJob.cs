using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Jobs;
using Framework.Metadata;
using Framework.Notifications;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Apps.Erp.Ess;

/// <summary>
/// Runs every 15 minutes: sends at most one reminder (inbox + mobile push) to employees who clocked in but have not
/// clocked out 15 minutes after their shift's scheduled end (including approved overtime), and at most one NCOUT alert
/// directing them to submit an Attendance Correction once the clock-out deadline has passed.
/// </summary>
public sealed class EssClockOutReminderJob : IScheduledJob
{
    public const int ReminderDelayMinutes = 15;

    public string Name => "Erp.EssClockOutReminder";
    public string Schedule => "@every_15m";

    public sealed record RunResult(int RemindersSent, int NcoutAlertsSent);

    public async Task ExecuteAsync(ScheduledJobContext context, CancellationToken ct)
    {
        var store = context.Services.GetRequiredService<IDocumentStore>();
        var users = context.Services.GetService<IUserDirectory>();
        var inbox = context.Services.GetService<INotificationStore>();
        if (users is null || inbox is null) return;

        var ess = context.Services.GetService<EssAttendanceService>();
        var push = context.Services.GetService<EssPushDispatcher>();
        var liveFeed = context.Services.GetService<INotificationLiveFeed>();
        var clock = context.Services.GetService<TimeProvider>() ?? TimeProvider.System;
        var log = context.Services.GetService<ILoggerFactory>()?.CreateLogger<EssClockOutReminderJob>();

        var result = await RunAsync(store, users, inbox, context.TenantId, clock, ess, push, liveFeed, ct);
        if (result.RemindersSent + result.NcoutAlertsSent > 0)
            log?.LogInformation("Clock-out reminders: {Reminders} reminder(s), {Alerts} NCOUT alert(s)", result.RemindersSent, result.NcoutAlertsSent);
    }

    internal static async Task<RunResult> RunAsync(
        IDocumentStore store,
        IUserDirectory users,
        INotificationStore inbox,
        string tenantId,
        TimeProvider clock,
        EssAttendanceService? ess = null,
        EssPushDispatcher? push = null,
        INotificationLiveFeed? liveFeed = null,
        CancellationToken ct = default)
    {
        var zone = ess?.TimeZone ?? FieldTypeSettings.DefaultTimeZone;
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var yesterday = today.AddDays(-1);

        var m = new Masters(store, tenantId);
        var policy = ess is not null
            ? await ess.GetPolicyAsync(tenantId, ct)
            : await LoadPolicyFallbackAsync(m, ct);

        var attendances = await m.QueryAsync("Attendance",
            [new FilterClause("attendance_date", ">=", D.Iso(yesterday)), new FilterClause("attendance_date", "<=", D.Iso(today))],
            ct, take: 20_000);
        if (attendances.Count == 0) return new RunResult(0, 0);

        // Preload approved overtime for [yesterday, today] once to avoid N+1 queries.
        var overtimeByEmpDate = (await m.QueryAsync("OvertimeRequest",
                [new FilterClause("overtime_date", ">=", D.Iso(yesterday)), new FilterClause("overtime_date", "<=", D.Iso(today))],
                ct, take: 20_000))
            .Where(o => o.WorkflowState == Approval.Approved)
            .GroupBy(o => (o.Data.Str("employee") ?? "", o.Data.Date("overtime_date") ?? default))
            .ToDictionary(g => g.Key, g => g.Sum(o => o.Data.Dec("hours")));

        // Map employee_number -> linked user(s) once.
        var usersByEmp = (await users.ListAsync(tenantId, ct))
            .Where(u => u.Attr("employee") is { Length: > 0 })
            .GroupBy(u => u.Attr("employee")!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var newlyWritten = new List<Notification>();
        int reminders = 0, ncoutAlerts = 0;

        foreach (var att in attendances)
        {
            if (att.Data.Bool("code_manual")) continue;
            var code = att.Data.Str("attendance_code");
            if (code is AttendanceCodes.DayOff or AttendanceCodes.TimeOffPaid or AttendanceCodes.TimeOffDeduction) continue;

            var checkIn = DatetimeFieldType.ToZone(att.Data.GetValueOrDefault("check_in"));
            var checkOut = DatetimeFieldType.ToZone(att.Data.GetValueOrDefault("check_out"));
            if (checkIn is not { } ci || checkOut is not null) continue;

            var schedEnd = DatetimeFieldType.ToZone(att.Data.GetValueOrDefault("scheduled_end_datetime"));
            if (schedEnd is not { } se) continue;

            var emp = att.Data.Str("employee");
            var workDate = att.Data.Date("attendance_date");
            if (string.IsNullOrWhiteSpace(emp) || workDate is not { } wd) continue;
            if (!usersByEmp.TryGetValue(emp, out var targetUsers) || targetUsers.Count == 0) continue;

            var approvedOt = overtimeByEmpDate.GetValueOrDefault((emp, wd));
            var effectiveEnd = se.AddHours((double)Math.Max(0m, approvedOt));
            var remindAt = effectiveEnd.AddMinutes(ReminderDelayMinutes);
            if (now < remindAt) continue;

            var deadline = EssAttendanceRules.OvernightCutoff(ci, policy, se, approvedOt);
            var isPastDeadline = now > deadline;

            var effectiveEndLocal = TimeZoneInfo.ConvertTime(effectiveEnd, zone);
            var deadlineLocal = TimeZoneInfo.ConvertTime(deadline, zone);
            var dateStr = wd.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);

            string key, subject, body, docType;
            string? docName;
            if (!isPastDeadline)
            {
                key = $"ess-clockout-reminder:{emp}:{D.Iso(wd)}";
                subject = "Reminder: Don't forget to clock out";
                body = $"Your shift on {dateStr} ended at {effectiveEndLocal:HH:mm}. Please clock out in the ESS app before {deadlineLocal:HH:mm}.";
                docType = "Attendance";
                docName = att.Name;
            }
            else
            {
                key = $"ess-ncout-alert:{emp}:{D.Iso(wd)}";
                subject = $"Missing clock-out on {dateStr}";
                body = $"Your shift on {dateStr} passed the clock-out deadline ({deadlineLocal:HH:mm}) without a clock-out (NCOUT). Please submit an Attendance Correction.";
                docType = "AttendanceCorrection";
                docName = null;
            }

            foreach (var u in targetUsers)
            {
                var id = DeterministicId($"{tenantId}|{key}|{u.Id}");
                // Skip if already delivered so push notifications are never duplicated across 15-minute runs.
                if (inbox.ForUser(tenantId, u.Id).Any(existing => existing.Id == id)) continue;

                var n = new Notification(id, tenantId, u.Id, subject, body, docType, docName, now);
                inbox.Add(n);
                newlyWritten.Add(n);
                if (isPastDeadline) ncoutAlerts++;
                else reminders++;
            }
        }

        if (newlyWritten.Count > 0)
        {
            if (liveFeed is not null)
            {
                foreach (var n in newlyWritten)
                    await liveFeed.PublishAsync(n, ct);
            }
            if (push is not null)
                await push.DispatchAsync(newlyWritten, ct);
        }

        return new RunResult(reminders, ncoutAlerts);
    }

    private static async Task<EssAttendancePolicy> LoadPolicyFallbackAsync(Masters m, CancellationToken ct)
    {
        var hs = await m.SingleAsync("HRSettings", ct);
        var defaults = new EssAttendancePolicy();
        var overnight = hs.TryGetValue("ess_overnight_window_hours", out var ov) && ov is not null && D.ToDec(ov) is var on && on > 0 ? (int)on : defaults.OvernightWindowHours;
        var finalize = hs.TryGetValue("attendance_finalize_hours", out var fh) && fh is not null && D.ToDec(fh) is var fn && fn >= 0 ? (int)fn : defaults.FinalizeAfterHours;
        return defaults with { OvernightWindowHours = overnight, FinalizeAfterHours = finalize };
    }

    private static Guid DeterministicId(string key) =>
        new(MD5.HashData(Encoding.UTF8.GetBytes(key)));
}
