using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;

namespace Framework.Metadata;

/// <summary>
/// A business process model (BPMN subset): swimlanes, flow nodes (start/end events, tasks, sub-processes, exclusive
/// and parallel gateways) and sequence flows. Stored as JSON in the <c>diagram</c> field of a ProcessModel document.
/// Unlike <see cref="WorkflowDef"/> (the state machine of one document), a process model describes work end to end,
/// across roles and systems.
/// </summary>
public sealed class ProcessDef
{
    public List<ProcessLaneDef> Lanes { get; set; } = [];
    public List<ProcessNodeDef> Nodes { get; set; } = [];
    public List<ProcessFlowDef> Flows { get; set; } = [];
}

public sealed class ProcessLaneDef
{
    public string Id { get; set; } = "";
    /// <summary>Who does the work in this lane: a role, a department or an external party.</summary>
    public string Name { get; set; } = "";
    /// <summary>Process dictionary entry (role or organization unit) this lane stands for, if any.</summary>
    public string? Ref { get; set; }
}

public sealed class ProcessNodeDef
{
    public string Id { get; set; } = "";
    /// <summary>One of <see cref="ProcessKinds"/>.</summary>
    public string Kind { get; set; } = ProcessKinds.Task;
    public string Name { get; set; } = "";
    /// <summary>Id of the lane the node belongs to.</summary>
    public string Lane { get; set; } = "";
    /// <summary>Tasks only: one of <see cref="ProcessTaskTypes"/>, or null for an unspecified task.</summary>
    public string? TaskType { get; set; }
    /// <summary>IT system used for the step (attribute, e.g. "FrogFrame ERP", "Email").</summary>
    public string? System { get; set; }
    /// <summary>FrogFrame DocType this step creates or works on (e.g. "PurchaseOrder"): ties the model to real data.</summary>
    public string? DocType { get; set; }
    /// <summary>
    /// Process mining: the activity in the event log of <see cref="DocType"/> that marks this step done, e.g. the
    /// workflow state "Approved", or "Created" / "Submitted" / "Cancelled". Steps with an activity are compared with
    /// what really happens (conformance).
    /// </summary>
    public string? Activity { get; set; }
    public string? Documentation { get; set; }
    /// <summary>
    /// Process dictionary entries this step uses: IT systems, business objects, risks, controls (entry names).
    /// </summary>
    public List<string>? Refs { get; set; }
    /// <summary>
    /// Sub-processes: process code of the process model that details this step (e.g. "P2P-02"). A code, not a
    /// document name, so the link follows the model through its revisions.
    /// </summary>
    public string? Process { get; set; }
    /// <summary>Top-left corner on the canvas (diagram units).</summary>
    public double X { get; set; }
    public double Y { get; set; }
}

public sealed class ProcessFlowDef
{
    public string Id { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    /// <summary>Condition or outcome label, e.g. "Approved" (expected on flows out of an exclusive gateway).</summary>
    public string? Label { get; set; }
}

public static class ProcessKinds
{
    public const string Start = "start";
    public const string End = "end";
    public const string Task = "task";
    public const string Subprocess = "subprocess";
    public const string Exclusive = "exclusive";
    public const string Parallel = "parallel";
    public static readonly IReadOnlyList<string> All = [Start, Task, Subprocess, Exclusive, Parallel, End];
    public static bool IsGateway(string kind) => kind is Exclusive or Parallel;
    public static bool IsEvent(string kind) => kind is Start or End;

    public static string Label(string kind) => kind switch
    {
        Start => "Start event", End => "End event", Task => "Task", Subprocess => "Sub-process",
        Exclusive => "Exclusive gateway (XOR)", Parallel => "Parallel gateway (AND)", _ => kind,
    };
}

public static class ProcessTaskTypes
{
    public const string User = "user";
    public const string Service = "service";
    public const string Manual = "manual";
    public static readonly IReadOnlyList<string> All = [User, Service, Manual];
}

/// <summary>
/// Pure functions on <see cref="ProcessDef"/>: parsing, geometry, the edits the process designer makes, modeling
/// checks and BPMN 2.0 XML export. Same style as <see cref="WorkflowGraph"/>.
/// </summary>
public static partial class ProcessGraph
{
    public enum Severity { Error, Warning }

