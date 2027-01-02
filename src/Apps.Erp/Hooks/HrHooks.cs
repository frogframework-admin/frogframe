using Framework.Actions;
using Framework.Documents;
using Framework.Hooks;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Apps.Erp.Hooks;

internal static class Hr
{
    public const string Left = "Left";

    public static readonly (string Name, string Code, long Order, string? ParentType, string Description)[] DefaultUnitTypes =
    [
        ("Board of Directors", "BOD", 1, null, "Executive board level"),
        ("Directorate", "DIR", 2, "Board of Directors", "Directorate level"),
        ("Division", "DIV", 3, "Directorate", "Division level"),
        ("Department", "DEPT", 4, null, "Department level"),
        ("Sub-department", "SUBDEPT", 5, "Department", "Sub-department level"),
        ("Section", "SEC", 6, "Department", "Section level"),
        ("Team", "TEAM", 7, null, "Operational team or squad"),
        ("Branch", "BRANCH", 3, null, "Regional branch or office"),
    ];

    public static DateOnly Today(TimeProvider clock) => DateOnly.FromDateTime(clock.GetLocalNow().Date);

    /// <summary>Ensures the 8 default system OrganizationUnitType master documents exist in the tenant store.</summary>
    public static async Task EnsureDefaultUnitTypesAsync(IDocumentStore store, string tenant, CancellationToken ct)
    {
        var uow = new UnitOfWork();
        var now = DateTimeOffset.UtcNow;
        foreach (var (name, code, order, parentType, desc) in DefaultUnitTypes)
        {
            if (await store.GetAsync(tenant, "OrganizationUnitType", name, ct) is not null) continue;
            uow.Upserts.Add((new Document
            {
                TenantId = tenant,
                DocType = "OrganizationUnitType",
                Name = name,
                Owner = "system",
                ModifiedBy = "system",
                Created = now,
                Modified = now,
                Version = 1,
                SchemaVersion = 1,
                DocStatus = DocStatus.Draft,
                Data = new Dictionary<string, object?>
                {
                    ["type_code"] = code,
                    ["type_name"] = name,
                    ["hierarchy_order"] = order,
                    ["parent_type"] = parentType,
                    ["is_active"] = true,
                    ["is_system"] = true,
                    ["description"] = desc,
                },
            }, null));
        }
        if (uow.Upserts.Count > 0) await store.CommitAsync(uow, ct);
    }

    /// <summary>Checks whether an OrganizationUnit version row is effective on the given date.</summary>
    public static bool IsUnitValidOn(Document unit, DateOnly date)
    {
        var status = unit.Data.Str("status") ?? (unit.Data.Bool("is_active") ? "Active" : "Closed");
        if (status is "Draft" or "Planned") return false;
        var from = unit.Data.Date("effective_from");
        var to = unit.Data.Date("effective_to");
        if (status == "Closed" && to is null) return false;
        if (from is not null && date < from.Value) return false;
        if (to is not null && date > to.Value) return false;
        return true;
    }

    /// <summary>Resolves the OrganizationUnit version row valid on <paramref name="asOfDate"/> (by direct name or canonical base_unit_code).</summary>
    public static async Task<Document?> GetOrgUnitAsOfAsync(Masters m, string? unitNameOrCode, DateOnly? asOfDate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(unitNameOrCode)) return null;
        var direct = await m.GetAsync("OrganizationUnit", unitNameOrCode, ct);
        if (asOfDate is not { } date)
            return direct;

