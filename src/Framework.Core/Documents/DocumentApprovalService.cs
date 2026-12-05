using System.Text.RegularExpressions;
using Framework.Expressions;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Framework.Validation;

namespace Framework.Documents;

/// <summary>Resolves workflow approvers and builds workflow progress views for documents.</summary>
public sealed class DocumentApprovalService(
    IMetadataProvider metadata,
    IDocumentStore store,
    Framework.Validation.DocumentEvaluator evaluator,
    IUserAccountRepository? users = null)
{
    private static readonly Regex EmployeeFieldConditionRegex = new(
        @"\b([a-zA-Z_][a-zA-Z0-9_]*)\s*==\s*user\.employee\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex EmptyClauseRegex = new(
        @"(!?)\s*empty\(\s*([a-zA-Z_][a-zA-Z0-9_]*)\s*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private CompiledDocType TopLevel(string docType)
    {
        if (!metadata.Current.TryGet(docType, out var meta) || meta.Def.IsChild)
            throw new DocumentNotFoundException("DocType", docType);
        return meta;
    }

    public async Task<PendingApprovalInfo> GetPendingApprovalAsync(Document doc, CancellationToken ct = default)
    {
        var meta = TopLevel(doc.DocType);
        if (meta.Workflow is null)
        {
            var isFinalized = doc.DocStatus == DocStatus.Submitted;
            return new PendingApprovalInfo(false, isFinalized, null, [], []);
        }

        var workflow = meta.Workflow;
        var currentState = WorkflowEngine.CurrentState(meta, doc);
        var waitingOn = await ResolveWaitingOnAsync(meta, workflow, currentState, doc, ct);
        var steps = BuildWorkflowSteps(workflow, currentState, doc);
        var finalized = doc.DocStatus == DocStatus.Submitted && waitingOn.Count == 0;
        return new PendingApprovalInfo(true, finalized, currentState, waitingOn, steps);
    }

    public static string? FormatWaitingOnSummary(PendingApprovalInfo info)
    {
        if (info.WaitingOn.Count == 0) return null;
        return string.Join(", ", info.WaitingOn.Select(w =>
            string.IsNullOrWhiteSpace(w.Detail) ? w.DisplayName : $"{w.DisplayName} ({w.Detail})"));
    }

    private async Task<List<PendingApproverTarget>> ResolveWaitingOnAsync(
        CompiledDocType meta, CompiledWorkflow workflow, string? currentState, Document doc, CancellationToken ct)
    {
        var targets = new List<PendingApproverTarget>();
        if (string.IsNullOrEmpty(currentState) || currentState == workflow.Def.InitialState) return targets;
        if (!workflow.States.TryGetValue(currentState, out var stateInfo) || stateInfo.DocStatus == DocStatus.Cancelled || stateInfo.Tone == "negative")
            return targets;

        var outgoing = workflow.Transitions
            .Where(t => t.Def.From == currentState
                && t.Def.To != workflow.Def.InitialState
                && !(workflow.States.TryGetValue(t.Def.To, out var to) && to.DocStatus == DocStatus.Cancelled))
            .ToList();
        if (outgoing.Count == 0) return targets;

        var scope = DocumentService.ScopeData(doc);
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<UserAccount>? cachedTenantUsers = null;

        foreach (var transition in outgoing)
        {
            var personFields = ExtractPersonConditionFields(transition.Def.Condition);
            if (personFields.Count > 0)
            {
                foreach (var fieldName in personFields)
                {
                    var employeeId = doc.Data.GetValueOrDefault(fieldName)?.ToString()?.Trim();
                    if (string.IsNullOrEmpty(employeeId)) continue;

                    var probe = new UserContext("_probe", "_probe", doc.TenantId,
                        transition.Def.AllowedRoles.ToHashSet(StringComparer.OrdinalIgnoreCase),
                        new Dictionary<string, string> { ["employee"] = employeeId });
                    if (!evaluator.Bool(transition.Condition, true, scope, probe)) continue;

                    if (!seenKeys.Add($"person:{employeeId}")) continue;
                    var (display, detail) = await ResolveEmployeeLabelAsync(doc.TenantId, employeeId, ct);
                    targets.Add(new PendingApproverTarget(display, detail, "person"));
                }
                continue;
            }

            var roleProbe = new UserContext("_probe", "_probe", doc.TenantId,
                transition.Def.AllowedRoles.ToHashSet(StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, string>());
            if (!evaluator.Bool(transition.Condition, true, scope, roleProbe)) continue;

            foreach (var role in transition.Def.AllowedRoles)
            {
                if (role is UserContext.SystemManager or UserContext.Administrator or "Employee") continue;
                if (!seenKeys.Add($"role:{role}")) continue;

                cachedTenantUsers ??= users is not null ? await users.ListAsync(doc.TenantId, ct) : [];
                var holders = cachedTenantUsers
                    .Where(u => u.IsActive && !string.IsNullOrWhiteSpace(u.FullName) && RoleGroups.Expand(u.Roles).Contains(role))
                    .Select(u => u.FullName.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var detail = holders.Count switch
                {
                    0 => null,
                    <= 3 => string.Join(", ", holders),
                    _ => $"{string.Join(", ", holders.Take(2))} +{holders.Count - 2}"
                };
                targets.Add(new PendingApproverTarget(role, detail, "role"));
            }
        }

        return targets;
    }

    private async Task<(string DisplayName, string? Detail)> ResolveEmployeeLabelAsync(string tenantId, string employeeId, CancellationToken ct)
    {
        var employee = await store.GetAsync(tenantId, "Employee", employeeId, ct);
        if (employee is null) return (employeeId, null);

        var fullName = employee.Data.GetValueOrDefault("full_name")?.ToString()?.Trim();
        var position = employee.Data.GetValueOrDefault("position")?.ToString()?.Trim();
        var unit = employee.Data.GetValueOrDefault("organization_unit")?.ToString()?.Trim();
        var display = string.IsNullOrEmpty(fullName) ? employeeId : fullName;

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

        return (display, detail);
    }

    private static List<string> ExtractPersonConditionFields(string? condition)
    {
        if (string.IsNullOrWhiteSpace(condition)) return [];
        var fields = new List<string>();
        foreach (Match match in EmployeeFieldConditionRegex.Matches(condition))
        {
            var field = match.Groups[1].Value;
            if (!fields.Contains(field, StringComparer.Ordinal))
                fields.Add(field);
        }
        return fields;
    }

    private static bool StaticEmptyClausesMatch(string? condition, Document doc)
    {
        if (string.IsNullOrWhiteSpace(condition)) return true;
        foreach (Match match in EmptyClauseRegex.Matches(condition))
        {
            var negated = match.Groups[1].Value == "!";
            var field = match.Groups[2].Value;
            var isEmpty = Values.IsEmpty(doc.Data.GetValueOrDefault(field));
            if (negated && isEmpty) return false;
            if (!negated && !isEmpty) return false;
        }
        return true;
    }

    private static List<WorkflowStepView> BuildWorkflowSteps(CompiledWorkflow workflow, string? currentState, Document doc)
    {
        var ordered = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = workflow.Def.InitialState;

        while (!string.IsNullOrEmpty(current) && visited.Add(current))
        {
            ordered.Add(current);
            var outgoing = workflow.Transitions
                .Where(t => t.Def.From == current && !visited.Contains(t.Def.To) && workflow.States.TryGetValue(t.Def.To, out var state)
                    && state.DocStatus != DocStatus.Cancelled && state.Tone != "negative")
                .ToList();
            if (outgoing.Count == 0) break;

            var preferred = outgoing.FirstOrDefault(t => t.Def.To == currentState)
                ?? outgoing.FirstOrDefault(t => StaticEmptyClausesMatch(t.Def.Condition, doc))
                ?? outgoing[0];
            current = preferred.Def.To;
        }

        if (!string.IsNullOrEmpty(currentState) && !ordered.Contains(currentState, StringComparer.Ordinal))
        {
            var currentIsNegative = workflow.States.TryGetValue(currentState, out var currentInfo)
                && (currentInfo.Tone == "negative" || currentInfo.DocStatus == DocStatus.Cancelled);
            if (currentIsNegative)
            {
                var predecessorIndex = -1;
                foreach (var transition in workflow.Transitions.Where(t => t.Def.To == currentState))
                {
                    var index = ordered.IndexOf(transition.Def.From);
                    if (index > predecessorIndex) predecessorIndex = index;
                }
                ordered.Insert(predecessorIndex >= 0 ? predecessorIndex + 1 : ordered.Count, currentState);
                var stopIndex = ordered.IndexOf(currentState);
                if (stopIndex >= 0 && stopIndex + 1 < ordered.Count)
                    ordered.RemoveRange(stopIndex + 1, ordered.Count - stopIndex - 1);
            }
            else
            {
                ordered.Add(currentState);
            }
        }

        var currentIndex = !string.IsNullOrEmpty(currentState) ? ordered.IndexOf(currentState) : -1;
        var views = new List<WorkflowStepView>(ordered.Count);
        for (var i = 0; i < ordered.Count; i++)
        {
            var state = ordered[i];
            var stateInfo = workflow.States.GetValueOrDefault(state);
            var tone = stateInfo?.Tone ?? "neutral";
            var docStatus = stateInfo?.DocStatus ?? DocStatus.Draft;
            var isNegative = tone == "negative" || docStatus == DocStatus.Cancelled;
            var isCurrent = i == currentIndex;
            var isCompleted = currentIndex >= 0 && i < currentIndex;
            views.Add(new WorkflowStepView(state, tone, isCurrent, isCompleted, isNegative, docStatus));
        }
        return views;
    }
}
