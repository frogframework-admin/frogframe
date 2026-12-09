using System.Diagnostics;

namespace Framework.Observability;

/// <summary>Small helpers that keep the assistant's metric tags consistent (see <see cref="FrogFrameTelemetry"/>).</summary>
public static class AiMetrics
{
    public static void Request(string feature, string slot, string status, string? model, double ms)
    {
        FrogFrameTelemetry.AiRequests.Add(1,
            new KeyValuePair<string, object?>("feature", feature), new("slot", slot), new("status", status));
        if (status == "ok")
            FrogFrameTelemetry.AiDuration.Record(ms, new KeyValuePair<string, object?>("feature", feature), new("model", model ?? "unknown"));
    }

    public static void Tokens(string? model, long input, long output)
    {
        var m = model ?? "unknown";
        if (input > 0) FrogFrameTelemetry.AiTokens.Add(input, new KeyValuePair<string, object?>("direction", "input"), new("model", m));
        if (output > 0) FrogFrameTelemetry.AiTokens.Add(output, new KeyValuePair<string, object?>("direction", "output"), new("model", m));
    }

    public static void ToolCall(string? tool, bool ok) =>
        FrogFrameTelemetry.AiToolCalls.Add(1,
            new KeyValuePair<string, object?>("tool", string.IsNullOrEmpty(tool) ? "unknown" : tool), new("source", "builtin"), new("status", ok ? "ok" : "error"));

    public static void Proposal(string kind, string outcome) =>
        FrogFrameTelemetry.AiProposals.Add(1, new KeyValuePair<string, object?>("kind", kind), new("outcome", outcome));

    public static void RagHits(string source, int count) =>
        FrogFrameTelemetry.AiRagHits.Record(count, new KeyValuePair<string, object?>("source", source));

    public static void Feedback(int rating) =>
        FrogFrameTelemetry.AiFeedback.Add(1, new KeyValuePair<string, object?>("rating", rating > 0 ? "up" : "down"));

    /// <summary>Counts tool calls of one answer: a call is an error when its result carries an exception.</summary>
    public sealed class ToolTally
    {
        private readonly Dictionary<string, string> names = new();
        private readonly HashSet<string> failed = new();

        public void Call(string callId, string? name) => names[callId] = name ?? "unknown";
        public void Result(string callId, bool hasError) { if (hasError) failed.Add(callId); }

        public void Flush()
        {
            foreach (var (id, name) in names) ToolCall(name, !failed.Contains(id));
            names.Clear(); failed.Clear();
        }
    }
}
