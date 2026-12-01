using System.Xml.Linq;
using Apps.Erp;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Process modeling, phase 2: process dictionary references, configurable modeling conventions, where-used, and the
/// SVG picture of a model.
/// </summary>
sealed partial class Tests
{
    private static ProcessConventions SampleConventions(bool strict) => new()
    {
        RequireTaskType = strict, RequireTaskSystem = strict, RequireTaskDocumentation = strict, RequireLaneFromDictionary = strict,
        RequireDecisionLabels = strict, RequireEventNames = strict, MaxSteps = strict ? 3 : 0,
        Dictionary = new Dictionary<string, ProcessDictionaryItem>
        {
            ["PDE-1"] = new("PDE-1", "Buyer", ProcessDictionaryTypes.Role),
            ["PDE-2"] = new("PDE-2", "FrogFrame ERP", ProcessDictionaryTypes.ItSystem),
            ["PDE-3"] = new("PDE-3", "Purchase order", ProcessDictionaryTypes.BusinessObject),
            ["PDE-4"] = new("PDE-4", "Legacy fax", ProcessDictionaryTypes.ItSystem, Active: false),
        },
    };

    [Test]
    public Task Process_conventions_and_dictionary_references_are_checked()
    {
        var p = SampleProcess();
        Assert.Equal(0, ProcessGraph.Check(p, SampleConventions(strict: false)).Count, "no rules switched on, no references: clean");
        Assert.True(!SampleConventions(false).AnyRule && SampleConventions(true).AnyRule, "AnyRule");

        // Strict rules on the sample: lanes not from the dictionary, tasks without documentation, untyped systems…
        var strict = SampleConventions(strict: true);
        var issues = ProcessGraph.Check(p, strict);
        bool Has(ProcessGraph.Severity s, string text, string? node = null, string? lane = null) =>
            issues.Any(i => i.Severity == s && i.Message.Contains(text, StringComparison.Ordinal) && (node is null || i.Node == node) && (lane is null || i.Lane == lane));
        Assert.True(Has(ProcessGraph.Severity.Error, "not linked to a role", lane: "req"), "lane must come from the dictionary");
        Assert.True(Has(ProcessGraph.Severity.Error, "no documentation", node: "t1"), "task documentation required");
        Assert.True(Has(ProcessGraph.Severity.Error, "which IT system", node: "t1"), "t1 has no system");
        Assert.True(!issues.Any(i => i.Node == "t3" && i.Message.Contains("IT system")), "t3 names its system in free text");
        Assert.True(Has(ProcessGraph.Severity.Warning, "at most 3"), "too many steps (4 > 3)");

        // Fix t1 with a dictionary IT system; reference an unknown and an inactive entry on t2; lane refs.
        var t1 = p.Nodes.Single(n => n.Id == "t1");
        t1.Refs = ["PDE-2", "PDE-3"];
        p.Nodes.Single(n => n.Id == "t2").Refs = ["PDE-99", "PDE-4"];
        p.Lanes[0].Ref = "PDE-1";
        p.Lanes[1].Ref = "PDE-3"; // a business object is not a performer
        issues = ProcessGraph.Check(p, strict);
        Assert.True(!issues.Any(i => i.Node == "t1" && i.Message.Contains("IT system")), "an IT system reference satisfies the rule");
        Assert.True(Has(ProcessGraph.Severity.Warning, "not in the process dictionary", node: "t2"), "unknown reference");
        Assert.True(Has(ProcessGraph.Severity.Warning, "no longer active", node: "t2"), "inactive reference");
        Assert.True(!issues.Any(i => i.Lane == "req"), "Requester lane is now the Buyer role");
        Assert.True(Has(ProcessGraph.Severity.Warning, "should be a role or organization unit", lane: "mgr"), "lane typed wrongly");

        // Manual tasks need no system; unlabeled XOR branch becomes an error; unnamed events.
        var t2 = p.Nodes.Single(n => n.Id == "t2");
        t2.TaskType = ProcessTaskTypes.Manual;
        p.Flows.Single(f => f.Id == "f5").Label = null;
        p.Nodes.Single(n => n.Id == "e1").Name = "";
        issues = ProcessGraph.Check(p, strict);
        Assert.True(!issues.Any(i => i.Node == "t2" && i.Message.Contains("IT system")), "manual task exempt");
        Assert.True(issues.Any(i => i.Flow == "f5" && i.Severity == ProcessGraph.Severity.Error), "decision label required");
        Assert.True(Has(ProcessGraph.Severity.Error, "end event has no name", node: "e1"), "event names required");
        t2.TaskType = null;
        Assert.True(ProcessGraph.Check(p, strict).Any(i => i.Node == "t2" && i.Message.Contains("no task type")), "task type required");

        // References: sorted, distinct, packed for where-used.
        Assert.True(ProcessGraph.References(p).SequenceEqual(["PDE-1", "PDE-2", "PDE-3", "PDE-4", "PDE-99"]), string.Join(",", ProcessGraph.References(p)));
        Assert.Equal("|PDE-1|PDE-2|PDE-3|PDE-4|PDE-99|", ProcessGraph.PackReferences(p), "packed");
        Assert.True(ProcessGraph.PackReferences(p).Contains(ProcessGraph.ReferenceToken("PDE-1")) && !"|PDE-10|".Contains(ProcessGraph.ReferenceToken("PDE-1")),
            "token matches whole names only");
        Assert.Equal("", ProcessGraph.PackReferences(ProcessGraph.Template()), "no references");

        // BPMN documentation names the referenced entries.
        var xml = XDocument.Parse(ProcessGraph.ToBpmnXml(p, "P2P-01", "Purchase", strict.Dictionary));
        XNamespace bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
        var doc1 = (string?)xml.Descendants(bpmn + "userTask").Single(t => (string?)t.Attribute("id") == "t1").Element(bpmn + "documentation");
        Assert.True(doc1?.Contains("FrogFrame ERP (IT system)") == true, $"references in documentation: {doc1}");
        return Task.CompletedTask;
    }

