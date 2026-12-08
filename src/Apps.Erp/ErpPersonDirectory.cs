using Framework.Documents;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp;

/// <summary>
/// The ERP's people are Employee documents: <c>user.employee</c> names an Employee, and the user page keeps
/// <c>Employee.user_id</c> in sync. Approval panels show the employee's full name with the position title
/// (or the organization unit when there is no position). Moved out of the framework, behaviour unchanged.
/// </summary>
public sealed class EmployeePersonDirectory(IDocumentStore store) : IPersonDirectory
{
    public string DocType => "Employee";

    public string? UserIdField => "user_id";

    public async Task<PersonInfo?> FindAsync(string tenantId, string personId, CancellationToken ct = default)
    {
        var employee = await store.GetAsync(tenantId, "Employee", personId, ct);
        if (employee is null) return null;

        var fullName = employee.Data.GetValueOrDefault("full_name")?.ToString()?.Trim();
        var position = employee.Data.GetValueOrDefault("position")?.ToString()?.Trim();
        var unit = employee.Data.GetValueOrDefault("organization_unit")?.ToString()?.Trim();
        var display = string.IsNullOrEmpty(fullName) ? personId : fullName;

        string? detail = null;
        if (!string.IsNullOrEmpty(position))
        {
            var positionDoc = await store.GetAsync(tenantId, "Position", position, ct);
            var positionTitle = positionDoc?.Data.GetValueOrDefault("position_title")?.ToString()?.Trim();
            detail = !string.IsNullOrEmpty(positionTitle) ? positionTitle : position;
        }
        else if (!string.IsNullOrEmpty(unit))
        {
            var unitDoc = await store.GetAsync(tenantId, "OrganizationUnit", unit, ct);
            var unitName = unitDoc?.Data.GetValueOrDefault("org_unit_name")?.ToString()?.Trim();
            detail = !string.IsNullOrEmpty(unitName) ? unitName : unit;
        }

        return new PersonInfo(personId, display, detail);
    }

    public async Task<PersonAccountDefaults?> AccountDefaultsAsync(string tenantId, string personId, CancellationToken ct = default)
    {
        var emp = await store.GetAsync(tenantId, "Employee", personId, ct);
        if (emp is null) return null;
        return new PersonAccountDefaults(
            FullName: Str(emp.Data, "full_name") ?? emp.Name,
            UserName: (Str(emp.Data, "employee_number") ?? emp.Name).Trim().ToLowerInvariant(),
            Email: Str(emp.Data, "work_email") ?? Str(emp.Data, "personal_email"),
            Department: Str(emp.Data, "organization_unit"));
    }

    private static string? Str(IDictionary<string, object?> d, string key) =>
        d.TryGetValue(key, out var v) && v is not null ? v.ToString() is { Length: > 0 } s ? s : null : null;
}

/// <summary>Employee link options show the position title (or, without a position, the job profile title) as a second line.</summary>
public sealed class EmployeeLinkSubtitles(IDocumentStore store) : ILinkSubtitleProvider
{
    public bool AppliesTo(string docType) => string.Equals(docType, "Employee", StringComparison.Ordinal);

    public async Task<IReadOnlyDictionary<string, string?>> GetSubtitlesAsync(
        string tenantId, IReadOnlyList<Dictionary<string, object?>> items, CancellationToken ct = default)
    {
        var posIds = items.Select(i => i.GetValueOrDefault("position") as string).Where(s => s is { Length: > 0 }).Distinct(StringComparer.Ordinal).Cast<string>().ToList();
        var jobIds = items.Where(i => string.IsNullOrEmpty(i.GetValueOrDefault("position") as string))
            .Select(i => i.GetValueOrDefault("job_profile") as string).Where(s => s is { Length: > 0 }).Distinct(StringComparer.Ordinal).Cast<string>().ToList();

        var posTitles = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (posIds.Count > 0)
        {
            var q = new StoreQuery(tenantId, "Position", RowScope.All, [new FilterClause(StandardFields.Name, "in", posIds)], null, [], [], 0, posIds.Count);
            foreach (var d in (await store.QueryAsync(q, ct)).Items)
                posTitles[d.Name] = d.Data.GetValueOrDefault("position_title")?.ToString();
        }
        var jobTitles = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (jobIds.Count > 0)
        {
            var q = new StoreQuery(tenantId, "JobProfile", RowScope.All, [new FilterClause(StandardFields.Name, "in", jobIds)], null, [], [], 0, jobIds.Count);
            foreach (var d in (await store.QueryAsync(q, ct)).Items)
                jobTitles[d.Name] = d.Data.GetValueOrDefault("job_title")?.ToString();
        }

        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var i in items)
        {
            var name = (string)i[StandardFields.Name]!;
            var posId = i.GetValueOrDefault("position") as string;
            var jobId = i.GetValueOrDefault("job_profile") as string;
            result[name] = (posId is not null ? posTitles.GetValueOrDefault(posId) : null)
                ?? (jobId is not null ? jobTitles.GetValueOrDefault(jobId) : null);
        }
        return result;
    }
}
