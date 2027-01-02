using System.Globalization;
using Apps.Erp.Home;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Files;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Framework.Web;
using Microsoft.Extensions.Options;
using Framework.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Apps.Erp.Ess;

/// <summary>
/// ESS (Employee Self-Service) Mobile Application API, version 1: <c>/api/ess/v1</c>. Documentation: docs/guides/ess-mobile-api.md.
/// All endpoints use Bearer tokens from <c>POST /api/auth/login</c> (refreshed via <c>POST /api/auth/refresh</c>) and always operate
/// in the context of the employee bound to the account (<c>employee</c> claim); API keys are rejected.
/// </summary>
public static class EssEndpoints
{
    public const string Prefix = "/api/ess/v1";

    public static IEndpointRouteBuilder MapEssApi(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup(Prefix).RequireRateLimiting(ServiceCollectionExtensions.ApiRateLimit);

        // ---------------- Profile & Home ----------------
        g.MapGet("/me", (Func<HttpContext, Task<IResult>>)(http => Ess(http, async (user, emp, sp, ct) =>
        {
            var svc = sp.GetRequiredService<EssAttendanceService>();
            var p = await svc.GetProfileAsync(user.TenantId, emp, ct) ?? throw new DocumentNotFoundException("Employee", emp);
            var policy = await svc.GetPolicyAsync(user.TenantId, ct);
            var sites = EssAttendanceRules.CandidateSites(p, await svc.GetSitesAsync(user.TenantId, ct));
            return Results.Ok(new
            {
                employee = p.Employee, fullName = p.FullName, jobTitle = p.JobTitle, position = p.Position, organizationUnit = p.OrganizationUnit,
                company = p.Company, reportsTo = p.ReportsTo, location = p.LocationCode, status = p.Status,
                photoUrl = PhotoUrl(p.Photo),
                shift = new { name = p.ShiftType, start = p.ShiftStart, end = p.ShiftEnd },
                attendance = new
                {
                    mode = p.AttendanceMode,
                    deviceBinding = policy.BindDevice,
                    deviceRegistered = !string.IsNullOrWhiteSpace(p.DeviceId),
                    requirePhoto = policy.RequirePhoto,
                    maxAccuracyMeters = policy.MaxAccuracyM,
                    minPunchIntervalMinutes = policy.MinPunchIntervalMinutes,
                    maxOfflineHours = policy.MaxOfflineHours,
                    rejectOutsideGeofence = policy.RejectOutsideGeofence,
                    rejectMockLocation = policy.RejectMockLocation,
                    sites = sites.Select(s => new { code = s.Code, name = s.Name, latitude = s.Latitude, longitude = s.Longitude, radiusMeters = s.RadiusM }),
                },
                timeZone = svc.TimeZone.Id,
                serverTime = Now(sp),
            });
        })));

        g.MapGet("/home", (Func<HttpContext, Task<IResult>>)(http => Ess(http, async (user, emp, sp, ct) =>
        {
            var svc = sp.GetRequiredService<EssAttendanceService>();
            var store = sp.GetRequiredService<IDocumentStore>();
            var m = new Masters(store, user.TenantId);
            var now = Now(sp);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, svc.TimeZone).DateTime);
            var yesterday = today.AddDays(-1);
            var policy = await svc.GetPolicyAsync(user.TenantId, ct);
            var profile = await svc.GetProfileAsync(user.TenantId, emp, ct);
            var punches = await sp.GetRequiredService<IEssPunchStore>().ListAsync(user.TenantId, emp, yesterday, today, ct);

            // Overnight shift session check: keep yesterday's open clock-in active only until scheduled end + approved OT + finalize grace.
            var prevCounted = punches.Where(p => p.WorkDate == yesterday && p.Counts).OrderBy(p => p.PunchTime).ToList();
            var openPrev = prevCounted.LastOrDefault() is { PunchType: "in" } openIn ? openIn : null;
            bool prevSessionOpen = false;
            object? unclosedShift = null;
            if (openPrev is not null)
            {
                var (prevSchedEnd, prevOtHours) = await svc.ResolveShiftCutoffAsync(user.TenantId, emp, yesterday, profile, ct);
                var cutoff = EssAttendanceRules.OvernightCutoff(openPrev.PunchTime, policy, prevSchedEnd, prevOtHours);
                if (now <= cutoff)
                {
                    prevSessionOpen = true;
                }
                else
                {
                    var prevAtt = (await m.QueryAsync("Attendance", [new("employee", "=", emp), new("attendance_date", "=", D.Iso(yesterday))], ct, take: 1)).FirstOrDefault();
                    unclosedShift = new
                    {
                        workDate = D.Iso(yesterday),
                        checkIn = TimeZoneInfo.ConvertTime(openPrev.PunchTime, svc.TimeZone),
                        scheduledEnd = prevSchedEnd is { } se ? TimeZoneInfo.ConvertTime(se, svc.TimeZone) : (DateTimeOffset?)null,
                        deadline = TimeZoneInfo.ConvertTime(cutoff, svc.TimeZone),
                        code = prevAtt?.Data.Str("attendance_code") ?? AttendanceCodes.NoClockOut,
                        canRequestCorrection = true,
                        message = "Previous shift has no clock-out. Please submit an Attendance Correction.",
                    };
                }
            }

            var todayPunches = punches.Where(p => p.WorkDate == today || (prevSessionOpen && p.WorkDate == yesterday)).ToList();
            var attendance = (await m.QueryAsync("Attendance", [new("employee", "=", emp), new("attendance_date", "=", D.Iso(today))], ct, take: 1)).FirstOrDefault();
            var todaySched = (await m.QueryAsync("EmployeeDailySchedule", [new("employee", "=", emp), new("work_date", "=", D.Iso(today))], ct, take: 1)).FirstOrDefault();
            // Only what the screen shows: the newest payslip and the requests that wait, not the whole history.
            var requests = sp.GetRequiredService<EssRequestService>();
            var payslipTask = m.QueryAsync("Payslip", [new("employee", "=", emp), new(StandardFields.DocStatus, "=", (decimal)DocStatus.Submitted)], ct, "period", "desc", 1);
            var pendingTask = requests.PendingCountAsync(user, emp, ct);
            var inboxTask = requests.ApprovalInboxAsync(user, includeOverrides: false, ct);
            await Task.WhenAll(payslipTask, pendingTask, inboxTask);
            var payslip = (await payslipTask).FirstOrDefault();
            return Results.Ok(new
            {
                serverTime = now,
                today = new
                {
                    workDate = D.Iso(today),
                    lastPunchType = todayPunches.LastOrDefault(p => p.Counts)?.PunchType,
                    punches = todayPunches.Select(p => PunchDto(p, svc.TimeZone)),
                    attendance = attendance is null ? null : AttendanceDto(attendance),
                    schedule = todaySched is null ? null : ScheduleDto(todaySched),
                    unclosedShift,
                },
                leave = await LeaveTypesAsync(m, emp, today, ct),
                latestPayslip = payslip is null ? null : PayslipSummary(payslip),
                pendingApprovals = (await inboxTask).Count,
                myPendingRequests = await pendingTask,
            });
        })));

        g.MapGet("/subordinates", (HttpContext http, bool? includeInactive, string? search, int? skip, int? take) => Ess(http, async (user, emp, sp, ct) =>
        {
            var page = await sp.GetRequiredService<EssAttendanceService>()
                .GetSubordinatesAsync(user.TenantId, emp, includeInactive == true, search, skip ?? 0, take ?? 10, ct);
            return Results.Ok(page);
        }));

        g.MapGet("/who-is-away", (HttpContext http, string? scope, string? search, int? skip, int? take) => Ess(http, async (user, emp, sp, ct) =>
        {
            var defaultTake = sp.GetService<IOptions<UiOptions>>()?.Value.WhoIsAwayPageSize
                ?? UiOptions.From(sp.GetService<IConfiguration>()).WhoIsAwayPageSize;
            var overview = await sp.GetRequiredService<TeamHomeService>().OverviewAsync(user, ct);
            var page = EssAttendanceService.PaginateWhoIsAway(overview, scope, search, skip ?? 0, take ?? defaultTake);
            return Results.Ok(page);
        }));

        // ---------------- Roster & Shift Swaps ----------------
        g.MapGet("/schedules", (HttpContext http, string? from, string? to, string? month) => Ess(http, async (user, emp, sp, ct) =>
        {
            var svc = sp.GetRequiredService<EssAttendanceService>();
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Now(sp), svc.TimeZone).DateTime);
            DateOnly start, end;
            if (!string.IsNullOrWhiteSpace(month) && DateOnly.TryParseExact(month.Trim() + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var mStart))
            {
                start = mStart;
                end = mStart.AddMonths(1).AddDays(-1);
            }
            else
            {
                start = ParseDate(from, "from") ?? new DateOnly(today.Year, today.Month, 1);
                end = ParseDate(to, "to") ?? start.AddMonths(1).AddDays(-1);
            }
            if (end < start || end.DayNumber - start.DayNumber > 62)
                throw new ValidationFailedException([new FieldError("to", "Date range cannot exceed 62 days and 'to' cannot be earlier than 'from'")]);

            var m = new Masters(sp.GetRequiredService<IDocumentStore>(), user.TenantId);
            var rows = await m.QueryAsync("EmployeeDailySchedule",
                [new("employee", "=", emp), new("work_date", ">=", D.Iso(start)), new("work_date", "<=", D.Iso(end))],
                ct, "work_date", "asc", 100);
            return Results.Ok(new { from = D.Iso(start), to = D.Iso(end), schedules = rows.Select(ScheduleDto) });
        }));

        g.MapGet("/shift-swaps", (Func<HttpContext, Task<IResult>>)(http => Ess(http, async (user, emp, sp, ct) =>
        {
            var m = new Masters(sp.GetRequiredService<IDocumentStore>(), user.TenantId);
            var outgoing = await m.QueryAsync("ShiftSwapRequest", [new("requester", "=", emp)], ct, "swap_date", "desc", 50);
            var incoming = await m.QueryAsync("ShiftSwapRequest", [new("target_employee", "=", emp)], ct, "swap_date", "desc", 50);
            return Results.Ok(new
            {
                outgoing = outgoing.Select(SwapDto),
                incoming = incoming.Select(SwapDto),
            });
        })));

        g.MapPost("/shift-swaps", (HttpContext http, EssShiftSwapRequest body) => Ess(http, async (user, emp, sp, ct) =>
        {
            var docs = sp.GetRequiredService<DocumentService>();
            var doc = await docs.InsertAsync(user, "ShiftSwapRequest", new Dictionary<string, object?>
            {
                ["requester"] = emp,
                ["target_employee"] = body.TargetEmployee,
                ["swap_date"] = body.SwapDate,
                ["target_swap_date"] = string.IsNullOrWhiteSpace(body.TargetSwapDate) ? body.SwapDate : body.TargetSwapDate,
                ["reason"] = body.Reason,
            }, "Created via ESS Mobile", ct);
            if (body.Submit == true)
                doc = await docs.RunActionAsync(user, "ShiftSwapRequest", doc.Name, "Submit for peer acceptance", doc.Version, null, ct);
            return Results.Created($"{Prefix}/shift-swaps/{doc.Name}", SwapDto(doc));
        }));

        g.MapGet("/shift-preferences", (Func<HttpContext, Task<IResult>>)(http => Ess(http, async (user, emp, sp, ct) =>
        {
            var m = new Masters(sp.GetRequiredService<IDocumentStore>(), user.TenantId);
            var rows = await m.QueryAsync("ShiftPreference", [new("employee", "=", emp)], ct, "from_date", "desc", 100);
            return Results.Ok(new { items = rows.Select(PreferenceDto) });
        })));

        g.MapPost("/shift-preferences", (HttpContext http, EssShiftPreferenceRequest body) => Ess(http, async (user, emp, sp, ct) =>
        {
            var docs = sp.GetRequiredService<DocumentService>();
            var doc = await docs.InsertAsync(user, "ShiftPreference", new Dictionary<string, object?>
            {
                ["employee"] = emp,
                ["preference_type"] = string.IsNullOrWhiteSpace(body.PreferenceType) ? "Prefer" : body.PreferenceType,
                ["shift_type"] = body.ShiftType,
                ["from_date"] = body.FromDate,
                ["to_date"] = body.ToDate,
                ["days_of_week"] = body.DaysOfWeek,
                ["weight"] = body.Weight ?? 3,
                ["reason"] = body.Reason,
                ["status"] = "Active",
            }, "Created via ESS Mobile", ct);
            return Results.Created($"{Prefix}/shift-preferences/{doc.Name}", PreferenceDto(doc));
        }));

        // ---------------- Attendance ----------------
        g.MapPost("/attendance/punches", (HttpContext http, EssPunchRequest body) => Ess(http, async (user, emp, sp, ct) =>
        {
            var svc = sp.GetRequiredService<EssAttendanceService>();
            var result = await svc.PunchAsync(user, emp, body, ct);
            var dto = PunchResultDto(result, svc.TimeZone);
            return result.Punch.Status == EssPunchStatus.Rejected
                ? Results.Json(dto, statusCode: StatusCodes.Status422UnprocessableEntity)
                : result.Duplicate ? Results.Ok(dto) : Results.Json(dto, statusCode: StatusCodes.Status201Created);
        }));

        g.MapPost("/attendance/punches/{id:guid}/photo", (HttpContext http, Guid id) => Ess(http, async (user, emp, sp, ct) =>
        {
            Stream content;
            if (http.Request.HasFormContentType)
            {
                var form = await http.Request.ReadFormAsync(ct);
                var file = form.Files.GetFile("photo") ?? form.Files.FirstOrDefault()
                           ?? throw new ValidationFailedException([new FieldError("photo", "Upload a photo in the 'photo' form field")]);
                content = file.OpenReadStream();
            }
            else content = http.Request.Body;
            await using (content)
            {
                var fileId = await sp.GetRequiredService<EssAttendanceService>().AttachPhotoAsync(user, emp, id, content, ct);
                return Results.Ok(new { id, photoFileId = fileId });
            }
        })).DisableAntiforgery();

        g.MapGet("/attendance", (HttpContext http, string? from, string? to) => Ess(http, async (user, emp, sp, ct) =>
        {
            var svc = sp.GetRequiredService<EssAttendanceService>();
            var store = sp.GetRequiredService<IDocumentStore>();
            var m = new Masters(store, user.TenantId);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Now(sp), svc.TimeZone).DateTime);
            var start = ParseDate(from, "from") ?? new DateOnly(today.Year, today.Month, 1);
            var end = ParseDate(to, "to") ?? today;
            if (end < start || end.DayNumber - start.DayNumber > 62)
                throw new ValidationFailedException([new FieldError("to", "Date range cannot exceed 62 days and 'to' cannot be earlier than 'from'")]);

            var punchesTask = sp.GetRequiredService<IEssPunchStore>().ListAsync(user.TenantId, emp, start, end, ct);
            var docsTask = m.QueryAsync("Attendance",
                [new("employee", "=", emp), new("attendance_date", ">=", D.Iso(start)), new("attendance_date", "<=", D.Iso(end))], ct, take: 100);
            var schedsTask = m.QueryAsync("EmployeeDailySchedule",
                [new("employee", "=", emp), new("work_date", ">=", D.Iso(start)), new("work_date", "<=", D.Iso(end))], ct, take: 100);
            var leavesTask = m.QueryAsync("LeaveApplication",
                [new("employee", "=", emp), new("from_date", "<=", D.Iso(end)), new("to_date", ">=", D.Iso(start))], ct, take: 100);
            var empDocTask = m.GetAsync("Employee", emp, ct);

            await Task.WhenAll(punchesTask, docsTask, schedsTask, leavesTask, empDocTask);

            var punches = punchesTask.Result;
            var docs = docsTask.Result.ToDictionary(d => d.Data.Str("attendance_date") ?? "", d => d);
            var scheds = schedsTask.Result.ToDictionary(d => d.Data.Str("work_date") ?? "", d => d);
            var leaves = leavesTask.Result
                .Where(l => l.DocStatus == DocStatus.Submitted || string.Equals(l.WorkflowState, "Approved", StringComparison.OrdinalIgnoreCase))
                .Select(l => (
                    From: D.ToDate(l.Data.GetValueOrDefault("from_date")),
                    To: D.ToDate(l.Data.GetValueOrDefault("to_date")),
                    Type: l.Data.Str("leave_type")))
                .Where(l => l.From is not null && l.To is not null)
                .ToList();

            var holidayDates = new Dictionary<DateOnly, (bool IsWeeklyOff, string? Desc)>();
            var listName = empDocTask.Result?.Data.Str("holiday_list");
            if (string.IsNullOrWhiteSpace(listName))
            {
                var companyName = empDocTask.Result?.Data.Str("company");
                var company = string.IsNullOrWhiteSpace(companyName)
                    ? (await m.QueryAsync("Company", [], ct, take: 1)).FirstOrDefault()
                    : await m.GetAsync("Company", companyName, ct);
                listName = company?.Data.Str("default_holiday_list");
            }
            if (!string.IsNullOrWhiteSpace(listName) && await m.GetAsync("HolidayList", listName, ct) is { } hl)
            {
                foreach (var row in hl.Data.Rows("holidays"))
                {
                    if (D.ToDate(row.GetValueOrDefault("holiday_date")) is { } hd && hd >= start && hd <= end)
                        holidayDates[hd] = (row.Bool("weekly_off"), row.Str("description"));
                }
            }

            var days = new List<object>();
            for (var day = end; day >= start; day = day.AddDays(-1))
            {
                var key = D.Iso(day);
                var dayPunches = punches.Where(p => p.WorkDate == day).ToList();
                docs.TryGetValue(key, out var doc);
                scheds.TryGetValue(key, out var sched);

                string? dayType = null;
                string? dayLabel = null;

                var leave = leaves.FirstOrDefault(l => day >= l.From!.Value && day <= l.To!.Value);
                if (leave.From is not null || string.Equals(doc?.Data.Str("status"), "On Leave", StringComparison.OrdinalIgnoreCase)
                    || !string.IsNullOrWhiteSpace(doc?.Data.Str("leave_application")))
                {
                    dayType = "Timeoff";
                    dayLabel = leave.Type;
                }
                else if (sched?.Data.Bool("is_public_holiday") == true
                         || (sched?.Data.Str("day_category")?.Contains("Holiday", StringComparison.OrdinalIgnoreCase) == true)
                         || (holidayDates.TryGetValue(day, out var hInfo) && !hInfo.IsWeeklyOff))
                {
                    dayType = "Holiday";
                    dayLabel = holidayDates.TryGetValue(day, out var hd) ? hd.Desc : null;
                }
                else if (sched?.Data.Bool("is_rest_day") == true
                         || (sched?.Data.Str("day_category")?.Contains("Rest", StringComparison.OrdinalIgnoreCase) == true)
                         || (sched?.Data.Str("day_category")?.Contains("Off", StringComparison.OrdinalIgnoreCase) == true)
                         || string.Equals(sched?.Data.Str("schedule_type"), "Off", StringComparison.OrdinalIgnoreCase)
                         || (holidayDates.TryGetValue(day, out var wInfo) && wInfo.IsWeeklyOff)
                         || (sched is null && holidayDates.Count == 0 && day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday))
                {
                    dayType = "Dayoff";
                }

                var shiftName = sched?.Data.Str("shift_type");
                if (string.IsNullOrWhiteSpace(shiftName)) shiftName = doc?.Data.Str("shift_type");
                string? FormatShiftTime(object? val) =>
                    DatetimeFieldType.ToZone(val) is { } dt
                        ? TimeZoneInfo.ConvertTime(dt, svc.TimeZone).ToString("HH:mm", CultureInfo.InvariantCulture)
                        : null;
                var shiftStart = FormatShiftTime(sched?.Data.GetValueOrDefault("scheduled_start_datetime"));
                var shiftEnd = FormatShiftTime(sched?.Data.GetValueOrDefault("scheduled_end_datetime"));

                days.Add(new
                {
                    date = key,
                    dayType,
                    dayLabel,
                    shift = shiftName,
                    shiftStart,
                    shiftEnd,
                    attendance = doc is not null ? AttendanceDto(doc) : null,
                    punches = dayPunches.Select(p => PunchDto(p, svc.TimeZone)),
                });
            }
            return Results.Ok(new { from = D.Iso(start), to = D.Iso(end), days });
        }));

        // ---------------- Leave ----------------
        g.MapGet("/leave/types", (HttpContext http, string? asOf) => Ess(http, async (user, emp, sp, ct) =>
        {
            var svc = sp.GetRequiredService<EssAttendanceService>();
            // asOf: the balance of another period, for example next year's allocation when leave in January is requested in December.
            var date = ParseDate(asOf, "asOf") ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Now(sp), svc.TimeZone).DateTime);
            return Results.Ok(new { asOf = D.Iso(date), items = await LeaveTypesAsync(new Masters(sp.GetRequiredService<IDocumentStore>(), user.TenantId), emp, date, ct) });
        }));

        // The same rules as saving the request, without saving: working days, balance and why it would be refused.
        g.MapPost("/leave/preview", (HttpContext http, EssLeaveRequest body) => Ess(http, async (user, emp, sp, ct) =>
        {
            var m = new Masters(sp.GetRequiredService<IDocumentStore>(), user.TenantId);
            var from = ParseDate(body.FromDate, "fromDate") ?? throw new ValidationFailedException([new FieldError("fromDate", "The first day is required")]);
            var to = ParseDate(body.ToDate, "toDate") ?? from;
            if (to < from || to.DayNumber - from.DayNumber > 366)
                throw new ValidationFailedException([new FieldError("toDate", "The last day must be on or after the first day, at most one year later")]);
            var employee = await m.RequireAsync("Employee", emp, "employee", "Employee", ct);
            var type = await m.RequireAsync("LeaveType", body.LeaveType, "leaveType", "Leave type", ct);
            var check = await LeaveMath.EvaluateAsync(m, employee, type, from, to, body.HalfDay, null, ct);
            var errors = check.Errors.ToList();
            if (type.Data.Bool("requires_attachment") && string.IsNullOrWhiteSpace(body.AttachmentFileId))
                errors.Add(new FieldError("attachment", $"{type.Name} needs a supporting document"));
            return Results.Ok(new
            {
                leaveType = type.Name, fromDate = D.Iso(from), toDate = D.Iso(to), totalDays = check.Days,
                balance = check.Balance, balanceAfter = check.Balance - check.Days, canSubmit = errors.Count == 0,
                // A supervisor who goes away without a substitute: the app offers to appoint one (POST /delegations).
                suggestSubstitute = !body.HalfDay && await EssDelegationService.SubstituteMissingAsync(m, emp, from, to, ct),
                errors = errors.Select(e => new { path = e.Path, message = e.Message }),
            });
        }));

        g.MapGet("/leave/applications", (HttpContext http, int? year) => Ess(http, async (user, emp, sp, ct) =>
        {
            var m = new Masters(sp.GetRequiredService<IDocumentStore>(), user.TenantId);
            var y = year ?? Now(sp).Year;
            var items = (await m.QueryAsync("LeaveApplication", [new("employee", "=", emp)], ct, take: 1000))
                .Where(d => d.Data.Date("from_date")?.Year == y || d.Data.Date("to_date")?.Year == y)
                .OrderByDescending(d => d.Data.Str("from_date")).ToList();
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Now(sp), sp.GetRequiredService<EssAttendanceService>().TimeZone).DateTime);
            var cancellations = (await m.QueryAsync("LeaveCancellation", [new("employee", "=", emp), new(StandardFields.WorkflowState, "=", "Pending Approval")], ct, take: 200))
                .Where(c => c.Data.Str("leave_application") is not null).ToLookup(c => c.Data.Str("leave_application")!, c => c.Name);
            return Results.Ok(new { year = y, items = items.Select(d => LeaveDto(d, cancellations[d.Name].FirstOrDefault(), today)) });
        }));

        g.MapPost("/leave/applications", (HttpContext http, EssLeaveRequest body) => Ess(http, async (user, emp, sp, ct) =>
        {
            var docs = sp.GetRequiredService<DocumentService>();
            var payload = new Dictionary<string, object?>
            {
                ["employee"] = emp, ["leave_type"] = body.LeaveType, ["from_date"] = body.FromDate, ["to_date"] = body.ToDate,
                ["half_day"] = body.HalfDay, ["reason"] = body.Reason,
            };
            if (!string.IsNullOrWhiteSpace(body.AttachmentFileId)) payload["attachment"] = body.AttachmentFileId;
            var doc = await docs.InsertAsync(user, "LeaveApplication", payload, ct);
            if (body.Submit != false)
                doc = await docs.RunActionAsync(user, "LeaveApplication", doc.Name, "Submit for approval", doc.Version, null, ct);
            return Results.Json(LeaveDto(doc), statusCode: StatusCodes.Status201Created);
        }));

        g.MapPost("/leave/applications/{name}/withdraw", (HttpContext http, string name) => Ess(http, async (user, emp, sp, ct) =>
        {
            var docs = sp.GetRequiredService<DocumentService>();
            var doc = await OwnAsync(docs, user, "LeaveApplication", name, emp, ct);
            doc = await docs.RunActionAsync(user, "LeaveApplication", name, "Withdraw", doc.Version, null, ct);
            return Results.Ok(LeaveDto(doc));
        }));

        // ---------------- Cancelling approved leave (before it starts; the approver decides) ----------------
        g.MapPost("/leave/applications/{name}/cancel", (HttpContext http, string name, EssLeaveCancelRequest body) => Ess(http, async (user, emp, sp, ct) =>
        {
            var docs = sp.GetRequiredService<DocumentService>();
            await OwnAsync(docs, user, "LeaveApplication", name, emp, ct);
            if (string.IsNullOrWhiteSpace(body.Reason)) throw new ValidationFailedException([new FieldError("reason", "Say why the leave is cancelled")]);
            var doc = await docs.InsertAsync(user, "LeaveCancellation", new Dictionary<string, object?>
            {
                ["employee"] = emp, ["leave_application"] = name, ["reason"] = body.Reason.Trim(),
            }, "Created via ESS Mobile", ct);
            doc = await docs.RunActionAsync(user, "LeaveCancellation", doc.Name, "Submit for approval", doc.Version, null, ct);
            return Results.Json(LeaveCancellationDto(doc), statusCode: StatusCodes.Status201Created);
        }));

        g.MapGet("/leave/cancellations", (Func<HttpContext, Task<IResult>>)(http => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(new { items = (await sp.GetRequiredService<EssRequestService>().MineAsync(user, "LeaveCancellation", "employee", emp, 100, ct)).Select(LeaveCancellationDto) }))));

        g.MapPost("/leave/cancellations/{name}/withdraw", (HttpContext http, string name) => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(LeaveCancellationDto(await sp.GetRequiredService<EssRequestService>().WithdrawAsync(user, "LeaveCancellation", "employee", emp, name, ct)))));

        // ---------------- Payslips ----------------
        g.MapGet("/payslips", (HttpContext http, int? year) => Ess(http, async (user, emp, sp, ct) =>
        {
            var m = new Masters(sp.GetRequiredService<IDocumentStore>(), user.TenantId);
            var y = (year ?? Now(sp).Year).ToString(CultureInfo.InvariantCulture);
            var items = (await m.QueryAsync("Payslip", [new("employee", "=", emp)], ct, take: 500))
                .Where(p => p.DocStatus == DocStatus.Submitted && (p.Data.Str("period") ?? "").StartsWith(y, StringComparison.Ordinal))
                .OrderByDescending(p => p.Data.Str("period"))
                .Select(PayslipSummary);
            return Results.Ok(new { year = y, items });
        }));

        g.MapGet("/payslips/{name}", (HttpContext http, string name) => Ess(http, async (user, emp, sp, ct) =>
        {
            var doc = await new Masters(sp.GetRequiredService<IDocumentStore>(), user.TenantId).GetAsync("Payslip", name, ct);
            if (doc is null || doc.Data.Str("employee") != emp || doc.DocStatus != DocStatus.Submitted)
                throw new DocumentNotFoundException("Payslip", name);
            var d = doc.Data;
            static object Lines(List<Dictionary<string, object?>> rows) =>
                rows.Select(r => new { component = r.Str("salary_component"), amount = r.Dec("amount") });
            return Results.Ok(new
            {
                summary = PayslipSummary(doc),
                earnings = Lines(d.Rows("earnings")),
                deductions = Lines(d.Rows("deductions")),
                workingDays = d.Dec("working_days"), payableDays = d.Dec("payable_days"), unpaidLeaveDays = d.Dec("unpaid_leave_days"),
                employeeContributions = d.Dec("employee_contributions"), pph21 = d.Dec("pph21_withheld"), otherDeductions = d.Dec("other_deductions"),
                bpjs = new { jht = d.Dec("jht_employee"), jp = d.Dec("jp_employee"), kesehatan = d.Dec("kes_employee") },
                ptkpStatus = d.Str("ptkp_status"), terCategory = d.Str("ter_category"),
                // Paid by the company on top of the salary: not part of net pay.
                benefits = Lines(d.Rows("benefits")), totalBenefits = d.Dec("total_benefits"),
                employer = new
                {
                    jht = d.Dec("jht_employer"), jp = d.Dec("jp_employer"), jkk = d.Dec("jkk"), jkm = d.Dec("jkm"), kesehatan = d.Dec("kes_employer"),
                    total = d.Dec("employer_contributions"),
                },
                tax = new
                {
                    method = d.Str("tax_method"), taxableGross = d.Dec("taxable_gross"), terRate = d.Dec("ter_rate"), pph21 = d.Dec("pph21"),
                    borneByGovernment = d.Dec("pph21_dtp"), allowance = d.Dec("tax_allowance"),
                },
                // null when the payroll run did not use attendance.
                attendance = d.Str("attendance_from_date") is null ? null : new
                {
                    from = d.Str("attendance_from_date"), to = d.Str("attendance_to_date"),
                    presentDays = d.Dec("att_present_days"), onTimeDays = d.Dec("att_on_time_days"),
                    lateDays = d.Dec("att_late_days"), lateMinutes = d.Dec("att_late_minutes"),
                    earlyOutDays = d.Dec("att_early_out_days"), earlyOutMinutes = d.Dec("att_early_out_minutes"),
                    noClockInDays = d.Dec("att_no_clock_in_days"), noClockOutDays = d.Dec("att_no_clock_out_days"),
                    absentDays = d.Dec("att_absent_days"), paidTimeOffDays = d.Dec("att_time_off_paid_days"),
                    deductedTimeOffDays = d.Dec("att_time_off_deduction_days"), dayOffDays = d.Dec("att_day_off_days"),
                },
            });
        }));

        // ---------------- Shift swap: peer answer & withdraw ----------------
        g.MapPost("/shift-swaps/{name}/{answer}", (HttpContext http, string name, string answer, EssDecisionBody? body) => Ess(http, async (user, emp, sp, ct) =>
        {
            var docs = sp.GetRequiredService<DocumentService>();
            var doc = await docs.GetAsync(user, "ShiftSwapRequest", name, ct);
            var (action, field) = answer.ToLowerInvariant() switch
            {
                "accept" => ("Accept swap", "target_employee"),
                "decline" => ("Decline swap", "target_employee"),
                "withdraw" => ("Withdraw", "requester"),
                _ => throw new ValidationFailedException([new FieldError("answer", "Use accept, decline or withdraw")]),
            };
            if (doc.Data.Str(field) != emp) throw new DocumentNotFoundException("ShiftSwapRequest", name);
            if (action == "Decline swap" && string.IsNullOrWhiteSpace(body?.Comment))
                throw new ValidationFailedException([new FieldError("comment", "A reason is required to decline")]);
            doc = await docs.RunActionAsync(user, "ShiftSwapRequest", name, action, doc.Version, body?.Comment, ct);
            return Results.Ok(SwapDto(doc));
        }));

        // ---------------- Face registration (face recognition on the phone) ----------------
        g.MapGet("/face", (Func<HttpContext, Task<IResult>>)(http => Ess(http, async (user, emp, sp, ct) =>
        {
            var svc = sp.GetRequiredService<EssRequestService>();
            var (all, active) = await svc.FaceStatusAsync(user, emp, ct);
            var policy = await sp.GetRequiredService<EssAttendanceService>().GetPolicyAsync(user.TenantId, ct);
            return Results.Ok(new
            {
                required = policy.RequireFace, minScore = policy.MinFaceScore, rejectMismatch = policy.RejectFaceMismatch,
                status = active is not null ? "active" : all.FirstOrDefault()?.WorkflowState switch
                {
                    "Pending Verification" => "pending",
                    "Rejected" => "rejected",
                    _ => "none",
                },
                active = active is null ? null : FaceDto(active),
                registrations = all.Select(FaceDto),
            });
        })));

        g.MapGet("/face/template", (Func<HttpContext, Task<IResult>>)(http => Ess(http, async (user, emp, sp, ct) =>
        {
            var result = await sp.GetRequiredService<EssRequestService>().ActiveTemplateAsync(user, emp, ct);
            if (result is not { } r)
                return DocApi.ProblemResult(404, "No verified face registration", "Register your face; HR verifies it before it can be used.");
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new
            {
                registration = r.Registration.Name, modelName = r.Registration.Data.Str("model_name"), modelVersion = r.Registration.Data.Str("model_version"),
                sha256 = r.Registration.Data.Str("template_sha256"), template = r.Template,
            });
        })));

        g.MapPost("/face/registrations", (HttpContext http) => Ess(http, async (user, emp, sp, ct) =>
        {
            if (!http.Request.HasFormContentType)
                throw new ValidationFailedException([new FieldError("photos", "Send multipart/form-data with photo files and a 'template' field")]);
            var form = await http.Request.ReadFormAsync(ct);
            var photos = new List<(byte[], string)>();
            foreach (var file in form.Files.Where(f => f.Name.StartsWith("photo", StringComparison.OrdinalIgnoreCase)).Take(EssRequestService.MaxFacePhotos + 1))
            {
                if (file.Length > FileService.MaxImageBytes)
                    throw new ValidationFailedException([new FieldError(file.Name, "Each photo can be at most 2 MB")]);
                using var ms = new MemoryStream();
                await file.CopyToAsync(ms, ct);
                photos.Add((ms.ToArray(), file.FileName));
            }
            double[]? template;
            try { template = System.Text.Json.JsonSerializer.Deserialize<double[]>(form["template"].ToString()); }
            catch (System.Text.Json.JsonException) { template = null; }
            decimal? Num(string key) => decimal.TryParse(form[key].ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
            var doc = await sp.GetRequiredService<EssRequestService>().RegisterFaceAsync(user, emp, new EssFaceRegistrationInput
            {
                Photos = photos, Template = template ?? [],
                ModelName = form["modelName"].ToString(), ModelVersion = form["modelVersion"].ToString(),
                Consent = bool.TryParse(form["consent"].ToString(), out var consent) && consent,
                QualityScore = Num("qualityScore"), LivenessScore = Num("livenessScore"),
                DeviceId = form["deviceId"].ToString(), AppVersion = form["appVersion"].ToString(),
            }, ct);
            return Results.Json(FaceDto(doc), statusCode: StatusCodes.Status201Created);
        })).DisableAntiforgery();

        g.MapPost("/face/registrations/{name}/withdraw", (HttpContext http, string name) => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(FaceDto(await sp.GetRequiredService<EssRequestService>().WithdrawAsync(user, "FaceRegistration", "employee", emp, name, ct)))));

        // ---------------- Overtime ----------------
        g.MapGet("/overtime", (Func<HttpContext, Task<IResult>>)(http => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(new { items = (await sp.GetRequiredService<EssRequestService>().MineAsync(user, "OvertimeRequest", "employee", emp, 100, ct)).Select(OvertimeDto) }))));

        g.MapPost("/overtime", (HttpContext http, EssOvertimeRequest body) => Ess(http, async (user, emp, sp, ct) =>
            Results.Json(OvertimeDto(await sp.GetRequiredService<EssRequestService>().CreateOvertimeAsync(user, emp, body, ct)), statusCode: StatusCodes.Status201Created)));

        g.MapPost("/overtime/{name}/withdraw", (HttpContext http, string name) => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(OvertimeDto(await sp.GetRequiredService<EssRequestService>().WithdrawAsync(user, "OvertimeRequest", "employee", emp, name, ct)))));

        // ---------------- Attendance correction ----------------
        g.MapGet("/attendance/corrections", (Func<HttpContext, Task<IResult>>)(http => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(new { items = (await sp.GetRequiredService<EssRequestService>().MineAsync(user, "AttendanceCorrection", "employee", emp, 100, ct)).Select(CorrectionDto) }))));

        g.MapPost("/attendance/corrections", (HttpContext http, EssCorrectionRequest body) => Ess(http, async (user, emp, sp, ct) =>
            Results.Json(CorrectionDto(await sp.GetRequiredService<EssRequestService>().CreateCorrectionAsync(user, emp, body, ct)), statusCode: StatusCodes.Status201Created)));

        g.MapPost("/attendance/corrections/{name}/withdraw", (HttpContext http, string name) => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(CorrectionDto(await sp.GetRequiredService<EssRequestService>().WithdrawAsync(user, "AttendanceCorrection", "employee", emp, name, ct)))));

        // ---------------- Biodata change ----------------
        g.MapGet("/profile/biodata", (Func<HttpContext, Task<IResult>>)(http => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(new { categories = await sp.GetRequiredService<EssRequestService>().BiodataAsync(user, emp, ct) }))));

        g.MapGet("/profile/change-requests", (Func<HttpContext, Task<IResult>>)(http => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(new { items = (await sp.GetRequiredService<EssRequestService>().MineAsync(user, "BiodataChangeRequest", "employee", emp, 50, ct)).Select(BiodataDto) }))));

        g.MapPost("/profile/change-requests", (HttpContext http, EssBiodataRequest body) => Ess(http, async (user, emp, sp, ct) =>
            Results.Json(BiodataDto(await sp.GetRequiredService<EssRequestService>().CreateBiodataChangeAsync(user, emp, body, ct)), statusCode: StatusCodes.Status201Created)));

        g.MapPost("/profile/change-requests/{name}/withdraw", (HttpContext http, string name) => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(BiodataDto(await sp.GetRequiredService<EssRequestService>().WithdrawAsync(user, "BiodataChangeRequest", "employee", emp, name, ct)))));

        // ---------------- Attachments for requests ----------------
        g.MapPost("/files/{doctype}/{field}", (HttpContext http, string doctype, string field) => Ess(http, async (user, emp, sp, ct) =>
        {
            if (!http.Request.HasFormContentType)
                throw new ValidationFailedException([new FieldError("file", "Send multipart/form-data with a 'file' field")]);
            var form = await http.Request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault()
                       ?? throw new ValidationFailedException([new FieldError("file", "Upload a file in the 'file' form field")]);
            await using var stream = file.OpenReadStream();
            var id = await sp.GetRequiredService<EssRequestService>().UploadAsync(user, doctype, field, file.FileName, stream, ct);
            return Results.Json(new { fileId = id, fileName = file.FileName, size = file.Length }, statusCode: StatusCodes.Status201Created);
        })).DisableAntiforgery();

        // ---------------- Approvals (Manager) ----------------
        g.MapGet("/approvals", (HttpContext http, string? stage, bool? includeOverrides) => Ess(http, async (user, emp, sp, ct) =>
        {
            var inbox = await sp.GetRequiredService<EssRequestService>().ApprovalInboxAsync(user, includeOverrides == true, ct);
            var items = inbox.Where(i => string.IsNullOrWhiteSpace(stage) || string.Equals(i.Stage, stage, StringComparison.OrdinalIgnoreCase)).ToList();
            return Results.Ok(new
            {
                counts = inbox.GroupBy(i => i.Stage).ToDictionary(g => g.Key, g => g.Count()),
                items = items.Select(ApprovalDto),
            });
        }));

        g.MapGet("/approvals/history", (HttpContext http, int? take) => Ess(http, async (user, emp, sp, ct) =>
        {
            var items = await sp.GetRequiredService<EssRequestService>().ApprovalHistoryAsync(user, Math.Clamp(take ?? 50, 1, 200), ct);
            return Results.Ok(new { items = items.Select(ApprovalDto) });
        }));

        g.MapGet("/approvals/{doctype}/{name}", (HttpContext http, string doctype, string name) => Ess(http, async (user, emp, sp, ct) =>
        {
            var item = (await sp.GetRequiredService<EssRequestService>().ApprovalInboxAsync(user, includeOverrides: true, ct))
                .FirstOrDefault(i => i.Meta.Name == doctype && i.Doc.Name == name);
            var sheet = await EssDocumentSheet.BuildAsync(sp, user, doctype, name, ct);
            if (item is not null)
                return Results.Ok(new { summary = ApprovalDto(item), details = ApprovalDetails(item.Doc), sheet });

            var doc = await sp.GetRequiredService<DocumentService>().GetAsync(user, doctype, name, ct);
            var meta = sp.GetRequiredService<IMetadataProvider>().Current.Get(doctype);
            var historyItem = new EssApproval(meta, doc, "history", [], false);
            return Results.Ok(new { summary = ApprovalDto(historyItem), details = ApprovalDetails(doc), sheet });
        }));

        g.MapGet("/documents/{doctype}/{name}/sheet", (HttpContext http, string doctype, string name) => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(await EssDocumentSheet.BuildAsync(sp, user, doctype, name, ct))));

        g.MapPost("/documents/{doctype}/{name}/action", (HttpContext http, string doctype, string name, EssDecisionBody body) => Ess(http, async (user, emp, sp, ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Action))
                throw new ValidationFailedException([new FieldError("action", "action is required")]);
            var docsSvc = sp.GetRequiredService<DocumentService>();
            var current = await docsSvc.GetAsync(user, doctype, name, ct);
            await docsSvc.RunActionAsync(user, doctype, name, body.Action, current.Version,
                string.IsNullOrWhiteSpace(body.Comment) ? null : body.Comment.Trim(), ct);
            return Results.Ok(await EssDocumentSheet.BuildAsync(sp, user, doctype, name, ct));
        }));

        g.MapPost("/approvals/{doctype}/{name}/{decision}", (HttpContext http, string doctype, string name, string decision, EssDecisionBody? body) =>
            Ess(http, async (user, emp, sp, ct) =>
            {
                // The workflow decides who may act (supervisor, project approver, HR); the action matching the decision is
                // chosen from the actions available to this user in the document's current state.
                var doc = await sp.GetRequiredService<EssRequestService>().DecideAsync(user, doctype, name, decision, body?.Action, body?.Comment, ct);
                return Results.Ok(new { doctype, name, state = doc.WorkflowState, docstatus = (int)doc.DocStatus });
            }));

        // ---------------- 360 feedback ----------------
        g.MapGet("/feedback/requests", (Func<HttpContext, Task<IResult>>)(http => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(new { items = (await sp.GetRequiredService<EssFeedbackService>().RequestsAsync(user, emp, ct)).Select(d => EssFeedbackService.RequestDto(d, false)) }))));

        g.MapGet("/feedback/requests/{name}", (HttpContext http, string name) => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(EssFeedbackService.RequestDto(await sp.GetRequiredService<EssFeedbackService>().GetAsync(user, emp, name, ct), true))));

        g.MapPut("/feedback/requests/{name}", (HttpContext http, string name, EssFeedbackSave body) => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(EssFeedbackService.RequestDto(await sp.GetRequiredService<EssFeedbackService>().SaveAsync(user, emp, name, body, ct), true))));

        g.MapGet("/feedback/results", (Func<HttpContext, Task<IResult>>)(http => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(new { items = (await sp.GetRequiredService<EssFeedbackService>().ResultsAsync(user, emp, ct)).Select(EssFeedbackService.ResultDto) }))));

        // ---------------- Goals (OKR) ----------------
        g.MapGet("/goals", (HttpContext http, string? scope, string? period) => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(new { items = (await sp.GetRequiredService<EssGoalService>().ListAsync(user, emp, scope, period, ct)).Select(d => EssGoalService.Dto(d, false)) })));

        g.MapGet("/goals/{name}", (HttpContext http, string name) => Ess(http, async (user, emp, sp, ct) =>
        {
            var svc = sp.GetRequiredService<EssGoalService>();
            var doc = await svc.GetAsync(user, name, ct);
            return Results.Ok(EssGoalService.Dto(doc, true, await svc.TitleOfAsync(user, doc.Data.Str("parent_objective"), ct)));
        }));

        g.MapPut("/goals/{name}/key-results/{index:int}", (HttpContext http, string name, int index, EssKeyResultCheckIn body) => Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(EssGoalService.Dto(await sp.GetRequiredService<EssGoalService>().CheckInAsync(user, emp, name, index, body, ct), true))));

        // ---------------- Notifications, push devices, expense claims ----------------
        g.MapEssMobileApi();
        g.MapEssManagerApi();
        g.MapEssTicketApi();
        g.MapEssRecordApi();

        return app;
    }

    // ------------------------------------------------------------------ helpers

    internal static string? PhotoUrl(string? photo) =>
        string.IsNullOrWhiteSpace(photo) ? null
        : photo.StartsWith('/') || photo.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? photo
        : $"/files/{Uri.EscapeDataString(photo)}";

    internal static Task<IResult> Ess(HttpContext http, Func<UserContext, string, IServiceProvider, CancellationToken, Task<IResult>> action) =>
        DocApi.RunAuthenticated(http, async (user, sp) =>
            user.Attr("employee") is { Length: > 0 } emp
                ? await action(user, emp, sp, http.RequestAborted)
                : DocApi.ProblemResult(403, "Account not linked to an employee",
                    "This account has no linked employee record ('employee' claim). Ask HR to link your account to an employee profile."));

    private static DateTimeOffset Now(IServiceProvider sp) => (sp.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();

    private static DateOnly? ParseDate(string? value, string field) =>
        string.IsNullOrWhiteSpace(value) ? null
        : DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d
        : throw new ValidationFailedException([new FieldError(field, "Date format must be yyyy-MM-dd")]);

    private static async Task<Document> OwnAsync(DocumentService docs, UserContext user, string docType, string name, string emp, CancellationToken ct)
    {
        var doc = await docs.GetAsync(user, docType, name, ct);
        return doc.Data.Str("employee") == emp ? doc : throw new DocumentNotFoundException(docType, name);
    }

    private static object PunchDto(EssPunch p, TimeZoneInfo zone) => new
    {
        id = p.Id, type = p.PunchType, status = p.Status,
        reasons = p.Reasons.Select(r => new { code = r, message = EssReason.Message(r) }),
        punchTime = p.PunchTime, localTime = TimeZoneInfo.ConvertTime(p.PunchTime, zone).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
        workDate = D.Iso(p.WorkDate), location = p.LocationCode, distanceMeters = p.DistanceM,
        latitude = p.Latitude, longitude = p.Longitude, accuracyMeters = p.AccuracyM,
        isOffline = p.IsOffline, hasPhoto = p.PhotoFileId is not null, photoUrl = PhotoUrl(p.PhotoFileId),
        attendance = p.AttendanceName, processError = p.ProcessError,
    };

    private static object PunchResultDto(EssPunchResult r, TimeZoneInfo zone) => new
    {
        id = r.Punch.Id, type = r.Punch.PunchType, status = r.Punch.Status, duplicate = r.Duplicate,
        reasons = r.Punch.Reasons.Select(code => new { code, message = EssReason.Message(code) }),
        punchTime = r.Punch.PunchTime, serverTime = r.Punch.ServerTime,
        localTime = TimeZoneInfo.ConvertTime(r.Punch.PunchTime, zone).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
        workDate = D.Iso(r.Punch.WorkDate),
        location = r.Site is null ? null : new { code = r.Site.Code, name = r.Site.Name, distanceMeters = r.Punch.DistanceM, radiusMeters = r.Site.RadiusM },
    };

    private static object AttendanceDto(Document d) => new
    {
        name = d.Name, date = d.Data.Str("attendance_date"), status = d.Data.Str("status"),
        checkIn = DatetimeFieldType.ToZone(d.Data.GetValueOrDefault("check_in")), checkOut = DatetimeFieldType.ToZone(d.Data.GetValueOrDefault("check_out")),
        workingHours = d.Data.Dec("working_hours"), lateMinutes = d.Data.Dec("late_minutes"), leaveApplication = d.Data.Str("leave_application"),
        code = d.Data.Str("attendance_code"), codeFinal = d.Data.Bool("code_final"), earlyOutMinutes = d.Data.Dec("early_out_minutes"),
        source = d.Data.Str("source"), notes = d.Data.Str("ess_flags"),
    };

    private static object FaceDto(Document d) => new
    {
        name = d.Name, state = d.WorkflowState ?? "Draft", active = d.Data.Bool("is_active"),
        photos = new[] { d.Data.Str("photo_1"), d.Data.Str("photo_2"), d.Data.Str("photo_3") }.Where(p => p is not null).Count(),
        modelName = d.Data.Str("model_name"), modelVersion = d.Data.Str("model_version"), sha256 = d.Data.Str("template_sha256"),
        dimensions = d.Data.Dec("template_dimensions"), verifiedAt = DatetimeFieldType.ToZone(d.Data.GetValueOrDefault("verified_at")),
        created = d.Created,
    };

    private static object OvertimeDto(Document d) => new
    {
        name = d.Name, date = d.Data.Str("overtime_date"), hours = d.Data.Dec("hours"), dayType = d.Data.Str("day_type"),
        weightedHours = d.Data.Dec("weighted_hours"), project = d.Data.Str("project"), reason = d.Data.Str("reason"),
        approver = d.Data.Str("approver"), projectApprover = d.Data.Str("project_approver"), period = d.Data.Str("period"),
        state = d.WorkflowState ?? "Draft", docstatus = (int)d.DocStatus,
    };

    private static object CorrectionDto(Document d) => new
    {
        name = d.Name, date = d.Data.Str("attendance_date"), correctionType = d.Data.Str("correction_type"),
        recordedCheckIn = DatetimeFieldType.ToZone(d.Data.GetValueOrDefault("current_check_in")),
        recordedCheckOut = DatetimeFieldType.ToZone(d.Data.GetValueOrDefault("current_check_out")), recordedCode = d.Data.Str("current_code"),
        checkIn = DatetimeFieldType.ToZone(d.Data.GetValueOrDefault("requested_check_in")),
        checkOut = DatetimeFieldType.ToZone(d.Data.GetValueOrDefault("requested_check_out")),
        reason = d.Data.Str("reason"), attachment = d.Data.Str("attachment"), approver = d.Data.Str("approver"),
        state = d.WorkflowState ?? "Draft", docstatus = (int)d.DocStatus,
    };

    private static object BiodataDto(Document d) => new
    {
        name = d.Name, category = d.Data.Str("category"), reason = d.Data.Str("reason"), attachment = d.Data.Str("attachment"),
        changes = d.Data.Rows("changes").Select(r => new { field = r.Str("field"), label = r.Str("label"), currentValue = r.Str("current_value"), newValue = r.Str("new_value") }),
        state = d.WorkflowState ?? "Draft", docstatus = (int)d.DocStatus, created = d.Created,
    };

    private static object LeaveDto(Document d) => new
    {
        name = d.Name, leaveType = d.Data.Str("leave_type"), fromDate = d.Data.Str("from_date"), toDate = d.Data.Str("to_date"),
        halfDay = d.Data.Bool("half_day"), totalDays = d.Data.Dec("total_days"), reason = d.Data.Str("reason"),
        approver = d.Data.Str("leave_approver"), state = d.WorkflowState ?? "Draft", docstatus = (int)d.DocStatus,
    };

    /// <summary>In the employee's own list: also whether a cancellation is pending and whether one can be asked for.</summary>
    private static object LeaveDto(Document d, string? cancellation, DateOnly today) => new
    {
        name = d.Name, leaveType = d.Data.Str("leave_type"), fromDate = d.Data.Str("from_date"), toDate = d.Data.Str("to_date"),
        halfDay = d.Data.Bool("half_day"), totalDays = d.Data.Dec("total_days"), reason = d.Data.Str("reason"),
        approver = d.Data.Str("leave_approver"), state = d.WorkflowState ?? "Draft", docstatus = (int)d.DocStatus,
        pendingCancellation = cancellation,
        canRequestCancellation = cancellation is null && d.WorkflowState == Approval.Approved && d.Data.Date("from_date") > today,
    };

    private static object LeaveCancellationDto(Document d) => new
    {
        name = d.Name, leaveApplication = d.Data.Str("leave_application"), leaveType = d.Data.Str("leave_type"),
        fromDate = d.Data.Str("from_date"), toDate = d.Data.Str("to_date"), totalDays = d.Data.Dec("total_days"), reason = d.Data.Str("reason"),
        approver = d.Data.Str("approver"), state = d.WorkflowState ?? "Draft", docstatus = (int)d.DocStatus, created = d.Created,
    };

    private static object PayslipSummary(Document p) => new
    {
        name = p.Name, period = p.Data.Str("period"), grossEarnings = p.Data.Dec("gross_earnings"), netPay = p.Data.Dec("net_pay"),
        pph21 = p.Data.Dec("pph21_withheld"), pdfUrl = $"/api/print/Payslip/{Uri.EscapeDataString(p.Name)}/pdf",
    };

    private static async Task<List<object>> LeaveTypesAsync(Masters m, string emp, DateOnly today, CancellationToken ct) =>
        (await EssLeave.BalancesAsync(m, emp, today, ct)).Select(b => (object)new
        {
            leaveType = b.LeaveType, isPaid = b.IsPaid, isAnnualQuota = b.IsAnnualQuota, requiresAttachment = b.RequiresAttachment,
            maxConsecutiveDays = b.MaxConsecutiveDays, allocated = b.Allocated, used = b.Used, pending = b.Pending, balance = b.Balance, available = b.Available,
            validFrom = b.ValidFrom, validTo = b.ValidTo,
        }).ToList();

    private static object ApprovalDto(EssApproval item)
    {
        var d = item.Doc;
        var x = d.Data;
        var (title, amount) = d.DocType switch
        {
            "LeaveApplication" => ($"{x.Str("leave_type")} {x.Str("from_date")} to {x.Str("to_date")} ({x.Dec("total_days"):0.#} days)", (decimal?)null),
            "LeaveCancellation" => ($"Cancel {x.Str("leave_type")} {x.Str("from_date")} to {x.Str("to_date")} ({x.Dec("total_days"):0.#} days)", (decimal?)null),
            "PurchaseRequest" => ($"Purchase Request: {x.Str("purpose")}", (decimal?)x.Dec("total_estimate")),
            "TrainingRequest" => ($"Training: {x.Str("training_title") ?? x.Str("training_program")}", (decimal?)x.Dec("estimated_cost")),
            "ITServiceRequest" => ($"IT service: {x.Str("item_name") ?? x.Str("catalog_item")}", (decimal?)x.Dec("total")),
            "ITAccessRequest" => ($"IT access: {x.Str("request_type")} {x.Str("system")} ({x.Str("access_level")})", (decimal?)null),
            "JobRequisition" => ($"Job requisition: {x.Str("job_title") ?? x.Str("position") ?? d.Name}", (decimal?)null),
            "OvertimeRequest" => ($"Overtime {x.Str("overtime_date")} {x.Dec("hours"):0.#} hours", (decimal?)null),
            "ShiftSwapRequest" => ($"Shift swap {x.Str("swap_date")} with {x.Str("target_employee_name") ?? x.Str("target_employee")}", (decimal?)null),
            "AttendanceCorrection" => ($"Attendance correction {x.Str("attendance_date")}: {x.Str("correction_type")}", (decimal?)null),
            "FaceRegistration" => ("Face registration", (decimal?)null),
            "BiodataChangeRequest" => ($"Biodata change: {x.Str("category")}", (decimal?)null),
            "ExpenseClaim" => ($"Expense Claim: {x.Str("purpose")}", (decimal?)x.Dec("total_claimed")),
            _ => ($"Employee Advance: {x.Str("purpose")}", (decimal?)x.Dec("advance_amount")),
        };
        return new
        {
            doctype = d.DocType, doctypeTitle = item.Meta.Title, name = d.Name,
            employee = x.Str("employee") ?? x.Str("requester") ?? x.Str("requested_by") ?? x.Str("hiring_manager"),
            employeeName = x.Str("employee_name") ?? x.Str("requester_name") ?? x.Str("requested_for_name"),
            title, amount, reason = x.Str("reason") ?? x.Str("justification") ?? x.Str("purpose"), state = d.WorkflowState, stage = item.Stage, isOverride = item.IsOverride,
            submittedAt = d.Modified,
            actions = item.Actions.Select(a => new { action = a.Action, kind = a.Kind, toState = a.ToState, requireComment = a.RequireComment }),
        };
    }

    /// <summary>What the approver needs to decide: requested vs recorded values, photos and attachments (as <c>/files/{id}</c> URLs).</summary>
    private static object ApprovalDetails(Document d)
    {
        var x = d.Data;
        string? Url(string field) => x.Str(field) is { } id ? $"/files/{Uri.EscapeDataString(id)}" : null;
        return d.DocType switch
        {
            "FaceRegistration" => new
            {
                photos = new[] { Url("photo_1"), Url("photo_2"), Url("photo_3") }.Where(u => u is not null),
                modelName = x.Str("model_name"), modelVersion = x.Str("model_version"), dimensions = x.Dec("template_dimensions"),
                qualityScore = x.Dec("quality_score"), livenessScore = x.Dec("liveness_score"),
                consentAt = DatetimeFieldType.ToZone(x.GetValueOrDefault("consent_at")), deviceId = x.Str("device_id"),
            },
            "AttendanceCorrection" => CorrectionDto(d),
            "BiodataChangeRequest" => BiodataDto(d) is var b ? new { request = b, attachment = Url("attachment") } : null,
            "OvertimeRequest" => OvertimeDto(d),
            "LeaveApplication" => LeaveDto(d) is var l ? new { request = l, attachment = Url("attachment") } : null,
            "LeaveCancellation" => LeaveCancellationDto(d),
            "ShiftSwapRequest" => SwapDto(d),
            "ExpenseClaim" => EssMobileEndpoints.ClaimDto(d),
            _ => (object)x.Where(kv => kv.Value is string or decimal or bool or long or int).ToDictionary(kv => kv.Key, kv => kv.Value),
        };
    }

    private static object ScheduleDto(Document d) => new
    {
        name = d.Name,
        workDate = d.Data.Str("work_date"),
        scheduleType = d.Data.Str("schedule_type"),
        dayCategory = d.Data.Str("day_category"),
        shiftType = d.Data.Str("shift_type"),
        scheduledStart = DatetimeFieldType.ToZone(d.Data.GetValueOrDefault("scheduled_start_datetime")),
        scheduledEnd = DatetimeFieldType.ToZone(d.Data.GetValueOrDefault("scheduled_end_datetime")),
        isPublicHoliday = d.Data.Bool("is_public_holiday"),
        isRestDay = d.Data.Bool("is_rest_day"),
        isLocked = d.Data.Bool("is_locked"),
        sourceType = d.Data.Str("source_type"),
    };

    private static object SwapDto(Document d) => new
    {
        name = d.Name,
        requester = d.Data.Str("requester"),
        requesterName = d.Data.Str("requester_name"),
        targetEmployee = d.Data.Str("target_employee"),
        targetEmployeeName = d.Data.Str("target_employee_name"),
        swapDate = d.Data.Str("swap_date"),
        targetSwapDate = d.Data.Str("target_swap_date"),
        requesterShift = d.Data.Str("requester_shift_type"),
        targetShift = d.Data.Str("target_shift_type"),
        reason = d.Data.Str("reason"),
        state = d.WorkflowState,
        modified = d.Modified,
    };

    private static object PreferenceDto(Document d) => new
    {
        name = d.Name,
        employee = d.Data.Str("employee"),
        preferenceType = d.Data.Str("preference_type"),
        shiftType = d.Data.Str("shift_type"),
        fromDate = d.Data.Str("from_date"),
        toDate = d.Data.Str("to_date"),
        daysOfWeek = d.Data.Str("days_of_week"),
        weight = (int)d.Data.Dec("weight"),
        reason = d.Data.Str("reason"),
        status = d.Data.Str("status"),
    };
}

public sealed record EssLeaveRequest(string? LeaveType, string? FromDate, string? ToDate, bool HalfDay, string? Reason, bool? Submit, string? AttachmentFileId = null);
public sealed record EssLeaveCancelRequest(string? Reason);
public sealed record EssShiftSwapRequest(string TargetEmployee, string SwapDate, string? TargetSwapDate, string? Reason, bool? Submit);
public sealed record EssShiftPreferenceRequest(string? PreferenceType, string? ShiftType, string? FromDate, string? ToDate, string? DaysOfWeek, int? Weight, string? Reason);
/// <param name="Action">Optional: the exact workflow action when the state offers several (e.g. "Approve (HR)").</param>
public sealed record EssDecisionBody(string? Comment, string? Action = null);
