using System.Xml.Linq;
using Apps.Erp;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Metadata;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Process models (BPMN subset): designer edits (add, connect, move between lanes, auto layout), modeling checks,
/// BPMN 2.0 export, and the ProcessModel review workflow (errors block review, publish stamps, amend = next revision).
/// </summary>
sealed partial class Tests
{
    /// <summary>Purchase request approval: Requester → Manager decides (XOR) → Purchasing orders, or rejected.</summary>
    private static ProcessDef SampleProcess()
    {
        var p = new ProcessDef
        {
            Lanes = [new() { Id = "req", Name = "Requester" }, new() { Id = "mgr", Name = "Manager" }, new() { Id = "pur", Name = "Purchasing" }],
            Nodes =
            [
                new() { Id = "s", Kind = ProcessKinds.Start, Name = "Need identified", Lane = "req" },
                new() { Id = "t1", Kind = ProcessKinds.Task, Name = "Create purchase request", Lane = "req", TaskType = ProcessTaskTypes.User, DocType = "PurchaseRequest" },
                new() { Id = "t2", Kind = ProcessKinds.Task, Name = "Review request", Lane = "mgr", TaskType = ProcessTaskTypes.User },
                new() { Id = "g", Kind = ProcessKinds.Exclusive, Name = "Approved?", Lane = "mgr" },
                new() { Id = "t3", Kind = ProcessKinds.Task, Name = "Create purchase order", Lane = "pur", TaskType = ProcessTaskTypes.User, System = "FrogFrame ERP" },
                new() { Id = "e1", Kind = ProcessKinds.End, Name = "Ordered", Lane = "pur" },
                new() { Id = "e2", Kind = ProcessKinds.End, Name = "Rejected", Lane = "mgr" },
            ],
            Flows =
            [
                new() { Id = "f1", From = "s", To = "t1" },
                new() { Id = "f2", From = "t1", To = "t2" },
                new() { Id = "f3", From = "t2", To = "g" },
                new() { Id = "f4", From = "g", To = "t3", Label = "Yes" },
                new() { Id = "f5", From = "g", To = "e2", Label = "No" },
                new() { Id = "f6", From = "t3", To = "e1" },
            ],
        };
        ProcessGraph.AutoLayout(p);
        return p;
    }

    [Test]
    public Task Process_graph_checks_a_valid_model_and_flags_modeling_mistakes()
    {
        var p = SampleProcess();
        Assert.Equal(0, ProcessGraph.Check(p).Count, "the sample model is clean: " + string.Join("; ", ProcessGraph.Check(p).Select(i => i.Message)));
        Assert.True(ProcessGraph.Reachable(p).SetEquals(p.Nodes.Select(n => n.Id)), "every node reachable from the start");

        // Unlabeled branch out of a decision: warning, not an error.
        p.Flows.Single(f => f.Id == "f5").Label = null;
        var w = ProcessGraph.Check(p);
        Assert.True(w.Count == 1 && w[0].Severity == ProcessGraph.Severity.Warning && w[0].Flow == "f5", "unlabeled XOR branch");

        // A dangling task, an unnamed task, a step in no lane, an orphan step and an empty lane.
        p.Nodes.Add(new() { Id = "t4", Kind = ProcessKinds.Task, Name = "", Lane = "nowhere" });
        p.Flows.Add(new() { Id = "f7", From = "t3", To = "t4" });
        p.Nodes.Add(new() { Id = "t5", Kind = ProcessKinds.Task, Name = "Orphan", Lane = "pur" });
        p.Lanes.Add(new() { Id = "empty", Name = "Finance" });
        var issues = ProcessGraph.Check(p);
        bool Has(ProcessGraph.Severity s, string? node = null, string? lane = null, string? text = null) =>
            issues.Any(i => i.Severity == s && (node is null || i.Node == node) && (lane is null || i.Lane == lane) && (text is null || i.Message.Contains(text)));
        Assert.True(Has(ProcessGraph.Severity.Error, "t4", text: "leads nowhere"), "dead end");
        Assert.True(Has(ProcessGraph.Severity.Error, "t4", text: "no name"), "unnamed task");
        Assert.True(Has(ProcessGraph.Severity.Error, "t4", text: "not in a lane"), "unknown lane");
        Assert.True(Has(ProcessGraph.Severity.Error, "t5", text: "Nothing leads"), "orphan step");
        Assert.True(Has(ProcessGraph.Severity.Warning, lane: "empty"), "empty lane");
        Assert.True(ProcessGraph.HasErrors(issues), "errors present");

        // No start or end at all.
        var bare = new ProcessDef { Lanes = [new() { Id = "l", Name = "Team" }], Nodes = [new() { Id = "t", Kind = ProcessKinds.Task, Name = "Work", Lane = "l" }] };
        var b = ProcessGraph.Check(bare);
        Assert.True(b.Any(i => i.Message.Contains("no start")) && b.Any(i => i.Message.Contains("no end")), "start and end events required");

        // A gateway that neither splits nor joins.
        var g = ProcessGraph.Template();
        var gw = ProcessGraph.AddNode(g, ProcessKinds.Parallel, 400, 75);
        g.Flows.Single(f => f.From == "task_1").To = gw.Id;
        ProcessGraph.Connect(g, gw.Id, "end_1");
        Assert.True(ProcessGraph.Check(g).Any(i => i.Node == gw.Id && i.Severity == ProcessGraph.Severity.Warning), "pointless gateway");
        return Task.CompletedTask;
    }

