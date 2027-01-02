using System.Globalization;
using Apps.Erp.Home;
using Apps.Erp.Hooks;
using Framework.Documents;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Apps.Erp.Ess;

public sealed record EssTicketReply(string? Text);
public sealed record EssTicketActionBody(string? Comment, decimal? Rating);

/// <summary>
/// ESS endpoints for supervisors (team of the day, handing approvals to a substitute) and for help tickets to HR and IT
/// (<c>/api/ess/v1</c>). Documentation: docs/guides/ess-mobile-api.md sections 23–25.
/// </summary>
public static class EssManagerEndpoints
{
    public const int MaxLeaveDays = 92;

    public static IEndpointRouteBuilder MapEssManagerApi(this IEndpointRouteBuilder g)
    {
        // ---------------- Team of the day ----------------
        g.MapGet("/team/today", (HttpContext http, string? date, string? leaveTo) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var zone = sp.GetRequiredService<EssAttendanceService>().TimeZone;
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime((sp.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow(), zone).DateTime);
            var day = Date(date, "date") ?? today;
            if (day > today || today.DayNumber - day.DayNumber > 31)
                throw new ValidationFailedException([new FieldError("date", "Choose today or one of the last 31 days")]);
            var until = Date(leaveTo, "leaveTo") ?? day.AddDays(14);
            if (until < day || until.DayNumber - day.DayNumber > MaxLeaveDays)
                throw new ValidationFailedException([new FieldError("leaveTo", $"At most {MaxLeaveDays} days after the date")]);

            var (members, leaves) = await sp.GetRequiredService<TeamHomeService>().TeamDayAsync(user.TenantId, emp, day, day, until, ct);
            return Results.Ok(new
            {
                date = D.Iso(day),
                total = members.Count,
                counts = members.GroupBy(x => x.Code).ToDictionary(x => x.Key, x => x.Count()),
                items = members.Select(x => new
                {
                    employee = x.Employee, fullName = x.FullName, jobTitle = x.Position, photoUrl = EssEndpoints.PhotoUrl(x.Photo), status = x.Code,
                    checkIn = x.CheckIn, checkOut = x.CheckOut, lateMinutes = x.LateMinutes, scheduledStart = x.ScheduledStart, scheduledEnd = x.ScheduledEnd,
                    dayOffReason = x.Code == "day_off" ? x.Detail : null,
                    leave = x.LeaveType is null ? null : new { leaveType = x.LeaveType, fromDate = x.LeaveFrom, toDate = x.LeaveTo },
                }),
                leaveTo = D.Iso(until),
                leaves = leaves.Select(l => new
                {
                    name = l.Name, employee = l.Data.Str("employee"), fullName = l.Data.Str("employee_name"), leaveType = l.Data.Str("leave_type"),
                    fromDate = l.Data.Str("from_date"), toDate = l.Data.Str("to_date"), halfDay = l.Data.Bool("half_day"), totalDays = l.Data.Dec("total_days"),
                    state = l.WorkflowState,
                }),
            });
        }));

        // ---------------- Approval delegation ----------------
        g.MapGet("/delegations", (Func<HttpContext, Task<IResult>>)(http => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var (mine, forOthers) = await sp.GetRequiredService<EssDelegationService>().ListAsync(user, emp, ct);
            var today = Hr.Today(sp.GetService<TimeProvider>() ?? TimeProvider.System);
            return Results.Ok(new { items = mine.Select(d => DelegationDto(d, today)), forOthers = forOthers.Select(d => DelegationDto(d, today)) });
        })));

        g.MapGet("/delegations/candidates", (HttpContext http, string? search, int? take) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(new { items = await sp.GetRequiredService<EssDelegationService>().CandidatesAsync(user, emp, search, Math.Clamp(take ?? 30, 1, 100), ct) })));

        g.MapPost("/delegations", (HttpContext http, EssDelegationRequest body) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var doc = await sp.GetRequiredService<EssDelegationService>().CreateAsync(user, emp, body, ct);
            return Results.Json(DelegationDto(doc, Hr.Today(sp.GetService<TimeProvider>() ?? TimeProvider.System)), statusCode: StatusCodes.Status201Created);
        }));

        g.MapPost("/delegations/{name}/end", (HttpContext http, string name) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(DelegationDto(await sp.GetRequiredService<EssDelegationService>().EndAsync(user, emp, name, ct),
                Hr.Today(sp.GetService<TimeProvider>() ?? TimeProvider.System)))));
        return g;
    }

    public static IEndpointRouteBuilder MapEssTicketApi(this IEndpointRouteBuilder g)
    {
        g.MapGet("/tickets/options", (Func<HttpContext, Task<IResult>>)(http => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(await sp.GetRequiredService<EssTicketService>().OptionsAsync(user, ct)))));

        g.MapGet("/tickets", (HttpContext http, bool? open, int? take) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(new { items = await sp.GetRequiredService<EssTicketService>().ListAsync(user, emp, open, Math.Clamp(take ?? 50, 1, 200), ct) })));

        g.MapPost("/tickets", (HttpContext http, EssTicketRequest body) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var svc = sp.GetRequiredService<EssTicketService>();
            var doc = await svc.CreateAsync(user, emp, body, ct);
            return Results.Json(await svc.GetAsync(user, emp, body.Type!.Trim(), doc.Name, ct), statusCode: StatusCodes.Status201Created);
        }));

        g.MapGet("/tickets/{type}/{name}", (HttpContext http, string type, string name) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(await sp.GetRequiredService<EssTicketService>().GetAsync(user, emp, type, name, ct))));

        g.MapPost("/tickets/{type}/{name}/reply", (HttpContext http, string type, string name, EssTicketReply body) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var svc = sp.GetRequiredService<EssTicketService>();
            await svc.ReplyAsync(user, emp, type, name, body.Text, ct);
            return Results.Ok(await svc.GetAsync(user, emp, type, name, ct));
        }));

        g.MapPost("/tickets/{type}/{name}/{action}", (HttpContext http, string type, string name, string action, EssTicketActionBody? body) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var svc = sp.GetRequiredService<EssTicketService>();
            await svc.ActAsync(user, emp, type, name, action, body?.Comment, body?.Rating, ct);
            return Results.Ok(await svc.GetAsync(user, emp, type, name, ct));
        }));
        return g;
    }

    private static object DelegationDto(Document d, DateOnly today)
    {
        var x = d.Data;
        var active = x.Str("status") == "Active";
        return new
        {
            name = d.Name, supervisor = x.Str("delegator"), supervisorName = x.Str("delegator_name"), @delegate = x.Str("delegate"), delegateName = x.Str("delegate_name"),
            fromDate = x.Str("from_date"), toDate = x.Str("to_date"), includeExpenses = x.Bool("include_expenses"), reason = x.Str("reason"),
            status = !active ? x.Str("status")!.ToLowerInvariant() : x.Date("to_date") < today ? "ended" : x.Date("from_date") > today ? "planned" : "active",
        };
    }

    private static DateOnly? Date(string? value, string field) =>
        string.IsNullOrWhiteSpace(value) ? null
        : DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d
        : throw new ValidationFailedException([new FieldError(field, "Date format must be yyyy-MM-dd")]);
}
