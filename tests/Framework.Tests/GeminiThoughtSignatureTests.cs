using System.Text.Json.Nodes;
using Framework.Web.AI;

sealed partial class Tests
{
    [Test]
    public async Task GeminiThoughtSignaturePolicy_replays_captured_signatures_and_falls_back_to_skip_value()
    {
        await Task.CompletedTask;
        Assert.True(GeminiThoughtSignaturePolicy.AppliesTo("https://generativelanguage.googleapis.com/v1beta/openai"), "applies to Gemini endpoint");
        Assert.True(!GeminiThoughtSignaturePolicy.AppliesTo("https://my-resource.openai.azure.com/openai/v1/"), "does not apply to Azure OpenAI");

        var policy = new GeminiThoughtSignaturePolicy();
        policy.RememberSignatures("""
            {"choices":[{"message":{"role":"assistant","tool_calls":[
              {"id":"call_a","type":"function","function":{"name":"x","arguments":"{}"},"extra_content":{"google":{"thought_signature":"SIG-A"}}}
            ]}}]}
            """);

        var updated = policy.AddSignatures("""
            {"model":"m","messages":[
              {"role":"user","content":"hi"},
              {"role":"assistant","content":null,"tool_calls":[
                {"id":"call_a","type":"function","function":{"name":"x","arguments":"{}"}},
                {"id":"call_b","type":"function","function":{"name":"y","arguments":"{}"}}
              ]},
              {"role":"tool","tool_call_id":"call_a","content":"1"}
            ]}
            """);

        Assert.True(updated is not null, "request body is rewritten");
        var calls = JsonNode.Parse(updated!)!["messages"]![1]!["tool_calls"]!.AsArray();
        Assert.Equal("SIG-A", calls[0]!["extra_content"]!["google"]!["thought_signature"]!.GetValue<string>(), "captured signature replayed");
        Assert.Equal(GeminiThoughtSignaturePolicy.SkipValidatorSignature,
            calls[1]!["extra_content"]!["google"]!["thought_signature"]!.GetValue<string>(), "unknown call uses skip value");

        Assert.True(policy.AddSignatures("""{"messages":[{"role":"user","content":"hi"}]}""") is null, "requests without tool calls are unchanged");
    }
}