    /// <summary>A modeling problem. Errors block review and publishing; warnings do not.</summary>
    public sealed record Issue(Severity Severity, string Message, string? Node = null, string? Flow = null, string? Lane = null);

    // ---------------- geometry ----------------

    public const double Grid = 10;
    /// <summary>Width of the lane title column on the left of every lane.</summary>
    public const double LaneHeader = 36;
    public const double LaneHeight = 150;
    public const double MinWidth = 900;

    public static double Snap(double v) => Math.Round(v / Grid) * Grid;

    /// <summary>Size of a node's shape (events are circles, gateways diamonds, tasks rounded boxes).</summary>
    public static (double W, double H) Size(string kind) => kind switch
    {
        ProcessKinds.Start or ProcessKinds.End => (36, 36),
        ProcessKinds.Exclusive or ProcessKinds.Parallel => (50, 50),
        _ => (120, 64),
    };

    public static double LaneTop(int index) => index * LaneHeight;

    public static double Width(ProcessDef p) =>
        Math.Max(MinWidth, p.Nodes.Count == 0 ? 0 : p.Nodes.Max(n => n.X + Size(n.Kind).W) + 160);

    public static double Height(ProcessDef p) => Math.Max(1, p.Lanes.Count) * LaneHeight;

    /// <summary>Lane at a vertical position (clamped to the first and last lane).</summary>
    public static ProcessLaneDef? LaneAt(ProcessDef p, double y)
    {
        if (p.Lanes.Count == 0) return null;
        var i = (int)Math.Floor(y / LaneHeight);
        return p.Lanes[Math.Clamp(i, 0, p.Lanes.Count - 1)];
    }

    public static int LaneIndex(ProcessDef p, string laneId)
    {
        var i = p.Lanes.FindIndex(l => l.Id == laneId);
        return i < 0 ? 0 : i;
    }

    // ---------------- JSON ----------------

    /// <summary>Parses the stored diagram. Blank → a starter model (one lane, start → task → end).</summary>
    public static ProcessDef Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Template();
        var p = JsonSerializer.Deserialize<ProcessDef>(json, MetadataJson.Options) ?? Template();
        p.Lanes ??= []; p.Nodes ??= []; p.Flows ??= [];
        return p;
    }

    private static readonly JsonSerializerOptions Compact = new(MetadataJson.Options) { WriteIndented = false };

    /// <summary>JSON of the model; compact by default (how the diagram field stores it).</summary>
    public static string Serialize(ProcessDef p, bool indented = false) => JsonSerializer.Serialize(p, indented ? MetadataJson.Options : Compact);

    public static ProcessDef Clone(ProcessDef p) => Parse(Serialize(p));

    /// <summary>Starter model for a new process: one lane with start → first task → end.</summary>
    public static ProcessDef Template(string laneName = "Process owner")
    {
        var p = new ProcessDef { Lanes = [new() { Id = "lane_1", Name = laneName }] };
        p.Nodes.Add(new() { Id = "start_1", Kind = ProcessKinds.Start, Name = "Start", Lane = "lane_1" });
        p.Nodes.Add(new() { Id = "task_1", Kind = ProcessKinds.Task, Name = "First task", Lane = "lane_1", TaskType = ProcessTaskTypes.User });
        p.Nodes.Add(new() { Id = "end_1", Kind = ProcessKinds.End, Name = "End", Lane = "lane_1" });
        p.Flows.Add(new() { Id = "flow_1", From = "start_1", To = "task_1" });
        p.Flows.Add(new() { Id = "flow_2", From = "task_1", To = "end_1" });
        AutoLayout(p);
        return p;
    }

    // ---------------- edits ----------------

    /// <summary>An id not used yet by any lane, node or flow: "task_1", "task_2", …</summary>
    public static string NewId(ProcessDef p, string prefix)
    {
        var used = p.Lanes.Select(l => l.Id).Concat(p.Nodes.Select(n => n.Id)).Concat(p.Flows.Select(f => f.Id)).ToHashSet(StringComparer.Ordinal);
        for (var i = 1; ; i++)
            if (!used.Contains($"{prefix}_{i}")) return $"{prefix}_{i}";
    }