        var baseCode = direct?.Data.Str("base_unit_code") ?? direct?.Data.Str("org_unit_code") ?? unitNameOrCode;
        var versions = await m.QueryAsync("OrganizationUnit", [new FilterClause("base_unit_code", "=", baseCode)], ct, "effective_from", "desc", 50);
        var match = versions.FirstOrDefault(u => IsUnitValidOn(u, date));
        if (match is not null) return match;
        if (direct is not null && IsUnitValidOn(direct, date)) return direct;
        return versions.Count == 0 ? direct : null;
    }

    /// <summary>Returns all descendant OrganizationUnit rows (including the parent unit itself) valid on <paramref name="asOfDate"/>.</summary>
    public static async Task<IReadOnlyList<Document>> DescendantUnitsAsOfAsync(Masters m, string? parentUnitNameOrCode, DateOnly asOfDate, CancellationToken ct)
    {
        var root = await GetOrgUnitAsOfAsync(m, parentUnitNameOrCode, asOfDate, ct);
        if (root is null) return [];
        var rootPath = root.Data.Str("materialized_path") ?? $"/{root.Data.Str("org_unit_code") ?? root.Name}/";
        var candidates = await m.QueryAsync("OrganizationUnit", [new FilterClause("materialized_path", "startswith", rootPath)], ct, take: 5000);
        return candidates
            .Where(u => (u.Data.Str("materialized_path") ?? "").StartsWith(rootPath, StringComparison.Ordinal) && IsUnitValidOn(u, asOfDate))
            .ToList();
    }

    /// <summary>Returns all active employees belonging to <paramref name="parentUnitNameOrCode"/> or any of its valid descendant units on <paramref name="asOfDate"/>.</summary>
    public static async Task<IReadOnlyList<Document>> EmployeesInSubtreeAsOfAsync(Masters m, string? parentUnitNameOrCode, DateOnly asOfDate, CancellationToken ct)
    {
        var units = await DescendantUnitsAsOfAsync(m, parentUnitNameOrCode, asOfDate, ct);
        if (units.Count == 0) return [];
        var validNames = units.Select(u => u.Name)
            .Concat(units.Select(u => u.Data.Str("base_unit_code")).OfType<string>())
            .ToHashSet(StringComparer.Ordinal);
        var allEmps = await m.QueryAsync("Employee", [], ct, take: 10_000);
        var result = new List<Document>();
        foreach (var emp in allEmps.Where(e => e.Data.Str("status") != Left))
        {
            if (emp.Data.Date("hire_date") is { } hire && hire > asOfDate) continue;
            if (emp.Data.Date("separation_date") is { } sep && sep < asOfDate) continue;
            var empUnit = emp.Data.Str("organization_unit");
            var resolved = await GetOrgUnitAsOfAsync(m, empUnit, asOfDate, ct);
            if ((resolved is not null && validNames.Contains(resolved.Name)) || (empUnit is not null && validNames.Contains(empUnit)))
                result.Add(emp);
        }
        return result;
    }

    /// <summary>Active holder of a position (primary source: Employee.position; fallback: active Acting/Primary EmployeeAssignment).</summary>
    public static async Task<Document?> HolderAsync(Masters m, string? position, string? except, CancellationToken ct, DateOnly? asOfDate = null)
    {
        if (position is null) return null;
        var primary = (await m.QueryAsync("Employee", [new FilterClause("position", "=", position)], ct, take: 20))
            .FirstOrDefault(e => e.Name != except && e.Data.Str("status") != Left);
        if (primary is not null) return primary;

        var assignments = (await m.QueryAsync("EmployeeAssignment", [new FilterClause("position", "=", position), new FilterClause("status", "=", "Active")], ct, take: 20))
            .Where(a => a.Data.Str("employee") != except && a.Data.Str("assignment_type") is "Acting" or "Primary")
            .Where(a => asOfDate is not { } d || ((a.Data.Date("start_date") is not { } s || s <= d) && (a.Data.Date("end_date") is not { } e || d <= e)))
            .OrderByDescending(a => a.Data.Date("start_date"))
            .ToList();
        foreach (var a in assignments)
        {
            if (await m.GetAsync("Employee", a.Data.Str("employee"), ct) is { } emp && emp.Data.Str("status") != Left)
                return emp;
        }
        return null;
    }

    /// <summary>Supervisor resolution: holder of "reports to" position; if empty, head of the organization unit valid on <paramref name="asOfDate"/>, walking up parent units.</summary>
    public static async Task<string?> ManagerForAsync(Masters m, string self, string? position, string? orgUnit, CancellationToken ct, DateOnly? asOfDate = null)
    {
        var pos = await m.GetAsync("Position", position, ct);
        if (await HolderAsync(m, pos?.Data.Str("reports_to_position"), self, ct, asOfDate) is { } boss) return boss.Name;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (var unit = await GetOrgUnitAsOfAsync(m, orgUnit, asOfDate, ct);
             unit is not null && visited.Add(unit.Name);
             unit = await GetOrgUnitAsOfAsync(m, unit.Data.Str("parent_org_unit"), asOfDate, ct))
        {
            if (await HolderAsync(m, unit.Data.Str("manager_position"), self, ct, asOfDate) is { } head) return head.Name;
        }
        return null;
    }

    public sealed record ResolvedApprovers(
        string? LineApprover,
        string? ProjectApprover,
        bool LineDelegated,
        string? OriginalLineApprover);

    /// <summary>Returns true if <paramref name="employeeId"/> has an Approved LeaveApplication covering <paramref name="asOfDate"/>.</summary>
    public static async Task<bool> IsOnApprovedLeaveAsync(Masters m, string employeeId, DateOnly asOfDate, CancellationToken ct)
    {
        // Only approved leave: a request still "Pending Approval" is also submitted (docstatus 1) but the person is not away yet.
        var leaves = await m.QueryAsync("LeaveApplication",
            [new FilterClause("employee", "=", employeeId), new FilterClause("workflow_state", "=", Approval.Approved)], ct, take: 200);
        return leaves.Any(l => Overlaps(asOfDate, asOfDate, l.Data.Date("from_date"), l.Data.Date("to_date")));
    }

    /// <summary>Finds an active Acting (Plt.) employee substituting for <paramref name="managerId"/> (or their position) on <paramref name="asOfDate"/>.</summary>
    public static async Task<string?> FindActingDelegateAsync(Masters m, string managerId, string? managerPosition, string exceptEmployee, DateOnly asOfDate, CancellationToken ct)
    {
        var activeActing = (await m.QueryAsync("EmployeeAssignment",
            [new FilterClause("assignment_type", "=", "Acting"), new FilterClause("status", "=", "Active")], ct, take: 200))
            .Where(a => a.Data.Str("employee") is { } holder && holder != exceptEmployee && holder != managerId)
            .Where(a => !a.Data.ContainsKey("has_approval_authority") || a.Data.Bool("has_approval_authority"))
            .Where(a => (a.Data.Date("start_date") is not { } s || s <= asOfDate) && (a.Data.Date("end_date") is not { } e || asOfDate <= e))
            .OrderByDescending(a => a.Data.Str("acting_for") == managerId ? 1 : 0)
            .ThenByDescending(a => a.Data.Date("start_date"))
            .ToList();

        foreach (var a in activeActing)
        {
            var matchesManager = a.Data.Str("acting_for") == managerId;
            var matchesPosition = managerPosition is not null && a.Data.Str("position") == managerPosition;
            if (!matchesManager && !matchesPosition) continue;
            var holderId = a.Data.Str("employee")!;
            if (await m.GetAsync("Employee", holderId, ct) is { } emp && emp.Data.Str("status") != Left)
                return holderId;
        }
        return null;
    }

    /// <summary>
    /// The substitute <paramref name="managerId"/> appointed with an Approval Delegation that is active on
    /// <paramref name="asOfDate"/>, or null. A substitute who delegated as well is followed; one who left, is on leave or is the
    /// requester is not used. <paramref name="money"/>: only delegations that include expenses count.
    /// </summary>
    public static async Task<string?> DelegateOfAsync(Masters m, string managerId, string exceptEmployee, DateOnly asOfDate, bool money, CancellationToken ct)
    {
        string? found = null;
        var visited = new HashSet<string>(StringComparer.Ordinal) { managerId };
        for (var current = managerId; ;)
        {
            var next = (await m.QueryAsync("ApprovalDelegation", [new FilterClause("delegator", "=", current), new FilterClause("status", "=", "Active")], ct, take: 50))
                .Where(x => x.Data.Date("from_date") <= asOfDate && asOfDate <= x.Data.Date("to_date") && (!money || x.Data.Bool("include_expenses")))
                .OrderByDescending(x => x.Data.Str("from_date"), StringComparer.Ordinal).FirstOrDefault()?.Data.Str("delegate");
            if (next is null || next == exceptEmployee || !visited.Add(next)) return found;
            if (await m.GetAsync("Employee", next, ct) is not { } emp || emp.Data.Str("status") == Left || await IsOnApprovedLeaveAsync(m, next, asOfDate, ct)) return found;
            found = current = next;
        }
    }

    /// <summary>
    /// Resolves solid-line approver (with the substitute the manager appointed, or Acting/Plt. substitution if the manager is on
    /// leave or vacant) and dotted-line / project approver from EmployeeAssignment and Project. Enforces no self-approval.
    /// </summary>
    public static async Task<ResolvedApprovers> ResolveApproversAsync(
        Masters m, Document employee, string? project, DateOnly asOfDate, CancellationToken ct, string? preferredLineField = null, bool useDelegation = true)
    {
        var money = preferredLineField == "expense_approver";
        var self = employee.Name;
        var origLine = (preferredLineField is not null ? employee.Data.Str(preferredLineField) : null)
            ?? employee.Data.Str("reports_to")
            ?? await ManagerForAsync(m, self, employee.Data.Str("position"), employee.Data.Str("organization_unit"), ct, asOfDate);

        if (origLine == self) origLine = null;

        string? resolvedLine = origLine;
        bool delegated = false;

        if (origLine is not null && useDelegation && await DelegateOfAsync(m, origLine, self, asOfDate, money, ct) is { } substitute)
        {
            resolvedLine = substitute;
            delegated = true;
        }
        else if (origLine is not null)
        {
            var bossDoc = await m.GetAsync("Employee", origLine, ct);
            var bossUnavailable = bossDoc is null || bossDoc.Data.Str("status") == Left
                || await IsOnApprovedLeaveAsync(m, origLine, asOfDate, ct);
            if (bossUnavailable)
            {
                var acting = await FindActingDelegateAsync(m, origLine, bossDoc?.Data.Str("position"), self, asOfDate, ct);
                if (acting is not null)
                {
                    resolvedLine = acting;
                    delegated = true;
                }
            }
        }
        else if (employee.Data.Str("position") is { } myPos)
        {
            var posDoc = await m.GetAsync("Position", myPos, ct);
            if (posDoc?.Data.Str("reports_to_position") is { } bossPos)
            {
                var acting = await FindActingDelegateAsync(m, "", bossPos, self, asOfDate, ct);
                if (acting is not null) { resolvedLine = acting; delegated = true; }
            }
        }

        string? projectApprover = null;
        if (!string.IsNullOrWhiteSpace(project))
        {
            var dotted = (await m.QueryAsync("EmployeeAssignment",
                [new FilterClause("employee", "=", self), new FilterClause("status", "=", "Active")], ct, take: 100))
                .Where(a => a.Data.Str("reporting_line") == "Dotted" && a.Data.Str("project") == project)
                .Where(a => (a.Data.Date("start_date") is not { } s || s <= asOfDate) && (a.Data.Date("end_date") is not { } e || asOfDate <= e))
                .OrderByDescending(a => a.Data.Date("start_date"))
                .FirstOrDefault();

            projectApprover = dotted?.Data.Str("dotted_line_manager");
            var projDoc = await m.GetAsync("Project", project, ct);
            projectApprover ??= projDoc?.Data.Str("project_manager");

            if (projectApprover == self)
            {
                var sponsor = projDoc?.Data.Str("sponsor");
                projectApprover = sponsor != self ? sponsor : null;
            }

            if (projectApprover is not null && useDelegation && await DelegateOfAsync(m, projectApprover, self, asOfDate, money, ct) is { } pmSubstitute)
                projectApprover = pmSubstitute;
            else if (projectApprover is not null)
            {
                var pmDoc = await m.GetAsync("Employee", projectApprover, ct);
                if (pmDoc is null || pmDoc.Data.Str("status") == Left || await IsOnApprovedLeaveAsync(m, projectApprover, asOfDate, ct))
                {
                    var actingPm = await FindActingDelegateAsync(m, projectApprover, pmDoc?.Data.Str("position"), self, asOfDate, ct);
                    if (actingPm is not null) projectApprover = actingPm;
                }
            }
        }

        // The same person on both stages would approve twice: the line approval covers it.
        if (projectApprover is not null && projectApprover == resolvedLine) projectApprover = null;

        return new ResolvedApprovers(resolvedLine, projectApprover, delegated, origLine);
    }

    public static bool Overlaps(DateOnly? aFrom, DateOnly? aTo, DateOnly? bFrom, DateOnly? bTo) =>
        (aFrom ?? DateOnly.MinValue) <= (bTo ?? DateOnly.MaxValue) && (bFrom ?? DateOnly.MinValue) <= (aTo ?? DateOnly.MaxValue);

    /// <summary>Activates a Planned OrganizationUnit on <paramref name="effectiveDate"/>, closing its predecessor version and re-pointing active Positions.</summary>
    public static async Task<int> ActivatePlannedUnitAsync(SystemDocs sys, Masters m, Document planned, DateOnly effectiveDate, CancellationToken ct)
    {
        var baseCode = planned.Data.Str("base_unit_code") ?? planned.Data.Str("org_unit_code") ?? planned.Name;
        var prevName = planned.Data.Str("previous_version");
        var candidates = await m.QueryAsync("OrganizationUnit", [new FilterClause("base_unit_code", "=", baseCode)], ct, take: 100);
        var closedUnits = new HashSet<string>(StringComparer.Ordinal);

        foreach (var old in candidates.Where(u => u.Name != planned.Name && u.Data.Str("status") == "Active"))
        {
            if (Overlaps(effectiveDate, planned.Data.Date("effective_to"), old.Data.Date("effective_from"), old.Data.Date("effective_to")))
            {
                var closeDate = effectiveDate.AddDays(-1);
                var oldFrom = old.Data.Date("effective_from");
                if (oldFrom is not null && closeDate < oldFrom.Value) closeDate = oldFrom.Value;
                await sys.UpdateAsync("OrganizationUnit", old.Name, new Dictionary<string, object?>
                {
                    ["effective_to"] = D.Iso(closeDate),
                }, ct);
                closedUnits.Add(old.Name);
            }
        }
        if (prevName is not null && prevName != planned.Name && !closedUnits.Contains(prevName))
            closedUnits.Add(prevName);

        await sys.UpdateAsync("OrganizationUnit", planned.Name, new Dictionary<string, object?>
        {
            ["status"] = "Active",
            ["is_active"] = true,
            ["effective_from"] = D.Iso(effectiveDate),
        }, ct);

        int movedPositions = 0;
        foreach (var oldUnitName in closedUnits)
        {
            var positions = await m.QueryAsync("Position", [new FilterClause("organization_unit", "=", oldUnitName)], ct, take: 1000);
            foreach (var pos in positions.Where(p => p.Data.Str("status") != "Closed"))
            {
                await sys.UpdateAsync("Position", pos.Name, new Dictionary<string, object?>
                {
                    ["organization_unit"] = planned.Name,
                }, ct);
                movedPositions++;
                if (pos.Data.Str("current_employee") is { } holder)
                    await sys.TouchAsync("Employee", holder, ct);
            }
        }
        return movedPositions;
    }

    // ---------------------------------------------------------------------------------------------
    // Position template per unit type
    // ---------------------------------------------------------------------------------------------

    public sealed record PositionTemplateResult(int Created, int Closed, IReadOnlyList<string> FilledSurplus)
    {
        public static readonly PositionTemplateResult None = new(0, 0, []);
    }

    /// <summary>True when the unit takes part in the Position staffing model and is active.</summary>
    public static bool UsesPositionTemplate(IDictionary<string, object?> unit) =>
        (unit.Str("staffing_model") ?? "Position") == "Position"
        && (unit.Str("status") ?? "Active") == "Active"
        && unit.Bool("is_active");

    /// <summary>
    /// True for a unit that is a new version of an existing unit (effective-dated reorganization). Its positions are migrated
    /// from the predecessor by <see cref="ActivatePlannedUnitAsync"/>, so the template must not create them again.
    /// </summary>
    public static async Task<bool> IsReorganizedVersionAsync(Masters m, Document unit, CancellationToken ct)
    {
        if (unit.Data.Str("previous_version") is not null) return true;
        var baseCode = unit.Data.Str("base_unit_code") ?? unit.Data.Str("org_unit_code") ?? unit.Name;
        var versions = await m.QueryAsync("OrganizationUnit", [new FilterClause("base_unit_code", "=", baseCode)], ct, take: 20);
        return versions.Any(u => u.Name != unit.Name);
    }

    /// <summary>
    /// Brings a unit's positions in line with the position template of its unit type. Idempotent: only the missing positions
    /// per job profile are created (every open position of that job profile in the unit counts, manual or not).
    /// With <paramref name="closeSurplus"/>, vacant auto-created positions above the template quantity are closed; filled
    /// positions and the unit's head position are never closed, they are reported instead.
    /// </summary>
    public static async Task<PositionTemplateResult> ApplyPositionTemplateAsync(
        SystemDocs sys, Masters m, Document unit, bool closeSurplus, DateOnly today, CancellationToken ct)
    {
        var u = unit.Data;
        if (!UsesPositionTemplate(u)) return PositionTemplateResult.None;
        var unitType = await m.GetAsync("OrganizationUnitType", u.Str("unit_type"), ct);
        var lines = unitType?.Data.Rows("position_template")
            .Where(r => r.Str("job_profile") is not null)
            .OrderByDescending(r => r.Bool("is_head"))
            .ToList() ?? [];
        if (lines.Count == 0) return PositionTemplateResult.None;

        var open = (await m.QueryAsync("Position", [new FilterClause("organization_unit", "=", unit.Name)], ct, take: 2000))
            .Where(p => p.Data.Str("status") != "Closed")
            .ToList();

        // Head of this unit: the unit's head position, else an open head position in the unit.
        string? headPos = null;
        if (u.Str("manager_position") is { } mp && open.Any(p => p.Name == mp)) headPos = mp;
        headPos ??= open.FirstOrDefault(p => p.Data.Bool("is_manager_position"))?.Name;
        // The head reports to the head of the parent unit (if it has one).
        var parentHead = (await m.GetAsync("OrganizationUnit", u.Str("parent_org_unit"), ct))?.Data.Str("manager_position");

        var unitName = u.Str("org_unit_name") ?? unit.Name;
        var created = 0; var closed = 0;
        var filledSurplus = new List<string>();

        foreach (var line in lines)
        {
            var jobName = line.Str("job_profile")!;
            var job = await m.GetAsync("JobProfile", jobName, ct);
            if (job is null) continue;
            var isHead = line.Bool("is_head");
            var quantity = isHead ? 1 : Math.Max(1, (int)line.Dec("quantity"));
            var have = open.Where(p => p.Data.Str("job_profile") == jobName).ToList();

            for (var n = have.Count + 1; n <= quantity; n++)
            {
                var payload = new Dictionary<string, object?>
                {
                    ["position_title"] = PositionTitle(line.Str("title_pattern"), job.Data.Str("job_title") ?? jobName, unitName, n, quantity),
                    ["job_profile"] = jobName,
                    ["organization_unit"] = unit.Name,
                    ["is_manager_position"] = isHead,
                    ["effective_from"] = D.Iso(u.Date("effective_from") is { } ef && ef > today ? ef : today),
                    ["auto_created"] = true,
                };
                if ((isHead ? parentHead : headPos) is { } reportsTo) payload["reports_to_position"] = reportsTo;
                if (u.Str("location") is { } loc) payload["location"] = loc;
                if (line.Str("worker_type") is { } wt) payload["worker_type"] = wt;
                if (line.Str("time_type") is { } tt) payload["time_type"] = tt;
                var pos = await sys.InsertAsync("Position", payload, $"Created from the position template of unit type {unitType!.Name}", ct);
                open.Add(pos);
                created++;
                if (isHead) headPos ??= pos.Name;
            }

            if (!closeSurplus || have.Count <= quantity) continue;
            var surplus = have.Count - quantity;
            var closable = have
                .Where(p => p.Data.Bool("auto_created") && p.Data.Str("status") == "Vacant" && p.Name != headPos)
                .OrderByDescending(p => p.Name, StringComparer.Ordinal)
                .Take(surplus)
                .ToList();
            foreach (var p in closable)
                if (await sys.UpdateAsync("Position", p.Name, new Dictionary<string, object?> { ["status"] = "Closed" }, ct) is not null)
                    closed++;
            if (surplus > closable.Count)
                filledSurplus.Add($"{unit.Name}: {surplus - closable.Count} x {jobName}");
        }

        if (u.Str("manager_position") is null && headPos is not null)
            await sys.UpdateAsync("OrganizationUnit", unit.Name, new Dictionary<string, object?> { ["manager_position"] = headPos }, ct);

        return new PositionTemplateResult(created, closed, filledSurplus);
    }

    private static string PositionTitle(string? pattern, string job, string unit, int n, int quantity)
    {
        var p = string.IsNullOrWhiteSpace(pattern) ? (quantity > 1 ? "{job} {unit} {n}" : "{job} {unit}") : pattern;
        return p.Replace("{job}", job).Replace("{unit}", unit).Replace("{n}", n.ToString("00", System.Globalization.CultureInfo.InvariantCulture)).Trim();
    }
}

