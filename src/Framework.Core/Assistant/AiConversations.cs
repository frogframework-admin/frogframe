using System.Collections.Concurrent;
using Framework.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Framework.Assistant;

/// <summary>One saved assistant chat. Owned by (tenant, user); other users never see it.</summary>
public sealed record AiConversation(
    string Id, string TenantId, string UserId, string Title, string? Summary, int SummaryUpTo, int TurnCount,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>One stored message. <see cref="ProposalsJson"/> holds read-only summaries of the cards shown with an assistant answer;
/// the live (confirmable) proposals stay in server memory and expire, so a reloaded chat never offers a stale Apply button.</summary>
public sealed record AiStoredMessage(
    long Id, int Seq, string Role, string Content, string? PageUrl, string? ProposalsJson, int? Feedback,
    int? PromptTokens, int? OutputTokens, int? LatencyMs, DateTimeOffset CreatedAt);

public sealed record AiConversationWithMessages(AiConversation Conversation, IReadOnlyList<AiStoredMessage> Messages);

/// <summary>Persistence of assistant chats. Every method is scoped by tenant AND user: a conversation id alone grants nothing.</summary>
public interface IAiConversationStore
{
    Task<AiConversation> CreateAsync(string tenantId, string userId, string title, CancellationToken ct = default);
    Task<IReadOnlyList<AiConversation>> ListByUserAsync(string tenantId, string userId, int take, CancellationToken ct = default);
    /// <summary>The conversation with all its messages, or null when it does not exist or belongs to someone else.</summary>
    Task<AiConversationWithMessages?> GetWithMessagesAsync(string tenantId, string userId, string conversationId, CancellationToken ct = default);
    /// <summary>Appends a message and returns it with its id and sequence number; null when the conversation is not the user's.</summary>
    Task<AiStoredMessage?> AppendMessageAsync(string tenantId, string userId, string conversationId, string role, string content,
        string? pageUrl = null, string? proposalsJson = null, int? promptTokens = null, int? outputTokens = null, int? latencyMs = null, CancellationToken ct = default);
    Task<bool> UpdateSummaryAsync(string tenantId, string userId, string conversationId, string summary, int summaryUpTo, CancellationToken ct = default);
    /// <summary>Sets thumbs feedback (-1, 1, or null to clear) on an assistant message.</summary>
    Task<bool> SetFeedbackAsync(string tenantId, string userId, string conversationId, long messageId, int? feedback, CancellationToken ct = default);
    Task<bool> DeleteAsync(string tenantId, string userId, string conversationId, CancellationToken ct = default);
    Task<int> DeleteAllAsync(string tenantId, string userId, CancellationToken ct = default);
    /// <summary>Retention: removes conversations of the tenant not updated since <paramref name="cutoff"/>. Returns how many.</summary>
    Task<int> PurgeOlderThanAsync(string tenantId, DateTimeOffset cutoff, CancellationToken ct = default);
}

/// <summary>In-memory store for tests and single-node development.</summary>
public sealed class InMemoryAiConversationStore(TimeProvider? clock = null) : IAiConversationStore
{
    private sealed class Chat(AiConversation header)
    {
        public AiConversation Header = header;
        public readonly List<AiStoredMessage> Messages = [];
    }

    private readonly ConcurrentDictionary<string, Chat> chats = new(StringComparer.Ordinal);
    private long nextMessageId;
    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    private Chat? Mine(string tenantId, string userId, string id) =>
        chats.TryGetValue(id ?? "", out var chat) && chat.Header.TenantId == tenantId
        && string.Equals(chat.Header.UserId, userId, StringComparison.OrdinalIgnoreCase) ? chat : null;

    public Task<AiConversation> CreateAsync(string tenantId, string userId, string title, CancellationToken ct = default)
    {
        var now = Now;
        var header = new AiConversation("conv_" + Guid.NewGuid().ToString("N")[..16], tenantId, userId, Clip(title), null, 0, 0, now, now);
        chats[header.Id] = new Chat(header);
        return Task.FromResult(header);
    }

    public Task<IReadOnlyList<AiConversation>> ListByUserAsync(string tenantId, string userId, int take, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AiConversation>>(chats.Values
            .Where(c => c.Header.TenantId == tenantId && string.Equals(c.Header.UserId, userId, StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Header).OrderByDescending(h => h.UpdatedAt).Take(Math.Clamp(take, 1, 100)).ToList());

    public Task<AiConversationWithMessages?> GetWithMessagesAsync(string tenantId, string userId, string conversationId, CancellationToken ct = default)
    {
        var chat = Mine(tenantId, userId, conversationId);
        if (chat is null) return Task.FromResult<AiConversationWithMessages?>(null);
        lock (chat) return Task.FromResult<AiConversationWithMessages?>(new(chat.Header, chat.Messages.ToList()));
    }

    public Task<AiStoredMessage?> AppendMessageAsync(string tenantId, string userId, string conversationId, string role, string content,
        string? pageUrl = null, string? proposalsJson = null, int? promptTokens = null, int? outputTokens = null, int? latencyMs = null, CancellationToken ct = default)
    {
        var chat = Mine(tenantId, userId, conversationId);
        if (chat is null) return Task.FromResult<AiStoredMessage?>(null);
        lock (chat)
        {
            var now = Now;
            var message = new AiStoredMessage(Interlocked.Increment(ref nextMessageId), chat.Messages.Count + 1, role, content, pageUrl, proposalsJson,
                null, promptTokens, outputTokens, latencyMs, now);
            chat.Messages.Add(message);
            chat.Header = chat.Header with { UpdatedAt = now, TurnCount = chat.Messages.Count(m => m.Role == "user") };
            return Task.FromResult<AiStoredMessage?>(message);
        }
    }

    public Task<bool> UpdateSummaryAsync(string tenantId, string userId, string conversationId, string summary, int summaryUpTo, CancellationToken ct = default)
    {
        var chat = Mine(tenantId, userId, conversationId);
        if (chat is null) return Task.FromResult(false);
        lock (chat) chat.Header = chat.Header with { Summary = summary, SummaryUpTo = summaryUpTo };
        return Task.FromResult(true);
    }

    public Task<bool> SetFeedbackAsync(string tenantId, string userId, string conversationId, long messageId, int? feedback, CancellationToken ct = default)
    {
        var chat = Mine(tenantId, userId, conversationId);
        if (chat is null || feedback is not (null or -1 or 1)) return Task.FromResult(false);
        lock (chat)
        {
            var index = chat.Messages.FindIndex(m => m.Id == messageId && m.Role == "assistant");
            if (index < 0) return Task.FromResult(false);
            chat.Messages[index] = chat.Messages[index] with { Feedback = feedback };
            return Task.FromResult(true);
        }
    }

    public Task<bool> DeleteAsync(string tenantId, string userId, string conversationId, CancellationToken ct = default) =>
        Task.FromResult(Mine(tenantId, userId, conversationId) is { } chat && chats.TryRemove(chat.Header.Id, out _));

    public Task<int> DeleteAllAsync(string tenantId, string userId, CancellationToken ct = default)
    {
        var ids = chats.Values.Where(c => c.Header.TenantId == tenantId && string.Equals(c.Header.UserId, userId, StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Header.Id).ToList();
        return Task.FromResult(ids.Count(id => chats.TryRemove(id, out _)));
    }

    public Task<int> PurgeOlderThanAsync(string tenantId, DateTimeOffset cutoff, CancellationToken ct = default)
    {
        var ids = chats.Values.Where(c => c.Header.TenantId == tenantId && c.Header.UpdatedAt < cutoff).Select(c => c.Header.Id).ToList();
        return Task.FromResult(ids.Count(id => chats.TryRemove(id, out _)));
    }

    public static string Clip(string title)
    {
        var t = (title ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();
        return t.Length == 0 ? "New chat" : t.Length > 80 ? t[..80] + "…" : t;
    }
}

/// <summary>How long assistant chats are kept (<c>AI:RetentionDays</c> is read by the job through this options object).</summary>
public sealed class AiConversationRetentionOptions
{
    /// <summary>Days since the last message. 0 or less keeps chats until users delete them.</summary>
    public int RetentionDays { get; init; } = 90;
}

/// <summary>Daily job that deletes assistant chats not used for longer than the retention period.</summary>
public sealed class AiConversationRetentionJob : IScheduledJob
{
    public string Name => "Framework.AiConversationRetention";
    public string Schedule => "@daily";

    public async Task ExecuteAsync(ScheduledJobContext context, CancellationToken ct)
    {
        var days = context.Services.GetService<AiConversationRetentionOptions>()?.RetentionDays ?? 90;
        if (days <= 0) return;
        var store = context.Services.GetService<IAiConversationStore>();
        if (store is null) return;
        await store.PurgeOlderThanAsync(context.TenantId, context.ScheduledTime.AddDays(-days), ct);
    }
}
