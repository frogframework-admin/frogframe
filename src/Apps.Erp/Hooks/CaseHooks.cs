using System.Globalization;
using Framework.Documents;
using Framework.Hooks;
using Framework.Jobs;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Apps.Erp.Hooks;

public sealed class Case { }
public sealed class CaseTeam { }

/// <summary>
/// Case management rules (docs/guides/case-management.md), kept free of I/O so they can be tested directly:
/// workflow states, SLA targets, when a resolution needs supervisor approval, and when a target was missed.
/// </summary>
public static class CaseRules
{
    public const string New = "New", InProgress = "In Progress", AwaitingRequester = "Awaiting Requester", Escalated = "Escalated",
        PendingApproval = "Pending Approval", Resolved = "Resolved", Closed = "Closed", Cancelled = "Cancelled";

    public static readonly IReadOnlyList<string> OpenStates = [New, InProgress, AwaitingRequester, Escalated, PendingApproval];

    /// <summary>Resolutions that give the customer money or goods: always approved by a supervisor.</summary>
    public static readonly IReadOnlyList<string> ApprovalResolutions = ["Refund", "Credit note", "Compensation"];

    public static readonly IReadOnlyList<string> StaffRoles = [ErpRoles.CaseAgent, ErpRoles.CaseSupervisor, ErpRoles.CaseAdmin];

    public static bool IsOpen(string? state) => state is null || OpenStates.Contains(state);

    public static bool IsStaff(UserContext user) => StaffRoles.Any(user.HasRole);

    /// <summary>
    /// A resolution needs supervisor approval when the case type says so, when it is a refund, credit note or
    /// compensation, or when a compensation amount is above the threshold (threshold 0: any amount).
    /// </summary>
    public static bool RequiresApproval(bool typeRequiresApproval, string? resolutionType, decimal compensation, decimal threshold) =>
        typeRequiresApproval
        || (resolutionType is not null && ApprovalResolutions.Contains(resolutionType))
        || (compensation > 0 && compensation > Math.Max(threshold, 0));

    /// <summary>The target row of an SLA policy for a priority (null: no target, so no due dates).</summary>
    public static (decimal ResponseHours, decimal ResolutionHours)? Target(IEnumerable<IDictionary<string, object?>> targets, string? priority)
    {
        var row = targets.FirstOrDefault(r => r.Str("priority") == priority);
        return row is null ? null : (row.Dec("first_response_hours"), row.Dec("resolution_hours"));
    }

    /// <summary>Calendar hours after <paramref name="opened"/>, to the second.</summary>
    public static DateTimeOffset Due(DateTimeOffset opened, decimal hours) => opened.AddSeconds((double)Math.Round(hours * 3600m));

    /// <summary>
    /// Missed targets. A target counts as missed when it was met late, or when it is still open and its due time has
    /// passed. A stopped clock (cancelled before a response) keeps the flag it had.
    /// </summary>
    public static (bool? Response, bool? Resolution) Breaches(DateTimeOffset? responseDue, DateTimeOffset? responded,
        DateTimeOffset? resolutionDue, DateTimeOffset? resolved, bool open, DateTimeOffset now)
    {
        bool? response = responseDue is not { } rd ? false : responded is { } r ? r > rd : open ? now > rd : null;
        bool? resolution = resolutionDue is not { } sd ? false : resolved is { } s ? s > sd : open ? now > sd : null;
        return (response, resolution);
    }

    /// <summary>The value of a field, null when absent (IDictionary has no GetValueOrDefault).</summary>
    public static object? Value(IDictionary<string, object?> d, string key) => d.TryGetValue(key, out var v) ? v : null;

    public static string Stamp(DateTimeOffset t) => t.ToUniversalTime().ToString(DatetimeFieldType.Format, CultureInfo.InvariantCulture);