/// <summary>Organization unit type: dynamic hierarchy level definition; system-seeded types cannot be deleted.</summary>
public sealed class OrganizationUnitTypeHook(IDocumentStore store)
    : IBeforeValidate<OrganizationUnitType>, IBeforeDelete<OrganizationUnitType>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var errors = new Errors();
        var code = d.Str("type_code")?.Trim().ToUpperInvariant();
        if (code is not null) d["type_code"] = code;
        var name = d.Str("type_name") ?? c.Doc.Name;

        if (d.Str("parent_type") == name)
            errors.Add("parent_type", "An organization unit type cannot be its own parent type");

        var existing = await m.QueryAsync("OrganizationUnitType", [new FilterClause("type_code", "=", code)], ct, take: 10);
        if (existing.FirstOrDefault(x => x.Name != name && x.Name != c.Doc.Name) is { } dup)
            errors.Add("type_code", $"Type code {code} is already used by {dup.Name}");

        // Position template: one line per job profile, at most one head line (quantity 1), active job profiles only.
        var lines = d.Rows("position_template");
        var jobs = new HashSet<string>(StringComparer.Ordinal);
        var heads = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var r = lines[i]; var p = $"position_template[{i}]";
            if (r.Str("job_profile") is not { } jp) continue;
            if (!jobs.Add(jp)) errors.Add($"{p}.job_profile", $"Job profile {jp} appears more than once in the position template");
            if (await m.GetAsync("JobProfile", jp, ct) is { } job && job.Data.TryGetValue("is_active", out var active) && active is false)
                errors.Add($"{p}.job_profile", $"Job profile {jp} is inactive");
            if (r.Dec("quantity") < 1) errors.Add($"{p}.quantity", "The quantity must be at least 1");
            if (r.Bool("is_head"))
            {
                heads++;
                if (r.Dec("quantity") > 1) errors.Add($"{p}.quantity", "The head position line must have quantity 1");
            }
        }
        if (heads > 1) errors.Add("position_template", "Only one line can be the head position");

        errors.ThrowIfAny();

        if (c.Previous is not null)
        {
            static string TplSig(IReadOnlyList<Dictionary<string, object?>> rows) =>
                string.Join("|", rows.Select(r => $"{r.Str("job_profile")}:{r.Dec("quantity")}:{r.Bool("is_head")}:{r.Str("title_pattern")}"));
            if (TplSig(c.Previous.Data.Rows("position_template")) != TplSig(lines))
                c.Messages.Add("Position template updated. Run 'Sync positions to units' to update existing units.");
        }
    }

    public Task BeforeDeleteAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.Data.Bool("is_system"))
            throw Errors.One("name", "System organization unit types cannot be deleted");
        return Task.CompletedTask;
    }
}

/// <summary>
/// Employee. Position model: unit, job profile, grade, location, and cost center are derived from the position; one active holder per position.
/// Supervisor is derived from position/unit hierarchy; default leave &amp; expense approvers = supervisor.
/// </summary>
public sealed class EmployeeHook(IDocumentStore store, TimeProvider? clock = null)
    : IBeforeValidate<Employee>, IAfterSave<Employee>, IOnLoad<Employee>, IOnFieldChange<Employee>
{
    private static readonly string[] MonthNames =
    [
        "January", "February", "March", "April", "May", "June",
        "July", "August", "September", "October", "November", "December",
    ];

    internal static string MonthOption(int month) =>
        $"{month:00} - {MonthNames[Math.Clamp(month, 1, 12) - 1]}";

    private async Task<DateOnly> ActiveAnchorAsync(string tenantId, CancellationToken ct)
    {
        var today = Hr.Today(clock);
        var (cutoffStart, cutoffEnd) = await AttendanceDays.RecapCutOffAsync(store, tenantId, ct);
        return cutoffStart > cutoffEnd && today.Day >= cutoffStart ? today.AddMonths(1) : today;
    }

    private static DateOnly ResolveAnchor(IDictionary<string, object?> d, DateOnly fallback)
    {
        var mStr = d.Str("attendance_month");
        var yStr = d.Str("attendance_year");
        var month = mStr is { Length: >= 2 } && int.TryParse(mStr.AsSpan(0, 2), System.Globalization.CultureInfo.InvariantCulture, out var m) && m is >= 1 and <= 12
            ? m
            : fallback.Month;
        var year = int.TryParse(yStr, System.Globalization.CultureInfo.InvariantCulture, out var y) && y is >= 1900 and <= 2100
            ? y
            : fallback.Year;
        return new DateOnly(year, month, 1);
    }

    public async Task OnLoadAsync(HookContext c, CancellationToken ct)
    {
        var anchor = await ActiveAnchorAsync(c.Doc.TenantId, ct);
        c.Doc.Data["attendance_month"] = MonthOption(anchor.Month);
        c.Doc.Data["attendance_year"] = anchor.Year.ToString("0000", System.Globalization.CultureInfo.InvariantCulture);
        var m = new Masters(store, c.Doc.TenantId);
        await PayslipHook.FillAttendanceTabAsync(m, c.Doc, c.Doc.Data, anchor, ct);
    }

    public async Task OnFieldChangeAsync(HookContext c, string fieldName, CancellationToken ct)
    {
        if (fieldName is not ("attendance_month" or "attendance_year")) return;
        var d = c.Doc.Data;
        var m = new Masters(store, c.Doc.TenantId);
        var empId = !string.IsNullOrEmpty(c.Doc.Name) ? c.Doc.Name : d.Str("employee_number");
        if (string.IsNullOrWhiteSpace(empId)) return;
        var emp = !string.IsNullOrEmpty(c.Doc.Name) ? c.Doc : await m.GetAsync("Employee", empId, ct);
        if (emp is null) return;

        var fallback = await ActiveAnchorAsync(c.Doc.TenantId, ct);
        var anchor = ResolveAnchor(d, fallback);
        d["attendance_month"] = MonthOption(anchor.Month);
        d["attendance_year"] = anchor.Year.ToString("0000", System.Globalization.CultureInfo.InvariantCulture);
        await PayslipHook.FillAttendanceTabAsync(m, emp, d, anchor, ct);
    }
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var errors = new Errors();
        var me = d.Str("employee_number") ?? c.Doc.Name;
        var company = await CompanyInfo.LoadAsync(m, d.Str("company"), ct);
        var prev = c.Previous?.Data;

        if (d.Str("status") == Hr.Left)
        {
            if (d.Str("separation_date") is null)
            {
                var sep = (await m.QueryAsync("EmployeeSeparation", [new FilterClause("employee", "=", me)], ct, take: 10))
                    .FirstOrDefault(s => s.DocStatus == DocStatus.Submitted);
                if (sep is null && !c.User.IsAdmin) errors.Add("status", "The Left status is applied through Employee Separation");
                d["separation_date"] = sep?.Data.Str("last_working_date");
            }
            d["position"] = null;
        }
        else if (prev?.Str("status") == Hr.Left) d["separation_date"] = null;

        var positionChanged = prev?.Str("position") != d.Str("position");
        if (d.Str("position") is { } positionName)
        {
            var pos = await m.RequireAsync("Position", positionName, "position", "Position", ct);
            if (pos.Data.Str("status") is "Closed" or "Frozen") errors.Add("position", $"Position {pos.Name} is {pos.Data.Str("status")}");
            if (pos.Data.Bool("is_manager_position") && await Hr.HolderAsync(m, pos.Name, me, ct) is { } holder && holder.Data.Str("position") == pos.Name)
                errors.Add("position", $"Head position {pos.Name} is already filled by {holder.Name}");
            d["organization_unit"] = pos.Data.Str("organization_unit");
            d["job_profile"] = pos.Data.Str("job_profile");
            if (positionChanged) { d["grade"] = pos.Data.Str("grade"); d["cost_center"] = pos.Data.Str("cost_center"); d["location"] = pos.Data.Str("location"); }
        }
        d.SetIfEmpty("grade", await m.StrAsync("JobProfile", d.Str("job_profile"), "default_grade", ct));
        var asOf = d.Date("last_job_change_date") ?? d.Date("hire_date");
        var unitDoc = await Hr.GetOrgUnitAsOfAsync(m, d.Str("organization_unit"), asOf, ct);
        d.SetIfEmpty("cost_center", unitDoc?.Data.Str("cost_center") ?? await m.StrAsync("OrganizationUnit", d.Str("organization_unit"), "cost_center", ct) ?? company.Default("default_cost_center"));
        d.SetIfEmpty("location", unitDoc?.Data.Str("location") ?? await m.StrAsync("OrganizationUnit", d.Str("organization_unit"), "location", ct));

        var oldBoss = prev?.Str("reports_to");
        if (d.Str("reports_to") is null || (positionChanged && d.Str("reports_to") == oldBoss))
            d["reports_to"] = await Hr.ManagerForAsync(m, me, d.Str("position"), d.Str("organization_unit"), ct, asOf);
        foreach (var row in d.Rows("competencies"))
        {
            var code = row.Str("competency");
            if (!string.IsNullOrEmpty(code))
                row["competency_name"] = await m.StrAsync("Competency", code, "competency_name", ct);
        }
        foreach (var approver in new[] { "leave_approver", "expense_approver" })
            if (d.Str(approver) is null || (oldBoss is not null && d.Str(approver) == oldBoss && d.Str("reports_to") != oldBoss))
                d[approver] = d.Str("reports_to");

        var hs = await m.SingleAsync("HRSettings", ct);
        d.SetIfEmpty("holiday_list", hs.Str("default_holiday_list") ?? company.Default("default_holiday_list"));
        d.SetIfEmpty("shift_type", hs.Str("default_shift_type"));
        d.SetIfEmpty("leave_policy", hs.Str("default_leave_policy"));
        if (d.Date("probation_end_date") is { } pe && d.Date("hire_date") is { } hd && pe < hd)
            errors.Add("probation_end_date", "The probation end date is before the date of joining");
        if (d.Str("reports_to") == me) errors.Add("reports_to", "An employee cannot report to themselves");
        errors.ThrowIfAny();
    }

    public Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        var oldPos = c.Previous?.Data.Str("position"); var newPos = c.Doc.Data.Str("position");
        if (oldPos != newPos || c.Previous?.Data.Str("status") != c.Doc.Data.Str("status"))
            ErpEvents.Emit(c, ErpEvents.PositionSync, new() { ["old_position"] = oldPos, ["new_position"] = newPos });

        var d = c.Doc.Data;
        var prev = c.Previous?.Data;
        if (d.Str("user_id") is null && (c.Previous is null || (d.Bool("create_user_account") && prev is not null && !prev.Bool("create_user_account"))))
            ErpEvents.Emit(c, ErpEvents.EmployeeUser, new() { ["force"] = d.Bool("create_user_account") ? "1" : "0" });
        else if (prev is not null && d.Str("user_id") is not null
                 && (prev.Str("full_name") != d.Str("full_name")
                     || prev.Str("work_email") != d.Str("work_email")
                     || prev.Str("personal_email") != d.Str("personal_email")
                     || prev.Str("organization_unit") != d.Str("organization_unit")))
            ErpEvents.Emit(c, ErpEvents.EmployeeUser, new() { ["sync"] = "1" });

        if (c.Previous is null)
            ErpEvents.Emit(c, ErpEvents.EmployeeSalaryDraft, new());

        return Task.CompletedTask;
    }
}

