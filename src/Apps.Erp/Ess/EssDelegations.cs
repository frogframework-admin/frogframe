using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Ess;

/// <param name="Delegate">Employee who approves in the period.</param>
/// <param name="IncludeExpenses">False: expense claims, advances and purchase requests stay with the supervisor (default true).</param>
public sealed record EssDelegationRequest(string? Delegate, string? FromDate, string? ToDate, string? Reason, bool? IncludeExpenses);

public sealed record EssDelegateCandidate(string Employee, string FullName, string? JobTitle, string? OrganizationUnit, string? PhotoUrl);

/// <summary>
/// Handing approvals to a substitute from the ESS app. Created as the employee: the Approval Delegation hook checks the period and
/// the substitute, and moves the requests that are waiting.
/// </summary>
public sealed class EssDelegationService(DocumentService docs, IDocumentStore store, TimeProvider clock, IUserDirectory users)
{
    /// <summary>What the employee handed over and what was handed to them, newest first.</summary>
    public async Task<(IReadOnlyList<Document> Mine, IReadOnlyList<Document> ForOthers)> ListAsync(UserContext user, string employee, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var mine = await m.QueryAsync("ApprovalDelegation", [new("delegator", "=", employee)], ct, "from_date", "desc", 50);
        var others = await m.QueryAsync("ApprovalDelegation", [new("delegate", "=", employee), new("status", "=", "Active"), new("to_date", ">=", D.Iso(Hr.Today(clock)))], ct, "from_date", "desc", 50);
        return (mine, others);
    }

    public Task<Document> CreateAsync(UserContext user, string employee, EssDelegationRequest req, CancellationToken ct) =>
        docs.InsertAsync(user, "ApprovalDelegation", new Dictionary<string, object?>
        {
            ["delegator"] = employee, ["delegate"] = req.Delegate, ["from_date"] = req.FromDate, ["to_date"] = req.ToDate ?? req.FromDate,
            ["reason"] = req.Reason, ["include_expenses"] = req.IncludeExpenses ?? true,
        }, "Created via ESS Mobile", ct);

    /// <summary>Stops a delegation now (or cancels one that has not started).</summary>
    public async Task<Document> EndAsync(UserContext user, string employee, string name, CancellationToken ct)
    {
        var doc = await docs.GetAsync(user, "ApprovalDelegation", name, ct);
        if (doc.Data.Str("delegator") != employee) throw new DocumentNotFoundException("ApprovalDelegation", name);
        return await docs.UpdateAsync(user, "ApprovalDelegation", name, doc.Version, new Dictionary<string, object?> { ["status"] = "Ended" }, ct);
    }

    /// <summary>
    /// Employees with a login who can stand in. Without a search: the own team, colleagues with the same supervisor and the
    /// supervisor; with at least two letters: by name in the whole company.
    /// </summary>
    public async Task<IReadOnlyList<EssDelegateCandidate>> CandidatesAsync(UserContext user, string employee, string? search, int take, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var me = await m.GetAsync("Employee", employee, ct) ?? throw new DocumentNotFoundException("Employee", employee);
        var boss = me.Data.Str("reports_to");
        List<Document> people = [];
        if (search?.Trim() is { Length: >= 2 } q)
        {
            people.AddRange(await m.QueryAsync("Employee", [new("full_name", "like", q)], ct, "full_name", "asc", 200));
            people = people.Where(e => e.Data.Str("company") == me.Data.Str("company")).ToList();
        }
        else
        {
            people.AddRange(await m.QueryAsync("Employee", [new("reports_to", "=", employee)], ct, "full_name", "asc", 100));
            if (boss is not null)
            {
                people.AddRange(await m.QueryAsync("Employee", [new("reports_to", "=", boss)], ct, "full_name", "asc", 100));
                if (await m.GetAsync("Employee", boss, ct) is { } b) people.Add(b);
            }
        }
        var withLogin = (await users.ListAsync(user.TenantId, ct)).Select(u => u.Attr("employee")).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var result = new List<EssDelegateCandidate>();
        foreach (var e in people.DistinctBy(e => e.Name).Where(e => e.Name != employee && e.Data.Str("status") != Hr.Left && withLogin.Contains(e.Name)).Take(take))
            result.Add(new(e.Name, e.Data.Str("full_name") ?? e.Name,
                await m.StrAsync("Position", e.Data.Str("position"), "position_title", ct) ?? await m.StrAsync("JobProfile", e.Data.Str("job_profile"), "job_title", ct),
                e.Data.Str("organization_unit"), EssEndpoints.PhotoUrl(e.Data.Str("photo"))));
        return result;
    }

    /// <summary>
    /// For the leave form: whether others wait for this employee's approval and no substitute covers the whole period yet.
    /// </summary>
    internal static async Task<bool> SubstituteMissingAsync(Masters m, string employee, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var approves = false;
        foreach (var field in new[] { "reports_to", "leave_approver", "expense_approver" })
            approves = approves || (await m.QueryAsync("Employee", [new(field, "=", employee), new("status", "!=", Hr.Left)], ct, take: 1)).Count > 0;
        return approves && !(await m.QueryAsync("ApprovalDelegation", [new("delegator", "=", employee), new("status", "=", "Active")], ct, take: 100))
            .Any(x => x.Data.Date("from_date") <= from && to <= x.Data.Date("to_date"));
    }
}
