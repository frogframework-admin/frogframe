namespace Framework.Metadata;

/// <summary>One step of a model as readers see it: in flow order, with who does it.</summary>
public sealed record ProcessStepRow(int Number, ProcessNodeDef Node, ProcessLaneDef? Lane);

public static partial class ProcessGraph
{
    /// <summary>
    /// Nodes in reading order: by column of the flow (longest path from a start event, back flows ignored), then by
    /// lane, then top to bottom. The order of the "who does what" table of the process hub.
    /// </summary>
    public static IReadOnlyList<ProcessNodeDef> FlowOrder(ProcessDef p)
    {
        var ids = p.Nodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var forward = p.Flows.Where(f => ids.Contains(f.From) && ids.Contains(f.To) && f.From != f.To).ToList();
        var dag = new HashSet<(string, string)>();
        var color = new Dictionary<string, int>(StringComparer.Ordinal);
        void Dfs(string n)
        {
            color[n] = 1;
            foreach (var f in forward.Where(f => f.From == n))
            {
                var c = color.GetValueOrDefault(f.To);
                if (c == 1) continue;
                dag.Add((f.From, f.To));
                if (c == 0) Dfs(f.To);
            }
            color[n] = 2;
        }
        foreach (var s in p.Nodes.Where(n => n.Kind == ProcessKinds.Start)) if (!color.ContainsKey(s.Id)) Dfs(s.Id);
        foreach (var n in p.Nodes) if (!color.ContainsKey(n.Id)) Dfs(n.Id);
        var level = new Dictionary<string, int>(StringComparer.Ordinal);
        int Level(string n) => level.TryGetValue(n, out var v) ? v
            : level[n] = dag.Where(e => e.Item2 == n).Select(e => Level(e.Item1) + 1).DefaultIfEmpty(0).Max();
        return p.Nodes.GroupBy(n => n.Id).Select(g => g.First())
            .OrderBy(n => Level(n.Id)).ThenBy(n => LaneIndex(p, n.Lane)).ThenBy(n => n.Y).ThenBy(n => n.X).ToList();
    }

    /// <summary>The steps (tasks and sub-processes) in reading order, numbered from 1, with their lane.</summary>
    public static IReadOnlyList<ProcessStepRow> Steps(ProcessDef p)
    {
        var lanes = p.Lanes.ToDictionary(l => l.Id, StringComparer.Ordinal);
        return FlowOrder(p).Where(n => n.Kind is ProcessKinds.Task or ProcessKinds.Subprocess)
            .Select((n, i) => new ProcessStepRow(i + 1, n, lanes.GetValueOrDefault(n.Lane))).ToList();
    }

    /// <summary>
    /// Words a reader may search for: lane names, step and event names, decision labels, IT systems, linked DocTypes
    /// and the titles of referenced dictionary entries. Kept on the document so the hub search finds a process by
    /// one of its steps.
    /// </summary>
    public static string SearchText(ProcessDef p, IReadOnlyDictionary<string, ProcessDictionaryItem>? dictionary = null, int maxLength = 4000)
    {
        var parts = new List<string?>();
        parts.AddRange(p.Lanes.Select(l => l.Name));
        foreach (var n in p.Nodes)
        {
            parts.Add(n.Name);
            parts.Add(n.System);
            parts.Add(n.DocType);
            parts.Add(n.Process);
        }
        parts.AddRange(p.Flows.Select(f => f.Label));
        foreach (var r in References(p))
            parts.Add(dictionary is not null && dictionary.TryGetValue(r, out var e) ? e.Title : r);
        var text = string.Join(" · ", parts.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase));
        return text.Length <= maxLength ? text : text[..maxLength];
    }

    /// <summary>Process codes the model's sub-process steps link to (distinct, sorted).</summary>
    public static IReadOnlyList<string> LinkedProcesses(ProcessDef p) =>
        p.Nodes.Where(n => n.Kind == ProcessKinds.Subprocess && !string.IsNullOrWhiteSpace(n.Process))
            .Select(n => n.Process!.Trim()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
}
