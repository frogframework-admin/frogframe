using System.Globalization;
using Framework.Documents;
using Framework.Hooks;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Hooks;

/// <summary>
/// IT requests that need a line manager: the approver is the manager of the employee the request is for, or the substitute the
/// manager appointed (<see cref="Hr.ResolveApproversAsync"/>). Set while the request is a draft and again when it is submitted;
/// afterwards only the delegation job moves it.
/// </summary>
public sealed class ItRequestApproverHook(IDocumentStore store, TimeProvider clock)
    : IBeforeValidate<ITServiceRequest>, IBeforeTransition<ITServiceRequest>, IBeforeValidate<ITAccessRequest>, IBeforeTransition<ITAccessRequest>
{
    public Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocType == "ITServiceRequest") ItTicket.ProtectReplies(c);
        return c.Doc.WorkflowState is null or "Draft" ? ResolveAsync(c, ct) : Task.CompletedTask;
    }

    public async Task BeforeTransitionAsync(HookContext c, CancellationToken ct)
    {
        if (c.FromState == "Draft") await ResolveAsync(c, ct);
        if (c.ToState == "Fulfilled") c.Doc.Data.SetIfEmpty("fulfilled_at", ItTicket.Stamp(clock.GetUtcNow()));
    }

    private async Task ResolveAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var field = c.Doc.DocType == "ITAccessRequest" ? "manager_approver" : "approver";
        c.Doc.Data[field] = await m.GetAsync("Employee", c.Doc.Data.Str("requested_for"), ct) is { } person
            ? (await Hr.ResolveApproversAsync(m, person, null, Hr.Today(clock), ct, "reports_to")).LineApprover : null;
    }
}

internal static class ItTicket
{
    public static string Stamp(DateTimeOffset t) => t.ToUniversalTime().ToString(DatetimeFieldType.Format, CultureInfo.InvariantCulture);

    /// <summary>
    /// The conversation of a ticket is a record: someone who does not work in IT can add replies in their own name, not change
    /// or remove what was written, nor write in the name of someone else.
    /// </summary>
    public static void ProtectReplies(HookContext c)
    {
        if (c.User.IsAdmin || c.User.HasRole(ErpRoles.ItServiceDesk) || c.User.HasRole(ErpRoles.ItAdmin)) return;
        static string Key(IDictionary<string, object?> r) => string.Join('\u001f', r.Str("note_date"), r.Str("author"), r.Str("note"), r.Str("attachment"));
        var before = c.Previous?.Data.Rows("comments") ?? [];
        var after = c.Doc.Data.Rows("comments");
        if (after.Count < before.Count || !before.Select(Key).SequenceEqual(after.Take(before.Count).Select(Key)))
            throw Errors.One("comments", "Earlier replies cannot be changed or removed. Add a new one.");
        var me = c.User.Attr("employee");
        if (after.Skip(before.Count).Any(r => r.Str("author") is { } author && author != me))
            throw Errors.One("comments", "You can only write in your own name");
    }
}

/// <summary>
/// IT incident: the assignment group follows the category when none was chosen, and each step records its time (first response,
/// resolved, closed) and how often the incident was reopened.
/// </summary>
public sealed class ITIncidentHook(IDocumentStore store, TimeProvider clock) : IBeforeValidate<ITIncident>, IBeforeTransition<ITIncident>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        ItTicket.ProtectReplies(c);
        var d = c.Doc.Data;
        if (d.Str("assignment_group") is null && d.Str("category") is { } category)
            d["assignment_group"] = await new Masters(store, c.Doc.TenantId).StrAsync("ITServiceCategory", category, "default_group", ct);
    }

    public Task BeforeTransitionAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        var now = ItTicket.Stamp(clock.GetUtcNow());
        switch (c.ToState)
        {
            case "In Progress" when c.FromState == "Resolved":
                d["reopen_count"] = (long)d.Dec("reopen_count") + 1;
                d["resolved_at"] = null;
                break;
            case "In Progress": d.SetIfEmpty("responded_at", now); break;
            case "Resolved": d["resolved_at"] = now; break;
            case "Closed" or "Cancelled": d["closed_at"] = now; break;
        }
        return Task.CompletedTask;
    }
}

