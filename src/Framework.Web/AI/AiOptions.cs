using Microsoft.Extensions.Configuration;

namespace Framework.Web.AI;

/// <summary>
/// Configuration section <c>AI</c>. The AI designer is off unless <see cref="Enabled"/> is true and an endpoint and
/// deployment are set.
/// </summary>
/// <example>
/// "AI": {
///   "Enabled": true,
///   "Provider": "AzureOpenAI",
///   "Endpoint": "https://my-resource.openai.azure.com/openai/v1/",
///   "Deployment": "gpt-5-mini",
///   "Auth": "ManagedIdentity"
/// }
/// </example>
public sealed class AiOptions
{
    public const string SectionName = "AI";

    public bool Enabled { get; set; }

    /// <summary>Only "AzureOpenAI" is implemented (Azure OpenAI in Microsoft Foundry, OpenAI-compatible v1 endpoint).</summary>
    public string Provider { get; set; } = "AzureOpenAI";

    /// <summary>Azure OpenAI v1 endpoint, e.g. <c>https://&lt;resource&gt;.openai.azure.com/openai/v1/</c>.</summary>
    public string? Endpoint { get; set; }

    /// <summary>Deployment name created in Microsoft Foundry (not necessarily the model name).</summary>
    public string? Deployment { get; set; }

    /// <summary>Optional second deployment for authoring and long reasoning (<see cref="AiModelSlot.Heavy"/>). Empty = use <see cref="Deployment"/>.</summary>
    public string? HeavyDeployment { get; set; }

    /// <summary>
    /// "ManagedIdentity" (production; optional <see cref="ManagedIdentityClientId"/> for a user-assigned identity),
    /// "DefaultCredential" (development: Azure CLI / Visual Studio sign-in), or "ApiKey".
    /// </summary>
    public string Auth { get; set; } = "ManagedIdentity";

    public string? ManagedIdentityClientId { get; set; }

    /// <summary>Only for Auth = "ApiKey". Keep it in a secret store or environment variable (AI__ApiKey), not in appsettings.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Entra ID token scope for the Azure OpenAI v1 endpoint.</summary>
    public string TokenScope { get; set; } = "https://ai.azure.com/.default";

    /// <summary>Maximum tool calls (list/validate) the model may make in one attempt.</summary>
    public int MaxToolCalls { get; set; } = 8;

    /// <summary>Attempts including repairs: the server re-validates every answer and sends errors back.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Overall time limit for one request (all attempts).</summary>
    public int TimeoutSeconds { get; set; } = 90;

    /// <summary>Maximum length of the user's description.</summary>
    public int MaxPromptChars { get; set; } = 4000;

    /// <summary>Requests per user per hour.</summary>
    public int RequestsPerUserPerHour { get; set; } = 30;

    /// <summary>Maximum user turns allowed in one assistant conversation.</summary>
    public int MaxConversationTurns { get; set; } = 12;

    /// <summary>Estimated tokens of history above which older turns are compacted (tool results first, then a summary).</summary>
    public int CompactAtTokens { get; set; } = 24_000;

    /// <summary>Most recent messages that are never compacted.</summary>
    public int KeepRecentMessages { get; set; } = 6;

    /// <summary>Days a saved chat is kept after its last message. 0 = until the user deletes it.</summary>
    public int RetentionDays { get; set; } = 90;

    /// <summary>
    /// Semantic search over company documents (plan M7). Off by default: lexical search is used until this is on AND
    /// <see cref="EmbeddingDeployment"/> is set AND pgvector is installed (migration 054 / deploy/sql/enable-pgvector.sql).
    /// </summary>
    public bool RagEnabled { get; set; }

    /// <summary>Embedding deployment in Microsoft Foundry. Changing it re-embeds in the background while search keeps working.</summary>
    public string? EmbeddingDeployment { get; set; }

    /// <summary>Vector size, sent explicitly so Matryoshka models return exactly this many numbers. The database column is vector(1536).</summary>
    public int EmbeddingDimensions { get; set; } = 1536;

    /// <summary>Passages returned by a document search before the per-user access check.</summary>
    public int RagTopK { get; set; } = 6;

    /// <summary>Characters per indexed chunk (overlap is 200). Changing it takes effect when documents are re-indexed.</summary>
    public int RagChunkSizeChars { get; set; } = 1400;

    /// <summary>Daily token budgets (<c>AI:Quota:*</c>). 0 = unlimited.</summary>
    public AiQuotaOptions Quota { get; set; } = new();

    public static AiOptions From(IConfiguration? configuration)
    {
        var options = new AiOptions();
        configuration?.GetSection(SectionName).Bind(options);
        return options;
    }
}

/// <summary>Daily token budgets for the assistant, enforced before each model call (plan Rule 4.9).</summary>
/// <summary>Identifies an embedding model in the database: deployment and size, so a change of either starts a fresh set of vectors.</summary>
public static class AiEmbeddingModel
{
    public static string Id(AiOptions o) => $"{o.EmbeddingDeployment}:{o.EmbeddingDimensions}";
    public static bool Configured(AiOptions o) => o.RagEnabled && !string.IsNullOrWhiteSpace(o.EmbeddingDeployment) && o.EmbeddingDimensions is > 0 and <= 2000;
}

public sealed class AiQuotaOptions
{
    /// <summary>Total input + output tokens all users of one tenant may use per day. 0 = unlimited.</summary>
    public long TenantTokensPerDay { get; set; }

    /// <summary>Total input + output tokens one user may use per day. 0 = unlimited.</summary>
    public long UserTokensPerDay { get; set; }
}

/// <summary>Whether the AI designer may be used right now. Read on every request so configuration reloads apply.</summary>
public interface IAiSwitch
{
    bool IsEnabled { get; }

    /// <summary>Why it is off (shown to System Managers), or null when enabled.</summary>
    string? DisabledReason { get; }
}

public sealed class ConfigurationAiSwitch(IConfiguration? configuration) : IAiSwitch
{
    public bool IsEnabled => DisabledReason is null;

    public string? DisabledReason
    {
        get
        {
            var o = AiOptions.From(configuration);
            if (!o.Enabled) return "AI is switched off (AI:Enabled = false).";
            if (!string.Equals(o.Provider, "AzureOpenAI", StringComparison.OrdinalIgnoreCase)) return $"AI provider '{o.Provider}' is not supported.";
            if (string.IsNullOrWhiteSpace(o.Endpoint) || string.IsNullOrWhiteSpace(o.Deployment)) return "AI:Endpoint and AI:Deployment must be set.";
            if (string.Equals(o.Auth, "ApiKey", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(o.ApiKey)) return "AI:ApiKey must be set when AI:Auth = ApiKey.";
            return null;
        }
    }
}
