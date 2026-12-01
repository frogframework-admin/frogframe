using Apps.Erp;
using Apps.Erp.Processes;
using Framework.Documents;
using Framework.Metadata;
using Framework.Mining;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Process modeling, phase 4: process mining from the audit trail (event log, variants, directly-follows graph,
/// waiting times, rework, conformance with the model).
/// </summary>
sealed partial class Tests
{
    private static readonly DateTimeOffset MiningT0 = new(2026, 3, 2, 8, 0, 0, TimeSpan.Zero);

    /// <summary>Purchase requests: 3 straight approvals, 1 rejection, 1 sent back and resubmitted, 1 still open.</summary>
    private static List<MiningEvent> SampleLog()
    {
        var log = new List<MiningEvent>();
        void Case(string id, params (string Activity, double Hours)[] steps)
        {
            foreach (var (a, h) in steps) log.Add(new MiningEvent(id, a, MiningT0.AddHours(h), "u1"));
        }
        Case("PR-1", ("Created", 0), ("Pending Approval", 1), ("Approved", 5));
        Case("PR-2", ("Created", 0), ("Pending Approval", 2), ("Approved", 26));
        Case("PR-3", ("Created", 0), ("Pending Approval", 1), ("Approved", 9));
        Case("PR-4", ("Created", 0), ("Pending Approval", 1), ("Rejected", 3));
        Case("PR-5", ("Created", 0), ("Pending Approval", 1), ("Draft", 4), ("Pending Approval", 6), ("Approved", 30));
        Case("PR-6", ("Created", 0), ("Pending Approval", 1));
        return log;
    }

    /// <summary>Model: Requester creates → Manager reviews (Pending Approval) → XOR → Approved | Rejected.</summary>
    private static ProcessDef MiningModel()
    {
        var p = SampleProcess();
        p.Nodes.Single(n => n.Id == "t1").Activity = "Created";
        p.Nodes.Single(n => n.Id == "t2").Activity = "Pending Approval";
        p.Nodes.Single(n => n.Id == "t3").Activity = "Approved";
        var reject = ProcessGraph.AddNode(p, ProcessKinds.Task, 700, 225);
        reject.Name = "Notify rejection"; reject.Activity = "Rejected";
        p.Flows.Single(f => f.Id == "f5").To = reject.Id;
        ProcessGraph.Connect(p, reject.Id, "e2");
        foreach (var n in p.Nodes.Where(n => n.Activity is not null)) n.DocType = "PurchaseRequest";
        return p;
    }

    [Test]
    public Task Process_mining_variants_waits_bottlenecks_and_rework()
    {
        // Events out of order on purpose: analysis sorts by time.
        var events = SampleLog().OrderByDescending(e => e.At).ToList();
        var r = ProcessMining.Analyze(events, endActivities: ["Approved", "Rejected"]);
        Assert.Equal(6, r.CaseCount, "cases");
        Assert.Equal(19, r.EventCount, "events");
        Assert.Equal(5, r.CompletedCases, "PR-6 is still open");

        Assert.Equal(4, r.Variants.Count, "variants");
        Assert.True(r.Variants[0].Activities.SequenceEqual(["Created", "Pending Approval", "Approved"]) && r.Variants[0].Cases == 3, "happy path first");
        Assert.Equal(0.5, r.Variants[0].Share, "half of the cases");
        Assert.Equal(9.0, r.Variants[0].Throughput.Median, "median of 5, 26, 9 hours");
        Assert.True(r.Variants[0].SampleCases.SequenceEqual(["PR-1", "PR-2", "PR-3"]), "sample cases");

        var pa = r.Transitions.Single(t => t.From == "Pending Approval" && t.To == "Approved");
        Assert.Equal(4, pa.Count, "approvals");
        Assert.Equal(60.0, pa.Wait.Average * pa.Wait.Count, "waits 4, 24, 8 and 24 hours");
        Assert.Equal(16.0, pa.Wait.Median, "median wait before approval");
        Assert.Equal("Pending Approval → Approved", $"{r.Bottlenecks()[0].From} → {r.Bottlenecks()[0].To}", "the approval wait is the bottleneck");

        Assert.Equal(1, r.ReworkCases, "PR-5 went back to Draft");
        var rw = r.Rework.Single();
        Assert.True(rw.Activity == "Pending Approval" && rw.Cases == 1 && rw.Repeats == 1, "rework on approval");
        var created = r.Activities.Single(a => a.Name == "Created");
        Assert.True(created.IsStart && !created.IsEnd && created.Cases == 6, "start activity");
        Assert.True(r.Activities.Single(a => a.Name == "Pending Approval").IsEnd, "PR-6 ends waiting");
        Assert.Equal(30.0, r.Throughput.Max, "longest case PR-5: 30 h");
        Assert.Equal(MiningT0, r.From, "log start");

        // Layout reads left to right; the back edge Draft → Pending Approval does not pull columns back.
        var map = ProcessMining.MapLayout(r);
        Assert.True(map["Created"].Column == 0 && map["Pending Approval"].Column == 1 && map["Approved"].Column >= 2, "columns");
        Assert.True(map["Draft"].Column > map["Pending Approval"].Column, "Draft after Pending Approval");

        // CSV: header, one line per event, and spreadsheet formulas neutralised.
        var csv = ProcessMining.ToCsv(ProcessMining.Analyze([new MiningEvent("=HYPERLINK()", "A,B", MiningT0, "x")]), includeActor: true);
        Assert.Equal("case_id,activity,timestamp,resource\n\"'=HYPERLINK()\",\"A,B\",2026-03-02T08:00:00Z,x\n", csv, "csv");
        Assert.True(ProcessMining.FormatHours(0.5) == "30 min" && ProcessMining.FormatHours(6.26) == "6.3 h" && ProcessMining.FormatHours(72) == "3 d", "durations");
        Assert.Equal(0, ProcessMining.Analyze([]).CaseCount, "empty log");
        return Task.CompletedTask;
    }

    [Test]
    public Task Process_mining_conformance_with_the_model()
    {
        var model = MiningModel();
        var mapped = ProcessMining.MappedSteps(model, "PurchaseRequest");
        Assert.Equal(4, mapped.Count, "four mapped steps");
        var (allowed, starts, ends) = ProcessMining.ModelRules(model, mapped);
        Assert.True(starts.SetEquals(["Created"]), "start");
        Assert.True(allowed.SetEquals([("Created", "Pending Approval"), ("Pending Approval", "Approved"), ("Pending Approval", "Rejected")]),
            "directly-follows through the gateway: " + string.Join("; ", allowed));
        Assert.True(ends.SetEquals(["Approved", "Rejected"]), "ends");

        var log = ProcessMining.Analyze(SampleLog());
        var c = ProcessMining.Conformance(log, model, "PurchaseRequest");
        Assert.Equal(5, c.ConformingCases, "only PR-5 deviates (PR-6 is open, which is allowed without requireEnd)");
        Assert.True(Math.Abs(c.Fitness - 5.0 / 6) < 1e-9, "fitness");
        Assert.True(c.Deviations.Any(d => d.Kind == ProcessMining.DeviationStep && d.From == "Pending Approval" && d.To == "Draft" && d.SampleCases.SequenceEqual(["PR-5"])),
            "sent back to draft is not in the model");
        Assert.True(c.UnmodeledActivities.SequenceEqual(["Draft"]), "Draft is not a modeled step");
        Assert.Equal(0, c.UnobservedSteps.Count, "every mapped step happened");

        var strict = ProcessMining.Conformance(log, model, "PurchaseRequest", requireEnd: true);
        Assert.Equal(4, strict.ConformingCases, "requiring an end: PR-6 deviates too");
        Assert.True(strict.Deviations.Any(d => d.Kind == ProcessMining.DeviationEnd && d.From == "Pending Approval"), "unexpected end");

        // A modeled step that never happens, and steps of another DocType are ignored.
        model.Nodes.Single(n => n.Id == "t3").Activity = "Ordered";
        model.Nodes.Add(new() { Id = "x", Kind = ProcessKinds.Task, Name = "Pay", Lane = "pur", DocType = "PaymentEntry", Activity = "Submitted" });
        var c2 = ProcessMining.Conformance(log, model, "PurchaseRequest");
        Assert.True(c2.UnobservedSteps.Single().Id == "t3", "Ordered never observed");
        Assert.True(!c2.StepActivities.ContainsKey("x"), "other DocType ignored");
        return Task.CompletedTask;
    }

    [Test]
    public Task Process_mining_event_log_from_the_audit_trail()
    {
        AuditEntry A(string doc, string action, double h, string? to = null, params FieldChange[] changes) => new()
        {
            TenantId = "acme", DocType = "PurchaseRequest", DocName = doc, Action = action, Actor = "Ana", At = MiningT0.AddHours(h),
            ToState = to, Changes = changes,
        };
        var audit = new[]
        {
            A("PR-1", "Dibuat", 0),
            A("PR-1", "Diubah", 0.5, null, new FieldChange("notes", null, "x")),
            A("PR-1", AuditActions.Comment, 0.7),
            A("PR-1", "Submit for approval", 1, "Pending Approval"),
            A("PR-1", "Dicetak", 1.5),
            A("PR-1", "Approve", 3, "Approved"),
            A("PR-2", "Dibuat lewat impor #imp_1", 0, null, new FieldChange("status", null, "Open")),
            A("PR-2", "Diubah", 2, null, new FieldChange("status", "Open", "Closed")),
            A("PR-3", "submit", 1), A("PR-3", "cancel", 2), A("PR-4", "Amend", 3),
        };
        var plain = AuditEventLog.FromAudit(audit).ToList();
        Assert.True(plain.Where(e => e.CaseId == "PR-1").Select(e => e.Activity).SequenceEqual(["Created", "Pending Approval", "Approved"]),
            "edits, comments and prints are not activities");
        Assert.True(plain.Where(e => e.CaseId == "PR-3").Select(e => e.Activity).SequenceEqual(["Submitted", "Cancelled"]), "submit and cancel");
        Assert.Equal("Amended", plain.Single(e => e.CaseId == "PR-4").Activity, "amend");
        Assert.Equal("Ana", plain[0].Actor, "actor");

        var withStatus = AuditEventLog.FromAudit(audit, new EventLogOptions(StatusField: "status")).Where(e => e.CaseId == "PR-2").Select(e => e.Activity);
        Assert.True(withStatus.SequenceEqual(["Created", "Open", "Closed"]), "status field changes: " + string.Join(",", withStatus));

        var def = new DocTypeDef { Name = "X", Document = new DocumentDef { AllowSubmit = true, AllowCancel = true, AllowAmend = true },
            Fields = [new FieldDef { Name = "status", Type = "Select", Options = ["Open", "Closed"] }] };
        Assert.True(AuditEventLog.PossibleActivities(def, null, "status").SequenceEqual(["Created", "Submitted", "Cancelled", "Amended", "Open", "Closed"]), "no workflow");
        var wf = new WorkflowDef { States = [new() { Name = "Draft" }, new() { Name = "Approved" }] };
        Assert.True(AuditEventLog.PossibleActivities(def, wf).SequenceEqual(["Created", "Draft", "Approved", "Amended"]), "workflow states");
        return Task.CompletedTask;
    }

    [Test]
    public async Task Process_mining_service_reads_the_audit_trail_with_the_users_permissions()
    {
        await using var sp = BuildEssRequestProvider();
        var docs = sp.GetRequiredService<DocumentService>();
        var owner = BpmUser("owner", ErpRoles.BpmProcessOwner, "Employee", "System Manager");
        var mining = sp.GetRequiredService<ProcessMiningService>();

        // Three process models go through review: two straight, one returned once.
        async Task<Document> Model(string code)
        {
            var d = await docs.InsertAsync(owner, "ProcessModel", new Dictionary<string, object?> { ["process_code"] = code, ["process_name"] = code });
            return await docs.RunActionAsync(owner, "ProcessModel", d.Name, "Submit for review", d.Version, null);
        }
        var a = await Model("M-A"); await docs.RunActionAsync(owner, "ProcessModel", a.Name, "Publish", a.Version, null);
        var b = await Model("M-B"); await docs.RunActionAsync(owner, "ProcessModel", b.Name, "Publish", b.Version, null);
        var c = await Model("M-C");
        c = await docs.RunActionAsync(owner, "ProcessModel", c.Name, "Return to modeler", c.Version, "Add the rejection path");
        c = await docs.RunActionAsync(owner, "ProcessModel", c.Name, "Submit for review", c.Version, null);
        await docs.RunActionAsync(owner, "ProcessModel", c.Name, "Publish", c.Version, null);

        var run = await mining.AnalyzeAsync(owner, new MiningRequest("ProcessModel"));
        Assert.Equal(3, run.Result.CaseCount, "three cases");
        Assert.True(run.Result.Variants[0].Activities.SequenceEqual(["Created", "In Review", "Published"]) && run.Result.Variants[0].Cases == 2, "main variant");
        Assert.Equal(1, run.Result.ReworkCases, "M-C went back to Draft");
        Assert.True(run.EndActivities.Contains("Published") && run.EndActivities.Contains("Retired"), "end states from the workflow");
        Assert.Equal(3, run.Result.CompletedCases, "all published");
        Assert.True(!run.Truncated, "not truncated");

        await Assert.Throws<PermissionDeniedException>(() => mining.AnalyzeAsync(BpmUser("staff", "Employee"), new MiningRequest("ProcessModel")),
            "process mining is for process owners, modelers and system managers");
        Assert.True(mining.MinableDocTypes(owner).Any(d => d.Name == "ProcessModel"), "ProcessModel can be mined");
    }
}