    [Test]
    public Task Process_graph_designer_edits_lanes_and_layout()
    {
        var p = ProcessGraph.Template();
        Assert.Equal(0, ProcessGraph.Check(p).Count, "the starter model is valid");
        Assert.Equal(3, p.Nodes.Count, "start, task, end");

        // Add a lane and drop a task into it: the lane follows the vertical position, the shape stays inside the band.
        var lane2 = ProcessGraph.AddLane(p, "Finance");
        var t = ProcessGraph.AddNode(p, ProcessKinds.Task, 500, ProcessGraph.LaneHeight + 75);
        Assert.Equal(lane2.Id, t.Lane, "dropped in the second lane");
        Assert.True(t.Y >= ProcessGraph.LaneHeight && t.Y + 64 <= 2 * ProcessGraph.LaneHeight, $"inside the band ({t.Y})");
        Assert.Equal(0d, t.X % ProcessGraph.Grid, "snapped to the grid");
        ProcessGraph.MoveNode(p, t.Id, t.X, 5);
        Assert.Equal("lane_1", t.Lane, "moved up into the first lane");
        Assert.True(t.Y >= ProcessGraph.Grid, "kept inside the canvas");

        // Connect rules.
        Assert.True(ProcessGraph.Connect(p, "task_1", t.Id) is not null, "task → task");
        Assert.True(ProcessGraph.Connect(p, "task_1", t.Id) is null, "no duplicate flow");
        Assert.True(ProcessGraph.Connect(p, t.Id, t.Id) is null, "no loop on one step");
        Assert.True(ProcessGraph.Connect(p, t.Id, "start_1") is null, "nothing enters a start event");
        Assert.True(ProcessGraph.Connect(p, "end_1", t.Id) is null, "nothing leaves an end event");
        Assert.True(ProcessGraph.Connect(p, "task_1", "missing") is null, "unknown node");

        // Lanes: a lane with steps cannot be removed; moving a lane carries its steps.
        Assert.True(!ProcessGraph.RemoveLane(p, "lane_1"), "lane with steps stays");
        t.Lane = lane2.Id; t.Y = ProcessGraph.LaneHeight + 40;
        var before = t.Y;
        Assert.True(ProcessGraph.MoveLane(p, lane2.Id, -1), "move Finance up");
        Assert.Equal(lane2.Id, p.Lanes[0].Id, "Finance is first");
        Assert.Equal(before - ProcessGraph.LaneHeight, t.Y, "its step moved with it");
        Assert.True(!ProcessGraph.MoveLane(p, lane2.Id, -1), "already first");

        // Remove a node: its flows go too. Then the empty lane can be removed.
        ProcessGraph.RemoveNode(p, t.Id);
        Assert.True(p.Flows.All(f => f.From != t.Id && f.To != t.Id), "flows removed with the node");
        Assert.True(ProcessGraph.RemoveLane(p, lane2.Id), "empty lane removed");
        Assert.True(p.Nodes.All(n => n.Y < ProcessGraph.LaneHeight), "remaining steps moved up into the first band");

        // Auto layout: left to right along the flow, each step in its lane's band.
        var s = SampleProcess();
        double X(string id) => s.Nodes.Single(n => n.Id == id).X;
        Assert.True(X("s") < X("t1") && X("t1") < X("t2") && X("t2") < X("g") && X("g") < X("t3") && X("t3") < X("e1"), "columns follow the flow");
        foreach (var n in s.Nodes)
        {
            var top = ProcessGraph.LaneTop(ProcessGraph.LaneIndex(s, n.Lane));
            Assert.True(n.Y >= top && n.Y + ProcessGraph.Size(n.Kind).H <= top + ProcessGraph.LaneHeight, $"{n.Id} inside its lane");
        }

        // JSON round trip; blank → starter model.
        var copy = ProcessGraph.Parse(ProcessGraph.Serialize(s));
        Assert.Equal(ProcessGraph.Serialize(s), ProcessGraph.Serialize(copy), "round trip");
        Assert.Equal(3, ProcessGraph.Parse(null).Nodes.Count, "blank diagram gives the template");
        Assert.Equal("task_2", ProcessGraph.NewId(ProcessGraph.Template(), "task"), "next free id");
        return Task.CompletedTask;
    }