    public static DateTimeOffset? Time(object? value) => value switch
    {
        DateTimeOffset x => x,
        DateTime x => new DateTimeOffset(DateTime.SpecifyKind(x, DateTimeKind.Utc)),
        string s when DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) => t,
        _ => null,
    };

    /// <summary>Active member of the team, or its supervisor.</summary>
    public static bool IsTeamMember(IDictionary<string, object?> team, string? employee) =>
        employee is not null &&
        (team.Str("supervisor") == employee || team.Rows("members").Any(r => r.Str("employee") == employee && r.Bool("is_active")));

    /// <summary>Recomputes the breach flags in the document data.</summary>
    public static void ApplyBreaches(IDictionary<string, object?> d, bool open, DateTimeOffset now)
    {
        var (response, resolution) = Breaches(Time(Value(d, "first_response_due")), Time(Value(d, "first_responded_at")),
            Time(Value(d, "resolution_due")), Time(Value(d, "resolved_at")), open, now);
        if (response is { } r) d["response_breached"] = r;
        if (resolution is { } s) d["resolution_breached"] = s;
    }
}

/// <summary>
/// Case: defaults from the case type, category and settings (priority, team, SLA policy, contact details), checks
/// (requester kind, category of the type, assignee in the team, employees raise cases only for themselves), SLA due
/// dates, whether the resolution needs approval, the timestamps of each step and the escalation counters.
/// </summary>
public sealed class CaseHook(IDocumentStore store, TimeProvider? clock = null) : IBeforeValidate<Case>, IBeforeTransition<Case>
{
    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var prev = c.Previous?.Data;
        var now = Now;
        var errors = new Errors();

        var type = await m.RequireAsync("CaseType", d.Str("case_type"), "case_type", "Case type", ct);
        if (!type.Data.Bool("is_active") && prev?.Str("case_type") != type.Name)
            errors.Add("case_type", $"Case type {type.Name} is not active");

        // Who raised it.
        var requester = d.Str("requester_type") ?? "Customer";
        d["requester_type"] = requester;
        switch (type.Data.Str("requester_kind"))
        {
            case "Customer" when requester != "Customer":
                errors.Add("requester_type", $"Case type {type.Name} is for customer cases"); break;
            case "Employee" when requester != "Employee":
                errors.Add("requester_type", $"Case type {type.Name} is for employee cases"); break;
        }
        if (requester == "Employee")
        {
            d["customer"] = null; d["customer_name"] = null; d["contact"] = null;
            if (!CaseRules.IsStaff(c.User) && !c.User.IsAdmin && d.Str("employee") != c.User.Attr("employee"))
                errors.Add("employee", "You can only raise a case for yourself");
            if (await m.GetAsync("Employee", d.Str("employee"), ct) is { } emp)
            {
                d.SetIfEmpty("contact_name", emp.Data.Str("full_name"));
                d.SetIfEmpty("contact_email", emp.Data.Str("work_email"));
                d.SetIfEmpty("contact_phone", emp.Data.Str("mobile"));
            }
        }
        else
        {
            d["employee"] = null; d["employee_name"] = null;
            if (d.Str("contact") is { } contactName && await m.GetAsync("Contact", contactName, ct) is { } contact)
            {
                d.SetIfEmpty("contact_name", contact.Data.Str("full_name"));
                d.SetIfEmpty("contact_email", contact.Data.Str("email"));
                d.SetIfEmpty("contact_phone", contact.Data.Str("mobile") ?? contact.Data.Str("phone"));
            }
            if (await m.GetAsync("Customer", d.Str("customer"), ct) is { } customer)
            {
                d.SetIfEmpty("contact_name", customer.Data.Str("customer_name"));
                d.SetIfEmpty("contact_email", customer.Data.Str("email"));
                d.SetIfEmpty("contact_phone", customer.Data.Str("phone"));
            }
        }

        // Classification and routing defaults.
        Document? category = null;
        if (d.Str("category") is { } categoryName)
        {
            category = await m.RequireAsync("CaseCategory", categoryName, "category", "Category", ct);
            if (category.Data.Str("case_type") is { } categoryType && categoryType != type.Name)
                errors.Add("category", $"Category {categoryName} belongs to case type {categoryType}");
        }
        var settings = await m.SingleAsync("CaseSettings", ct);
        var typeChanged = prev is not null && prev.Str("case_type") != type.Name;
        if (typeChanged) d["sla_policy"] = null;
        d.SetIfEmpty("priority", type.Data.Str("default_priority") ?? "3 - Medium");
        d.SetIfEmpty("team", category?.Data.Str("default_team") ?? type.Data.Str("default_team") ?? settings.Str("default_team"));
        d.SetIfEmpty("sla_policy", type.Data.Str("sla_policy") ?? settings.Str("default_sla_policy"));
        d.SetIfEmpty("opened_at", CaseRules.Stamp(now));

