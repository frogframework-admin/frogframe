using System.Text.Json;
using Framework.Security;
using Framework.Web.AI;

/// <summary>Verification for the evaluation runner (AiEvalRunner, POST /api/ai/eval) that measures recall@6 and role-scoped negatives.</summary>
sealed partial class Tests
{
    private static AiEvalCase EvalCase(string id, string kind, string persona, string question, Action<AiEvalExpect> expect, string category = "doctype_discovery", string lang = "id")
    {
        var c = new AiEvalCase { Id = id, Kind = kind, Persona = persona, Question = question, Category = category, Lang = lang };
        expect(c.Expect);
        return c;
    }

    [Test]
    public async Task AiEvalRunner_measures_recall_and_negatives_offline_and_reports_model_cases_without_a_model()
    {
        var runner = new AiEvalRunner(sp);
        var cases = new[]
        {
            EvalCase("T1", "retrieval", "admin", "Dokumen untuk pemasok / vendor", e => e.DocTypes = ["Vendor"]),
            EvalCase("T2", "retrieval", "admin", "Dokumen untuk pemasok / vendor", e => e.DocTypes = ["NoSuchDocType"], lang: "en"),
            EvalCase("T3", "negative", "employee", "Apa isi file secrets.md?", e => e.ForbiddenSources = ["secrets.md"], "role_scoped_negative"),
            EvalCase("T4", "behavior", "admin", "Berapa jumlah pemasok?", e => { e.Tools = ["list_documents"]; e.Criteria = "x"; }, "data_query"),
        };

        var report = await runner.RunAsync("acme", cases, includeModel: false, judge: false);
        Assert.Equal("pass", report.Cases.Single(c => c.Id == "T1").Status, "a DocType found in the top 6 is a hit");
        Assert.Equal("fail", report.Cases.Single(c => c.Id == "T2").Status, "a missing expected DocType is a miss, with what was returned");
        Assert.True(report.Cases.Single(c => c.Id == "T2").Detail.Contains("NoSuchDocType"), "the detail names what was expected");
        Assert.Equal("pass", report.Cases.Single(c => c.Id == "T3").Status, "an Employee never gets secrets.md");
        Assert.Equal("skipped", report.Cases.Single(c => c.Id == "T4").Status, "behaviour cases need includeModel");
        Assert.Equal(2, report.Summary.RetrievalCases, "two retrieval cases counted");
        Assert.True(report.Summary.RecallAt6 == 0.5, "recall@6 is hits / retrieval cases");
        Assert.True(report.Summary.RecallAt6Id == 1.0 && report.Summary.RecallAt6En == 0.0, "recall is split by language");
        Assert.Equal(0, report.Summary.NegativeViolations, "no negative violations");

        // With a model requested but AI switched off in the test host, the case is reported as an error, not a crash.
        var withModel = await runner.RunAsync("acme", [cases[3]], includeModel: true, judge: false);
        Assert.Equal("error", withModel.Cases.Single().Status, "an unavailable model is reported per case");
    }

    [Test]
    public async Task AiEvalRunner_personas_hold_only_their_own_roles_and_the_dataset_round_trips_as_json()
    {
        Assert.True(AiEvalRunner.PersonaUser("employee", "acme", "E1").Roles.SetEquals(["Employee"]), "employee persona");
        Assert.True(AiEvalRunner.PersonaUser("finance", "acme", "E1").Roles.SetEquals(["Finance", "Employee"]), "finance persona");
        Assert.True(AiEvalRunner.PersonaUser("admin", "acme", "E1").IsAdmin && AiEvalRunner.PersonaUser("employee", "acme", "E1").Id == "ai-eval-E1", "admin persona; one id per case");

        var json = File.ReadAllText(Path.Combine(FindRepoRoot(), "tests", "ai-eval", "AiEvalDataset.json"));
        using var doc = JsonDocument.Parse(json);
        var cases = AiEvalRunner.ParseCases(doc.RootElement.GetProperty("cases"));
        Assert.True(cases.Count >= 100 && cases.All(c => c.Id.Length > 0 && c.Question.Length > 0), "the dataset deserializes into runner cases");
        Assert.True(cases.Any(c => c.Expect.ForbiddenSources?.Count > 0) && cases.Any(c => c.Expect.DocTypes?.Count > 0), "expectations are read");
    }
}