/// <summary>
/// Inbox notifications (and so push) of help tickets: HR cases, IT incidents and IT service requests. The people who handle a
/// ticket (assignee, otherwise the team) hear of a new ticket, an answer and a reopened one; the employee hears when it is
/// taken up, when a question waits for them, when there is a reply and when it is resolved. Never the person who acted.
/// </summary>
public sealed class TicketNotifier(IDocumentStore store, IUserDirectory? users = null, INotificationStore? inbox = null)
    : IAfterSave<Case>, IAfterSave<ITIncident>, IAfterSave<ITServiceRequest>
{
    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (users is null || inbox is null) return;
        var d = c.Doc.Data;
        var prev = c.Previous?.Data;
        var name = c.Doc.Name;
        var isCase = c.Doc.DocType == "Case";
        var isRequest = c.Doc.DocType == "ITServiceRequest";
        var state = c.Doc.WorkflowState;
        var from = c.Previous?.WorkflowState;
        var changed = c.Previous is null || state != from;
        var me = c.User.Attr("employee");
        string?[] requester = isCase ? [d.Str("employee")] : [d.Str("requested_by"), d.Str("requested_for")];
        var byRequester = me is not null && requester.Contains(me);
        var who = d.Str("employee_name") ?? d.Str("customer_name") ?? d.Str("requester_name") ?? "";
        var about = d.Str("subject") ?? d.Str("short_description") ?? d.Str("item_name") ?? name;

        if (changed)
            switch (state)
            {
                case "New" when c.Previous is null:
                    await HandlersAsync($"New {c.Meta.Title.ToLowerInvariant()} from {who}", about, "new"); break;
                case "Awaiting Requester" or "On Hold":
                    await RequesterAsync(state == "On Hold" ? $"{name} is on hold" : $"{name} needs your answer",
                        state == "On Hold" ? about : $"{about}. Open the ticket to read the question and reply.", "wait"); break;
                case "In Progress" when from is "Awaiting Requester" && byRequester:
                    await HandlersAsync($"{who} answered {name}", about, "answered"); break;
                case "In Progress" when from is "Resolved":
                    await HandlersAsync($"{name} was reopened", about, "reopened");
                    await RequesterAsync($"{name} was reopened", about, "reopened"); break;
                case "In Progress" when from is "New":
                    await RequesterAsync($"{name} is being handled", about, "started"); break;
                case "In Progress" when from is "Escalated" or "Pending Approval":
                    await HandlersAsync($"{name} is back with you", about, "returned"); break;
                case "Escalated":
                    await ToAsync([d.Str("escalated_to"), await SupervisorAsync()], $"{name} was escalated to you", about, "escalated"); break;
                case "Pending Approval" when isCase:
                    if (await SupervisorAsync() is { } boss && boss != d.Str("assigned_to")) await ToAsync([boss], $"Case {name} awaits your approval", about, "approval");
                    else await RoleAsync(ErpRoles.CaseSupervisor, $"Case {name} awaits your approval", about, "approval");
                    break;
                case "In Fulfillment":
                    await HandlersAsync($"{name} is ready to be fulfilled", $"{about} for {who}", "fulfil");
                    await RequesterAsync(from == "Pending Approval" ? $"{name} was approved" : $"{name} is being handled", about, "fulfil"); break;
                case "Resolved":
                    await RequesterAsync($"{name} is resolved", $"{about}. Check the result: close the ticket, or reopen it if the problem is still there.", "resolved"); break;
                case "Closed" or "Cancelled" when !isRequest:
                    await RequesterAsync($"{name}: {state}", about, "end"); break;
            }

        if (d.Str("assigned_to") is { } assignee && assignee != me && c.Previous is not null && prev!.Str("assigned_to") != assignee)
            await ToAsync([assignee], $"{name} was assigned to you", about, "assigned");

        // Text written without a workflow step.
        if (prev is null) return;
        if (!changed && byRequester && d.Str("additional_information") is { } info && info != prev.Str("additional_information"))
            await HandlersAsync($"{who} added information to {name}", about, "info");
        if (!isCase && d.Rows("comments").Count > prev.Rows("comments").Count)
        {
            if (byRequester) await HandlersAsync($"{who} replied on {name}", about, "reply");
            else await RequesterAsync($"New reply on {name}", about, "reply");
        }

        Task RequesterAsync(string subject, string body, string kind) => ToAsync(requester, subject, body, kind);

        async Task HandlersAsync(string subject, string body, string kind)
        {
            var people = d.Str("assigned_to") is { } one ? [one] : await TeamAsync();
            if (people.Count > 0) await ToAsync(people, subject, body, kind);
            else await RoleAsync(isCase ? ErpRoles.CaseSupervisor : ErpRoles.ItServiceDesk, subject, body, kind);
        }

        Task ToAsync(IEnumerable<string?> employees, string subject, string body, string kind) =>
            Notify.ToEmployeesAsync(users, inbox, c.Doc.TenantId, employees.Where(e => e != me), subject, body, c.Doc.DocType, name, Key(kind), ct);

        Task RoleAsync(string role, string subject, string body, string kind) =>
            Notify.ToRoleAsync(users, inbox, c.Doc.TenantId, role, subject, body, c.Doc.DocType, name, Key(kind), ct);

        string Key(string kind) => $"ticket|{name}|{c.Doc.Version}|{kind}";

        async Task<Document?> TeamDocAsync() => isCase
            ? await new Masters(store, c.Doc.TenantId).GetAsync("CaseTeam", d.Str("team"), ct)
            : await new Masters(store, c.Doc.TenantId).GetAsync("ITAssignmentGroup", d.Str("assignment_group"), ct);

        async Task<string?> SupervisorAsync() => (await TeamDocAsync())?.Data.Str(isCase ? "supervisor" : "manager");

        async Task<List<string?>> TeamAsync() =>
            (await TeamDocAsync())?.Data.Rows("members").Where(r => r.Bool("is_active")).Select(r => r.Str("employee")).Where(e => e is not null).ToList() ?? [];
    }
}