/// <summary>Position: holder &amp; status computed from Employee/EmployeeAssignment; default grade/cost center from job profile/unit.</summary>
public sealed class PositionHook(IDocumentStore store) : IBeforeValidate<Position>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var job = await m.RequireAsync("JobProfile", d.Str("job_profile"), "job_profile", "Job profile", ct);
        d.SetIfEmpty("grade", job.Data.Str("default_grade"));
        var unitId = d.Str("organization_unit");
        d.SetIfEmpty("cost_center", await m.StrAsync("OrganizationUnit", unitId, "cost_center", ct));
        if (job.Data.Str("allowed_unit_types") is { } allowedStr && !string.IsNullOrWhiteSpace(allowedStr) && !string.IsNullOrEmpty(unitId))
        {
            var unitType = await m.StrAsync("OrganizationUnit", unitId, "unit_type", ct);
            var allowed = allowedStr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (!string.IsNullOrEmpty(unitType) && !allowed.Contains(unitType, StringComparer.OrdinalIgnoreCase))
                c.Messages.Add($"Advisory: Job profile {job.Name} recommends unit type(s) '{allowedStr}', but unit {unitId} has type '{unitType}'.");
        }
        if (c.Previous is null && job.Data.Bool("is_manager_job")) d["is_manager_position"] = true;

        var holder = await Hr.HolderAsync(m, c.Doc.Name, null, ct);
        d["current_employee"] = holder?.Name;
        var status = d.Str("status");
        if (holder is not null && status is "Closed" or "Frozen")
            throw Errors.One("status", $"The position is still filled by {holder.Name}; move the employee first");
        if (holder is not null) d["status"] = "Filled";
        else if (status is null or "Filled") d["status"] = "Vacant";
    }
}

/// <summary>
/// Organization unit: dynamic unit types, cycle prevention, effective-dated overlap validation, closure checks,
/// materialized path &amp; breadcrumb computation, and automatic path cascade to descendant units.
/// </summary>
public sealed class OrganizationUnitHook(IDocumentStore store)
    : IBeforeValidate<OrganizationUnit>, IAfterSave<OrganizationUnit>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        var errors = new Errors();
        var code = d.Str("org_unit_code") ?? c.Doc.Name;

        if (d.Str("unit_type") is { } ut && Hr.DefaultUnitTypes.Any(x => x.Name == ut))
            await Hr.EnsureDefaultUnitTypesAsync(store, c.Doc.TenantId, ct);

        var m = new Masters(store, c.Doc.TenantId);

        if (d.Str("previous_version") is { } prevVer && await m.GetAsync("OrganizationUnit", prevVer, ct) is { } prevUnit)
            d.SetIfEmpty("base_unit_code", prevUnit.Data.Str("base_unit_code") ?? prevUnit.Data.Str("org_unit_code") ?? prevUnit.Name);
        d.SetIfEmpty("base_unit_code", code);
        var baseCode = d.Str("base_unit_code") ?? code;

        if (c.Previous is not null && c.Previous.Data.Bool("is_active") && !d.Bool("is_active") && d.Str("status") == "Active")
            d["status"] = "Closed";
        d.SetIfEmpty("status", d.Bool("is_active") ? "Active" : "Closed");
        var status = d.Str("status") ?? "Active";
        d["is_active"] = status == "Active";

        var from = d.Date("effective_from");
        var to = d.Date("effective_to");
        if (from is not null && to is not null && to < from)
            errors.Add("effective_to", "The effective end date must be on or after the effective start date");

        // Advisory parent type check
        var unitTypeDoc = await m.GetAsync("OrganizationUnitType", d.Str("unit_type"), ct);
        var parentName = d.Str("parent_org_unit");
        var parentDoc = await m.GetAsync("OrganizationUnit", parentName, ct);
        if (unitTypeDoc?.Data.Str("parent_type") is { } expectedParent && parentDoc is not null)
        {
            var actualParentType = parentDoc.Data.Str("unit_type");
            if (actualParentType is not null && actualParentType != expectedParent)
                c.Messages.Add($"Advisory: unit type '{unitTypeDoc.Name}' recommends parent type '{expectedParent}', but parent '{parentDoc.Name}' has type '{actualParentType}'");
        }

        // Cycle prevention (including logical base_unit_code cycles across versions) & path calculation
        var ancestorCodes = new List<string>();
        var ancestorNames = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal) { code };
        var cur = parentDoc;
        while (cur is not null)
        {
            var curCode = cur.Data.Str("org_unit_code") ?? cur.Name;
            var curBase = cur.Data.Str("base_unit_code") ?? curCode;
            var sameBase = curBase == baseCode && Hr.Overlaps(from, to, cur.Data.Date("effective_from"), cur.Data.Date("effective_to"));
            if (curCode == code || sameBase)
            {
                errors.Add("parent_org_unit", $"Circular organization hierarchy detected involving unit '{code}'");
                break;
            }
            if (!visited.Add(curCode)) break;
            ancestorCodes.Add(curCode);
            ancestorNames.Add(cur.Data.Str("org_unit_name") ?? curCode);
            cur = await m.GetAsync("OrganizationUnit", cur.Data.Str("parent_org_unit"), ct);
        }
        ancestorCodes.Reverse();
        ancestorNames.Reverse();
        ancestorCodes.Add(code);
        ancestorNames.Add(d.Str("org_unit_name") ?? code);
        d["depth"] = (long)ancestorCodes.Count;
        d["materialized_path"] = "/" + string.Join("/", ancestorCodes) + "/";
        d["breadcrumb"] = string.Join(" > ", ancestorNames);

        // Overlap check: only one Active row per base_unit_code on any date
        if (status == "Active")
        {
            var sameUnits = await m.QueryAsync("OrganizationUnit", [new FilterClause("base_unit_code", "=", baseCode)], ct, take: 100);
            foreach (var other in sameUnits.Where(u => u.Name != code && u.Name != c.Doc.Name && (u.Data.Str("status") ?? "Active") == "Active"))
            {
                if (Hr.Overlaps(from, to, other.Data.Date("effective_from"), other.Data.Date("effective_to")))
                {
                    errors.Add("effective_from", $"Active validity period overlaps with version {other.Name} for unit {baseCode}");
                    break;
                }
            }
        }

        // Closure check: closing a unit or ending its validity requires no active Position to be stranded
        if (status == "Closed" || to is not null)
        {
            var activePositions = (await m.QueryAsync("Position", [new FilterClause("organization_unit", "=", code)], ct, take: 100))
                .Where(p => p.Data.Str("status") is not "Closed").ToList();
            if (activePositions.Count > 0)
            {
                var sameUnits = await m.QueryAsync("OrganizationUnit", [new FilterClause("base_unit_code", "=", baseCode)], ct, take: 100);
                var hasSuccessor = to is not null && sameUnits.Any(u =>
                    u.Name != code && u.Name != c.Doc.Name
                    && (u.Data.Str("status") ?? "Active") is "Active" or "Planned"
                    && u.Data.Date("effective_from") is { } sf && sf <= to.Value.AddDays(1)
                    && (u.Data.Date("effective_to") is null || u.Data.Date("effective_to") > to.Value));
                if (!hasSuccessor)
                    errors.Add(status == "Closed" ? "status" : "effective_to",
                        $"Cannot close unit {code} while active position {activePositions[0].Name} is still assigned to it");
            }
        }

        errors.ThrowIfAny();
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        var oldPos = c.Previous?.Data.Str("manager_position"); var newPos = c.Doc.Data.Str("manager_position");
        if (c.Previous is not null && oldPos != newPos)
            ErpEvents.Emit(c, ErpEvents.OrgManagerChanged, new() { ["old_position"] = oldPos, ["new_position"] = newPos });

        // Position template: create the unit's positions when it becomes an active Position-model unit (new, activated,
        // switched to the Position model) or changes unit type. The handler skips reorganized versions and is idempotent.
        if (Hr.UsesPositionTemplate(c.Doc.Data)
            && (c.Previous is null || !Hr.UsesPositionTemplate(c.Previous.Data) || c.Previous.Data.Str("unit_type") != c.Doc.Data.Str("unit_type")))
            ErpEvents.Emit(c, ErpEvents.OrgPositionTemplate, new());

        if (c.Previous is null) return;
        var oldPath = c.Previous.Data.Str("materialized_path");
        var newPath = c.Doc.Data.Str("materialized_path");
        var oldCrumb = c.Previous.Data.Str("breadcrumb");
        var newCrumb = c.Doc.Data.Str("breadcrumb");
        if (oldPath == newPath && oldCrumb == newCrumb) return;

        // Cascade recalculated materialized_path, depth, and breadcrumb to all descendant units and linked Positions/Employees
        var m = new Masters(store, c.Doc.TenantId);
        var allUnits = await m.QueryAsync("OrganizationUnit", [], ct, take: 10_000);
        var childrenByParent = allUnits
            .Where(u => u.Name != c.Doc.Name && u.Data.Str("parent_org_unit") is not null)
            .GroupBy(u => u.Data.Str("parent_org_unit")!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var uow = new UnitOfWork();
        var updatedUnits = new Dictionary<string, (string Path, string Crumb)>(StringComparer.Ordinal)
        {
            [c.Doc.Name] = (newPath ?? $"/{c.Doc.Name}/", newCrumb ?? c.Doc.Name)
        };
        var queue = new Queue<(string Name, string Path, long Depth, string Crumb)>();
        queue.Enqueue((c.Doc.Name, newPath ?? $"/{c.Doc.Name}/", (long)c.Doc.Data.Dec("depth"), newCrumb ?? c.Doc.Name));
        var seen = new HashSet<string>(StringComparer.Ordinal) { c.Doc.Name };

        while (queue.Count > 0)
        {
            var (parentName, parentPath, parentDepth, parentCrumb) = queue.Dequeue();
            if (!childrenByParent.TryGetValue(parentName, out var children)) continue;
            foreach (var child in children)
            {
                if (!seen.Add(child.Name)) continue;
                var childCode = child.Data.Str("org_unit_code") ?? child.Name;
                var childTitle = child.Data.Str("org_unit_name") ?? childCode;
                var cPath = $"{parentPath}{childCode}/";
                var cDepth = parentDepth + 1;
                var cCrumb = $"{parentCrumb} > {childTitle}";
                var clone = child.Clone();
                clone.Data["materialized_path"] = cPath;
                clone.Data["depth"] = cDepth;
                clone.Data["breadcrumb"] = cCrumb;
                clone.Version = child.Version + 1;
                clone.Modified = c.Doc.Modified;
                uow.Upserts.Add((clone, child.Version));
                updatedUnits[child.Name] = (cPath, cCrumb);
                queue.Enqueue((child.Name, cPath, cDepth, cCrumb));
            }
        }

        // Refresh cached breadcrumb and path on Positions and Employees in the updated subtree
        foreach (var dt in new[] { "Position", "Employee" })
        {
            var docs = await m.QueryAsync(dt, [], ct, take: 10_000);
            foreach (var doc in docs)
            {
                if (doc.Data.Str("organization_unit") is { } uName && updatedUnits.TryGetValue(uName, out var info))
                {
                    if (doc.Data.Str("organization_path") == info.Path && doc.Data.Str("organization_breadcrumb") == info.Crumb)
                        continue;
                    var clone = doc.Clone();
                    clone.Data["organization_path"] = info.Path;
                    clone.Data["organization_breadcrumb"] = info.Crumb;
                    clone.Version = doc.Version + 1;
                    clone.Modified = c.Doc.Modified;
                    uow.Upserts.Add((clone, doc.Version));
                }
            }
        }

        if (uow.Upserts.Count > 0) await store.CommitAsync(uow, ct);
    }
}

/// <summary>Form action on a Planned OrganizationUnit to activate it on its effective date, close its predecessor version, and migrate active Positions.</summary>
public sealed class OrganizationUnitActivateAction(IDocumentStore store, TimeProvider clock) : IFormAction<OrganizationUnit>
{
    public string ActionId => "erp.org.activate_planned";
    public string Label => "Activate planned structure";
    public string Icon => "check-circle";
    public string Tone => "positive";

    public bool IsVisible(UserContext user, Document doc) =>
        doc.Data.Str("status") == "Planned" && user.HasRole(ErpRoles.HrEmployeeManagement);

    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct)
    {
        var m = new Masters(store, ctx.Doc.TenantId);
        var sys = new SystemDocs(ctx.Docs, ctx.Doc.TenantId);
        var effDate = ctx.Doc.Data.Date("effective_from") ?? Hr.Today(clock);
        var moved = await Hr.ActivatePlannedUnitAsync(sys, m, ctx.Doc, effDate, ct);
        return FormActionResult.Ok($"Organization unit {ctx.Doc.Name} activated effective {D.Iso(effDate)} ({moved} position(s) migrated).");
    }
}

