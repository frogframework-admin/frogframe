using System.Globalization;
using Apps.Erp.Ess;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Apps.Erp.Home;

/// <summary>A direct report's day: status (tone for the pill) and a short detail (check-in time, leave type…).</summary>
public sealed record TeamMemberToday(string Employee, string FullName, string? Position, string Status, string Tone, string? Detail)
{
    /// <summary>
    /// Status for programs: present, late, absent, leave, half_day_leave, day_off, not_checked_in, or scheduled (the shift has not
    /// started yet; <see cref="Status"/> says "Not checked in").
    /// </summary>
    public string Code { get; init; } = "";
    public string? Photo { get; init; }
    public string? CheckIn { get; init; }
    public string? CheckOut { get; init; }
    public int LateMinutes { get; init; }
    public string? LeaveType { get; init; }
    public DateOnly? LeaveFrom { get; init; }
    public DateOnly? LeaveTo { get; init; }
    public string? ScheduledStart { get; init; }
    public string? ScheduledEnd { get; init; }
}

/// <summary>Someone away: approved time off (leave) or a scheduled day off, for one day or a period.</summary>
public sealed record AwayEntry(string Employee, string FullName, string? Position, string Kind, string? Detail, DateOnly From, DateOnly To, bool HalfDay, string? Photo = null);

/// <summary>
/// Data of the "My team" and "Who is away" home panels. <see cref="CompanyWide"/>: the reader is an employee or HR
/// and sees the whole tenant in the away lists.
/// </summary>
public sealed record TeamOverview(
    DateOnly Date,
    IReadOnlyList<TeamMemberToday> DirectReports,
    IReadOnlyList<AwayEntry> AwayToday,
    int DayOffCountToday,
    IReadOnlyList<AwayEntry> UpcomingTimeOff,
    bool CompanyWide)
{
    public bool IsEmpty => DirectReports.Count == 0 && AwayToday.Count == 0 && DayOffCountToday == 0 && UpcomingTimeOff.Count == 0;
}

/// <summary>
/// "My team" for managers and "Who is away" for all employees and HR.
/// - Direct reports = active employees whose <c>reports_to</c> is the reader, with today's status in this order:
///   approved leave → day off (daily schedule REST/HOLIDAY or public holiday; without a schedule the holiday list and
///   weekly off) → attendance / clock-in → absent → not checked in yet.
/// - Time off = approved Leave Applications (pending ones are not shown). Day off = daily schedule REST/HOLIDAY, plus for
///   direct reports the holiday list / weekly off. All away employees are returned and paginated in the UI.
/// - Employees and HR (HR-Employee-Management, HR-Time-Attendance, HR-Admin, administrators) see the away lists for the whole tenant.
/// Reads go straight to the store; nothing here changes data.
/// </summary>
public sealed class TeamHomeService(IDocumentStore store, TimeProvider clock, IServiceProvider services)
{
    public const int MaxDirectReports = 200;
    public const int UpcomingDays = 7;

