using System.Globalization;
using System.Text;
using Framework.Metadata;

namespace Framework.Mining;

/// <summary>One event of an event log: a case (document) reached an activity at a time.</summary>
public sealed record MiningEvent(string CaseId, string Activity, DateTimeOffset At, string? Actor = null);

/// <summary>Durations of a set of cases or waits, in hours.</summary>
public sealed record DurationStats(int Count, double Average, double Median, double P90, double Min, double Max)
{
    public static readonly DurationStats Empty = new(0, 0, 0, 0, 0, 0);

    public static DurationStats Of(IEnumerable<double> hours)
    {
        var v = hours.Order().ToList();
        if (v.Count == 0) return Empty;
        return new(v.Count, v.Average(), Percentile(v, 0.5), Percentile(v, 0.9), v[0], v[^1]);
    }

    /// <summary>Linear interpolation between closest ranks (same as Excel PERCENTILE.INC).</summary>
    public static double Percentile(IReadOnlyList<double> sorted, double p)
    {
        if (sorted.Count == 0) return 0;
        var rank = p * (sorted.Count - 1);
        var lo = (int)Math.Floor(rank); var hi = (int)Math.Ceiling(rank);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (rank - lo);
    }
}

public sealed record MiningActivity(string Name, int Events, int Cases, bool IsStart, bool IsEnd);

/// <summary>A directly-follows relation: <paramref name="From"/> was immediately followed by <paramref name="To"/> in a case.</summary>
public sealed record MiningTransition(string From, string To, int Count, int Cases, DurationStats Wait);

public sealed record MiningVariant(int Rank, IReadOnlyList<string> Activities, int Cases, double Share, DurationStats Throughput, IReadOnlyList<string> SampleCases);

public sealed record MiningRework(string Activity, int Cases, int Repeats);

public sealed record MiningCase(string CaseId, IReadOnlyList<MiningEvent> Events)
{
    public DateTimeOffset Start => Events[0].At;
    public DateTimeOffset End => Events[^1].At;
    public double Hours => (End - Start).TotalHours;
    public string VariantKey => string.Join("\u001f", Events.Select(e => e.Activity));
}

/// <summary>Result of <see cref="ProcessMining.Analyze"/>.</summary>
public sealed record MiningResult(
    int CaseCount, int EventCount, int CompletedCases,
    DurationStats Throughput, DurationStats CompletedThroughput,
    IReadOnlyList<MiningActivity> Activities, IReadOnlyList<MiningTransition> Transitions,
    IReadOnlyList<MiningVariant> Variants, IReadOnlyList<MiningRework> Rework, int ReworkCases,
    IReadOnlyList<MiningCase> Cases, DateTimeOffset? From, DateTimeOffset? To)
{
    /// <summary>Transitions ranked as bottlenecks: total waiting time (median wait × occurrences), longest first.</summary>
    public IReadOnlyList<MiningTransition> Bottlenecks(int take = 10) =>
        Transitions.Where(t => t.Wait.Count > 0 && t.Wait.Median > 0)
            .OrderByDescending(t => t.Wait.Median * t.Count).ThenByDescending(t => t.Wait.Median).Take(take).ToList();
}

/// <summary>Conformance of the cases with a process model (directly-follows rules derived from the model).</summary>
public sealed record ConformanceResult(
    int Cases, int ConformingCases, double Fitness,
    IReadOnlyList<ConformanceDeviation> Deviations,
    IReadOnlyList<string> UnmodeledActivities,
    IReadOnlyList<ProcessNodeDef> UnobservedSteps,
    IReadOnlyDictionary<string, string> StepActivities,
    IReadOnlySet<(string From, string To)> Allowed,
    IReadOnlySet<string> AllowedStarts,
    IReadOnlySet<string> AllowedEnds);

/// <summary>
/// A kind of deviation and where: an unexpected start, an unexpected step from <paramref name="From"/> to
/// <paramref name="To"/>, or an unexpected end. <paramref name="Cases"/> cases show it.
/// </summary>
public sealed record ConformanceDeviation(string Kind, string? From, string? To, int Cases, IReadOnlyList<string> SampleCases);

/// <summary>
/// Process mining on an event log: cases and variants, activity frequencies, the directly-follows graph with waiting
/// times (bottlenecks), throughput times, rework, and conformance with a process model. Pure functions.
/// </summary>
public static class ProcessMining
{
    public const string DeviationStart = "Unexpected start";
    public const string DeviationStep = "Unexpected step";
    public const string DeviationEnd = "Unexpected end";