    [Test]
    public Task Process_graph_exports_bpmn_2_with_lanes_and_diagram()
    {
        var p = SampleProcess();
        var xml = ProcessGraph.ToBpmnXml(p, "P2P-01", "Purchase request approval");
        var doc = XDocument.Parse(xml);
        XNamespace bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
        XNamespace bpmndi = "http://www.omg.org/spec/BPMN/20100524/DI";
        var process = doc.Root!.Element(bpmn + "process")!;
        Assert.Equal("Process_P2P-01", (string?)process.Attribute("id"), "process id");
        Assert.Equal(3, process.Descendants(bpmn + "lane").Count(), "three lanes");
        Assert.Equal(3, process.Descendants(bpmn + "lane").Single(l => (string?)l.Attribute("name") == "Manager").Elements(bpmn + "flowNodeRef").Count(), "manager lane holds the review, the decision and the rejection end");
        Assert.Equal(1, process.Elements(bpmn + "startEvent").Count(), "start event");
        Assert.Equal(2, process.Elements(bpmn + "endEvent").Count(), "end events");
        Assert.Equal(3, process.Elements(bpmn + "userTask").Count(), "user tasks");
        Assert.Equal(1, process.Elements(bpmn + "exclusiveGateway").Count(), "XOR gateway");
        Assert.Equal(6, process.Elements(bpmn + "sequenceFlow").Count(), "flows");
        Assert.Equal("Yes", (string?)process.Elements(bpmn + "sequenceFlow").Single(f => (string?)f.Attribute("id") == "f4").Attribute("name"), "flow label");
        Assert.True(process.Elements(bpmn + "userTask").Any(t => ((string?)t.Element(bpmn + "documentation"))?.Contains("PurchaseRequest") == true), "linked DocType in documentation");
        var plane = doc.Root!.Element(bpmndi + "BPMNDiagram")!.Element(bpmndi + "BPMNPlane")!;
        Assert.Equal(1 + 3 + 7, plane.Elements(bpmndi + "BPMNShape").Count(), "pool + lanes + nodes have shapes");
        Assert.Equal(6, plane.Elements(bpmndi + "BPMNEdge").Count(), "every flow has an edge");
        Assert.True(plane.Elements(bpmndi + "BPMNEdge").All(e => e.Elements().Count() >= 2), "edges have waypoints");
        Assert.Equal("_1st", ProcessGraph.XmlId("1st"), "ids are valid xml names");
        return Task.CompletedTask;
    }

    private static UserContext BpmUser(string id, params string[] roles) =>
        new(id, id, "acme", RoleGroups.Expand(roles), new Dictionary<string, string>());

