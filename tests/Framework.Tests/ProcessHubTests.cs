using System.Xml.Linq;
using Apps.Erp;
using Apps.Erp.Processes;
using Framework.Documents;
using Framework.Metadata;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Process modeling, phase 3: the Process Hub (published processes for everyone): reading order of steps, search
/// text, sub-process links by process code, hierarchy, and lookups that follow a process through its revisions.
/// </summary>
sealed partial class Tests
{
    [Test]
    public Task Process_reading_order_search_text_and_subprocess_links()
    {
        var p = SampleProcess();
        var order = ProcessGraph.FlowOrder(p).Select(n => n.Id).ToList();
        Assert.True(order.IndexOf("s") < order.IndexOf("t1") && order.IndexOf("t1") < order.IndexOf("t2")
            && order.IndexOf("t2") < order.IndexOf("g") && order.IndexOf("g") < order.IndexOf("t3"), string.Join(",", order));
        var steps = ProcessGraph.Steps(p);
        Assert.True(steps.Select(s => s.Node.Id).SequenceEqual(["t1", "t2", "t3"]), "tasks in flow order: " + string.Join(",", steps.Select(s => s.Node.Id)));
        Assert.True(steps.Select(s => s.Number).SequenceEqual([1, 2, 3]) && steps[1].Lane?.Name == "Manager", "numbered, with their lane");

        // Sub-process linked by process code; BPMN callActivity names the called process.
        var sub = ProcessGraph.AddNode(p, ProcessKinds.Subprocess, 900, 75);
        sub.Name = "Receive goods"; sub.Process = "P2P-03";
        p.Flows.Single(f => f.Id == "f6").To = sub.Id;
        ProcessGraph.Connect(p, sub.Id, "e1");
        Assert.True(ProcessGraph.LinkedProcesses(p).SequenceEqual(["P2P-03"]), "linked processes");
        Assert.True(ProcessGraph.Steps(p).Last().Node.Id == sub.Id, "sub-process is the last step");
        XNamespace bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
        var call = XDocument.Parse(ProcessGraph.ToBpmnXml(p, "P2P-01", "Purchase")).Descendants(bpmn + "callActivity").Single();
        Assert.Equal("Process_P2P-03", (string?)call.Attribute("calledElement"), "calledElement");

        // Search text: lanes, steps, labels, systems, DocTypes, linked processes and dictionary titles.
        p.Nodes.Single(n => n.Id == "t2").Refs = ["PDE-2"];
        var text = ProcessGraph.SearchText(p, SampleConventions(false).Dictionary);
        foreach (var word in new[] { "Requester", "Review request", "Approved?", "Yes", "FrogFrame ERP", "PurchaseRequest", "P2P-03", "Receive goods" })
            Assert.True(text.Contains(word, StringComparison.Ordinal), $"search text has '{word}': {text}");
        Assert.Equal(1, text.Split(" · ").Count(w => w == "FrogFrame ERP"), "duplicates removed");
        Assert.True(ProcessGraph.SearchText(p, null, maxLength: 20).Length == 20, "capped");
        return Task.CompletedTask;
    }

    [Test]
    public Task Process_hub_tree_follows_parent_codes()
    {
        HubProcess P(string code, string? parent) => new(code + "-doc", code, code, null, null, null, null, null, 1, null, null, parent, null);
        var tree = ProcessHubService.BuildTree([P("L1", null), P("L2-B", "L1"), P("L2-A", "L1"), P("L3", "L2-A"), P("ORPHAN", "GONE"), P("X", "Y"), P("Y", "X")]);
        Assert.True(tree.Select(n => n.Process.Code).SequenceEqual(["L1", "ORPHAN", "X", "Y"]), "roots: " + string.Join(",", tree.Select(n => n.Process.Code)));
        var l1 = tree[0];
        Assert.True(l1.Children.Select(c => c.Process.Code).SequenceEqual(["L2-A", "L2-B"]), "children sorted by code");
        Assert.Equal("L3", l1.Children[0].Children.Single().Process.Code, "grandchild");
        Assert.Equal("/processes/L2-A", l1.Children[0].Process.Url, "hub url by code");
        return Task.CompletedTask;
    }

