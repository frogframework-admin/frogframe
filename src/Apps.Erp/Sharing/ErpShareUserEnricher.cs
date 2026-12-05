using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Persistence;
using Framework.Security;
using Framework.Sharing;

namespace Apps.Erp.Sharing;

/// <summary>
/// Enriches share candidates and existing shares with the linked Employee's full name
/// and job title (Position title, falling back to JobProfile or department).
/// </summary>
public sealed class ErpShareUserEnricher(IDocumentStore store) : IShareUserEnricher
{
    public async Task<IReadOnlyDictionary<string, ShareUserInfo>> EnrichAsync(
        string tenantId,
        IReadOnlyList<UserContext> users,
        CancellationToken ct = default)
    {
        if (users.Count == 0) return new Dictionary<string, ShareUserInfo>();

        var empIds = users
            .Select(u => u.Attr("employee"))
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Cast<string>()
            .ToList();

        var byEmpName = new Dictionary<string, Document>(StringComparer.OrdinalIgnoreCase);
        var byUserId = new Dictionary<string, Document>(StringComparer.OrdinalIgnoreCase);

        if (empIds.Count > 0)
        {
            var res = await store.QueryAsync(new StoreQuery(
                tenantId, "Employee", RowScope.All,
                [new FilterClause("name", "in", empIds)],
                null, [], [], 0, empIds.Count) { CountTotal = false }, ct);
            IndexEmployees(res.Items, byEmpName, byUserId);
        }

        // Also match Employee.user_id for users whose UserAccount.EmployeeId is not populated.
        var missingUserIds = users
            .Where(u => u.Attr("employee") is not { Length: > 0 } empId || !byEmpName.ContainsKey(empId))
            .Select(u => u.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (missingUserIds.Count > 0)
        {
            var res = await store.QueryAsync(new StoreQuery(
                tenantId, "Employee", RowScope.All,
                [new FilterClause("user_id", "in", missingUserIds)],
                null, [], [], 0, missingUserIds.Count) { CountTotal = false }, ct);
            IndexEmployees(res.Items, byEmpName, byUserId);
        }

        var employees = byEmpName.Values.DistinctBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var posTitles = await LoadTitlesAsync(
            tenantId, "Position", "position_title",
            employees.Select(e => e.Data.Str("position")), ct);
        var jobTitles = await LoadTitlesAsync(
            tenantId, "JobProfile", "job_title",
            employees.Where(e => string.IsNullOrWhiteSpace(e.Data.Str("position"))).Select(e => e.Data.Str("job_profile")), ct);

        var result = new Dictionary<string, ShareUserInfo>(users.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var u in users)
        {
            var emp = (u.Attr("employee") is { Length: > 0 } eid ? byEmpName.GetValueOrDefault(eid) : null)
                ?? byUserId.GetValueOrDefault(u.Id);
            if (emp is null)
            {
                var dept = u.Attr("department");
                if (!string.IsNullOrWhiteSpace(dept))
                    result[u.Id] = new ShareUserInfo(Department: dept);
                continue;
            }

            var posId = emp.Data.Str("position");
            var jobId = emp.Data.Str("job_profile");
            var title = (!string.IsNullOrWhiteSpace(posId) ? posTitles.GetValueOrDefault(posId) : null)
                ?? (!string.IsNullOrWhiteSpace(jobId) ? jobTitles.GetValueOrDefault(jobId) : null);
            var empDept = emp.Data.Str("department") ?? u.Attr("department");
            result[u.Id] = new ShareUserInfo(emp.Data.Str("full_name"), title, empDept, emp.Name);
        }

        return result;
    }

    private static void IndexEmployees(
        IReadOnlyList<Document> docs,
        Dictionary<string, Document> byEmpName,
        Dictionary<string, Document> byUserId)
    {
        foreach (var d in docs)
        {
            byEmpName.TryAdd(d.Name, d);
            var uid = d.Data.Str("user_id");
            if (!string.IsNullOrWhiteSpace(uid))
                byUserId.TryAdd(uid, d);
        }
    }

    private async Task<Dictionary<string, string?>> LoadTitlesAsync(
        string tenantId,
        string docType,
        string titleField,
        IEnumerable<string?> rawIds,
        CancellationToken ct)
    {
        var ids = rawIds.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).Cast<string>().ToList();
        var map = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (ids.Count == 0) return map;

        var res = await store.QueryAsync(new StoreQuery(
            tenantId, docType, RowScope.All,
            [new FilterClause("name", "in", ids)],
            null, [], [], 0, ids.Count) { CountTotal = false }, ct);
        foreach (var d in res.Items)
            map[d.Name] = d.Data.Str(titleField);
        return map;
    }
}
