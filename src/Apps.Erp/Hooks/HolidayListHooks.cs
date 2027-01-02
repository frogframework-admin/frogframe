using Framework.Administration;
using Framework.Documents;
using Framework.Hooks;
using Framework.Persistence;
using Framework.Security;
using Framework.Web;
using Framework.Web.Home;
using Microsoft.Extensions.DependencyInjection;

namespace Apps.Erp.Hooks;

/// <summary>
/// Holidays without a date. The yearly list is seeded with holidays whose date the government announces later (Idul Fitri, Nyepi …);
/// until someone fills them in, those days count as working days for leave, schedules and attendance.
/// </summary>
public static class HolidayDates
{
    /// <summary>Warning on the holiday list form and on the administrator's home page.</summary>
    public static IServiceCollection AddErpHolidays(this IServiceCollection services)
    {
        services.AddDocHook<HolidayList, HolidayListHook>();
        services.AddAdminCheck<HolidayDatesAdminCheck>();
        return services;
    }

    public static IReadOnlyList<string> Missing(Document list) =>
        list.Data.Rows("holidays").Where(r => r.Date("holiday_date") is null).Select(r => r.Str("description") ?? "?").ToList();

    /// <summary>Lists that are still in use (the last day has not passed) and have holidays without a date.</summary>
    internal static async Task<IReadOnlyList<(Document List, IReadOnlyList<string> Missing)>> OpenListsAsync(Masters m, DateOnly today, CancellationToken ct) =>
        (await m.QueryAsync("HolidayList", [new FilterClause("to_date", ">=", D.Iso(today))], ct, take: 200))
            .Select(l => (List: l, Missing: Missing(l))).Where(x => x.Missing.Count > 0).ToList();

    /// <summary>Tells the people who keep the calendar, at most once a month per list.</summary>
    internal static async Task RemindAsync(IServiceProvider sp, string tenant, Document list, CancellationToken ct)
    {
        var missing = Missing(list);
        if (missing.Count == 0 || sp.GetService<IUserDirectory>() is not { } users || sp.GetService<INotificationStore>() is not { } inbox) return;
        var today = Hr.Today(sp.GetService<TimeProvider>() ?? TimeProvider.System);
        foreach (var role in new[] { ErpRoles.HrTimeAttendance, ErpRoles.HrAdmin })
            await Notify.ToRoleAsync(users, inbox, tenant, role, $"{missing.Count} holidays in {list.Name} have no date yet",
                $"Until they are filled in, these count as working days: {string.Join(", ", missing)}.", "HolidayList", list.Name, $"holidays|{list.Name}|{today:yyyy-MM}", ct);
    }
}

public sealed class HolidayList { }

/// <summary>Saving a holiday list: says which holidays still need a date. Not an error, because some dates are announced later.</summary>
public sealed class HolidayListHook : IBeforeValidate<HolidayList>
{
    public Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        if (HolidayDates.Missing(c.Doc) is { Count: > 0 } missing)
            c.Messages.Add($"{missing.Count} holidays have no date yet and count as working days: {string.Join(", ", missing)}");
        return Task.CompletedTask;
    }
}

/// <summary>Administrator's home page: holiday lists in use with holidays that have no date.</summary>
public sealed class HolidayDatesAdminCheck(IDocumentStore store, TimeProvider clock) : IAdminCheck
{
    public string Id => "erp.holidays";

    public async Task<IReadOnlyList<AdminFinding>> RunAsync(UserContext admin, CancellationToken ct = default)
    {
        var open = await HolidayDates.OpenListsAsync(new Masters(store, admin.TenantId), Hr.Today(clock), ct);
        if (open.Count == 0) return [];
        return [new("erp.holidays.undated", AdminArea.Other, AdminSeverity.Warning, "{0} holidays have no date and count as working days",
            open.Sum(x => x.Missing.Count), open.Count == 1 ? $"/app/HolidayList/{Uri.EscapeDataString(open[0].List.Name)}" : "/app/HolidayList",
            open.SelectMany(x => x.Missing).Take(3).ToList())];
    }
}