/// <summary>
/// Form action on an OrganizationUnitType: applies its position template to every active Position-model unit of the type.
/// Adds missing positions (e.g. a new template line), closes vacant auto-created positions above a lowered quantity,
/// and reports filled positions that are above the template. Safe to run again.
/// </summary>
public sealed class OrganizationUnitTypeSyncPositionsAction(IDocumentStore store, TimeProvider clock) : IFormAction<OrganizationUnitType>
{
    public string ActionId => "erp.org.sync_position_template";
    public string Label => "Sync positions to units";
    public string Icon => "refresh-cw";

    public bool IsVisible(UserContext user, Document doc) =>
        doc.Data.Rows("position_template").Count > 0
        && (user.HasRole(ErpRoles.HrEmployeeManagement) || user.HasRole(ErpRoles.HrAdmin) || user.IsAdmin);

    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct)
    {
        var m = new Masters(store, ctx.Doc.TenantId);
        var sys = new SystemDocs(ctx.Docs, ctx.Doc.TenantId);
        var today = Hr.Today(clock);
        var units = (await m.QueryAsync("OrganizationUnit", [new FilterClause("unit_type", "=", ctx.Doc.Name)], ct, take: 5000))
            .Where(u => Hr.UsesPositionTemplate(u.Data))
            .ToList();

        int created = 0, closed = 0, manualCount = 0;
        var surplus = new List<string>();
        var failed = new List<string>();
        foreach (var unit in units)
        {
            try
            {
                manualCount += (await m.QueryAsync("Position", [new FilterClause("organization_unit", "=", unit.Name)], ct, take: 2000))
                    .Count(p => p.Data.Str("status") != "Closed" && !p.Data.Bool("auto_created"));
                var r = await Hr.ApplyPositionTemplateAsync(sys, m, unit, closeSurplus: true, today, ct);
                created += r.Created; closed += r.Closed; surplus.AddRange(r.FilledSurplus);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed.Add($"{unit.Name} ({ex.Message})");
            }
        }

        var message = $"{units.Count} unit(s) checked: {created} position(s) created, {closed} vacant position(s) closed.";
        if (manualCount > 0) message += $" Note: {manualCount} existing manual position(s) detected across synced units.";
        if (surplus.Count > 0) message += $" Filled positions above the template (review manually): {string.Join("; ", surplus)}.";
        if (failed.Count > 0) message += $" Failed: {string.Join("; ", failed)}.";
        return failed.Count > 0 && created == 0 && closed == 0 ? FormActionResult.Fail(message) : FormActionResult.Ok(message);
    }
}

/// <summary>Employee Assignment: secondary placements and acting appointments (Plt./Pj.) with effective dates.</summary>
public sealed class EmployeeAssignmentHook(IDocumentStore store)
    : IBeforeValidate<EmployeeAssignment>, IAfterSave<EmployeeAssignment>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var errors = new Errors();
        var emp = await Approval.ActiveEmployeeAsync(m, d.Str("employee"), ct);
        d["is_primary"] = d.Str("assignment_type") == "Primary";

        if (d.Str("position") is { } posName)
        {
            var pos = await m.RequireAsync("Position", posName, "position", "Position", ct);
            if (pos.Data.Str("status") is "Closed" or "Frozen")
                errors.Add("position", $"Position {pos.Name} is {pos.Data.Str("status")}");
            d.SetIfEmpty("organization_unit", pos.Data.Str("organization_unit"));
            d.SetIfEmpty("job_profile", pos.Data.Str("job_profile"));
        }

        var start = d.Date("start_date");
        var end = d.Date("end_date");
        if (start is not null && end is not null && end < start)
            errors.Add("end_date", "The end date must be on or after the start date");

        var asgType = d.Str("assignment_type");
        var repLine = d.Str("reporting_line") ?? "Solid";
        if (asgType == "Acting" && d.Str("acting_for") is null && d.Str("position") is null)
            errors.Add("acting_for", "An Acting (Plt.) assignment must specify either 'Acting for' or a 'Position'");
        if (d.Str("acting_for") == emp.Name)
            errors.Add("acting_for", "An employee cannot be Acting for themselves");
        if (repLine == "Dotted" && d.Str("dotted_line_manager") is null && d.Str("project") is null)
            errors.Add("dotted_line_manager", "A Dotted-line assignment must specify either a 'Dotted-line manager' or a 'Project'");
        if (d.Str("dotted_line_manager") == emp.Name)
            errors.Add("dotted_line_manager", "An employee cannot be their own dotted-line manager");
        if (d.Str("project") is { } prjCode && d.Str("dotted_line_manager") is null)
        {
            var prj = await m.GetAsync("Project", prjCode, ct);
            if (prj?.Data.Str("project_manager") is { } pm && pm != emp.Name)
                d["dotted_line_manager"] = pm;
        }

        if (d.Str("status") == "Active")
        {
            var existing = await m.QueryAsync("EmployeeAssignment", [new FilterClause("employee", "=", emp.Name), new FilterClause("status", "=", "Active")], ct, take: 100);
            foreach (var other in existing.Where(x => x.Name != c.Doc.Name))
            {
                var sameSlot = other.Data.Str("assignment_type") == d.Str("assignment_type")
                    && other.Data.Str("organization_unit") == d.Str("organization_unit")
                    && other.Data.Str("position") == d.Str("position");
                if (sameSlot && Hr.Overlaps(start, end, other.Data.Date("start_date"), other.Data.Date("end_date")))
                {
                    errors.Add("start_date", $"Overlaps with active assignment {other.Name}");
                    break;
                }
            }
        }

        errors.ThrowIfAny();
    }

    public Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        var oldPos = c.Previous?.Data.Str("position"); var newPos = c.Doc.Data.Str("position");
        if (oldPos is not null || newPos is not null)
            ErpEvents.Emit(c, ErpEvents.PositionSync, new() { ["old_position"] = oldPos, ["new_position"] = newPos });
        return Task.CompletedTask;
    }
}

/// <summary>Job Change: applied to Employee on the effective date (immediately if today or past, otherwise by the daily job).</summary>
public sealed class JobChangeHook(IDocumentStore store, TimeProvider clock)
    : IBeforeValidate<JobChange>, IAfterSave<JobChange>, IOnCancel<JobChange>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var errors = new Errors();
        var emp = await Approval.ActiveEmployeeAsync(m, d.Str("employee"), ct);
        if (d.Date("effective_date") is { } eff && emp.Data.Date("hire_date") is { } hire && eff < hire)
            errors.Add("effective_date", "The effective date is before the employee's date of joining");
        if (d.Str("new_position") is { } np)
        {
            var pos = await m.RequireAsync("Position", np, "new_position", "Position", ct);
            if (pos.Data.Str("status") is "Closed" or "Frozen") errors.Add("new_position", $"Position {np} is {pos.Data.Str("status")}");
            if (pos.Data.Bool("is_manager_position") && await Hr.HolderAsync(m, np, emp.Name, ct) is { } holder && holder.Data.Str("position") == np)
                errors.Add("new_position", $"Head position {np} is still filled by {holder.Name}");
            d.SetIfEmpty("new_organization_unit", pos.Data.Str("organization_unit"));
            d.SetIfEmpty("new_job_profile", pos.Data.Str("job_profile"));
            d.SetIfEmpty("new_grade", pos.Data.Str("grade"));
        }
        errors.ThrowIfAny();
    }

    public Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus == DocStatus.Submitted && c.Previous?.DocStatus == DocStatus.Draft
            && c.Doc.Data.Date("effective_date") <= Hr.Today(clock))
            ErpEvents.Emit(c, ErpEvents.JobChangeApply, new());
        return Task.CompletedTask;
    }

    public async Task OnCancelAsync(HookContext c, CancellationToken ct)
    {
        var emp = await new Masters(store, c.Doc.TenantId).GetAsync("Employee", c.Doc.Data.Str("employee"), ct);
        if (emp?.Data.Str("last_job_change") == c.Doc.Name)
            throw Errors.One("name", "This change has already been applied to the employee; create a new Job Change to reverse it");
    }
}

/// <summary>Employee Separation: default checklist; applied on the last working day (Employee → Left, user deactivated).</summary>
public sealed class EmployeeSeparationHook(IDocumentStore store, TimeProvider clock)
    : IBeforeValidate<EmployeeSeparation>, IAfterSave<EmployeeSeparation>, IOnCancel<EmployeeSeparation>
{
    private static readonly (string Task, string Who)[] DefaultChecklist =
    [
        ("Work handover", "Manager"), ("Return company assets (laptop, access card, vehicle)", "General Affairs"),
        ("Revoke system & email access", "IT"), ("Compute final pay & deductions, settle advances", "Finance"),
        ("Exit interview & employment certificate", "HR"), ("Report to BPJS Employment & Health", "HR"),
    ];

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var emp = await Approval.ActiveEmployeeAsync(m, d.Str("employee"), ct);
        if (d.Date("last_working_date") is { } last && emp.Data.Date("hire_date") is { } hire && last < hire)
            throw Errors.One("last_working_date", "The last working date is before the date of joining");
        var other = (await m.QueryAsync(c.Doc.DocType, [new FilterClause("employee", "=", emp.Name)], ct, take: 10))
            .FirstOrDefault(s => s.Name != c.Doc.Name && s.DocStatus == DocStatus.Submitted);
        if (other is not null) throw Errors.One("employee", $"Separation {other.Name} already exists");
        if (d.Rows("checklist").Count == 0)
            d["checklist"] = DefaultChecklist.Select(x => new Dictionary<string, object?> { ["task"] = x.Task, ["responsible"] = x.Who, ["is_done"] = false }).ToList();
    }

    public Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus == DocStatus.Submitted && c.Previous?.DocStatus == DocStatus.Draft
            && c.Doc.Data.Date("last_working_date") <= Hr.Today(clock))
            ErpEvents.Emit(c, ErpEvents.SeparationApply, new());
        return Task.CompletedTask;
    }

    public async Task OnCancelAsync(HookContext c, CancellationToken ct)
    {
        var emp = await new Masters(store, c.Doc.TenantId).GetAsync("Employee", c.Doc.Data.Str("employee"), ct);
        if (emp?.Data.Str("status") == Hr.Left)
            throw Errors.One("name", "The separation has already been applied; reactivate the employee through HR (status) before cancelling");
    }
}

