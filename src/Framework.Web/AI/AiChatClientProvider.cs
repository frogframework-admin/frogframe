using System.ClientModel;
using System.ClientModel.Primitives;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using OpenAI;

namespace Framework.Web.AI;

/// <summary>Supplies the <see cref="IChatClient"/> used by the AI designer. Tests replace it with a fake.</summary>
public interface IAiChatClientProvider
{
    /// <summary>Returns the chat client, or throws <see cref="AiUnavailableException"/> when AI is off or misconfigured.</summary>
    IChatClient GetChatClient();

    /// <summary>The client for a model slot. Implementations without a second slot (such as test fakes) serve every slot with the same client.</summary>
    IChatClient GetChatClient(AiModelSlot slot) => GetChatClient();

    /// <summary>
    /// Generator for <c>AI:EmbeddingDeployment</c>, or null when none is configured (the assistant then stays lexical-only).
    /// Callers pass <c>EmbeddingGenerationOptions { Dimensions = AI:EmbeddingDimensions }</c> on every call.
    /// </summary>
    IEmbeddingGenerator<string, Embedding<float>>? GetEmbeddingGenerator() => null;
}

/// <summary><c>Fast</c> (<c>AI:Deployment</c>) serves everyday chat; <c>Heavy</c> (<c>AI:HeavyDeployment</c>, optional) serves authoring and long multi-step reasoning.</summary>
public enum AiModelSlot { Fast, Heavy }

public sealed class AiUnavailableException(string message) : Exception(message);

/// <summary>
/// Azure OpenAI in Microsoft Foundry through the OpenAI-compatible v1 endpoint
/// (<c>https://&lt;resource&gt;.openai.azure.com/openai/v1/</c>), using the official OpenAI .NET SDK and
/// Microsoft.Extensions.AI. Authentication: Managed Identity (production), DefaultAzureCredential (development) or API key.
/// The client is created on first use and rebuilt when the AI configuration changes.
/// </summary>
public sealed class AzureOpenAiChatClientProvider(IConfiguration? configuration, IAiSwitch aiSwitch, ILoggerFactory? loggerFactory = null)
    : IAiChatClientProvider
{
    private readonly object _gate = new();
    private readonly Dictionary<AiModelSlot, (string Key, IChatClient Client)> _cached = [];
    private (string Key, IEmbeddingGenerator<string, Embedding<float>> Generator)? _embedding;

    public IEmbeddingGenerator<string, Embedding<float>>? GetEmbeddingGenerator()
    {
        if (aiSwitch.DisabledReason is { } reason) throw new AiUnavailableException(reason);
        var o = AiOptions.From(configuration);
        if (string.IsNullOrWhiteSpace(o.EmbeddingDeployment)) return null;
        var key = $"{o.Endpoint}|{o.EmbeddingDeployment}|{o.EmbeddingDimensions}|{o.Auth}|{o.ManagedIdentityClientId}|{o.TokenScope}|{o.ApiKey?.GetHashCode()}";
        lock (_gate)
        {
            if (_embedding is { } e && e.Key == key) return e.Generator;
            var generator = OpenAi(o).GetEmbeddingClient(o.EmbeddingDeployment).AsIEmbeddingGenerator(o.EmbeddingDimensions);
            _embedding = (key, generator);
            return generator;
        }
    }

    public IChatClient GetChatClient() => GetChatClient(AiModelSlot.Fast);

    public IChatClient GetChatClient(AiModelSlot slot)
    {
        if (aiSwitch.DisabledReason is { } reason) throw new AiUnavailableException(reason);

        var o = AiOptions.From(configuration);
        // Heavy falls back to the fast deployment when no heavy one is configured.
        var deployment = slot == AiModelSlot.Heavy && !string.IsNullOrWhiteSpace(o.HeavyDeployment) ? o.HeavyDeployment! : o.Deployment!;
        var key = $"{o.Endpoint}|{deployment}|{o.Auth}|{o.ManagedIdentityClientId}|{o.TokenScope}|{o.MaxToolCalls}|{o.ApiKey?.GetHashCode()}";

        lock (_gate)
        {
            if (_cached.TryGetValue(slot, out var c) && c.Key == key) return c.Client;
            var client = Create(o, deployment);
            _cached[slot] = (key, client);
            return client;
        }
    }

    private IChatClient Create(AiOptions o, string deployment)
    {
        var openAi = OpenAi(o);
        // The agent reuses this FunctionInvokingChatClient instead of adding its own, so the tool-call limit applies.
        return openAi.GetChatClient(deployment)
            .AsIChatClient()
            .AsBuilder()
            .UseFunctionInvocation(loggerFactory, f =>
            {
                f.MaximumIterationsPerRequest = Math.Clamp(o.MaxToolCalls, 1, 20);
                f.AllowConcurrentInvocation = false;
                f.IncludeDetailedErrors = false;
            })
            .Build();
    }

    private OpenAIClient OpenAi(AiOptions o)
    {
        var clientOptions = new OpenAIClientOptions { Endpoint = new Uri(o.Endpoint!) };
        // Gemini 3.x requires thought signatures to be echoed back on tool calls; the OpenAI SDK drops them.
        if (GeminiThoughtSignaturePolicy.AppliesTo(o.Endpoint))
            clientOptions.AddPolicy(new GeminiThoughtSignaturePolicy(), PipelinePosition.PerCall);

#pragma warning disable OPENAI001
        OpenAIClient openAi = o.Auth.ToLowerInvariant() switch
        {
            "apikey" => new OpenAIClient(new ApiKeyCredential(o.ApiKey!), clientOptions),
            "defaultcredential" => new OpenAIClient(new BearerTokenPolicy(new DefaultAzureCredential(), o.TokenScope), clientOptions),
            "managedidentity" => new OpenAIClient(new BearerTokenPolicy(ManagedIdentity(o), o.TokenScope), clientOptions),
            _ => throw new AiUnavailableException($"AI:Auth '{o.Auth}' is not supported. Use ManagedIdentity, DefaultCredential or ApiKey."),
        };
#pragma warning restore OPENAI001
        return openAi;
    }

    private static TokenCredential ManagedIdentity(AiOptions o) =>
        string.IsNullOrWhiteSpace(o.ManagedIdentityClientId)
            ? new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned)
            : new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(o.ManagedIdentityClientId));
}