    /// <summary>
    /// Analyzes an event log. Events are grouped by case and ordered by time (stable for equal times).
    /// A case is completed when its last activity is one of <paramref name="endActivities"/> (when given).
    /// </summary>
    public static MiningResult Analyze(IEnumerable<MiningEvent> events, IReadOnlyCollection<string>? endActivities = null, int maxVariants = 50)
    {
        var cases = events.Where(e => !string.IsNullOrWhiteSpace(e.CaseId) && !string.IsNullOrWhiteSpace(e.Activity))
            .Select((e, i) => (e, i))
            .GroupBy(x => x.e.CaseId, StringComparer.Ordinal)
            .Select(g => new MiningCase(g.Key, g.OrderBy(x => x.e.At).ThenBy(x => x.i).Select(x => x.e).ToList()))
            .OrderBy(c => c.Start).ThenBy(c => c.CaseId, StringComparer.Ordinal).ToList();

        var ends = endActivities is { Count: > 0 } ? new HashSet<string>(endActivities, StringComparer.Ordinal) : null;
        var completed = ends is null ? cases : cases.Where(c => ends.Contains(c.Events[^1].Activity)).ToList();

        var activities = cases.SelectMany(c => c.Events.Select(e => (c.CaseId, e.Activity)))
            .GroupBy(x => x.Activity, StringComparer.Ordinal)
            .Select(g => new MiningActivity(g.Key, g.Count(), g.Select(x => x.CaseId).Distinct().Count(),
                cases.Any(c => c.Events[0].Activity == g.Key), cases.Any(c => c.Events[^1].Activity == g.Key)))
            .OrderByDescending(a => a.Events).ThenBy(a => a.Name, StringComparer.Ordinal).ToList();

        var pairs = new Dictionary<(string, string), (int Count, HashSet<string> Cases, List<double> Waits)>();
        foreach (var c in cases)
            for (var i = 0; i + 1 < c.Events.Count; i++)
            {
                var key = (c.Events[i].Activity, c.Events[i + 1].Activity);
                if (!pairs.TryGetValue(key, out var v)) pairs[key] = v = (0, new HashSet<string>(StringComparer.Ordinal), []);
                v.Cases.Add(c.CaseId);
                v.Waits.Add((c.Events[i + 1].At - c.Events[i].At).TotalHours);
                pairs[key] = (v.Count + 1, v.Cases, v.Waits);
            }
        var transitions = pairs.Select(kv => new MiningTransition(kv.Key.Item1, kv.Key.Item2, kv.Value.Count, kv.Value.Cases.Count, DurationStats.Of(kv.Value.Waits)))
            .OrderByDescending(t => t.Count).ThenBy(t => t.From, StringComparer.Ordinal).ThenBy(t => t.To, StringComparer.Ordinal).ToList();

        var variants = cases.GroupBy(c => c.VariantKey, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Take(maxVariants)
            .Select((g, i) => new MiningVariant(i + 1, g.First().Events.Select(e => e.Activity).ToList(), g.Count(),
                cases.Count == 0 ? 0 : (double)g.Count() / cases.Count, DurationStats.Of(g.Select(c => c.Hours)),
                g.Take(5).Select(c => c.CaseId).ToList()))
            .ToList();

        var rework = cases.SelectMany(c => c.Events.GroupBy(e => e.Activity, StringComparer.Ordinal).Where(g => g.Count() > 1)
                .Select(g => (c.CaseId, Activity: g.Key, Repeats: g.Count() - 1)))
            .GroupBy(x => x.Activity, StringComparer.Ordinal)
            .Select(g => new MiningRework(g.Key, g.Select(x => x.CaseId).Distinct().Count(), g.Sum(x => x.Repeats)))
            .OrderByDescending(r => r.Cases).ThenBy(r => r.Activity, StringComparer.Ordinal).ToList();
        var reworkCases = cases.Count(c => c.Events.Select(e => e.Activity).Distinct(StringComparer.Ordinal).Count() < c.Events.Count);

        return new MiningResult(cases.Count, cases.Sum(c => c.Events.Count), completed.Count,
            DurationStats.Of(cases.Select(c => c.Hours)), DurationStats.Of(completed.Select(c => c.Hours)),
            activities, transitions, variants, rework, reworkCases, cases,
            cases.Count == 0 ? null : cases.Min(c => c.Start), cases.Count == 0 ? null : cases.Max(c => c.End));
    }

    /// <summary>
    /// Model steps mapped to log activities: step id → activity, for nodes whose <see cref="ProcessNodeDef.Activity"/>
    /// is set and whose DocType is <paramref name="docType"/> (or empty, meaning the analyzed DocType).
    /// </summary>
    public static IReadOnlyDictionary<string, string> MappedSteps(ProcessDef model, string docType) =>
        model.Nodes.Where(n => !string.IsNullOrWhiteSpace(n.Activity)
                && (string.IsNullOrWhiteSpace(n.DocType) || string.Equals(n.DocType, docType, StringComparison.Ordinal)))
            .ToDictionary(n => n.Id, n => n.Activity!.Trim(), StringComparer.Ordinal);

    /// <summary>
    /// Directly-follows rules of a model over its mapped steps: activity A may be followed by B when the model leads
    /// from A's step to B's step through unmapped nodes only (events, gateways, steps without an activity). Starts:
    /// mapped steps reachable that way from a start event; ends: mapped steps that can reach an end event that way.
    /// A mapped step may also repeat itself when the model loops back to it.
    /// </summary>
    public static (IReadOnlySet<(string, string)> Allowed, IReadOnlySet<string> Starts, IReadOnlySet<string> Ends) ModelRules(
        ProcessDef model, IReadOnlyDictionary<string, string> mapped)
    {
        var next = model.Flows.GroupBy(f => f.From, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(f => f.To).ToList(), StringComparer.Ordinal);
        var kinds = model.Nodes.GroupBy(n => n.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Kind, StringComparer.Ordinal);

        // Mapped steps (and whether an end event) reachable from a node through unmapped nodes only.
        (HashSet<string> Steps, bool End) Reach(string from)
        {
            var steps = new HashSet<string>(StringComparer.Ordinal);
            var end = false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>(next.GetValueOrDefault(from) ?? []);
            while (queue.Count > 0)
            {
                var id = queue.Dequeue();
                if (!seen.Add(id)) continue;
                if (mapped.ContainsKey(id)) { steps.Add(id); continue; }
                if (kinds.GetValueOrDefault(id) == ProcessKinds.End) end = true;
                foreach (var n in next.GetValueOrDefault(id) ?? []) queue.Enqueue(n);
            }
            return (steps, end);
        }

        var allowed = new HashSet<(string, string)>();
        var ends = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (step, activity) in mapped)
        {
            var (targets, end) = Reach(step);
            foreach (var t in targets) allowed.Add((activity, mapped[t]));
            if (end || targets.Count == 0) ends.Add(activity);
        }
        var starts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in model.Nodes.Where(n => n.Kind == ProcessKinds.Start))
            foreach (var t in Reach(s.Id).Steps) starts.Add(mapped[t]);
        return (allowed, starts, ends);
    }

    /// <summary>
    /// Replays every case on the model's directly-follows rules. A case conforms when it starts with an allowed
    /// start, every step follows an allowed one, and (for <paramref name="requireEnd"/>) it ends with an allowed end.
    /// Events of activities the model does not map are deviations too (unexpected steps around them).
    /// </summary>
    public static ConformanceResult Conformance(MiningResult log, ProcessDef model, string docType, bool requireEnd = false)
    {
        var mapped = MappedSteps(model, docType);
        var (allowed, starts, ends) = ModelRules(model, mapped);
        var modeled = mapped.Values.ToHashSet(StringComparer.Ordinal);
        var deviations = new Dictionary<(string Kind, string? From, string? To), List<string>>();
        var conforming = 0;
        void Add(string kind, string? from, string? to, string caseId)
        {
            if (!deviations.TryGetValue((kind, from, to), out var list)) deviations[(kind, from, to)] = list = [];
            if (!list.Contains(caseId)) list.Add(caseId);
        }
        foreach (var c in log.Cases)
        {
            var ok = true;
            var acts = c.Events.Select(e => e.Activity).ToList();
            if (!starts.Contains(acts[0])) { Add(DeviationStart, null, acts[0], c.CaseId); ok = false; }
            for (var i = 0; i + 1 < acts.Count; i++)
                if (!allowed.Contains((acts[i], acts[i + 1]))) { Add(DeviationStep, acts[i], acts[i + 1], c.CaseId); ok = false; }
            if (requireEnd && !ends.Contains(acts[^1])) { Add(DeviationEnd, acts[^1], null, c.CaseId); ok = false; }
            if (ok) conforming++;
        }
        var observed = log.Activities.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        return new ConformanceResult(
            log.CaseCount, conforming, log.CaseCount == 0 ? 0 : (double)conforming / log.CaseCount,
            deviations.Select(kv => new ConformanceDeviation(kv.Key.Kind, kv.Key.From, kv.Key.To, kv.Value.Count, kv.Value.Take(5).ToList()))
                .OrderByDescending(d => d.Cases).ThenBy(d => d.Kind, StringComparer.Ordinal).ToList(),
            log.Activities.Select(a => a.Name).Where(a => !modeled.Contains(a)).ToList(),
            model.Nodes.Where(n => mapped.TryGetValue(n.Id, out var a) && !observed.Contains(a)).ToList(),
            mapped, allowed, starts, ends);
    }

    /// <summary>
    /// Columns of the directly-follows map: longest path from the start activities, back edges ignored, so the map
    /// reads left to right. Rows within a column follow the order of first appearance.
    /// </summary>
    public static IReadOnlyDictionary<string, (int Column, int Row)> MapLayout(MiningResult r)
    {
        var names = r.Activities.Select(a => a.Name).ToList();
        var edges = r.Transitions.Where(t => t.From != t.To).ToList();
        var dag = new HashSet<(string, string)>();
        var color = new Dictionary<string, int>(StringComparer.Ordinal);
        void Dfs(string n)
        {
            color[n] = 1;
            foreach (var t in edges.Where(t => t.From == n).OrderByDescending(t => t.Count))
            {
                var c = color.GetValueOrDefault(t.To);
                if (c == 1) continue;
                dag.Add((t.From, t.To));
                if (c == 0) Dfs(t.To);
            }
            color[n] = 2;
        }
        foreach (var a in r.Activities.Where(a => a.IsStart).OrderByDescending(a => a.Events)) if (!color.ContainsKey(a.Name)) Dfs(a.Name);
        foreach (var n in names) if (!color.ContainsKey(n)) Dfs(n);
        var level = new Dictionary<string, int>(StringComparer.Ordinal);
        int Level(string n) => level.TryGetValue(n, out var v) ? v
            : level[n] = dag.Where(e => e.Item2 == n).Select(e => Level(e.Item1) + 1).DefaultIfEmpty(0).Max();
        var firstSeen = new Dictionary<string, int>(StringComparer.Ordinal);
        var k = 0;
        foreach (var c in r.Cases) foreach (var e in c.Events) if (!firstSeen.ContainsKey(e.Activity)) firstSeen[e.Activity] = k++;
        var result = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        foreach (var col in names.GroupBy(Level))
        {
            var row = 0;
            foreach (var n in col.OrderBy(n => firstSeen.GetValueOrDefault(n, int.MaxValue))) result[n] = (col.Key, row++);
        }
        return result;
    }

    /// <summary>The event log as CSV (case, activity, timestamp in UTC ISO 8601, resource), for other mining tools.</summary>
    public static string ToCsv(MiningResult r, bool includeActor = false)
    {
        var sb = new StringBuilder(includeActor ? "case_id,activity,timestamp,resource\n" : "case_id,activity,timestamp\n");
        foreach (var c in r.Cases)
            foreach (var e in c.Events)
            {
                sb.Append(Csv(c.CaseId)).Append(',').Append(Csv(e.Activity)).Append(',')
                  .Append(e.At.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
                if (includeActor) sb.Append(',').Append(Csv(e.Actor ?? ""));
                sb.Append('\n');
            }
        return sb.ToString();
    }

    /// <summary>Human duration: "45 min", "6.5 h", "3.2 d".</summary>
    public static string FormatHours(double hours) =>
        hours < 1 ? $"{Math.Round(hours * 60).ToString(CultureInfo.InvariantCulture)} min"
        : hours < 48 ? $"{Math.Round(hours, 1).ToString("0.#", CultureInfo.InvariantCulture)} h"
        : $"{Math.Round(hours / 24, 1).ToString("0.#", CultureInfo.InvariantCulture)} d";

    private static string Csv(string s) =>
        s.IndexOfAny([',', '"', '\n', '\r']) >= 0 || s.StartsWith('=') || s.StartsWith('+') || s.StartsWith('-') || s.StartsWith('@')
            ? "\"" + (s.StartsWith('=') || s.StartsWith('+') || s.StartsWith('-') || s.StartsWith('@') ? "'" : "") + s.Replace("\"", "\"\"") + "\""
            : s;
}