/// <summary>Onboarding List: populates checklist from OnboardingTemplate on new/template change and before validate.</summary>
public sealed class OnboardingListHook(IDocumentStore store)
    : IBeforeValidate<OnboardingList>, IOnNew<OnboardingList>, IOnFieldChange<OnboardingList>
{
    public Task OnNewAsync(HookContext c, CancellationToken ct) =>
        ApplyTemplateAsync(c, overwrite: false, ct);

    public async Task OnFieldChangeAsync(HookContext c, string fieldName, CancellationToken ct)
    {
        var d = c.Doc.Data;
        var m = new Masters(store, c.Doc.TenantId);
        if (fieldName == "employee" && !string.IsNullOrWhiteSpace(d.Str("employee")))
        {
            var emp = await m.GetAsync("Employee", d.Str("employee"), ct);
            if (emp is not null && !string.IsNullOrWhiteSpace(emp.Data.Str("hire_date")))
                d["start_date"] = emp.Data.Str("hire_date");
            await UpdateChecklistDueDatesAsync(m, d, ct);
        }
        else if (fieldName == "start_date")
        {
            await UpdateChecklistDueDatesAsync(m, d, ct);
        }
        else if (fieldName == "template")
        {
            await ApplyTemplateAsync(c, overwrite: true, ct);
        }
    }

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        var m = new Masters(store, c.Doc.TenantId);
        if (string.IsNullOrWhiteSpace(d.Str("start_date")) && !string.IsNullOrWhiteSpace(d.Str("employee")))
        {
            var emp = await m.GetAsync("Employee", d.Str("employee"), ct);
            d.SetIfEmpty("start_date", emp?.Data.Str("hire_date"));
        }
        await ApplyTemplateAsync(c, overwrite: false, ct);
        await UpdateChecklistDueDatesAsync(m, d, ct);
    }

    private async Task ApplyTemplateAsync(HookContext c, bool overwrite, CancellationToken ct)
    {
        var d = c.Doc.Data;
        if (!overwrite && d.Rows("checklist").Count > 0) return;
        var tplName = d.Str("template");
        if (string.IsNullOrWhiteSpace(tplName))
        {
            if (overwrite) d["checklist"] = new List<Dictionary<string, object?>>();
            return;
        }
        var tpl = await new Masters(store, c.Doc.TenantId).GetAsync("OnboardingTemplate", tplName, ct);
        if (tpl is null) return;
        var startDate = d.Date("start_date");
        var list = new List<Dictionary<string, object?>>();
        foreach (var row in tpl.Data.Rows("tasks"))
        {
            DateOnly? dueDate = null;
            if (startDate is not null && row.TryGetValue("due_days", out var dd) && dd is not null)
            {
                var days = (int)row.Dec("due_days");
                if (days >= 0)
                    dueDate = startDate.Value.AddDays(days);
            }
            list.Add(new Dictionary<string, object?>
            {
                ["task"] = row.Str("task"),
                ["responsible"] = row.Str("responsible"),
                ["due_date"] = dueDate?.ToString("yyyy-MM-dd"),
                ["is_done"] = false,
                ["notes"] = row.Str("notes")
            });
        }
        d["checklist"] = list;
    }

    private static async Task UpdateChecklistDueDatesAsync(Masters m, IDictionary<string, object?> d, CancellationToken ct)
    {
        var startDate = d.Date("start_date");
        var tplName = d.Str("template");
        var rows = d.Rows("checklist");
        if (startDate is null || string.IsNullOrWhiteSpace(tplName) || rows.Count == 0) return;
        var tpl = await m.GetAsync("OnboardingTemplate", tplName, ct);
        if (tpl is null) return;
        var tplTasks = tpl.Data.Rows("tasks");
        for (var i = 0; i < rows.Count && i < tplTasks.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(rows[i].Str("due_date")) || rows[i].Str("task") == tplTasks[i].Str("task"))
            {
                if (tplTasks[i].TryGetValue("due_days", out var dd) && dd is not null)
                {
                    var days = (int)tplTasks[i].Dec("due_days");
                    if (days >= 0)
                        rows[i]["due_date"] = startDate.Value.AddDays(days).ToString("yyyy-MM-dd");
                }
            }
        }
    }
}

/// <summary>Offboarding List: populates checklist from OffboardingTemplate on new/template change and before validate.</summary>
public sealed class OffboardingListHook(IDocumentStore store)
    : IBeforeValidate<OffboardingList>, IOnNew<OffboardingList>, IOnFieldChange<OffboardingList>
{
    public Task OnNewAsync(HookContext c, CancellationToken ct) =>
        ApplyTemplateAsync(c, overwrite: false, ct);

    public async Task OnFieldChangeAsync(HookContext c, string fieldName, CancellationToken ct)
    {
        var d = c.Doc.Data;
        var m = new Masters(store, c.Doc.TenantId);
        if (fieldName == "employee_separation" && !string.IsNullOrWhiteSpace(d.Str("employee_separation")))
        {
            var sep = await m.GetAsync("EmployeeSeparation", d.Str("employee_separation"), ct);
            if (sep is not null)
            {
                d.SetIfEmpty("employee", sep.Data.Str("employee"));
                if (!string.IsNullOrWhiteSpace(sep.Data.Str("last_working_date")))
                    d["last_working_date"] = sep.Data.Str("last_working_date");
            }
        }
        else if (fieldName == "template")
        {
            await ApplyTemplateAsync(c, overwrite: true, ct);
        }
    }

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        if (!string.IsNullOrWhiteSpace(d.Str("employee_separation")))
        {
            var sep = await new Masters(store, c.Doc.TenantId).GetAsync("EmployeeSeparation", d.Str("employee_separation"), ct);
            if (sep is not null)
            {
                d.SetIfEmpty("employee", sep.Data.Str("employee"));
                d.SetIfEmpty("last_working_date", sep.Data.Str("last_working_date"));
            }
        }
        await ApplyTemplateAsync(c, overwrite: false, ct);
    }

    private async Task ApplyTemplateAsync(HookContext c, bool overwrite, CancellationToken ct)
    {
        var d = c.Doc.Data;
        if (!overwrite && d.Rows("checklist").Count > 0) return;
        var tplName = d.Str("template");
        if (string.IsNullOrWhiteSpace(tplName))
        {
            if (overwrite) d["checklist"] = new List<Dictionary<string, object?>>();
            return;
        }
        var tpl = await new Masters(store, c.Doc.TenantId).GetAsync("OffboardingTemplate", tplName, ct);
        if (tpl is null) return;
        var list = new List<Dictionary<string, object?>>();
        foreach (var row in tpl.Data.Rows("tasks"))
        {
            list.Add(new Dictionary<string, object?>
            {
                ["task"] = row.Str("task"),
                ["responsible"] = row.Str("responsible"),
                ["is_done"] = false,
                ["notes"] = row.Str("notes")
            });
        }
        d["checklist"] = list;
    }
}

/// <summary>Employment Contract: no overlap; total PKWT duration including renewals at most 60 months (PP 35/2021); status computed on load.</summary>
public sealed class EmploymentContractHook(IDocumentStore store, TimeProvider clock)
    : IBeforeValidate<EmploymentContract>, IOnLoad<EmploymentContract>
{
    public const int MaxPkwtMonths = 60;

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var emp = await Approval.ActiveEmployeeAsync(m, d.Str("employee"), ct);
        var start = d.Date("start_date"); var end = d.Date("end_date");
        foreach (var o in (await m.QueryAsync(c.Doc.DocType, [new FilterClause("employee", "=", emp.Name)], ct, take: 100))
                 .Where(o => o.Name != c.Doc.Name && o.DocStatus == DocStatus.Submitted))
            if (Hr.Overlaps(start, end, o.Data.Date("start_date"), o.Data.Date("end_date")))
                throw Errors.One("start_date", $"Overlaps with contract {o.Name}");

        if (d.Str("contract_type") == "PKWT" && start is not null && end is not null)
        {
            var maxMonths = (int)(await m.SingleAsync("HRSettings", ct)).Dec("max_pkwt_months");
            if (maxMonths <= 0) maxMonths = MaxPkwtMonths;
            var months = AssetBook.MonthsBetween(start.Value, end.Value.AddDays(1));
            for (var prev = await m.GetAsync(c.Doc.DocType, d.Str("renewal_of"), ct); prev is not null; prev = await m.GetAsync(c.Doc.DocType, prev.Data.Str("renewal_of"), ct))
                if (prev.Data.Str("contract_type") == "PKWT" && prev.Data.Date("start_date") is { } ps && prev.Data.Date("end_date") is { } pe)
                    months += AssetBook.MonthsBetween(ps, pe.AddDays(1));
            if (months > maxMonths) throw Errors.One("end_date", $"Total fixed-term (PKWT) duration including renewals is {months} months, exceeding {maxMonths} months");
        }
    }

    public async Task OnLoadAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted) return;
        var renewed = (await new Masters(store, c.Doc.TenantId).QueryAsync(c.Doc.DocType, [new FilterClause("renewal_of", "=", c.Doc.Name)], ct, take: 5))
            .Any(x => x.DocStatus == DocStatus.Submitted);
        c.Doc.Data["status"] = renewed ? "Renewed" : c.Doc.Data.Date("end_date") is { } e && e < Hr.Today(clock) ? "Expired" : "Active";
    }
}

public sealed class LeaveAllocationHook(IDocumentStore store) : IBeforeValidate<LeaveAllocation>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var emp = await Approval.ActiveEmployeeAsync(m, d.Str("employee"), ct);
        var other = (await m.QueryAsync(c.Doc.DocType, [new FilterClause("employee", "=", emp.Name), new FilterClause("leave_type", "=", d.Str("leave_type"))], ct, take: 100))
            .FirstOrDefault(o => o.Name != c.Doc.Name && o.DocStatus != DocStatus.Cancelled
                && Hr.Overlaps(d.Date("from_date"), d.Date("to_date"), o.Data.Date("from_date"), o.Data.Date("to_date")));
        if (other is not null) throw Errors.One("from_date", $"Overlaps with allocation {other.Name}");
    }
}

/// <summary>Leave math: working days (respecting materialized EmployeeDailySchedule when available, or weekly off &amp; holiday list), quota balance, overlap.</summary>
internal static class LeaveMath
{
    public static async Task<HashSet<DayOfWeek>> WeeklyOffAsync(Masters m, Document emp, Document? holidayList, CancellationToken ct)
    {
        var shift = await m.GetAsync("ShiftType", emp.Data.Str("shift_type"), ct);
        var rule = shift?.Data.Str("working_days_per_week") switch
        {
            "6" => "Sunday",
            "5" => "Saturday & Sunday",
            _ => holidayList?.Data.Str("weekly_off") ?? "Saturday & Sunday",
        };
        return rule switch
        {
            "Sunday" => [DayOfWeek.Sunday],
            "None" => [],
            _ => [DayOfWeek.Saturday, DayOfWeek.Sunday],
        };
    }

    public static async Task<decimal> WorkingDaysAsync(Masters m, Document emp, DateOnly from, DateOnly to, bool includeHolidays, CancellationToken ct)
    {
        var schedules = await m.QueryAsync("EmployeeDailySchedule",
            [new FilterClause("employee", "=", emp.Name), new FilterClause("work_date", ">=", D.Iso(from)), new FilterClause("work_date", "<=", D.Iso(to))], ct, take: 400);
        var byDate = schedules
            .Where(s => s.Data.Date("work_date") is not null)
            .ToDictionary(s => s.Data.Date("work_date")!.Value, s => s);

        var hl = await m.GetAsync("HolidayList", emp.Data.Str("holiday_list"), ct);
        var off = await WeeklyOffAsync(m, emp, hl, ct);
        var holidays = hl?.Data.Rows("holidays").Select(h => h.Date("holiday_date")).OfType<DateOnly>().ToHashSet() ?? [];
        decimal days = 0;
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            if (includeHolidays) { days++; continue; }
            if (byDate.TryGetValue(day, out var sched))
            {
                var st = sched.Data.Str("schedule_type");
                var src = sched.Data.Str("source_type");
                if (st == "WORK" || (st == "LEAVE" && src == "Leave")) days++;
            }
            else if (!off.Contains(day.DayOfWeek) && !holidays.Contains(day))
            {
                days++;
            }
        }
        return days;
    }

    public static bool Active(Document a) => a.DocStatus != DocStatus.Cancelled && a.WorkflowState is not ("Rejected" or "Cancelled");

    /// <summary>A leave type for one gender (for example maternity leave) and the employee is recorded with another or none.</summary>
    public static bool AppliesTo(Document type, Document emp) =>
        type.Data.Str("applicable_gender") is not ("Female" or "Male") || emp.Data.Str("gender") == type.Data.Str("applicable_gender");

    /// <summary>
    /// The rules of a leave request without saving anything: working days in the range, balance of the allocation that
    /// covers it, and every reason why it would be refused. Used when a leave application is saved and by the preview in the
    /// ESS app, so both always give the same answer.
    /// </summary>
    /// <param name="exceptName">The application itself, so it does not count against its own balance or overlap.</param>
    public static async Task<LeaveCheck> EvaluateAsync(Masters m, Document emp, Document type, DateOnly from, DateOnly to, bool halfDay, string? exceptName, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        if (!AppliesTo(type, emp))
            errors.Add(new FieldError("leave_type", $"{type.Name} is only for {type.Data.Str("applicable_gender")!.ToLowerInvariant()} employees"));
        var days = await WorkingDaysAsync(m, emp, from, to, type.Data.Bool("include_holidays"), ct);
        if (halfDay) days = Math.Min(days, 0.5m);
        if (days <= 0) errors.Add(new FieldError("from_date", "There are no working days in this date range"));
        var max = type.Data.Dec("max_consecutive_days");
        if (max > 0 && days > max) errors.Add(new FieldError("to_date", $"At most {max:0.#} consecutive days for {type.Name}"));

        var mine = (await m.QueryAsync("LeaveApplication", [new FilterClause("employee", "=", emp.Name)], ct, take: 1000))
            .Where(a => a.Name != exceptName && Active(a)).ToList();
        if (mine.FirstOrDefault(a => Hr.Overlaps(from, to, a.Data.Date("from_date"), a.Data.Date("to_date"))) is { } clash)
            errors.Add(new FieldError("from_date", $"Overlaps with application {clash.Name}"));

        if (!type.Data.Bool("is_annual_quota")) return new LeaveCheck(days, false, null, errors);
        var alloc = (await m.QueryAsync("LeaveAllocation", [new FilterClause("employee", "=", emp.Name), new FilterClause("leave_type", "=", type.Name)], ct, take: 50))
            .FirstOrDefault(a => a.DocStatus == DocStatus.Submitted && a.Data.Date("from_date") <= from && to <= a.Data.Date("to_date"));
        if (alloc is null)
        {
            errors.Add(new FieldError("leave_type", $"There is no {type.Name} allocation for this period"));
            return new LeaveCheck(days, false, null, errors);
        }
        var aFrom = alloc.Data.Date("from_date"); var aTo = alloc.Data.Date("to_date");
        var used = mine.Where(a => a.DocStatus == DocStatus.Submitted && a.Data.Str("leave_type") == type.Name
                                   && Hr.Overlaps(aFrom, aTo, a.Data.Date("from_date"), a.Data.Date("to_date")))
            .Sum(a => a.Data.Dec("total_days"));
        var balance = alloc.Data.Dec("total_leaves") - used;
        if (days > balance) errors.Add(new FieldError("to_date", $"Only {balance:0.#} days of {type.Name} remain"));
        return new LeaveCheck(days, true, balance, errors);
    }
}

