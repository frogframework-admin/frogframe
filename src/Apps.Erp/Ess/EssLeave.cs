using Apps.Erp.Hooks;
using Framework.Documents;

namespace Apps.Erp.Ess;

/// <summary>
/// Leave balance of one leave type for one employee (ESS leave endpoints and the home page). <c>Used</c> counts approved
/// requests, <c>Pending</c> those waiting for a decision; <c>Balance</c> = allocated − used and <c>Available</c> also takes off
/// the pending days, because that is what a new request may still ask for.
/// </summary>
public sealed record EssLeaveBalance(string LeaveType, bool IsPaid, bool IsAnnualQuota, bool RequiresAttachment, decimal MaxConsecutiveDays,
    decimal? Allocated, decimal? Used, decimal? Pending, decimal? Balance, string? ValidFrom, string? ValidTo)
{
    public decimal? Available => Balance - (Pending ?? 0);
}

internal static class EssLeave
{
    /// <summary>
    /// Active leave types the employee may use, with the balance in the allocation valid on <paramref name="today"/> (quota
    /// types only). Types for the other gender are left out. Shared by the ESS API and the home page.
    /// </summary>
    internal static async Task<List<EssLeaveBalance>> BalancesAsync(Masters m, string emp, DateOnly today, CancellationToken ct)
    {
        var allocations = (await m.QueryAsync("LeaveAllocation", [new("employee", "=", emp)], ct, take: 200))
            .Where(a => a.DocStatus == DocStatus.Submitted).ToList();
        // Only applications that can overlap an allocation valid today count: skip years of history.
        var windowStart = allocations.Where(a => a.Data.Date("from_date") <= today && today <= a.Data.Date("to_date"))
            .Select(a => a.Data.Date("from_date") ?? today).DefaultIfEmpty(today).Min();
        var apps = (await m.QueryAsync("LeaveApplication", [new("employee", "=", emp), new("to_date", ">=", D.Iso(windowStart))], ct, take: 1000))
            .Where(LeaveMath.Active).ToList();
        var employee = await m.GetAsync("Employee", emp, ct);
        var result = new List<EssLeaveBalance>();
        foreach (var type in await m.QueryAsync("LeaveType", [], ct, take: 200))
        {
            if (type.Data.ContainsKey("is_active") && type.Data["is_active"] is false) continue;
            if (employee is not null && !LeaveMath.AppliesTo(type, employee)) continue;
            var quota = type.Data.Bool("is_annual_quota");
            var alloc = quota ? allocations.FirstOrDefault(a => a.Data.Str("leave_type") == type.Name
                                                                && a.Data.Date("from_date") <= today && today <= a.Data.Date("to_date")) : null;
            decimal? allocated = null, used = null, pending = null, balance = null;
            if (alloc is not null)
            {
                var from = alloc.Data.Date("from_date"); var to = alloc.Data.Date("to_date");
                var inWindow = apps.Where(a => a.Data.Str("leave_type") == type.Name && Hr.Overlaps(from, to, a.Data.Date("from_date"), a.Data.Date("to_date"))).ToList();
                allocated = alloc.Data.Dec("total_leaves");
                // A pending request is submitted too (docstatus 1): the workflow state tells it from an approved one.
                static bool IsPending(Document a) => a.WorkflowState?.StartsWith("Pending", StringComparison.Ordinal) == true;
                used = inWindow.Where(a => a.DocStatus == DocStatus.Submitted && !IsPending(a)).Sum(a => a.Data.Dec("total_days"));
                pending = inWindow.Where(IsPending).Sum(a => a.Data.Dec("total_days"));
                balance = allocated - used;
            }
            result.Add(new EssLeaveBalance(type.Name, type.Data.Bool("is_paid"), quota, type.Data.Bool("requires_attachment"),
                type.Data.Dec("max_consecutive_days"), allocated, used, pending, balance, alloc?.Data.Str("from_date"), alloc?.Data.Str("to_date")));
        }
        return result;
    }
}