    [Test]
    public async Task Process_model_review_blocks_errors_publishes_and_amend_starts_next_revision()
    {
        await using var sp = BuildEssRequestProvider();
        var docs = sp.GetRequiredService<DocumentService>();
        var modeler = BpmUser("modeler", ErpRoles.BpmProcessModeler, "Employee");
        var owner = BpmUser("owner", ErpRoles.BpmProcessOwner, "Employee");
        var staff = BpmUser("staff", "Employee");

        // New model without a diagram starts from the template and is summarized.
        var created = await docs.InsertAsync(modeler, "ProcessModel", new Dictionary<string, object?>
        {
            ["process_code"] = "P2P-01", ["process_name"] = "Purchase request approval",
        });
        Assert.Equal("P2P-01", created.Name, "named after the process code");
        Assert.Equal("Draft", created.WorkflowState, "starts as Draft");
        Assert.Equal(3, ProcessGraph.Parse(created.Data["diagram"] as string).Nodes.Count, "starter diagram");
        Assert.Equal(0m, Convert.ToDecimal(created.Data["error_count"]), "starter diagram has no errors");
        Assert.Equal(1m, Convert.ToDecimal(created.Data["revision"]), "revision 1");

        await Assert.Throws<PermissionDeniedException>(() => docs.InsertAsync(staff, "ProcessModel", new Dictionary<string, object?>
        {
            ["process_code"] = "X-1", ["process_name"] = "Not allowed",
        }), "employees only read process models");
        await Assert.Throws<ValidationFailedException>(() => docs.UpdateAsync(modeler, "ProcessModel", created.Name, created.Version,
            new Dictionary<string, object?> { ["diagram"] = "{\"nodes\": \"oops\"}" }), "unreadable diagram rejected");

        // A broken diagram saves (work in progress) but cannot go to review.
        var broken = ProcessGraph.Template();
        broken.Flows.Clear();
        var draft = await docs.UpdateAsync(modeler, "ProcessModel", created.Name, created.Version,
            new Dictionary<string, object?> { ["diagram"] = ProcessGraph.Serialize(broken) });
        Assert.True(Convert.ToDecimal(draft.Data["error_count"]) > 0, "errors counted");
        await Assert.Throws<ValidationFailedException>(() => docs.RunActionAsync(modeler, "ProcessModel", draft.Name, "Submit for review", draft.Version, null),
            "modeling errors block review");

        var good = await docs.UpdateAsync(modeler, "ProcessModel", draft.Name, draft.Version,
            new Dictionary<string, object?> { ["diagram"] = ProcessGraph.Serialize(SampleProcess()) });
        Assert.Equal(4m, Convert.ToDecimal(good.Data["step_count"]), "three tasks and a gateway; events are not steps");
        Assert.Equal(3m, Convert.ToDecimal(good.Data["lane_count"]), "three lanes");
        var review = await docs.RunActionAsync(modeler, "ProcessModel", good.Name, "Submit for review", good.Version, null);
        Assert.Equal("In Review", review.WorkflowState, "in review");

        // In review: the modeler can no longer change the diagram; the owner can.
        var changed = SampleProcess(); changed.Nodes.Single(n => n.Id == "t2").Name = "Check budget and approve";
        await Assert.Throws<ValidationFailedException>(() => docs.UpdateAsync(modeler, "ProcessModel", review.Name, review.Version,
            new Dictionary<string, object?> { ["diagram"] = ProcessGraph.Serialize(changed) }), "modeler locked out during review");
        var tweaked = await docs.UpdateAsync(owner, "ProcessModel", review.Name, review.Version,
            new Dictionary<string, object?> { ["diagram"] = ProcessGraph.Serialize(changed) });

        var published = await docs.RunActionAsync(owner, "ProcessModel", tweaked.Name, "Publish", tweaked.Version, null);
        Assert.Equal("Published", published.WorkflowState, "published");
        Assert.Equal(1, published.DocStatus, "published models are locked (submitted)");
        Assert.True(published.Data["published_on"] is string { Length: > 0 }, "published on stamped");
        Assert.Equal("owner", published.Data["published_by"] as string, "published by stamped");
        await Assert.Throws<Exception>(() => docs.UpdateAsync(owner, "ProcessModel", published.Name, published.Version,
            new Dictionary<string, object?> { ["process_name"] = "Edited after publishing" }), "published model cannot be edited");

        // Retire (comment required), then amend: the copy is the next revision, back in Draft, with the same diagram.
        await Assert.Throws<ValidationFailedException>(() => docs.RunActionAsync(owner, "ProcessModel", published.Name, "Retire", published.Version, null),
            "retire needs a comment");
        var retired = await docs.RunActionAsync(owner, "ProcessModel", published.Name, "Retire", published.Version, "Budget check moves to Finance");
        Assert.Equal("Retired", retired.WorkflowState, "retired");
        var next = await docs.RunActionAsync(owner, "ProcessModel", retired.Name, DocActions.Amend, retired.Version, null);
        Assert.Equal("P2P-01-1", next.Name, "amended copy");
        Assert.Equal("P2P-01", next.AmendedFrom, "linked to the previous revision");
        Assert.Equal(2m, Convert.ToDecimal(next.Data["revision"]), "revision 2");
        Assert.True(next.Data.GetValueOrDefault("published_on") is null, "not published yet");
        Assert.Equal(retired.Data["diagram"] as string, next.Data["diagram"] as string, "diagram carried over");

        Assert.True(ProcessModelHook.IsOwner(owner) && !ProcessModelHook.IsOwner(modeler), "owner role check");
        var read = await docs.GetAsync(staff, "ProcessModel", next.Name);
        Assert.Equal(next.Name, read.Name, "employees can read process models");
    }
}