    [Test]
    public Task Process_model_svg_picture_is_standalone()
    {
        var p = SampleProcess();
        p.Nodes.Single(n => n.Id == "t1").Name = "Create purchase request <urgent> & notify";
        var svg = ProcessGraph.ToSvg(p, "Purchase request approval", "P2P-01 · revision 2 · Published");
        var x = XDocument.Parse(svg); // well-formed: names are escaped
        XNamespace ns = "http://www.w3.org/2000/svg";
        Assert.Equal("svg", x.Root!.Name.LocalName, "root element");
        Assert.True(!svg.Contains("var(--", StringComparison.Ordinal), "no CSS variables: renders outside the app");
        Assert.Equal(3, x.Descendants(ns + "circle").Count(), "one start and two end events");
        Assert.Equal(1, x.Descendants(ns + "polygon").Count(), "one gateway");
        Assert.True(x.Descendants(ns + "text").Any(t => t.Value == "Purchase request approval"), "title");
        Assert.True(x.Descendants(ns + "text").Any(t => t.Value == "Requester"), "lane names");
        Assert.True(x.Descendants(ns + "text").Any(t => t.Value == "Yes"), "flow labels");
        Assert.Equal(6, x.Descendants(ns + "path").Count(e => (string?)e.Attribute("marker-end") == "url(#arrow)"), "one arrow per flow");
        Assert.True(ProcessGraph.WrapLabel("Create purchase request and notify the buyer by email today", 17, 3) is { Count: 3 } l && l[2].EndsWith('…'), "wrapped to 3 lines");
        return Task.CompletedTask;
    }