    public static ProcessLaneDef AddLane(ProcessDef p, string? name = null)
    {
        var lane = new ProcessLaneDef { Id = NewId(p, "lane"), Name = name ?? $"Lane {p.Lanes.Count + 1}" };
        p.Lanes.Add(lane);
        return lane;
    }

    /// <summary>Removes an empty lane. Returns false when nodes are still in it or it is the last lane.</summary>
    public static bool RemoveLane(ProcessDef p, string laneId)
    {
        if (p.Lanes.Count <= 1 || p.Nodes.Any(n => n.Lane == laneId)) return false;
        var index = p.Lanes.FindIndex(l => l.Id == laneId);
        if (index < 0) return false;
        p.Lanes.RemoveAt(index);
        // Lanes below move up one band: keep their nodes inside them.
        foreach (var n in p.Nodes.Where(n => LaneIndex(p, n.Lane) >= index)) n.Y -= LaneHeight;
        return true;
    }

    /// <summary>Moves a lane one place up (-1) or down (+1); its nodes move with it.</summary>
    public static bool MoveLane(ProcessDef p, string laneId, int direction)
    {
        var i = p.Lanes.FindIndex(l => l.Id == laneId);
        var j = i + Math.Sign(direction);
        if (i < 0 || j < 0 || j >= p.Lanes.Count) return false;
        var a = p.Lanes[i]; var b = p.Lanes[j];
        foreach (var n in p.Nodes)
        {
            if (n.Lane == a.Id) n.Y += (j - i) * LaneHeight;
            else if (n.Lane == b.Id) n.Y -= (j - i) * LaneHeight;
        }
        (p.Lanes[i], p.Lanes[j]) = (b, a);
        return true;
    }

    /// <summary>Adds a node centred on a canvas point; the lane comes from the vertical position.</summary>
    public static ProcessNodeDef AddNode(ProcessDef p, string kind, double centerX, double centerY)
    {
        if (!ProcessKinds.All.Contains(kind)) throw new ArgumentException($"Unknown node kind '{kind}'.", nameof(kind));
        if (p.Lanes.Count == 0) AddLane(p, "Process owner");
        var (w, h) = Size(kind);
        var node = new ProcessNodeDef
        {
            Id = NewId(p, kind),
            Kind = kind,
            Name = kind switch
            {
                ProcessKinds.Start => "Start", ProcessKinds.End => "End", ProcessKinds.Exclusive => "Decision?",
                ProcessKinds.Parallel => "", ProcessKinds.Subprocess => "New sub-process", _ => "New task",
            },
            TaskType = kind == ProcessKinds.Task ? ProcessTaskTypes.User : null,
        };
        p.Nodes.Add(node);
        Place(p, node, centerX - w / 2, centerY - h / 2);
        return node;
    }