/// <param name="Days">Working days of the request (0.5 for a half day).</param>
/// <param name="Balance">Days left before this request (approved and pending requests already taken off); null without a quota or allocation.</param>
internal sealed record LeaveCheck(decimal Days, bool HasAllocation, decimal? Balance, IReadOnlyList<FieldError> Errors);

/// <summary>
/// Leave application: calculated &amp; validated on save and before approval transition.
/// When approved, updates materialized EmployeeDailySchedule rows to LEAVE and checks shift manpower coverage.
/// </summary>
public sealed class LeaveApplicationHook(IDocumentStore store, TimeProvider clock)
    : IBeforeValidate<LeaveApplication>, IBeforeTransition<LeaveApplication>, IAfterSave<LeaveApplication>, IOnCancel<LeaveApplication>
{
    private async Task CheckAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var errors = new Errors();
        var emp = await Approval.ActiveEmployeeAsync(m, d.Str("employee"), ct);
        var type = await m.RequireAsync("LeaveType", d.Str("leave_type"), "leave_type", "Leave type", ct);
        var from = d.Date("from_date"); var to = d.Date("to_date");
        if (from is null || to is null || to < from) return;
        if (c.Doc.DocStatus == DocStatus.Draft)
        {
            // Who can approve is decided by who is available now, not on the first day of the leave.
            var resolved = await Hr.ResolveApproversAsync(m, emp, null, DateOnly.FromDateTime(clock.GetLocalNow().Date), ct, "leave_approver");
            d["leave_approver"] = resolved.LineApprover;
        }

        var check = await LeaveMath.EvaluateAsync(m, emp, type, from.Value, to.Value, d.Bool("half_day"), c.Doc.Name, ct);
        d["total_days"] = check.Days;
        if (check.HasAllocation) d["balance_before"] = check.Balance;
        foreach (var e in check.Errors) errors.Add(e.Path, e.Message);
        errors.ThrowIfAny();
    }

    public Task BeforeValidateAsync(HookContext c, CancellationToken ct) => CheckAsync(c, ct);

    public Task BeforeTransitionAsync(HookContext c, CancellationToken ct) =>
        c.ToState == "Pending Approval" || c.ToState == "Approved" ? CheckAsync(c, ct) : Task.CompletedTask;

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.WorkflowState == Approval.Approved && c.Previous?.WorkflowState != Approval.Approved)
            await WsmLeaveSync.ApplyApprovedLeaveAsync(store, c, ct);
        else if (c.Doc.WorkflowState == "Cancelled" && c.Previous?.WorkflowState == Approval.Approved)
            await WsmLeaveSync.RevertCancelledLeaveAsync(store, c, ct);
    }

    public Task OnCancelAsync(HookContext c, CancellationToken ct) =>
        WsmLeaveSync.RevertCancelledLeaveAsync(store, c, ct);
}

/// <summary>
/// Request of an employee to cancel their own approved leave that has not started yet. The line approver (or HR) decides; an
/// approved request cancels the leave application (<see cref="ErpEvents.LeaveCancellationApply"/>), which returns the days to
/// the balance and restores the daily schedule. Until then the leave stays approved. Leave that has started is changed by HR.
/// </summary>
public sealed class LeaveCancellationHook(IDocumentStore store, TimeProvider clock)
    : IBeforeValidate<LeaveCancellation>, IBeforeTransition<LeaveCancellation>, IAfterSave<LeaveCancellation>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        if (c.Doc.DocStatus != DocStatus.Draft || d.Str("leave_application") is null) return;
        var m = new Masters(store, c.Doc.TenantId);
        var leave = await CheckLeaveAsync(m, d, ct);
        var other = (await m.QueryAsync("LeaveCancellation", [new FilterClause("leave_application", "=", leave.Name)], ct, take: 20))
            .FirstOrDefault(x => x.Name != c.Doc.Name && x.WorkflowState is "Pending Approval" or Approval.Approved);
        if (other is not null) throw Errors.One("leave_application", $"{other.Name} already asks to cancel this leave ({other.WorkflowState})");

        d["leave_type"] = leave.Data.Str("leave_type");
        d["from_date"] = leave.Data.Str("from_date");
        d["to_date"] = leave.Data.Str("to_date");
        d["total_days"] = leave.Data.Dec("total_days");
        // The system chooses the approver, never the payload.
        var emp = await Approval.ActiveEmployeeAsync(m, d.Str("employee"), ct);
        d["approver"] = (await Hr.ResolveApproversAsync(m, emp, null, Hr.Today(clock), ct, "leave_approver")).LineApprover;
    }

    public async Task BeforeTransitionAsync(HookContext c, CancellationToken ct)
    {
        if (c.ToState is "Pending Approval" or Approval.Approved) await CheckLeaveAsync(new Masters(store, c.Doc.TenantId), c.Doc.Data, ct);
    }

    public Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (Approval.JustApproved(c)) ErpEvents.Emit(c, ErpEvents.LeaveCancellationApply, new());
        return Task.CompletedTask;
    }

    private async Task<Document> CheckLeaveAsync(Masters m, IDictionary<string, object?> d, CancellationToken ct)
    {
        var leave = await m.RequireAsync("LeaveApplication", d.Str("leave_application"), "leave_application", "Leave application", ct);
        if (leave.Data.Str("employee") != d.Str("employee")) throw Errors.One("leave_application", $"{leave.Name} is not a leave of this employee");
        if (leave.WorkflowState != Approval.Approved)
            throw Errors.One("leave_application", $"{leave.Name} is {leave.WorkflowState ?? "Draft"}: only approved leave needs a cancellation request");
        if (leave.Data.Date("from_date") is not { } from || from <= Hr.Today(clock))
            throw Errors.One("leave_application", $"{leave.Name} has already started: ask HR to change it");
        return leave;
    }

    /// <summary>Cancels the leave of an approved request (idempotent: leave that is no longer approved is left alone).</summary>
    internal static async Task ApplyAsync(SystemDocs sys, Masters m, Document request, CancellationToken ct)
    {
        if (await m.GetAsync("LeaveApplication", request.Data.Str("leave_application"), ct) is not { WorkflowState: Approval.Approved } leave) return;
        await sys.ActionAsync("LeaveApplication", leave.Name, "Cancel", $"{request.Name}: {request.Data.Str("reason")}", ct);
    }
}

/// <summary>Application of HR events to Employee, shared by the event handler (immediate) and daily job (future effective dates).</summary>
internal static class HrApply
{
    /// <summary>
    /// Applies a submitted Job Change to the employee. When the position changes, the mover's direct reports whose supervisor
    /// by structure is no longer the mover get a new supervisor (see <see cref="ReassignReportsAsync"/>).
    /// Returns the direct reports left without a supervisor (for an HR notice).
    /// </summary>
    public static async Task<IReadOnlyList<string>> JobChangeAsync(SystemDocs sys, IDocumentStore store, Document jc, CancellationToken ct)
    {
        var d = jc.Data;
        if (jc.DocStatus != DocStatus.Submitted || d.Str("employee") is not { } empName) return [];
        var emp = await sys.TryGetAsync("Employee", empName, ct);
        if (emp is null) return [];
        var eff = d.Date("effective_date");
        var lastDate = emp.Data.Date("last_job_change_date"); var lastName = emp.Data.Str("last_job_change");
        if (lastName == jc.Name || (lastDate is not null && eff is not null && (eff < lastDate || (eff == lastDate && string.CompareOrdinal(jc.Name, lastName) < 0))))
            return [];
        var patch = new Dictionary<string, object?> { ["last_job_change"] = jc.Name, ["last_job_change_date"] = d.Str("effective_date") };
        foreach (var f in new[] { "company", "organization_unit", "position", "job_profile", "grade", "location", "cost_center", "reports_to" })
            if (d.Str($"new_{f}") is { } v) patch[f] = v;
        if (d.Str("new_employment_type") is { } et) patch["employment_type"] = et;
        var oldPosition = emp.Data.Str("position");
        var updated = await sys.UpdateAsync("Employee", empName, patch, ct);

        var problems = new List<string>();
        if (d.Bool("adjust_salary") && d.Dec("new_base_salary") > 0m)
        {
            var effDate = d.Str("effective_date") ?? D.Iso(Hr.Today(TimeProvider.System));
            var component = d.Str("new_salary_component")
                ?? (await new Masters(store, jc.TenantId).SingleAsync("PayrollSettings", ct)).Str("base_salary_component");
            var salPayload = new Dictionary<string, object?>
            {
                ["employee"] = empName,
                ["company"] = d.Str("new_company") ?? emp.Data.Str("company"),
                ["from_date"] = effDate,
                ["is_active"] = true,
                ["remarks"] = $"From Job Change {jc.Name}",
                ["earnings"] = component is null ? null : new List<Dictionary<string, object?>>
                {
                    new() { ["salary_component"] = component, ["amount"] = d.Dec("new_base_salary") },
                },
            };
            // The job change stays applied; a salary that cannot be saved is reported to HR (HrNotices) instead of lost.
            if (component is null)
                problems.Add($"{empName}: salary from {jc.Name} was not saved (no salary component: set 'Base salary component' in Payroll Settings)");
            else try
            {
                var sa = await sys.InsertAsync("SalaryAssignment", salPayload, $"Created from Job Change {jc.Name}", ct);
                await sys.ActionAsync("SalaryAssignment", sa.Name, DocActions.Submit, null, ct);
            }
            catch (Exception ex) when (ex is ValidationFailedException or InvalidPayloadException or PermissionDeniedException)
            {
                problems.Add($"{empName}: salary from {jc.Name} was not saved ({ex.Message}); create the Salary Assignment manually");
            }
        }

        if (updated is null || updated.Data.Str("position") == oldPosition) return problems;
        problems.AddRange(await ReassignReportsAsync(sys, store, jc.TenantId, empName, ct));
        return problems;
    }

    /// <summary>
    /// Applies a submitted Employee Separation: Employee → Left (EmployeeHook clears the position, so it becomes Vacant),
    /// user account disabled, and on the first application the leaver's direct reports and approver links are moved to
    /// the supervisor by structure. Returns the employees left without a supervisor (for an HR notice).
    /// </summary>
    public static async Task<IReadOnlyList<string>> SeparationAsync(SystemDocs sys, IDocumentStore store, IUserAccountRepository? accounts, Document sep, CancellationToken ct)
    {
        if (sep.DocStatus != DocStatus.Submitted || sep.Data.Str("employee") is not { } empName) return [];
        var emp = await sys.TryGetAsync("Employee", empName, ct);
        if (emp is null) return [];
        IReadOnlyList<string> orphans = [];
        if (emp.Data.Str("status") != Hr.Left)
        {
            await sys.UpdateAsync("Employee", empName, new Dictionary<string, object?> { ["status"] = Hr.Left }, ct);
            orphans = await ReassignReportsAsync(sys, store, sep.TenantId, empName, ct);
        }
        if (accounts is not null && emp.Data.Str("user_id") is { } userId && await accounts.FindByIdAsync(userId, ct) is { IsActive: true } account)
        {
            account.IsActive = false;
            await accounts.UpdateAsync(account, ct);
        }
        return orphans;
    }