    [Test]
    public async Task Process_dictionary_conventions_and_where_used()
    {
        await using var sp = BuildEssRequestProvider();
        var docs = sp.GetRequiredService<DocumentService>();
        var owner = BpmUser("owner", ErpRoles.BpmProcessOwner, "Employee");
        var modeler = BpmUser("modeler", ErpRoles.BpmProcessModeler, "Employee");
        var staff = BpmUser("staff", "Employee");

        var buyer = await docs.InsertAsync(modeler, "ProcessDictionaryEntry", new Dictionary<string, object?> { ["entry_name"] = " Buyer ", ["entry_type"] = "Role" });
        Assert.Equal("Buyer", buyer.Data["entry_name"] as string, "name trimmed");
        var erp = await docs.InsertAsync(modeler, "ProcessDictionaryEntry", new Dictionary<string, object?>
        {
            ["entry_name"] = "FrogFrame ERP", ["entry_type"] = "IT system",
        });
        await Assert.Throws<ValidationFailedException>(() => docs.InsertAsync(modeler, "ProcessDictionaryEntry", new Dictionary<string, object?>
        {
            ["entry_name"] = "buyer", ["entry_type"] = "Role",
        }), "one name per type");
        await docs.InsertAsync(modeler, "ProcessDictionaryEntry", new Dictionary<string, object?> { ["entry_name"] = "Buyer", ["entry_type"] = "Business object" });
        await Assert.Throws<ValidationFailedException>(() => docs.InsertAsync(modeler, "ProcessDictionaryEntry", new Dictionary<string, object?>
        {
            ["entry_name"] = "PO", ["entry_type"] = "Business object", ["linked_doctype"] = "NoSuchDocType",
        }), "linked DocType must exist");
        await Assert.Throws<PermissionDeniedException>(() => docs.InsertAsync(staff, "ProcessDictionaryEntry", new Dictionary<string, object?>
        {
            ["entry_name"] = "Clerk", ["entry_type"] = "Role",
        }), "employees only read the dictionary");

        // Conventions: lanes must come from the dictionary.
        await docs.SetSingleAsync(owner, "ProcessModelingSettings", new Dictionary<string, object?> { ["require_lane_from_dictionary"] = true });
        var rules = await sp.GetRequiredService<ProcessConventionsService>().LoadAsync("acme");
        Assert.True(rules.RequireLaneFromDictionary && rules.Dictionary.Count == 3, "conventions and dictionary loaded");

        var model = await docs.InsertAsync(modeler, "ProcessModel", new Dictionary<string, object?> { ["process_code"] = "P2P-02", ["process_name"] = "Ordering" });
        Assert.Equal(1m, Convert.ToDecimal(model.Data["error_count"]), "template lane is not from the dictionary");
        await Assert.Throws<ValidationFailedException>(() => docs.RunActionAsync(modeler, "ProcessModel", model.Name, "Submit for review", model.Version, null),
            "convention errors block review");

        var diagram = ProcessGraph.Parse(model.Data["diagram"] as string);
        diagram.Lanes[0].Ref = buyer.Name;
        diagram.Nodes.Single(n => n.Kind == ProcessKinds.Task).Refs = [erp.Name];
        var fixedModel = await docs.UpdateAsync(modeler, "ProcessModel", model.Name, model.Version,
            new Dictionary<string, object?> { ["diagram"] = ProcessGraph.Serialize(diagram) });
        Assert.Equal(0m, Convert.ToDecimal(fixedModel.Data["error_count"]), "lane linked to the Buyer role");
        Assert.Equal($"|{buyer.Name}|{erp.Name}|", fixedModel.Data["dictionary_refs"] as string, "references kept for where-used");
        await docs.RunActionAsync(modeler, "ProcessModel", fixedModel.Name, "Submit for review", fixedModel.Version, null);

        // Where used, and delete protection.
        var used = await docs.ListAsync(staff, "ProcessModel", new ListRequest(
            Filters: [new FilterClause("dictionary_refs", "like", ProcessGraph.ReferenceToken(erp.Name))]), allowAllReadableFields: true);
        Assert.Equal(1, used.Items.Count, "the ERP system is used by one model");
        await Assert.Throws<ValidationFailedException>(() => docs.DeleteAsync(owner, "ProcessDictionaryEntry", erp.Name, erp.Version), "used entries cannot be deleted");
        var spare = await docs.InsertAsync(owner, "ProcessDictionaryEntry", new Dictionary<string, object?> { ["entry_name"] = "Spare", ["entry_type"] = "Risk" });
        await docs.DeleteAsync(owner, "ProcessDictionaryEntry", spare.Name, spare.Version);
    }
}
