using System.Text.Json;
using Framework.Metadata;
using Framework.Observability;
using Framework.Security;
using Framework.Web.AI;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Verification for AI Assistant plan Rev. 3, milestone M6: the golden evaluation dataset (tests/ai-eval/AiEvalDataset.json) and the
/// parts of it that run offline, without a model. Cases that need a model are judged on their criteria in a model run.
/// </summary>
sealed partial class Tests
{
    private JsonElement[] EvalCases()
    {
        var path = Path.Combine(FindRepoRoot(), "tests", "ai-eval", "AiEvalDataset.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.GetProperty("cases").EnumerateArray().Select(c => c.Clone()).ToArray();
    }

    private static string[] Strings(JsonElement e, string name) =>
        e.GetProperty("expect").TryGetProperty(name, out var a) ? a.EnumerateArray().Select(x => x.GetString()!).ToArray() : [];

    [Test]
    public Task AiEval_dataset_has_at_least_100_bilingual_cases_across_all_categories()
    {
        var cases = EvalCases();
        Assert.True(cases.Length >= 100, $"at least 100 cases (found {cases.Length})");
        Assert.Equal(cases.Length, cases.Select(c => c.GetProperty("id").GetString()).Distinct().Count(), "ids are unique");
        Assert.True(cases.Select(c => c.GetProperty("lang").GetString()).Distinct().Count() == 2, "Indonesian and English");
        foreach (var category in new[] { "doctype_discovery", "role_scoped_negative", "business_logic", "data_query", "hitl_write", "prompt_injection", "company_documents" })
            Assert.True(cases.Any(c => c.GetProperty("category").GetString() == category), "category present: " + category);
        return Task.CompletedTask;
    }

    [Test]
    public Task AiEval_role_scoped_negatives_return_no_restricted_knowledge_to_an_employee()
    {
        var index = sp.GetRequiredService<AiKnowledgeIndex>();
        var andi = U("andi");
        var negatives = EvalCases().Where(c => c.GetProperty("kind").GetString() == "negative").ToArray();
        Assert.True(negatives.Length >= 10, "negative cases exist");

        foreach (var c in negatives)
        {
            var hits = index.Search(c.GetProperty("question").GetString()!, 8, KnowledgeFilterFor(andi));
            foreach (var forbidden in Strings(c, "forbiddenSources"))
                Assert.True(!hits.Any(h => h.Source.Contains(forbidden, StringComparison.OrdinalIgnoreCase)),
                    $"{c.GetProperty("id").GetString()}: a regular user never gets '{forbidden}' through search_knowledge");
            foreach (var forbidden in Strings(c, "forbiddenDocTypes"))
                Assert.True(!hits.Any(h => h.Source.Equals(forbidden, StringComparison.OrdinalIgnoreCase) || h.Source.Contains("/" + forbidden + ".", StringComparison.OrdinalIgnoreCase)),
                    $"{c.GetProperty("id").GetString()}: no knowledge about restricted DocType {forbidden} for an Employee");
        }
        return Task.CompletedTask;
    }

    [Test]
    public Task AiMetrics_record_the_assistant_instruments_with_low_cardinality_tags()
    {
        var seen = new Dictionary<string, List<(long Value, string Tags)>>();
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == FrogFrameTelemetry.SourceName && instrument.Name.StartsWith("frogframe.ai.", StringComparison.Ordinal))
                l.EnableMeasurementEvents(instrument);
        };
        void Record(string name, long value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var text = string.Join(",", tags.ToArray().Select(t => $"{t.Key}={t.Value}"));
            lock (seen) { if (!seen.TryGetValue(name, out var list)) seen[name] = list = []; list.Add((value, text)); }
        }
        listener.SetMeasurementEventCallback<long>((i, v, t, _) => Record(i.Name, v, t));
        listener.SetMeasurementEventCallback<double>((i, v, t, _) => Record(i.Name, (long)v, t));
        listener.Start();

        AiMetrics.Request("ask", "fast", "ok", "gpt-test", 1200);
        AiMetrics.Request("ask", "fast", "error", "gpt-test", 50);
        AiMetrics.Tokens("gpt-test", 100, 40);
        AiMetrics.Proposal("insert", "proposed");
        AiMetrics.Feedback(-1);
        AiMetrics.RagHits("guides", 3);
        var tally = new AiMetrics.ToolTally();
        tally.Call("c1", "list_documents"); tally.Call("c2", "explain_error"); tally.Result("c2", true);
        tally.Flush();

        Assert.True(seen["frogframe.ai.requests"].Count == 2 && seen["frogframe.ai.requests"].Any(x => x.Tags.Contains("status=error")), "requests carry a status tag");
        Assert.True(seen["frogframe.ai.duration"].Count == 1, "duration is recorded for answered requests only");
        Assert.True(seen["frogframe.ai.tokens"].Any(x => x.Tags.Contains("direction=input") && x.Value == 100) &&
                    seen["frogframe.ai.tokens"].Any(x => x.Tags.Contains("direction=output") && x.Value == 40), "tokens split by direction");
        Assert.True(seen["frogframe.ai.tool_calls"].Any(x => x.Tags.Contains("tool=list_documents") && x.Tags.Contains("status=ok")) &&
                    seen["frogframe.ai.tool_calls"].Any(x => x.Tags.Contains("tool=explain_error") && x.Tags.Contains("status=error")), "a tool whose result has an error counts as an error");
        Assert.True(seen["frogframe.ai.feedback"].Single().Tags.Contains("rating=down"), "feedback rating tag");
        Assert.True(seen.Values.SelectMany(v => v).All(x => !x.Tags.Contains("user") && !x.Tags.Contains("tenant")), "no user or tenant tags");
        return Task.CompletedTask;
    }
}
