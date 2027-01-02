using Framework.Documents;
using Framework.Hooks;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Hooks;

/// <summary>
/// Approval delegation: a supervisor appoints a substitute for a period. The substitute must be an active employee with a login,
/// periods of one supervisor do not overlap, and two people cannot stand in for each other at the same time. Saving moves the
/// waiting requests (<see cref="ErpEvents.DelegationChanged"/>); new ones follow <see cref="Hr.DelegateOfAsync"/>.
/// </summary>
public sealed class ApprovalDelegationHook(IDocumentStore store, TimeProvider clock, IUserDirectory? users = null, INotificationStore? inbox = null)
    : IBeforeValidate<ApprovalDelegation>, IAfterSave<ApprovalDelegation>
{
    public const int MaxDays = 90;

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var prev = c.Previous?.Data;
        var today = Hr.Today(clock);
        var errors = new Errors();
        var status = d.Str("status") ?? "Active";

        if (prev is not null)
        {
            if (prev.Str("status") != "Active") throw Errors.One("status", $"{c.Doc.Name} is closed. Make a new delegation.");
            if (prev.Str("delegator") != d.Str("delegator")) errors.Add("delegator", "The supervisor cannot be changed. End this delegation and make a new one.");
            if (prev.Str("delegate") != d.Str("delegate")) errors.Add("delegate", "The substitute cannot be changed. End this delegation and make a new one.");
        }
        else if (status != "Active") errors.Add("status", "A new delegation is active");

        var from = d.Date("from_date") ?? throw Errors.One("from_date", "The first day is required");
        var to = d.Date("to_date") ?? throw Errors.One("to_date", "The last day is required");
        if (status != "Active")
        {
            // Stopped: before it started it is cancelled, otherwise today was the last day.
            if (from > today) d["status"] = "Cancelled";
            else if (to > today) d["to_date"] = D.Iso(today);
            errors.ThrowIfAny();
            return;
        }

        if (prev?.Date("from_date") != from && from < today) errors.Add("from_date", "The first day cannot be in the past");
        if (to < from) errors.Add("to_date", "The last day must be on or after the first day");
        else if (prev?.Date("to_date") != to && to < today) errors.Add("to_date", "The last day cannot be in the past");
        else if (to.DayNumber - from.DayNumber >= MaxDays) errors.Add("to_date", $"A delegation lasts at most {MaxDays} days. For longer, HR makes an Acting assignment.");

        var delegator = await Approval.ActiveEmployeeAsync(m, d.Str("delegator"), ct);
        var substitute = await m.RequireAsync("Employee", d.Str("delegate"), "delegate", "Employee", ct);
        if (substitute.Name == delegator.Name) errors.Add("delegate", "Choose someone else as the substitute");
        else if (substitute.Data.Str("status") == Hr.Left) errors.Add("delegate", $"{substitute.Data.Str("full_name") ?? substitute.Name} has left the company");
        else if (users is not null && !(await users.ListAsync(c.Doc.TenantId, ct)).Any(u => u.Attr("employee") == substitute.Name))
            errors.Add("delegate", $"{substitute.Data.Str("full_name") ?? substitute.Name} has no login, so they cannot approve");
        errors.ThrowIfAny();

        bool Meets(Document x) => x.Name != c.Doc.Name && Hr.Overlaps(from, to, x.Data.Date("from_date"), x.Data.Date("to_date"));
        if ((await m.QueryAsync("ApprovalDelegation", [new("delegator", "=", delegator.Name), new("status", "=", "Active")], ct, take: 200)).FirstOrDefault(Meets) is { } other)
            errors.Add("from_date", $"Overlaps with {other.Name} ({other.Data.Str("from_date")} to {other.Data.Str("to_date")})");
        if ((await m.QueryAsync("ApprovalDelegation", [new("delegator", "=", substitute.Name), new("delegate", "=", delegator.Name), new("status", "=", "Active")], ct, take: 200)).FirstOrDefault(Meets) is { } mutual)
            errors.Add("delegate", $"{substitute.Data.Str("full_name") ?? substitute.Name} delegated to you in this period ({mutual.Name})");
        errors.ThrowIfAny();

        var away = (await m.QueryAsync("LeaveApplication", [new("employee", "=", substitute.Name), new("workflow_state", "=", Approval.Approved)], ct, take: 200))
            .FirstOrDefault(l => Hr.Overlaps(from, to, l.Data.Date("from_date"), l.Data.Date("to_date")));
        if (away is not null)
            c.Messages.Add($"{substitute.Data.Str("full_name") ?? substitute.Name} is on leave from {away.Data.Str("from_date")} to {away.Data.Str("to_date")}. On those days requests stay with you.");
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        var prev = c.Previous?.Data;
        string[] watched = ["status", "from_date", "to_date"];
        if (prev is not null && watched.All(f => prev.Str(f) == d.Str(f)) && prev.Bool("include_expenses") == d.Bool("include_expenses")) return;
        ErpEvents.Emit(c, ErpEvents.DelegationChanged, new() { ["delegator"] = d.Str("delegator"), ["delegate"] = d.Str("delegate") });

        if (users is null || inbox is null) return;
        var who = d.Str("delegator_name") ?? d.Str("delegator");
        var period = $"{d.Str("from_date")} to {d.Str("to_date")}";
        var (subject, body) = d.Str("status") == "Active"
            ? ($"You approve for {who} from {period}", $"Requests that wait for {who} come to you in this period{(d.Bool("include_expenses") ? "" : ", except expense claims, advances and purchase requests")}.")
            : ($"You no longer approve for {who}", $"The delegation {c.Doc.Name} has stopped. Requests that still wait go back to {who}.");
        await Notify.ToEmployeesAsync(users, inbox, c.Doc.TenantId, [d.Str("delegate")], subject, body, c.Doc.DocType, c.Doc.Name,
            $"delegation|{c.Doc.Name}|{c.Doc.Version}", ct);
    }
}