    /// <summary>Moves a node (top-left corner): snapped to the grid, kept inside the canvas and inside one lane.</summary>
    public static void MoveNode(ProcessDef p, string nodeId, double x, double y)
    {
        var node = p.Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is not null) Place(p, node, x, y);
    }

    private static void Place(ProcessDef p, ProcessNodeDef node, double x, double y)
    {
        var (w, h) = Size(node.Kind);
        var lane = LaneAt(p, y + h / 2);
        node.Lane = lane?.Id ?? "";
        var top = LaneTop(LaneIndex(p, node.Lane));
        node.X = Math.Max(LaneHeader + Grid, Snap(x));
        node.Y = Math.Clamp(Snap(y), top + Grid, top + LaneHeight - h - Grid);
    }

    /// <summary>
    /// Adds a sequence flow drawn on the canvas. Refused (returns null) for a loop on one node, a flow into a start
    /// event, out of an end event, to an unknown node, or a second flow between the same two nodes.
    /// </summary>
    public static ProcessFlowDef? Connect(ProcessDef p, string from, string to)
    {
        var a = p.Nodes.FirstOrDefault(n => n.Id == from);
        var b = p.Nodes.FirstOrDefault(n => n.Id == to);
        if (a is null || b is null || a.Id == b.Id) return null;
        if (a.Kind == ProcessKinds.End || b.Kind == ProcessKinds.Start) return null;
        if (p.Flows.Any(f => f.From == from && f.To == to)) return null;
        var flow = new ProcessFlowDef { Id = NewId(p, "flow"), From = from, To = to };
        p.Flows.Add(flow);
        return flow;
    }

    public static void RemoveNode(ProcessDef p, string nodeId)
    {
        p.Nodes.RemoveAll(n => n.Id == nodeId);
        p.Flows.RemoveAll(f => f.From == nodeId || f.To == nodeId);
    }

    public static void RemoveFlow(ProcessDef p, string flowId) => p.Flows.RemoveAll(f => f.Id == flowId);

    /// <summary>
    /// Lays the model out left to right: column = longest path from a start event (back flows ignored), each node in
    /// the band of its lane; nodes sharing a lane and a column are stacked.
    /// </summary>
    public static void AutoLayout(ProcessDef p)
    {
        if (p.Lanes.Count == 0 && p.Nodes.Count > 0) AddLane(p, "Process owner");
        var ids = p.Nodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var forward = p.Flows.Where(f => ids.Contains(f.From) && ids.Contains(f.To) && f.From != f.To).ToList();

        // Depth-first from start events (then any node not reached) to drop back edges, so the rest is a DAG.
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
        foreach (var n in p.Nodes) Level(n.Id);

        const double colWidth = 170;
        foreach (var group in p.Nodes.GroupBy(n => (Lane: LaneIndex(p, n.Lane), Col: level[n.Id])))
        {
            var list = group.ToList();
            var top = LaneTop(group.Key.Lane);
            var slot = (LaneHeight - 2 * Grid) / list.Count;
            for (var i = 0; i < list.Count; i++)
            {
                var n = list[i];
                var (w, h) = Size(n.Kind);
                n.Lane = p.Lanes[group.Key.Lane].Id;
                n.X = Snap(LaneHeader + 30 + group.Key.Col * colWidth + (120 - w) / 2);
                n.Y = Snap(top + Grid + slot * i + (slot - h) / 2);
            }
        }
    }

    // ---------------- checks ----------------

    /// <summary>Nodes reachable from any start event by following sequence flows.</summary>
    public static IReadOnlySet<string> Reachable(ProcessDef p)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>(p.Nodes.Where(n => n.Kind == ProcessKinds.Start).Select(n => n.Id));
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!seen.Add(id)) continue;
            foreach (var f in p.Flows.Where(f => f.From == id)) queue.Enqueue(f.To);
        }
        return seen;
    }

    /// <summary>
    /// Modeling checks. Errors: no start or end event, duplicate or unknown ids, unnamed tasks, flows into a start or
    /// out of an end, steps with no way in or out, nodes outside any lane. Warnings: steps not reachable from a
    /// start, gateways that neither split nor join, unlabeled flows out of an exclusive decision, empty or unnamed
    /// lanes.
    /// </summary>
    public static IReadOnlyList<Issue> Check(ProcessDef p, ProcessConventions? conventions = null)
    {
        var list = new List<Issue>();
        var nodeIds = new HashSet<string>(StringComparer.Ordinal);
        var laneIds = p.Lanes.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);

        if (p.Lanes.Count == 0) list.Add(new(Severity.Error, "Add at least one lane (who does the work)."));
        if (p.Nodes.All(n => n.Kind != ProcessKinds.Start)) list.Add(new(Severity.Error, "The process has no start event."));
        if (p.Nodes.All(n => n.Kind != ProcessKinds.End)) list.Add(new(Severity.Error, "The process has no end event."));

        foreach (var l in p.Lanes)
        {
            if (string.IsNullOrWhiteSpace(l.Name)) list.Add(new(Severity.Warning, "A lane has no name.", Lane: l.Id));
            else if (p.Nodes.All(n => n.Lane != l.Id)) list.Add(new(Severity.Warning, $"Lane \"{l.Name}\" is empty.", Lane: l.Id));
        }

        var reachable = Reachable(p);
        foreach (var n in p.Nodes)
        {
            var label = Display(n);
            if (string.IsNullOrWhiteSpace(n.Id) || !nodeIds.Add(n.Id))
            { list.Add(new(Severity.Error, $"{label} has a missing or duplicate id.", Node: n.Id)); continue; }
            if (!ProcessKinds.All.Contains(n.Kind))
            { list.Add(new(Severity.Error, $"{label} has an unknown kind \"{n.Kind}\".", Node: n.Id)); continue; }
            if (!laneIds.Contains(n.Lane))
                list.Add(new(Severity.Error, $"{label} is not in a lane.", Node: n.Id));
            if (n.Kind is ProcessKinds.Task or ProcessKinds.Subprocess && string.IsNullOrWhiteSpace(n.Name))
                list.Add(new(Severity.Error, "A task has no name: say what is done (verb + object).", Node: n.Id));

            var ins = p.Flows.Count(f => f.To == n.Id);
            var outs = p.Flows.Count(f => f.From == n.Id);
            if (n.Kind == ProcessKinds.Start && ins > 0) list.Add(new(Severity.Error, $"{label} is a start event but has an incoming flow.", Node: n.Id));
            if (n.Kind == ProcessKinds.End && outs > 0) list.Add(new(Severity.Error, $"{label} is an end event but has an outgoing flow.", Node: n.Id));
            if (n.Kind != ProcessKinds.Start && ins == 0) list.Add(new(Severity.Error, $"Nothing leads to {label}.", Node: n.Id));
            if (n.Kind != ProcessKinds.End && outs == 0) list.Add(new(Severity.Error, $"{label} leads nowhere: connect it or end the process.", Node: n.Id));
            else if (ins > 0 && !reachable.Contains(n.Id))
                list.Add(new(Severity.Warning, $"{label} cannot be reached from a start event.", Node: n.Id));

            if (ProcessKinds.IsGateway(n.Kind) && ins <= 1 && outs <= 1 && ins + outs > 0)
                list.Add(new(Severity.Warning, $"{label} neither splits nor joins the flow; remove it or add branches.", Node: n.Id));
            if (n.Kind == ProcessKinds.Exclusive && outs > 1)
            {
                foreach (var f in p.Flows.Where(f => f.From == n.Id && string.IsNullOrWhiteSpace(f.Label)))
                    list.Add(new(conventions?.RequireDecisionLabels == true ? Severity.Error : Severity.Warning,
                        $"A branch out of {label} has no condition label.", Flow: f.Id));
            }
        }

        var flowIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in p.Flows)
        {
            if (string.IsNullOrWhiteSpace(f.Id) || !flowIds.Add(f.Id))
                list.Add(new(Severity.Error, "A flow has a missing or duplicate id.", Flow: f.Id));
            if (!nodeIds.Contains(f.From) || !nodeIds.Contains(f.To))
                list.Add(new(Severity.Error, $"A flow points to a step that does not exist ({f.From} → {f.To}).", Flow: f.Id));
        }
        if (conventions is not null) CheckConventions(p, conventions, list);
        return list;
    }

    public static bool HasErrors(IEnumerable<Issue> issues) => issues.Any(i => i.Severity == Severity.Error);

    internal static string Display(ProcessNodeDef n) =>
        string.IsNullOrWhiteSpace(n.Name) ? ProcessKinds.Label(n.Kind).ToLowerInvariant() : $"\"{n.Name}\"";

    // ---------------- BPMN 2.0 export ----------------

    private static readonly XNamespace Bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
    private static readonly XNamespace BpmnDi = "http://www.omg.org/spec/BPMN/20100524/DI";
    private static readonly XNamespace Dc = "http://www.omg.org/spec/DD/20100524/DC";
    private static readonly XNamespace Di = "http://www.omg.org/spec/DD/20100524/DI";

    /// <summary>
    /// BPMN 2.0 XML with diagram interchange (shapes and edges), so the model opens in other BPMN tools (SAP
    /// Signavio, Camunda Modeler, bpmn.io, …). One pool (participant) with the lanes of the model.
    /// </summary>
    public static string ToBpmnXml(ProcessDef p, string processKey, string processName,
        IReadOnlyDictionary<string, ProcessDictionaryItem>? dictionary = null)
    {
        var pid = XmlId("Process_" + processKey);
        var participantId = XmlId("Participant_" + processKey);
        string Id(string raw) => XmlId(raw);

        var process = new XElement(Bpmn + "process", new XAttribute("id", pid), new XAttribute("name", processName), new XAttribute("isExecutable", "false"));
        if (p.Lanes.Count > 0)
            process.Add(new XElement(Bpmn + "laneSet", new XAttribute("id", pid + "_lanes"),
                p.Lanes.Select(l => new XElement(Bpmn + "lane", new XAttribute("id", Id(l.Id)), new XAttribute("name", l.Name),
                    p.Nodes.Where(n => n.Lane == l.Id).Select(n => new XElement(Bpmn + "flowNodeRef", Id(n.Id)))))));

        foreach (var n in p.Nodes)
        {
            var tag = n.Kind switch
            {
                ProcessKinds.Start => "startEvent",
                ProcessKinds.End => "endEvent",
                ProcessKinds.Exclusive => "exclusiveGateway",
                ProcessKinds.Parallel => "parallelGateway",
                ProcessKinds.Subprocess => "callActivity",
                _ => n.TaskType switch { ProcessTaskTypes.User => "userTask", ProcessTaskTypes.Service => "serviceTask", ProcessTaskTypes.Manual => "manualTask", _ => "task" },
            };
            var el = new XElement(Bpmn + tag, new XAttribute("id", Id(n.Id)), new XAttribute("name", n.Name ?? ""));
            if (n.Kind == ProcessKinds.Subprocess && !string.IsNullOrWhiteSpace(n.Process))
                el.Add(new XAttribute("calledElement", XmlId("Process_" + n.Process!.Trim())));
            var doc = string.Join("\n", new[]
            {
                n.Documentation,
                string.IsNullOrWhiteSpace(n.System) ? null : $"System: {n.System}",
                string.IsNullOrWhiteSpace(n.DocType) ? null : $"Document: {n.DocType}",
                n.Refs is { Count: > 0 } refs ? $"References: {string.Join(", ", refs.Select(r => dictionary?.TryGetValue(r, out var e) == true ? $"{e.Title} ({e.Type})" : r))}" : null,
            }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (doc.Length > 0) el.Add(new XElement(Bpmn + "documentation", doc));
            el.Add(p.Flows.Where(f => f.To == n.Id).Select(f => new XElement(Bpmn + "incoming", Id(f.Id))));
            el.Add(p.Flows.Where(f => f.From == n.Id).Select(f => new XElement(Bpmn + "outgoing", Id(f.Id))));
            process.Add(el);
        }
        foreach (var f in p.Flows)
        {
            var el = new XElement(Bpmn + "sequenceFlow", new XAttribute("id", Id(f.Id)), new XAttribute("sourceRef", Id(f.From)), new XAttribute("targetRef", Id(f.To)));
            if (!string.IsNullOrWhiteSpace(f.Label)) el.Add(new XAttribute("name", f.Label));
            process.Add(el);
        }

        var collaboration = new XElement(Bpmn + "collaboration", new XAttribute("id", "Collaboration_" + XmlId(processKey)),
            new XElement(Bpmn + "participant", new XAttribute("id", participantId), new XAttribute("name", processName), new XAttribute("processRef", pid)));

        var width = Width(p);
        var plane = new XElement(BpmnDi + "BPMNPlane", new XAttribute("id", "Plane_" + XmlId(processKey)), new XAttribute("bpmnElement", collaboration.Attribute("id")!.Value));
        plane.Add(Shape(participantId, 0, 0, width, Height(p), horizontal: true));
        for (var i = 0; i < p.Lanes.Count; i++)
            plane.Add(Shape(Id(p.Lanes[i].Id), LaneHeader, LaneTop(i), width - LaneHeader, LaneHeight, horizontal: true));
        var byId = p.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        foreach (var n in p.Nodes)
        {
            var (w, h) = Size(n.Kind);
            plane.Add(Shape(Id(n.Id), n.X, n.Y, w, h, horizontal: null));
        }
        foreach (var f in p.Flows)
        {
            if (!byId.TryGetValue(f.From, out var a) || !byId.TryGetValue(f.To, out var b)) continue;
            var edge = new XElement(BpmnDi + "BPMNEdge", new XAttribute("id", Id(f.Id) + "_di"), new XAttribute("bpmnElement", Id(f.Id)));
            foreach (var (x, y) in Waypoints(a, b))
                edge.Add(new XElement(Di + "waypoint", new XAttribute("x", F(x)), new XAttribute("y", F(y))));
            plane.Add(edge);
        }

        var definitions = new XElement(Bpmn + "definitions",
            new XAttribute(XNamespace.Xmlns + "bpmn", Bpmn.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "bpmndi", BpmnDi.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "dc", Dc.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "di", Di.NamespaceName),
            new XAttribute("id", "Definitions_" + XmlId(processKey)),
            new XAttribute("targetNamespace", "https://frogframe.dev/bpmn"),
            new XAttribute("exporter", "FrogFrame"),
            collaboration, process,
            new XElement(BpmnDi + "BPMNDiagram", new XAttribute("id", "Diagram_" + XmlId(processKey)), plane));
        return new XDocument(new XDeclaration("1.0", "UTF-8", null), definitions).Declaration + "\n" + definitions;
    }

    /// <summary>Orthogonal route between two nodes: right side → left side, or bottom/top when stacked.</summary>
    public static IReadOnlyList<(double X, double Y)> Waypoints(ProcessNodeDef a, ProcessNodeDef b)
    {
        var (aw, ah) = Size(a.Kind); var (bw, bh) = Size(b.Kind);
        double acx = a.X + aw / 2, acy = a.Y + ah / 2, bcx = b.X + bw / 2, bcy = b.Y + bh / 2;
        if (b.X >= a.X + aw + 10)
        {
            double x1 = a.X + aw, x2 = b.X, mid = Snap((x1 + x2) / 2);
            return Math.Abs(acy - bcy) < 1 ? [(x1, acy), (x2, bcy)] : [(x1, acy), (mid, acy), (mid, bcy), (x2, bcy)];
        }
        if (Math.Abs(acx - bcx) < Math.Max(aw, bw) && Math.Abs(acy - bcy) > 1)
        {
            var down = bcy > acy;
            double y1 = down ? a.Y + ah : a.Y, y2 = down ? b.Y : b.Y + bh, mid = Snap((y1 + y2) / 2);
            return Math.Abs(acx - bcx) < 1 ? [(acx, y1), (bcx, y2)] : [(acx, y1), (acx, mid), (bcx, mid), (bcx, y2)];
        }
        // Back flow: leave from the bottom, run under both nodes, enter from the bottom.
        var below = Math.Max(a.Y + ah, b.Y + bh) + 24;
        return [(acx, a.Y + ah), (acx, below), (bcx, below), (bcx, b.Y + bh)];
    }

    private static XElement Shape(string element, double x, double y, double w, double h, bool? horizontal)
    {
        var shape = new XElement(BpmnDi + "BPMNShape", new XAttribute("id", element + "_di"), new XAttribute("bpmnElement", element));
        if (horizontal is not null) shape.Add(new XAttribute("isHorizontal", horizontal.Value ? "true" : "false"));
        shape.Add(new XElement(Dc + "Bounds", new XAttribute("x", F(x)), new XAttribute("y", F(y)), new XAttribute("width", F(w)), new XAttribute("height", F(h))));
        return shape;
    }

    /// <summary>A valid XML NCName from any text (ids in BPMN are xsd:ID).</summary>
    public static string XmlId(string raw)
    {
        var chars = (raw ?? "").Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_').ToArray();
        var s = new string(chars);
        return s.Length == 0 || !(char.IsLetter(s[0]) || s[0] == '_') ? "_" + s : s;
    }

    private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}