        // The assignee works in the team.
        if (d.Str("assigned_to") is { } assignee)
        {
            if (d.Str("team") is not { } teamName) errors.Add("team", "Choose the team before assigning the case");
            else if (await m.GetAsync("CaseTeam", teamName, ct) is { } team && !CaseRules.IsTeamMember(team.Data, assignee))
                errors.Add("assigned_to", $"{assignee} is not an active member of team {teamName}");
        }

        // SLA due dates: set when missing, and again when the priority, policy or type changes.
        var slaChanged = prev is null || typeChanged || prev.Str("priority") != d.Str("priority") || prev.Str("sla_policy") != d.Str("sla_policy");
        if (slaChanged || d.Str("resolution_due") is null)
            await ApplyDueDatesAsync(m, d, ct);

        // Updates: date and author default to now and the current user.
        var me = c.User.Attr("employee");
        foreach (var row in d.Rows("updates"))
        {
            row.SetIfEmpty("update_date", CaseRules.Stamp(now));
            row.SetIfEmpty("author", me);
        }
        // Contacting the requester is a first response.
        if (d.Str("first_responded_at") is null)
        {
            var contacted = d.Rows("updates").Where(r => r.Str("update_type") == "Customer contact")
                .Select(r => CaseRules.Time(CaseRules.Value(r, "update_date"))).OfType<DateTimeOffset>().ToList();
            if (contacted.Count > 0) d["first_responded_at"] = CaseRules.Stamp(contacted.Min());
        }

        d["requires_approval"] = CaseRules.RequiresApproval(type.Data.Bool("requires_approval"), d.Str("resolution_type"),
            d.Dec("compensation_amount"), settings.Dec("approval_threshold"));
        CaseRules.ApplyBreaches(d, CaseRules.IsOpen(c.Doc.WorkflowState), now);
        errors.ThrowIfAny();
    }

    private static async Task ApplyDueDatesAsync(Masters m, IDictionary<string, object?> d, CancellationToken ct)
    {
        var policy = await m.GetAsync("CaseSLAPolicy", d.Str("sla_policy"), ct);
        var opened = CaseRules.Time(CaseRules.Value(d, "opened_at"));
        if (policy is null || opened is null || CaseRules.Target(policy.Data.Rows("targets"), d.Str("priority")) is not { } target)
        {
            d["first_response_due"] = null;
            d["resolution_due"] = null;
            return;
        }
        d["first_response_due"] = CaseRules.Stamp(CaseRules.Due(opened.Value, target.ResponseHours));
        d["resolution_due"] = CaseRules.Stamp(CaseRules.Due(opened.Value, target.ResolutionHours));
    }

    public async Task BeforeTransitionAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        var now = Now;
        var me = c.User.Attr("employee");
        var m = new Masters(store, c.Doc.TenantId);
        var team = await m.GetAsync("CaseTeam", d.Str("team"), ct);

        switch (c.ToState)
        {
            case CaseRules.InProgress when c.FromState == CaseRules.New:
                // Accepting is the first response; an unassigned case goes to the team member who accepts it.
                d.SetIfEmpty("first_responded_at", CaseRules.Stamp(now));
                if (d.Str("assigned_to") is null)
                {
                    if (team is null || !CaseRules.IsTeamMember(team.Data, me))
                        throw Errors.One("assigned_to", "Assign the case to a member of the team, or accept it as a team member");
                    d["assigned_to"] = me;
                    d["assigned_to_name"] = await m.StrAsync("Employee", me, "full_name", ct);
                }
                break;
            case CaseRules.InProgress when c.FromState == CaseRules.Resolved:
                d["reopen_count"] = (long)d.Dec("reopen_count") + 1;
                d["resolved_at"] = null;
                d["approved_by"] = null;
                break;
            case CaseRules.Escalated:
                d["is_escalated"] = true;
                d["escalation_level"] = (long)d.Dec("escalation_level") + 1;
                d.SetIfEmpty("escalated_to", team?.Data.Str("supervisor"));
                break;
            case CaseRules.Resolved:
                d["resolved_at"] = CaseRules.Stamp(now);
                if (c.FromState == CaseRules.PendingApproval) d["approved_by"] = me;
                break;
            case CaseRules.Closed:
            case CaseRules.Cancelled:
                d["closed_at"] = CaseRules.Stamp(now);
                break;
        }
        CaseRules.ApplyBreaches(d, CaseRules.IsOpen(c.ToState), now);
    }
}

