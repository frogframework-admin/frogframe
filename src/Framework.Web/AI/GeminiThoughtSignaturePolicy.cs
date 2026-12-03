using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Framework.Web.AI;

/// <summary>
/// Gemini 3.x models on the OpenAI-compatible endpoint require every assistant tool call sent back in the
/// conversation to carry its <c>extra_content.google.thought_signature</c>. The OpenAI .NET SDK drops that
/// field, which makes the second request of a tool-calling loop fail with 400 INVALID_ARGUMENT.
/// This policy remembers signatures returned by the model (keyed by tool call id) and re-attaches them to
/// outgoing requests; when a signature is unknown it uses Google's documented validator-skip value.
/// </summary>
public sealed class GeminiThoughtSignaturePolicy : PipelinePolicy
{
    /// <summary>Documented placeholder that tells Gemini to skip signature validation.</summary>
    public const string SkipValidatorSignature = "skip_thought_signature_validator";

    private const int MaxRemembered = 2000;
    private readonly ConcurrentDictionary<string, string> _signatures = new(StringComparer.Ordinal);

    /// <summary>True when the endpoint is Google's Generative Language API.</summary>
    public static bool AppliesTo(string? endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
        && uri.Host.EndsWith("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase);

    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        RewriteRequest(message);
        ProcessNext(message, pipeline, currentIndex);
        CaptureResponse(message);
    }

    public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        RewriteRequest(message);
        await ProcessNextAsync(message, pipeline, currentIndex).ConfigureAwait(false);
        CaptureResponse(message);
    }

    /// <summary>Adds the thought signature to assistant tool calls in the request body. Returns the new body, or null when unchanged.</summary>
    public string? AddSignatures(string requestJson)
    {
        if (JsonNode.Parse(requestJson) is not JsonObject root || root["messages"] is not JsonArray messages) return null;
        var changed = false;
        foreach (var msg in messages.OfType<JsonObject>())
        {
            if (msg["role"]?.GetValue<string>() != "assistant" || msg["tool_calls"] is not JsonArray calls) continue;
            foreach (var call in calls.OfType<JsonObject>())
            {
                if (call["extra_content"]?["google"]?["thought_signature"] is not null) continue;
                var id = call["id"]?.GetValue<string>();
                var signature = id is not null && _signatures.TryGetValue(id, out var s) ? s : SkipValidatorSignature;
                call["extra_content"] = new JsonObject { ["google"] = new JsonObject { ["thought_signature"] = signature } };
                changed = true;
            }
        }
        return changed ? root.ToJsonString() : null;
    }

    /// <summary>Remembers thought signatures attached to tool calls in a chat completion response.</summary>
    public void RememberSignatures(string responseJson)
    {
        if (JsonNode.Parse(responseJson) is not JsonObject root || root["choices"] is not JsonArray choices) return;
        foreach (var choice in choices.OfType<JsonObject>())
        {
            if (choice["message"]?["tool_calls"] is not JsonArray calls) continue;
            foreach (var call in calls.OfType<JsonObject>())
            {
                var id = call["id"]?.GetValue<string>();
                var signature = call["extra_content"]?["google"]?["thought_signature"]?.GetValue<string>();
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(signature)) continue;
                if (_signatures.Count >= MaxRemembered) _signatures.Clear();
                _signatures[id] = signature;
            }
        }
    }

    private void RewriteRequest(PipelineMessage message)
    {
        if (message.Request.Content is not { } content) return;
        try
        {
            using var buffer = new MemoryStream();
            content.WriteTo(buffer);
            var body = System.Text.Encoding.UTF8.GetString(buffer.ToArray());
            if (!body.Contains("\"tool_calls\"", StringComparison.Ordinal)) return;
            if (AddSignatures(body) is { } updated)
                message.Request.Content = BinaryContent.Create(BinaryData.FromString(updated));
        }
        catch (System.Text.Json.JsonException)
        {
            // Not a JSON chat request; send unchanged.
        }
    }

    private void CaptureResponse(PipelineMessage message)
    {
        try
        {
            if (message.Response is not { IsError: false } response) return;
            var body = response.Content.ToString();
            if (body.Contains("thought_signature", StringComparison.Ordinal) && body.Contains("\"tool_calls\"", StringComparison.Ordinal))
                RememberSignatures(body);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            // Streaming or non-JSON response; nothing to remember.
        }
    }
}
