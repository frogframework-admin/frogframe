using System.Globalization;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Jobs;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Apps.Erp.Ess;

/// <summary>
/// Every 15 minutes: tells employees (inbox, and push on their phone) that a payslip is ready or an announcement was
/// published. A job instead of a hook, because one payroll run or one announcement reaches every employee: the person who
/// saves it does not wait. Each notice is sent once (deterministic notification id; announcements also keep
/// <c>notified_at</c>). Only recent documents are looked at, so an upgrade does not announce old ones.
/// The payslip notice carries no amount: it can be read on a locked phone.
/// </summary>
public sealed class EssPublishedNoticeJob : IScheduledJob
{
    public string Name => "Erp.EssPublishedNotices";
    public string Schedule => "@every_15m";

    /// <summary>Payslips submitted longer ago than this are not announced.</summary>
    public const int PayslipHours = 24;
    /// <summary>Announcements published (or last changed) longer ago than this are not announced.</summary>
    public const int AnnouncementDays = 3;

    public sealed record RunResult(int Payslips, int Announcements);

    public async Task ExecuteAsync(ScheduledJobContext context, CancellationToken ct)
    {
        if (context.Services.GetService<IUserDirectory>() is not { } users || context.Services.GetService<INotificationStore>() is not { } inbox) return;
        var clock = context.Services.GetService<TimeProvider>() ?? TimeProvider.System;
        var zone = context.Services.GetService<EssAttendanceService>()?.TimeZone ?? FieldTypeSettings.DefaultTimeZone;
        var result = await RunAsync(context.Services.GetRequiredService<IDocumentStore>(), context.Docs, users, inbox, context.TenantId, clock, zone, ct);
        if (result.Payslips + result.Announcements > 0)
            context.Services.GetService<ILoggerFactory>()?.CreateLogger<EssPublishedNoticeJob>().LogInformation("ESS notices: {Payslips} payslip(s), {Announcements} announcement(s)", result.Payslips, result.Announcements);
    }

    internal static async Task<RunResult> RunAsync(IDocumentStore store, DocumentService docs, IUserDirectory users, INotificationStore inbox,
        string tenant, TimeProvider clock, TimeZoneInfo zone, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var m = new Masters(store, tenant);

        var slips = await m.QueryAsync("Payslip",
            [new FilterClause(StandardFields.DocStatus, "=", (decimal)DocStatus.Submitted), new FilterClause(StandardFields.Modified, ">=", now.AddHours(-PayslipHours))],
            ct, StandardFields.Modified, "desc", Masters.MaxAll);
        var announcements = await DueAnnouncementsAsync(m, now, zone, ct);
        if (slips.Count == 0 && announcements.Count == 0) return new(0, 0);

        var byEmployee = (await users.ListAsync(tenant, ct)).Where(u => u.Attr("employee") is { Length: > 0 }).ToLookup(u => u.Attr("employee")!, StringComparer.Ordinal);

        foreach (var slip in slips)
            foreach (var u in byEmployee[slip.Data.Str("employee") ?? ""])
                Notify.User(inbox, tenant, u.Id, $"Your payslip for {slip.Data.Str("period")} is ready", $"Open {slip.Name} in the ESS app to see the details.",
                    "Payslip", slip.Name, $"payslip-ready|{slip.Name}");

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var employees = announcements.Count == 0 ? [] : await m.ByNamesAsync("Employee", byEmployee.Select(g => g.Key), ct);
        foreach (var a in announcements)
        {
            foreach (var emp in employees)
            {
                if (emp.Data.Str("status") == Hr.Left || !await Announcements.ReachesAsync(m, a, emp, today, ct)) continue;
                foreach (var u in byEmployee[emp.Name])
                    Notify.User(inbox, tenant, u.Id, a.Data.Str("title") ?? a.Name,
                        a.Data.Bool("require_acknowledgment") ? "New announcement. Please read it and confirm." : "New announcement.",
                        "Announcement", a.Name, $"announcement|{a.Name}");
            }
            // Someone may be confirming the announcement right now: the next run marks it, and nobody is told twice.
            try
            {
                await new SystemDocs(docs, tenant).UpdateAsync("Announcement", a.Name, new Dictionary<string, object?>
                {
                    ["notified_at"] = now.ToString(DatetimeFieldType.Format, CultureInfo.InvariantCulture),
                }, ct);
            }
            catch (ConcurrencyException) { }
        }
        return new(slips.Count, announcements.Count);
    }

    private static async Task<List<Document>> DueAnnouncementsAsync(Masters m, DateTimeOffset now, TimeZoneInfo zone, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        return (await m.QueryAsync("Announcement", [new FilterClause("is_published", "=", true)], ct, StandardFields.Modified, "desc", 500))
            .Where(a => a.Data.GetValueOrDefault("notified_at") is null)
            .Where(a => a.Data.Date("publish_from") is not { } from || from <= today)
            .Where(a => a.Data.Date("publish_to") is not { } to || to >= today)
            .Where(a => a.Modified >= now.AddDays(-AnnouncementDays) || a.Data.Date("publish_from") >= today.AddDays(-AnnouncementDays))
            .ToList();
    }
}
