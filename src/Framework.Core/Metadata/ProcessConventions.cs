namespace Framework.Metadata;

/// <summary>Types of process dictionary entries (shared vocabulary reused across process models).</summary>
public static class ProcessDictionaryTypes
{
    public const string Role = "Role";
    public const string OrganizationUnit = "Organization unit";
    public const string ItSystem = "IT system";
    public const string BusinessObject = "Business object";
    public const string Risk = "Risk";
    public const string Control = "Control";
    public static readonly IReadOnlyList<string> All = [Role, OrganizationUnit, ItSystem, BusinessObject, Risk, Control];

    /// <summary>Entry types a lane can stand for (who does the work).</summary>
    public static bool IsPerformer(string type) => type is Role or OrganizationUnit;
}

/// <summary>A process dictionary entry as the checks and the designer see it (name = document name).</summary>
public sealed record ProcessDictionaryItem(string Name, string Title, string Type, bool Active = true);

/// <summary>
/// Tenant modeling conventions (ProcessModelingSettings) plus the process dictionary. Rules switched on here add
/// errors or warnings to <see cref="ProcessGraph.Check"/>.
/// </summary>
public sealed class ProcessConventions
{
    /// <summary>Every task has a task type (user, system, manual).</summary>
    public bool RequireTaskType { get; init; }
    /// <summary>Every user or system task names its IT system (free text or an IT system from the dictionary).</summary>
    public bool RequireTaskSystem { get; init; }
    /// <summary>Every task and sub-process has documentation.</summary>
    public bool RequireTaskDocumentation { get; init; }
    /// <summary>Every lane is a role or organization unit from the dictionary.</summary>
    public bool RequireLaneFromDictionary { get; init; }
    /// <summary>Unlabeled branches out of an exclusive gateway are errors instead of warnings.</summary>
    public bool RequireDecisionLabels { get; init; }
    /// <summary>Start and end events are named (the trigger and the outcome).</summary>
    public bool RequireEventNames { get; init; }
    /// <summary>More steps than this (0 = no limit) is a warning: split the model into sub-processes.</summary>
    public int MaxSteps { get; init; }
    /// <summary>Dictionary entries by name. References to names not in here are flagged.</summary>
    public IReadOnlyDictionary<string, ProcessDictionaryItem> Dictionary { get; init; } = new Dictionary<string, ProcessDictionaryItem>();

    public static readonly ProcessConventions None = new();

    public bool AnyRule => RequireTaskType || RequireTaskSystem || RequireTaskDocumentation || RequireLaneFromDictionary
        || RequireDecisionLabels || RequireEventNames || MaxSteps > 0;
}

public static partial class ProcessGraph
{
    /// <summary>All dictionary entry names the model refers to (lanes and steps), sorted.</summary>
    public static IReadOnlyList<string> References(ProcessDef p) =>
        p.Lanes.Select(l => l.Ref).Concat(p.Nodes.SelectMany(n => n.Refs ?? []))
            .Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r!.Trim()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>
    /// References packed for a "like" search: "|PDE-00001|PDE-00007|" (where-used lookups filter on "|name|").
    /// Empty string when the model uses no dictionary entry.
    /// </summary>
    public static string PackReferences(ProcessDef p)
    {
        var refs = References(p);
        return refs.Count == 0 ? "" : "|" + string.Join("|", refs) + "|";
    }

    public static string ReferenceToken(string name) => "|" + name + "|";

    private static void CheckConventions(ProcessDef p, ProcessConventions c, List<Issue> list)
    {
        var dict = c.Dictionary;
        bool Known(string r, out ProcessDictionaryItem item) => dict.TryGetValue(r, out item!);

        foreach (var l in p.Lanes)
        {
            var laneName = string.IsNullOrWhiteSpace(l.Name) ? "A lane" : $"Lane \"{l.Name}\"";
            if (string.IsNullOrWhiteSpace(l.Ref))
            {
                if (c.RequireLaneFromDictionary)
                    list.Add(new(Severity.Error, $"{laneName} is not linked to a role or organization unit from the dictionary.", Lane: l.Id));
            }
            else if (!Known(l.Ref, out var item))
                list.Add(new(Severity.Warning, $"{laneName} refers to \"{l.Ref}\", which is not in the process dictionary.", Lane: l.Id));
            else if (!ProcessDictionaryTypes.IsPerformer(item.Type))
                list.Add(new(Severity.Warning, $"{laneName} refers to \"{item.Title}\" ({item.Type}); a lane should be a role or organization unit.", Lane: l.Id));
            else if (!item.Active)
                list.Add(new(Severity.Warning, $"{laneName} refers to \"{item.Title}\", which is no longer active.", Lane: l.Id));
        }

        foreach (var n in p.Nodes)
        {
            var label = Display(n);
            foreach (var r in (n.Refs ?? []).Where(r => !string.IsNullOrWhiteSpace(r)))
            {
                if (!Known(r, out var item))
                    list.Add(new(Severity.Warning, $"{label} refers to \"{r}\", which is not in the process dictionary.", Node: n.Id));
                else if (!item.Active)
                    list.Add(new(Severity.Warning, $"{label} refers to \"{item.Title}\", which is no longer active.", Node: n.Id));
            }

            var isTask = n.Kind == ProcessKinds.Task;
            if (isTask && c.RequireTaskType && string.IsNullOrWhiteSpace(n.TaskType))
                list.Add(new(Severity.Error, $"{label} has no task type (user, system or manual).", Node: n.Id));
            if (isTask && c.RequireTaskSystem && n.TaskType != ProcessTaskTypes.Manual && string.IsNullOrWhiteSpace(n.System)
                && !(n.Refs ?? []).Any(r => Known(r, out var i) && i.Type == ProcessDictionaryTypes.ItSystem))
                list.Add(new(Severity.Error, $"{label} does not say which IT system is used (or mark it a manual task).", Node: n.Id));
            if (n.Kind is ProcessKinds.Task or ProcessKinds.Subprocess && c.RequireTaskDocumentation && string.IsNullOrWhiteSpace(n.Documentation))
                list.Add(new(Severity.Error, $"{label} has no documentation.", Node: n.Id));
            if (ProcessKinds.IsEvent(n.Kind) && c.RequireEventNames && string.IsNullOrWhiteSpace(n.Name))
                list.Add(new(Severity.Error, n.Kind == ProcessKinds.Start
                    ? "A start event has no name: say what triggers the process."
                    : "An end event has no name: say what outcome is reached.", Node: n.Id));
        }

        var steps = p.Nodes.Count(n => !ProcessKinds.IsEvent(n.Kind));
        if (c.MaxSteps > 0 && steps > c.MaxSteps)
            list.Add(new(Severity.Warning, $"The model has {steps} steps (convention: at most {c.MaxSteps}). Split it into sub-processes."));
    }
}