    private EssAttendanceService? Ess => services.GetService<EssAttendanceService>();
    private TimeZoneInfo Zone => Ess?.TimeZone ?? FieldTypeSettings.DefaultTimeZone;
    private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Zone).DateTime);

    public static bool IsHr(UserContext u) =>
        u.IsAdmin || u.HasRole(ErpRoles.HrEmployeeManagement) || u.HasRole(ErpRoles.HrTimeAttendance) || u.HasRole(ErpRoles.HrAdmin);

    public async Task<TeamOverview> OverviewAsync(UserContext user, CancellationToken ct = default, DateOnly? on = null)
    {
        var today = on ?? Today;
        var m = new Masters(store, user.TenantId);
        var me = ErpHomeService.EmployeeOf(user);
        var companyWide = IsHr(user) || me is not null;

        var directs = me is null ? [] : (await m.QueryAsync("Employee", [new FilterClause("reports_to", "=", me)], ct, "full_name", "asc", MaxDirectReports))
            .Where(e => e.Data.Str("status") != Hr.Left && e.Name != me).ToList();
        if (directs.Count == 0 && !companyWide) return new(today, [], [], 0, [], false);
        var directIds = directs.Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        bool InScope(string? emp) => emp is not null && (companyWide || directIds.Contains(emp));

        // Approved leave from today to the end of the upcoming window (one query for the tenant, then the scope).
        var horizon = today.AddDays(UpcomingDays);
        var leaves = (await m.QueryAsync("LeaveApplication",
                [new FilterClause("from_date", "<=", D.Iso(horizon)), new FilterClause("to_date", ">=", D.Iso(today))], ct, "from_date", "asc", 5000))
            .Where(l => l.WorkflowState == Approval.Approved && InScope(l.Data.Str("employee")))
            .ToList();
        AwayEntry Leave(Document l) => new(l.Data.Str("employee")!, l.Data.Str("employee_name") ?? l.Data.Str("employee")!, null,
            "Time off", l.Data.Str("leave_type"), l.Data.Date("from_date") ?? today, l.Data.Date("to_date") ?? today, l.Data.Bool("half_day"));
        bool Covers(Document l, DateOnly d) => l.Data.Date("from_date") is { } f && l.Data.Date("to_date") is { } t && f <= d && d <= t;

        var leaveToday = leaves.Where(l => Covers(l, today)).GroupBy(l => l.Data.Str("employee")!).ToDictionary(g => g.Key, g => g.First());
        var upcoming = leaves.Where(l => l.Data.Date("from_date") is { } f && f > today).Select(Leave).ToList();

        // Daily schedules of today (scheduled rest days and holidays).
        var schedules = (await m.QueryAsync("EmployeeDailySchedule", [new FilterClause("work_date", "=", D.Iso(today))], ct, take: 20000))
            .Where(s => InScope(s.Data.Str("employee")))
            .GroupBy(s => s.Data.Str("employee")!).ToDictionary(g => g.Key, g => g.First());
        static bool IsOff(Document s) => s.Data.Str("schedule_type") is "REST" or "HOLIDAY" || s.Data.Bool("is_public_holiday");

        // Direct reports: one status each.
        var dayOff = new Dictionary<string, AwayEntry>(StringComparer.Ordinal);
        var directPositions = await PositionsAsync(m, directs, ct);
        var members = await MembersAsync(m, user.TenantId, directs, directPositions, leaveToday, schedules, today, ct);
        foreach (var x in members.Where(x => x.Code == "day_off"))
            dayOff[x.Employee] = new(x.Employee, x.FullName, x.Position, "Day off", x.Detail, today, today, false);

        // Day off outside the direct reports (company-wide view): from schedules only.
        if (companyWide)
        {
            foreach (var (emp, s) in schedules)
            {
                if (dayOff.ContainsKey(emp) || !IsOff(s) || leaveToday.ContainsKey(emp)) continue;
                dayOff[emp] = new(emp, s.Data.Str("employee_name") ?? emp, null, "Day off",
                    s.Data.Bool("is_public_holiday") ? "Public holiday" : s.Data.Str("day_category"), today, today, false);
            }
        }

        var away = leaveToday.Values.Select(Leave).Concat(dayOff.Values).ToList();
        (away, upcoming) = await EnrichAwayEntriesAsync(m, directs, directPositions, away, upcoming, ct);
        away = away
            .OrderBy(a => a.Kind == "Time off" ? 0 : 1)
            .ThenBy(a => a.FullName, StringComparer.CurrentCulture)
            .ToList();

        return new(today, members, away, 0, upcoming, companyWide);
    }

    /// <summary>
    /// The direct reports of <paramref name="manager"/> with their status on one day, and their leave in a period (approved and
    /// still waiting), for the supervisor's team screen in the ESS app. Same rules as the "My team" panel.
    /// </summary>
    public async Task<(IReadOnlyList<TeamMemberToday> Members, IReadOnlyList<Document> Leaves)> TeamDayAsync(
        string tenant, string manager, DateOnly day, DateOnly leaveFrom, DateOnly leaveTo, CancellationToken ct = default)
    {
        var m = new Masters(store, tenant);
        var directs = (await m.QueryAsync("Employee", [new FilterClause("reports_to", "=", manager)], ct, "full_name", "asc", MaxDirectReports))
            .Where(e => e.Data.Str("status") != Hr.Left && e.Name != manager).ToList();
        if (directs.Count == 0) return ([], []);
        var ids = directs.Select(e => (object?)e.Name).ToList();
        var first = leaveFrom < day ? leaveFrom : day;
        var last = leaveTo > day ? leaveTo : day;
        var leaves = (await m.QueryAsync("LeaveApplication",
                [new FilterClause("employee", "in", ids), new FilterClause("from_date", "<=", D.Iso(last)), new FilterClause("to_date", ">=", D.Iso(first))], ct, "from_date", "asc", 2000))
            .Where(l => l.WorkflowState is Approval.Approved or "Pending Approval").ToList();
        var onLeave = leaves.Where(l => l.WorkflowState == Approval.Approved && Hr.Overlaps(day, day, l.Data.Date("from_date"), l.Data.Date("to_date")))
            .GroupBy(l => l.Data.Str("employee")!).ToDictionary(g => g.Key, g => g.First());
        var schedules = (await m.QueryAsync("EmployeeDailySchedule", [new FilterClause("employee", "in", ids), new FilterClause("work_date", "=", D.Iso(day))], ct, take: MaxDirectReports * 2))
            .GroupBy(s => s.Data.Str("employee")!).ToDictionary(g => g.Key, g => g.First());
        var members = await MembersAsync(m, tenant, directs, await PositionsAsync(m, directs, ct), onLeave, schedules, day, ct);
        return (members, leaves.Where(l => Hr.Overlaps(leaveFrom, leaveTo, l.Data.Date("from_date"), l.Data.Date("to_date"))).ToList());
    }

    private static async Task<Dictionary<string, string?>> PositionsAsync(Masters m, IReadOnlyList<Document> employees, CancellationToken ct)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var e in employees) // masters are cached per name, so shared positions are read once
            result[e.Name] = await m.StrAsync("Position", e.Data.Str("position"), "position_title", ct)
                ?? await m.StrAsync("JobProfile", e.Data.Str("job_profile"), "job_title", ct);
        return result;
    }

    /// <summary>One status per employee: approved leave → day off → attendance / clock-in → absent → not checked in yet.</summary>
    private async Task<List<TeamMemberToday>> MembersAsync(Masters m, string tenant, IReadOnlyList<Document> employees, IReadOnlyDictionary<string, string?> positions,
        IReadOnlyDictionary<string, Document> onLeave, IReadOnlyDictionary<string, Document> schedules, DateOnly day, CancellationToken ct)
    {
        if (employees.Count == 0) return [];
        var attendance = (await m.QueryAsync("Attendance",
                [new FilterClause("employee", "in", employees.Select(e => (object?)e.Name).ToList()), new FilterClause("attendance_date", "=", D.Iso(day))], ct, take: employees.Count * 2))
            .GroupBy(a => a.Data.Str("employee")!).ToDictionary(g => g.Key, g => g.First());
        var members = new List<TeamMemberToday>();
        foreach (var e in employees)
        {
            var name = e.Data.Str("full_name") ?? e.Name;
            var position = positions.GetValueOrDefault(e.Name);
            var schedule = schedules.GetValueOrDefault(e.Name);
            TeamMemberToday row;
            if (onLeave.TryGetValue(e.Name, out var lv))
            {
                var half = lv.Data.Bool("half_day");
                var (from, to) = (lv.Data.Date("from_date") ?? day, lv.Data.Date("to_date") ?? day);
                row = new(e.Name, name, position, half ? "Half-day leave" : "On leave", "pending", $"{lv.Data.Str("leave_type")} · {D.Iso(from)} – {D.Iso(to)}")
                {
                    Code = half ? "half_day_leave" : "leave", LeaveType = lv.Data.Str("leave_type"), LeaveFrom = from, LeaveTo = to,
                };
            }
            else if (await DayOffDetailAsync(m, e, schedule, day, ct) is { } offDetail)
                row = new(e.Name, name, position, "Day off", "neutral", offDetail) { Code = "day_off" };
            else
                row = await AttendanceStatusAsync(tenant, e, name, position, attendance.GetValueOrDefault(e.Name), schedule, day, ct);
            members.Add(row with
            {
                Photo = e.Data.Str("photo"),
                ScheduledStart = LocalTime(schedule?.Data.GetValueOrDefault("scheduled_start_datetime")),
                ScheduledEnd = LocalTime(schedule?.Data.GetValueOrDefault("scheduled_end_datetime")),
            });
        }
        return members;
    }

    private static async Task<(List<AwayEntry> Away, List<AwayEntry> Upcoming)> EnrichAwayEntriesAsync(
        Masters m,
        IEnumerable<Document> knownEmployees,
        IReadOnlyDictionary<string, string?> knownPositions,
        List<AwayEntry> away,
        List<AwayEntry> upcoming,
        CancellationToken ct)
    {
        var empDocs = new Dictionary<string, Document>(StringComparer.Ordinal);
        foreach (var e in knownEmployees)
            empDocs[e.Name] = e;

        var neededIds = away.Concat(upcoming).Select(a => a.Employee).Distinct(StringComparer.Ordinal).ToList();
        var missingEmp = neededIds.Where(id => !empDocs.ContainsKey(id)).ToList();
        if (missingEmp.Count > 0)
        {
            foreach (var e in await m.QueryAsync("Employee", [new FilterClause("name", "in", missingEmp)], ct, take: missingEmp.Count))
                empDocs[e.Name] = e;
        }

        var posIds = new HashSet<string>(StringComparer.Ordinal);
        var jobIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in neededIds)
        {
            if (knownPositions.ContainsKey(id) || !empDocs.TryGetValue(id, out var e)) continue;
            if (e.Data.Str("position") is { Length: > 0 } p) posIds.Add(p);
            else if (e.Data.Str("job_profile") is { Length: > 0 } jp) jobIds.Add(jp);
        }

        var posTitles = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (posIds.Count > 0)
        {
            foreach (var d in await m.QueryAsync("Position", [new FilterClause("name", "in", posIds.ToList())], ct, take: posIds.Count))
                posTitles[d.Name] = d.Data.Str("position_title");
        }
        var jobTitles = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (jobIds.Count > 0)
        {
            foreach (var d in await m.QueryAsync("JobProfile", [new FilterClause("name", "in", jobIds.ToList())], ct, take: jobIds.Count))
                jobTitles[d.Name] = d.Data.Str("job_title");
        }

        var photos = new Dictionary<string, string?>(StringComparer.Ordinal);
        var positions = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (id, e) in empDocs)
        {
            photos[id] = e.Data.Str("photo") ?? e.Data.Str("foto");
            if (knownPositions.TryGetValue(id, out var kp))
            {
                positions[id] = kp;
            }
            else
            {
                var posId = e.Data.Str("position");
                var jobId = e.Data.Str("job_profile");
                positions[id] = (posId is not null ? posTitles.GetValueOrDefault(posId) : null)
                    ?? (jobId is not null ? jobTitles.GetValueOrDefault(jobId) : null);
            }
        }

        List<AwayEntry> Apply(List<AwayEntry> list) => list
            .Select(a => a with
            {
                FullName = empDocs.TryGetValue(a.Employee, out var ed) ? ed.Data.Str("full_name") ?? a.FullName : a.FullName,
                Photo = photos.GetValueOrDefault(a.Employee),
                Position = a.Position ?? positions.GetValueOrDefault(a.Employee),
            })
            .ToList();

        return (Apply(away), Apply(upcoming));
    }

    /// <summary>Why <paramref name="e"/> is off today, or null when it is a working day.</summary>
    private static async Task<string?> DayOffDetailAsync(Masters m, Document e, Document? schedule, DateOnly today, CancellationToken ct)
    {
        if (schedule is not null)
        {
            if (schedule.Data.Bool("is_public_holiday")) return "Public holiday";
            return schedule.Data.Str("schedule_type") is "REST" or "HOLIDAY" ? schedule.Data.Str("day_category") ?? "Rest day" : null;
        }
        var listName = e.Data.Str("holiday_list") ?? await m.StrAsync("Company", e.Data.Str("company"), "default_holiday_list", ct);
        var hl = await m.GetAsync("HolidayList", listName, ct);
        if (hl?.Data.Rows("holidays").FirstOrDefault(h => h.Date("holiday_date") == today) is { } holiday)
            return holiday.Str("description") ?? "Holiday";
        return (await LeaveMath.WeeklyOffAsync(m, e, hl, ct)).Contains(today.DayOfWeek) ? "Weekly day off" : null;
    }

    private async Task<TeamMemberToday> AttendanceStatusAsync(string tenant, Document e, string name, string? position, Document? att, Document? schedule, DateOnly today, CancellationToken ct)
    {
        var checkIn = att is null ? null : LocalTime(att.Data.GetValueOrDefault("check_in"));
        if (checkIn is null && services.GetService<IEssPunchStore>() is { } punches)
        {
            var first = (await punches.ListAsync(tenant, e.Name, today, today, ct))
                .Where(p => p.Counts && p.PunchType == "in").OrderBy(p => p.PunchTime).FirstOrDefault();
            if (first is not null) checkIn = TimeZoneInfo.ConvertTime(first.PunchTime, Zone).ToString("HH:mm", CultureInfo.InvariantCulture);
        }
        var code = att?.Data.Str("attendance_code");
        if (checkIn is not null)
        {
            var late = code is "LI" or "LI/EO";
            var minutes = att?.Data.Dec("late_minutes") ?? 0m;
            return new(e.Name, name, position, late ? "Late" : "Present", late ? "warning" : "positive",
                late && minutes > 0 ? $"In {checkIn} · {minutes:0} min late" : $"In {checkIn}")
            {
                Code = late ? "late" : "present", CheckIn = checkIn, CheckOut = LocalTime(att?.Data.GetValueOrDefault("check_out")), LateMinutes = late ? (int)minutes : 0,
            };
        }
        if (att?.Data.Str("status") == "Absent" || code == "ABS")
            return new(e.Name, name, position, "Absent", "negative", null) { Code = "absent" };
        var notStarted = DatetimeFieldType.ToZone(schedule?.Data.GetValueOrDefault("scheduled_start_datetime"), Zone) is { } start && clock.GetUtcNow() < start;
        return new(e.Name, name, position, "Not checked in", "neutral", null) { Code = notStarted ? "scheduled" : "not_checked_in" };
    }

    private string? LocalTime(object? value) =>
        DatetimeFieldType.ToZone(value, Zone) is { } dto ? dto.ToString("HH:mm", CultureInfo.InvariantCulture) : null;
}