    /// <summary>
    /// Moves the direct reports of <paramref name="boss"/> to their supervisor by structure (position "reports to", else the
    /// unit head walking up). The fields are cleared and EmployeeHook recomputes them, so the rules stay in one place:
    /// reports_to from position/unit, leave/expense approver = reports_to when empty.
    /// - Boss left: every active employee whose reports_to, leave_approver or expense_approver is the boss.
    /// - Boss moved: only employees who report to the boss and whose supervisor by structure is no longer the boss;
    ///   their leave/expense approver follows only when it was the boss. Manual overrides to other people are kept.
    /// Idempotent. Returns the employees that end up without a supervisor, or could not be updated.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ReassignReportsAsync(SystemDocs sys, IDocumentStore store, string tenant, string boss, CancellationToken ct)
    {
        var m = new Masters(store, tenant); // fresh reader: the boss's own record has just changed
        var bossDoc = await m.GetAsync("Employee", boss, ct);
        var bossGone = bossDoc is null || bossDoc.Data.Str("status") == Hr.Left;
        var fields = bossGone ? new[] { "reports_to", "leave_approver", "expense_approver" } : new[] { "reports_to" };

        var affected = new Dictionary<string, Document>(StringComparer.Ordinal);
        foreach (var f in fields)
            foreach (var e in await m.QueryAsync("Employee", [new FilterClause(f, "=", boss)], ct, take: 5000))
                if (e.Name != boss && e.Data.Str("status") != Hr.Left) affected.TryAdd(e.Name, e);

        var problems = new List<string>();
        foreach (var e in affected.Values.OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            var d = e.Data;
            if (!bossGone && await Hr.ManagerForAsync(m, e.Name, d.Str("position"), d.Str("organization_unit"), ct) == boss)
                continue; // the mover is still this employee's supervisor by structure
            var patch = new Dictionary<string, object?>();
            if (d.Str("reports_to") == boss) patch["reports_to"] = null;
            foreach (var f in new[] { "leave_approver", "expense_approver" })
                if (d.Str(f) == boss && (bossGone || patch.ContainsKey("reports_to"))) patch[f] = null;
            if (patch.Count == 0) continue;
            try
            {
                var updated = await sys.UpdateAsync("Employee", e.Name, patch, ct);
                if (updated is not null && updated.Data.Str("reports_to") is null) problems.Add($"{e.Name} has no supervisor");
                else if (updated?.Data.Str("reports_to") is { } newBoss && newBoss != boss)
                    await ReassignTalentDocsAsync(sys, m, e.Name, boss, newBoss, ct);
            }
            catch (ValidationFailedException ex)
            {
                problems.Add($"{e.Name} could not be updated: {ex.Message}");
            }
        }
        return problems;
    }

    private static async Task ReassignTalentDocsAsync(SystemDocs sys, Masters m, string empName, string oldBoss, string newBoss, CancellationToken ct)
    {
        foreach (var tr in await m.QueryAsync("TrainingRequest", [new FilterClause("employee", "=", empName), new FilterClause("approver", "=", oldBoss)], ct, take: 200))
        {
            if (tr.WorkflowState is not ("Draft" or "Pending Manager")) continue;
            try { await sys.UpdateAsync("TrainingRequest", tr.Name, new Dictionary<string, object?> { ["approver"] = newBoss }, ct); }
            catch (ValidationFailedException) { /* leave for ApprovalDelegationRefreshJob */ }
        }
        foreach (var apr in await m.QueryAsync("Appraisal", [new FilterClause("employee", "=", empName), new FilterClause("reviewer", "=", oldBoss)], ct, take: 200))
        {
            if (apr.WorkflowState is not ("Draft" or "Self review done")) continue;
            // reviewer is fetched from employee.reports_to on every save: saving the draft picks up the new manager.
            try { await sys.TouchAsync("Appraisal", apr.Name, ct); }
            catch (ValidationFailedException) { /* leave for ApprovalDelegationRefreshJob */ }
        }
    }

    public static async Task<string?> EnsureUserAsync(IServiceProvider services, string tenant, Document emp, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetService<IUserAccountRepository>();
        if (repo is null) return null;
        var userName = (emp.Data.Str("employee_number") ?? emp.Name).Trim().ToLowerInvariant();
        var normalizedUserName = userName.ToUpperInvariant();
        var email = (emp.Data.Str("work_email") ?? emp.Data.Str("personal_email"))?.Trim();
        if (await repo.FindByNormalizedUserNameAsync(normalizedUserName, ct) is { } existing)
        {
            if (existing.TenantId != tenant) return null;
            if (existing.EmployeeId is null)
            {
                existing.EmployeeId = emp.Name;
                existing.Department ??= emp.Data.Str("organization_unit");
                existing.Email ??= email;
                existing.NormalizedEmail ??= email?.ToUpperInvariant();
                await repo.UpdateAsync(existing, ct);
            }
            return existing.EmployeeId == emp.Name ? existing.Id : null;
        }

        var account = new UserAccount
        {
            Id = userName,
            UserName = userName,
            Email = email,
            FullName = emp.Data.Str("full_name") ?? emp.Name,
            TenantId = tenant,
            Department = emp.Data.Str("organization_unit"),
            EmployeeId = emp.Name,
            Roles = ["Employee"],
            MustChangePassword = true,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        var defaultPw = scope.ServiceProvider.GetService<IConfiguration>()?["Security:DefaultUserPassword"];
        if (scope.ServiceProvider.GetService<UserManager<UserAccount>>() is { } manager)
        {
            IdentityResult result;
            if (!string.IsNullOrWhiteSpace(defaultPw))
            {
                result = await manager.CreateAsync(account, defaultPw);
                if (!result.Succeeded && result.Errors.All(e => e.Code.StartsWith("Password", StringComparison.Ordinal)))
                {
                    account.PasswordHash = manager.PasswordHasher.HashPassword(account, defaultPw);
                    result = await manager.CreateAsync(account);
                }
            }
            else
            {
                result = await manager.CreateAsync(account);
            }
            if (!result.Succeeded)
                throw new InvalidOperationException($"Creating the user for {emp.Name} failed: {string.Join("; ", result.Errors.Select(e => e.Description))}");
        }
        else
        {
            account.NormalizedUserName = normalizedUserName;
            account.NormalizedEmail = email?.ToUpperInvariant();
            await repo.CreateAsync(account, ct);
        }
        return account.Id;
    }
}

/// <summary>Probation Evaluation: auto-fill reviewer, validate extension date, and update Employee or create draft EmployeeSeparation on submit.</summary>
public sealed class ProbationEvaluationHook(IDocumentStore store, IServiceProvider? services = null)
    : IBeforeValidate<ProbationEvaluation>, IAfterSave<ProbationEvaluation>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var empId = d.Str("employee");
        var manager = string.IsNullOrEmpty(empId) ? null : await m.StrAsync("Employee", empId, "reports_to", ct);
        if (string.IsNullOrEmpty(d.Str("reviewer"))) d["reviewer"] = manager;

        // Only HR may pick another reviewer; a line manager evaluates only their own direct reports.
        var isHr = c.User.IsAdmin || c.User.HasRole(ErpRoles.HrEmployeeManagement) || c.User.HasRole(ErpRoles.HrAdmin);
        if (!isHr)
        {
            var me = c.User.Attr("employee");
            if (string.IsNullOrEmpty(me) || me == empId)
                throw Errors.One("employee", "You cannot evaluate your own probation");
            if (d.Str("reviewer") != manager || me != manager)
                throw Errors.One("reviewer", "Only the employee's direct manager (or HR) can evaluate this probation");
        }

        if (d.Str("outcome") == "Extended")
        {
            var end = d.Date("probation_end_date");
            var ext = d.Date("extended_until");
            if (ext is not null && end is not null && ext <= end)
                throw Errors.One("extended_until", "Extended until date must be after the probation end date");
        }
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus == DocStatus.Submitted) return;
        var docs = services?.GetService<DocumentService>();
        var empId = c.Doc.Data.Str("employee");
        if (docs is null || string.IsNullOrEmpty(empId)) return;

        var sys = new SystemDocs(docs, c.Doc.TenantId);
        var outcome = c.Doc.Data.Str("outcome");
        if (outcome == "Extended" && c.Doc.Data.Str("extended_until") is { } ext)
        {
            await sys.UpdateAsync("Employee", empId, new Dictionary<string, object?> { ["probation_end_date"] = ext }, ct);
        }
        else if (outcome == "Failed")
        {
            var m = new Masters(store, c.Doc.TenantId);
            var existing = (await m.QueryAsync("EmployeeSeparation", [new FilterClause("employee", "=", empId)], ct, take: 5))
                .Any(x => x.DocStatus != DocStatus.Cancelled);
            if (!existing)
            {
                await docs.InsertAsync(sys.User, "EmployeeSeparation", new Dictionary<string, object?>
                {
                    ["employee"] = empId,
                    ["separation_type"] = "PHK",
                    ["reason"] = $"Failed probation evaluation ({c.Doc.Name})",
                    ["last_working_date"] = c.Doc.Data.Str("probation_end_date") ?? c.Doc.Data.Str("evaluation_date"),
                }, ct);
            }
        }
    }
}

public sealed class DisciplinaryAction { }

/// <summary>
/// Disciplinary Action (SP): "valid until" defaults to the issue date plus HR Settings › warning_validity_months
/// (default 6) for SP1–SP3; the status (Active / Expired) follows that date. Escalation is advisory only, because a
/// company regulation or PKB may allow a direct SP2/SP3 for serious violations: SP2 without an active SP1/SP2, or SP3
/// without an active SP2, shows a message.
/// </summary>
public sealed class DisciplinaryActionHook(IDocumentStore store, TimeProvider? clock = null) : IBeforeValidate<DisciplinaryAction>, IOnLoad<DisciplinaryAction>
{
    private static readonly string[] Letters = ["SP1", "SP2", "SP3"];

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var level = d.Str("warning_level");
        if (Letters.Contains(level) && d.Str("valid_until") is null && d.Date("issued_date") is { } issued)
        {
            var months = (int)(await m.SingleAsync("HRSettings", ct)).Dec("warning_validity_months");
            d["valid_until"] = D.Iso(issued.AddMonths(months > 0 ? months : 6).AddDays(-1));
        }

        if (c.Previous is null || c.Previous.Data.Str("warning_level") != level)
        {
            var required = level switch { "SP2" => new[] { "SP1", "SP2" }, "SP3" => new[] { "SP2", "SP3" }, _ => null };
            if (required is not null && d.Str("employee") is { } emp && d.Date("issued_date") is { } on)
            {
                var active = (await m.QueryAsync("DisciplinaryAction", [new FilterClause("employee", "=", emp)], ct, take: 200))
                    .Any(x => x.Name != c.Doc.Name && x.DocStatus == DocStatus.Submitted && required.Contains(x.Data.Str("warning_level"))
                        && x.Data.Date("valid_until") is { } until && until >= on);
                if (!active)
                    c.Messages.Add($"{emp} has no active {string.Join(" or ", required)} on {D.Iso(on)}; issue {level} directly only if the company regulation allows it for this violation");
            }
        }
        d["warning_status"] = Status(c.Doc, Hr.Today(clock ?? TimeProvider.System));
    }

    public Task OnLoadAsync(HookContext c, CancellationToken ct)
    {
        c.Doc.Data["warning_status"] = Status(c.Doc, Hr.Today(clock ?? TimeProvider.System));
        return Task.CompletedTask;
    }

    public static string Status(Document doc, DateOnly today) => doc.DocStatus switch
    {
        DocStatus.Draft => "Draft",
        DocStatus.Cancelled => "Cancelled",
        _ => doc.Data.Date("valid_until") is { } until && until < today ? "Expired" : "Active",
    };
}