/// <summary>Case team: member names from the employee records, no duplicate members, the supervisor is an active employee.</summary>
public sealed class CaseTeamHook(IDocumentStore store) : IBeforeValidate<CaseTeam>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var errors = new Errors();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var rows = d.Rows("members");
        for (var i = 0; i < rows.Count; i++)
        {
            var employee = rows[i].Str("employee");
            if (employee is null) continue;
            if (!seen.Add(employee)) { errors.Add($"members[{i}].employee", $"{employee} is listed twice"); continue; }
            rows[i]["employee_name"] = await m.StrAsync("Employee", employee, "full_name", ct);
        }
        if (d.Str("supervisor") is { } supervisor && await m.GetAsync("Employee", supervisor, ct) is { } boss && boss.Data.Str("status") == Hr.Left)
            errors.Add("supervisor", $"{supervisor} has left the company");
        errors.ThrowIfAny();
    }
}

/// <summary>
/// Hourly: marks open cases whose first-response or resolution due time has passed (the flags the list view filters
/// on), and tells the assignee and the team supervisor once per case and target (Case Settings › Notify on SLA breach).
/// </summary>
public sealed class CaseSlaJob : IScheduledJob
{
    public string Name => "Erp.CaseSla";
    public string Schedule => "@hourly";

    public async Task ExecuteAsync(ScheduledJobContext context, CancellationToken ct)
    {
        var store = context.Services.GetRequiredService<IDocumentStore>();
        var docs = context.Services.GetRequiredService<DocumentService>();
        var now = (context.Services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        var users = context.Services.GetService<IUserDirectory>();
        var inbox = context.Services.GetService<INotificationStore>();
        var tenant = context.TenantId;
        var m = new Masters(store, tenant);
        var sys = UserContext.System(tenant);
        var settings = await m.SingleAsync("CaseSettings", ct);
        var notify = !settings.ContainsKey("notify_on_breach") || settings.Bool("notify_on_breach");

        foreach (var doc in await m.QueryAsync("Case", [new FilterClause("docstatus", "=", 0)], ct, "created", "desc", 5000))
        {
            if (!CaseRules.IsOpen(doc.WorkflowState)) continue;
            var d = doc.Data;
            var (response, resolution) = CaseRules.Breaches(CaseRules.Time(CaseRules.Value(d, "first_response_due")),
                CaseRules.Time(CaseRules.Value(d, "first_responded_at")), CaseRules.Time(CaseRules.Value(d, "resolution_due")),
                CaseRules.Time(CaseRules.Value(d, "resolved_at")), open: true, now);
            var newResponse = response == true && !d.Bool("response_breached");
            var newResolution = resolution == true && !d.Bool("resolution_breached");
            if (!newResponse && !newResolution) continue;

            try
            {
                // The case hook recomputes both flags on save.
                await docs.UpdateAsync(sys, "Case", doc.Name, doc.Version, new Dictionary<string, object?>
                {
                    ["response_breached"] = response == true, ["resolution_breached"] = resolution == true,
                }, ct);
            }
            catch (Exception ex) when (ex is ConcurrencyException or ValidationFailedException or DocumentNotFoundException)
            {
                continue; // edited at the same moment or no longer valid: the next run tries again
            }

            if (!notify || users is null || inbox is null) continue;
            var supervisor = await m.StrAsync("CaseTeam", d.Str("team"), "supervisor", ct);
            var recipients = new[] { d.Str("assigned_to"), supervisor };
            var subject = d.Str("subject") ?? doc.Name;
            if (newResponse)
                await Notify.ToEmployeesAsync(users, inbox, tenant, recipients, $"First response overdue: {doc.Name}",
                    $"{subject}. The requester has not been contacted within the SLA.", "Case", doc.Name, $"case:{doc.Name}:response", ct);
            if (newResolution)
                await Notify.ToEmployeesAsync(users, inbox, tenant, recipients, $"Resolution overdue: {doc.Name}",
                    $"{subject}. The case is past its resolution due time.", "Case", doc.Name, $"case:{doc.Name}:resolution", ct);
        }
    }
}