    [Test]
    public async Task Process_hub_shows_published_revisions_to_everyone_and_searches_steps()
    {
        await using var sp = BuildEssRequestProvider();
        var docs = sp.GetRequiredService<DocumentService>();
        var owner = BpmUser("owner", ErpRoles.BpmProcessOwner, "Employee");
        var staff = BpmUser("staff", "Employee");
        var hub = sp.GetRequiredService<ProcessHubService>();

        async Task<Document> Publish(string code, string title, ProcessDef model, string? parent = null)
        {
            var d = await docs.InsertAsync(owner, "ProcessModel", new Dictionary<string, object?>
            {
                ["process_code"] = code, ["process_name"] = title, ["parent_process"] = parent, ["diagram"] = ProcessGraph.Serialize(model),
            });
            return await docs.RunActionAsync(owner, "ProcessModel", d.Name, "Publish", d.Version, null);
        }

        var root = await Publish("P2P", "Procure to pay", ProcessGraph.Template());
        var approval = await Publish("P2P-01", "Purchase request approval", SampleProcess(), parent: root.Name);
        await docs.InsertAsync(owner, "ProcessModel", new Dictionary<string, object?> { ["process_code"] = "DRAFT-1", ["process_name"] = "Not published yet" });

        var listed = await hub.ListPublishedAsync(staff);
        Assert.True(listed.Select(p => p.Code).SequenceEqual(["P2P", "P2P-01"]), "only published, sorted: " + string.Join(",", listed.Select(p => p.Code)));
        Assert.Equal("P2P", listed[1].ParentCode, "parent resolved to its code");
        var found = await hub.ListPublishedAsync(staff, "Review request");
        Assert.True(found.Count == 1 && found[0].Code == "P2P-01", "search finds a process by one of its steps");

        var view = await hub.GetAsync(staff, "p2p-01");
        Assert.True(view is not null && view.Parent?.Code == "P2P" && view.Model.Nodes.Count == 7, "opened by code (case-insensitive)");
        Assert.True((await hub.GetAsync(staff, "P2P"))!.Children.Single().Code == "P2P-01", "children");
        Assert.True(await hub.GetAsync(staff, "DRAFT-1") is null, "drafts are not in the hub");

        // New revision: retire + amend + publish. The hub follows the code to the new document; the child still
        // points at the retired parent document, and the hub still places it under the parent's code.
        var retired = await docs.RunActionAsync(owner, "ProcessModel", root.Name, "Retire", root.Version, "Restructure");
        var amended = await docs.RunActionAsync(owner, "ProcessModel", retired.Name, DocActions.Amend, retired.Version, null);
        var rev2 = await docs.RunActionAsync(owner, "ProcessModel", amended.Name, "Publish", amended.Version, null);
        var v2 = await hub.GetAsync(staff, "P2P");
        Assert.True(v2 is not null && v2.Doc.Name == rev2.Name && v2.Process.Revision == 2, "current revision");
        Assert.Equal("P2P", (await hub.ListPublishedAsync(staff)).Single(p => p.Code == "P2P-01").ParentCode, "parent code survives the revision");
        Assert.Equal("P2P-01", ProcessHubService.BuildTree(await hub.ListPublishedAsync(staff)).Single().Children.Single().Process.Code, "tree");
    }

    [Test]
    public async Task Process_demo_seeder_publishes_sample_hierarchy_idempotently()
    {
        await using var sp = BuildEssRequestProvider();
        await Apps.Erp.Hooks.ProcessDemoSeeder.EnsureSampleDataAsync(sp, "acme");
        await Apps.Erp.Hooks.ProcessDemoSeeder.EnsureSampleDataAsync(sp, "acme"); // idempotent

        var hub = sp.GetRequiredService<ProcessHubService>();
        var staff = BpmUser("staff", "Employee");
        var listed = await hub.ListPublishedAsync(staff);
        Assert.Equal(5, listed.Count, "five sample processes published");

        var p2p = await hub.GetAsync(staff, "P2P-01");
        Assert.True(p2p is not null && p2p.Parent?.Code == "GRP-P2P" && p2p.Model.Lanes.Count == 3, "P2P-01 hierarchy and lanes");
    }
}
