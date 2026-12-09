using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Framework.Assistant;
using Framework.Security;
using Framework.Web.AI;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>Verification for AI Assistant plan Rev. 3, milestone M4: saved chats, streaming, compaction, model slots, retention.</summary>
sealed partial class Tests
{
    /// <summary>Streams its reply in pieces; non-streaming calls (used for summaries) return <see cref="SummaryText"/>.</summary>
    private sealed class StreamingChatClient(params string[] pieces) : IChatClient
    {
        public const string SummaryText = "SUMMARY: vendor VND-0001 and file_0123456789abcdef were discussed.";
        public List<List<ChatMessage>> Calls { get; } = [];
        public int SummaryCalls { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            Calls.Add(list);
            if (list.Any(m => m.Role == ChatRole.System && m.Text.Contains("Summarise the earlier part"))) SummaryCalls++;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, SummaryText)));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Calls.Add(messages.ToList());
            foreach (var piece in pieces)
            {
                await Task.Yield();
                yield return new ChatResponseUpdate(ChatRole.Assistant, piece);
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private AiAssistantService StreamingAssistant(IChatClient client, IAiConversationStore store, int compactAt = 0, int keepRecent = 6, int turns = 1)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:RequestsPerUserPerHour"] = "1000",
            ["AI:MaxConversationTurns"] = turns.ToString(),
            ["AI:CompactAtTokens"] = compactAt.ToString(),
            ["AI:KeepRecentMessages"] = keepRecent.ToString(),
        }).Build();
        return new AiAssistantService(new FixedChatClientProvider(client), new AiOn(), configuration, sp.GetRequiredService<IServiceScopeFactory>(),
            new AiRequestRateLimiter(TimeProvider.System), NullLogger<AiAssistantService>.Instance, null, store);
    }

    private static async Task<List<AiStreamChunk>> Collect(IAsyncEnumerable<AiStreamChunk> stream)
    {
        var chunks = new List<AiStreamChunk>();
        await foreach (var chunk in stream) chunks.Add(chunk);
        return chunks;
    }

    [Test]
    public async Task AiConversationStore_is_owner_scoped_and_supports_summary_feedback_delete_and_purge()
    {
        var clock = new StepClock(DateTimeOffset.UtcNow);
        var store = new InMemoryAiConversationStore(clock);
        var chat = await store.CreateAsync("acme", "dewi", "  Judul\nchat  ");
        Assert.Equal("Judul chat", chat.Title, "title is a single trimmed line");

        Assert.True(await store.GetWithMessagesAsync("acme", "andi", chat.Id) is null, "another user cannot read the chat");
        Assert.True(await store.GetWithMessagesAsync("globex", "dewi", chat.Id) is null, "another tenant cannot read the chat");
        Assert.True(await store.AppendMessageAsync("acme", "andi", chat.Id, "user", "hi") is null, "another user cannot append");

        var u = await store.AppendMessageAsync("acme", "DEWI", chat.Id, "user", "Halo");
        var a = await store.AppendMessageAsync("acme", "dewi", chat.Id, "assistant", "Hai", null, "[{\"kind\":\"insert\"}]", 10, 5, 120);
        Assert.True(u!.Seq == 1 && a!.Seq == 2, "messages are numbered in order (user ids compare case-insensitively)");
        Assert.True(!await store.SetFeedbackAsync("acme", "dewi", chat.Id, u.Id, 1), "feedback only applies to assistant messages");
        Assert.True(!await store.SetFeedbackAsync("acme", "andi", chat.Id, a.Id, 1), "another user cannot rate");
        Assert.True(await store.SetFeedbackAsync("acme", "dewi", chat.Id, a.Id, -1), "owner can rate an answer");
        Assert.True(!await store.SetFeedbackAsync("acme", "dewi", chat.Id, a.Id, 5), "only -1, 1 or clear");
        Assert.True(await store.UpdateSummaryAsync("acme", "dewi", chat.Id, "ringkasan", 2), "summary saved");

        var loaded = (await store.GetWithMessagesAsync("acme", "dewi", chat.Id))!;
        Assert.True(loaded.Conversation.Summary == "ringkasan" && loaded.Conversation.SummaryUpTo == 2 && loaded.Conversation.TurnCount == 1, "header reflects summary and turns");
        Assert.True(loaded.Messages[1].Feedback == -1 && loaded.Messages[1].PromptTokens == 10, "feedback and token counts are kept");

        var other = await store.CreateAsync("acme", "dewi", "Lama");
        clock.Now += TimeSpan.FromDays(100);
        var fresh = await store.CreateAsync("acme", "dewi", "Baru");
        Assert.Equal(2, await store.PurgeOlderThanAsync("acme", clock.Now.AddDays(-90)), "retention removes chats unused for 90+ days");
        Assert.Equal(1, (await store.ListByUserAsync("acme", "dewi", 10)).Count, "only the recent chat remains");
        Assert.True(!await store.DeleteAsync("acme", "andi", fresh.Id), "another user cannot delete");
        Assert.True(await store.DeleteAsync("acme", "dewi", fresh.Id), "owner can delete");
        await store.CreateAsync("acme", "dewi", "x"); await store.CreateAsync("acme", "dewi", "y");
        Assert.Equal(2, await store.DeleteAllAsync("acme", "dewi"), "delete all removes only the caller's chats");
        Assert.True(other.Id != fresh.Id, "ids are unique");
    }

    [Test]
    public async Task AiHistoryCompactor_shortens_old_answers_but_keeps_recent_ones_and_identifiers()
    {
        var longAnswer = "Dokumen EMP-0001 dan file_0123456789abcdef " + new string('x', 900);
        var turns = new List<AiAssistantTurn>
        {
            new("user", "a"), new("assistant", longAnswer), new("user", "b"), new("assistant", longAnswer),
            new("user", "c"), new("assistant", longAnswer),
        };
        var pruned = AiHistoryCompactor.Prune(turns, keepRecent: 2);
        Assert.True(pruned[1].Content.Length < 600 && pruned[1].Content.Contains("EMP-0001") && pruned[1].Content.Contains("file_0123456789abcdef"), "old answers shrink but keep ids");
        Assert.Equal(longAnswer, pruned[5].Content, "the newest answers are untouched");
        Assert.Equal("a", pruned[0].Content, "user messages are never changed");
        Assert.True(AiHistoryCompactor.NeedsSummary(turns, null, compactAtTokens: 100, keepRecent: 2), "over budget needs a summary");
        Assert.True(!AiHistoryCompactor.NeedsSummary(turns, null, compactAtTokens: 0, keepRecent: 2), "0 disables compaction");
        Assert.Equal("user", turns[AiHistoryCompactor.RecentStart(turns, 3)].Role, "the recent part starts on a user message");
        await Task.CompletedTask;
    }

    [Test]
    public async Task AskStreamingAsync_streams_text_saves_the_chat_and_has_no_fixed_turn_limit()
    {
        var user = U("dewi");
        var store = new InMemoryAiConversationStore();
        var client = new StreamingChatClient("Halo ", "dunia");
        var assistant = StreamingAssistant(client, store, turns: 1); // the old stateless limit would stop at one turn

        var first = await Collect(assistant.AskStreamingAsync(user, "Pertanyaan pertama", "/app/Vendor/VND-0001"));
        Assert.Equal("Halo dunia", string.Concat(first.OfType<AiTextDelta>().Select(d => d.Text)), "text arrives in pieces");
        Assert.True(first.OfType<AiTextDelta>().Count() >= 2, "more than one delta");
        var done = first.OfType<AiCompleted>().Single();
        Assert.True(first.Last() is AiCompleted, "completion is the last event");

        var second = await Collect(assistant.AskStreamingAsync(user, "Pertanyaan kedua", "/", done.ConversationId));
        var third = await Collect(assistant.AskStreamingAsync(user, "Pertanyaan ketiga", "/", done.ConversationId));
        Assert.Equal(done.ConversationId, third.OfType<AiCompleted>().Single().ConversationId, "the same chat continues");
        var saved = (await store.GetWithMessagesAsync(user.TenantId, user.Id, done.ConversationId))!;
        Assert.Equal(6, saved.Messages.Count, "three exchanges are stored");
        Assert.Equal("Pertanyaan pertama", saved.Conversation.Title, "the first question becomes the title");
        Assert.True(client.Calls.Last().Any(m => m.Role == ChatRole.Assistant && m.Text == "Halo dunia"), "history comes from the store");

        // Another user's chat id is not found, and nothing is created for it.
        await Assert.Throws<ArgumentException>(async () => await Collect(assistant.AskStreamingAsync(U("andi"), "intip", "/", done.ConversationId)), "foreign chat id");
        Assert.Equal(0, (await store.ListByUserAsync(U("andi").TenantId, U("andi").Id, 10)).Count, "no chat was created for the other user");
        Assert.True(second.OfType<AiCompleted>().Single().TurnsUsed == 2, "turn count grows");
    }

    [Test]
    public async Task AskStreamingAsync_summarises_old_turns_when_over_budget_and_keeps_ids()
    {
        var user = U("dewi");
        var store = new InMemoryAiConversationStore();
        var client = new StreamingChatClient(new string('j', 400));
        var assistant = StreamingAssistant(client, store, compactAt: 150, keepRecent: 2, turns: 50);

        string? id = null;
        for (var i = 1; i <= 4; i++)
            id = (await Collect(assistant.AskStreamingAsync(user, $"Pertanyaan {i} tentang VND-0001", "/", id))).OfType<AiCompleted>().Single().ConversationId;

        Assert.True(client.SummaryCalls >= 1, "the older part was summarised by the model");
        var chat = (await store.GetWithMessagesAsync(user.TenantId, user.Id, id!))!;
        Assert.True(chat.Conversation.Summary!.Contains("VND-0001") && chat.Conversation.SummaryUpTo > 0, "summary and its cut-off are saved");
        var last = client.Calls.Last(c => c.Any(m => m.Role == ChatRole.User && m.Text.Contains("Summary of the earlier conversation")));
        Assert.True(last.Last().Text.Contains("file_0123456789abcdef"), "the summary reaches the next prompt");
        Assert.True(chat.Messages.Count == 8, "stored messages are never deleted by compaction");
    }

    [Test]
    public async Task AiModelSlot_falls_back_to_the_same_client_when_a_provider_has_one_slot()
    {
        var client = new ScriptedChatClient("x");
        IAiChatClientProvider provider = new FixedChatClientProvider(client);
        Assert.True(ReferenceEquals(provider.GetChatClient(AiModelSlot.Heavy), client), "Heavy falls back to the only client");
        Assert.True(ReferenceEquals(provider.GetChatClient(AiModelSlot.Fast), client), "Fast is the default client");
        Assert.Equal(null, AiOptions.From(new ConfigurationBuilder().Build()).HeavyDeployment, "no heavy deployment by default");
        await Task.CompletedTask;
    }

    [Test]
    public async Task AiChatApi_serves_chat_conversations_files_and_proposals_over_http()
    {
        var store = new InMemoryAiConversationStore();
        var client = new StreamingChatClient("Jawaban API siap.");
        var assistant = StreamingAssistant(client, store);
        var staging = new ChatFileStagingStore(TimeProvider.System);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddLogging();
        builder.Services.AddRateLimiter(o => o.AddPolicy("frogframe-api",
            _ => System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("test")));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IAiConversationStore>(store);
        builder.Services.AddSingleton<IChatFileStagingStore>(staging);
        builder.Services.AddSingleton(assistant);

        await using var app = builder.Build();
        app.UseRateLimiter();
        app.Use(async (HttpContext ctx, Func<Task> next) =>
        {
            if (ctx.Request.Headers.TryGetValue("X-Test-User", out var uid) && !string.IsNullOrWhiteSpace(uid))
            {
                var identity = new System.Security.Claims.ClaimsIdentity(
                [
                    new(System.Security.Claims.ClaimTypes.NameIdentifier, uid.ToString()),
                    new(System.Security.Claims.ClaimTypes.Name, uid.ToString()),
                    new(Framework.Web.Identity.FrogFrameClaims.Tenant, "acme"),
                    new(System.Security.Claims.ClaimTypes.Role, "Employee"),
                ], "TestBearer");
                ctx.User = new System.Security.Claims.ClaimsPrincipal(identity);
            }
            await next();
        });
        AiChatApi.Map(app);
        await app.StartAsync();

        var baseAddress = new Uri(app.Urls.First());
        using var http = new System.Net.Http.HttpClient { BaseAddress = baseAddress };

        // 1. Unauthenticated request is rejected (401).
        var unauth = await http.PostAsJsonAsync("/api/ai/chat", new { prompt = "Halo" });
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, unauth.StatusCode, "unauthenticated /api/ai/chat returns 401");

        // Helper to send authenticated Bearer requests as a specific user.
        System.Net.Http.HttpRequestMessage AuthReq(System.Net.Http.HttpMethod method, string url, string userId, System.Net.Http.HttpContent? body = null)
        {
            var req = new System.Net.Http.HttpRequestMessage(method, url) { Content = body };
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "test-token");
            req.Headers.Add("X-Test-User", userId);
            return req;
        }

        // 2. Upload a CV (.txt) via POST /api/ai/files.
        using var form = new System.Net.Http.MultipartFormDataContent();
        form.Add(new System.Net.Http.ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("CV Budi\nEmail: budi@example.com")), "file", "cv.txt");
        var uploadRes = await http.SendAsync(AuthReq(System.Net.Http.HttpMethod.Post, "/api/ai/files", "dewi", form));
        Assert.Equal(System.Net.HttpStatusCode.OK, uploadRes.StatusCode, "POST /api/ai/files uploads staged file");
        using var uploadJson = JsonDocument.Parse(await uploadRes.Content.ReadAsStringAsync());
        var fileId = uploadJson.RootElement.GetProperty("fileId").GetString()!;
        Assert.True(fileId.StartsWith("file_"), "returns fileId");

        // 3. POST /api/ai/chat creates a conversation and returns the assistant answer.
        var chatBody = new System.Net.Http.StringContent(
            JsonSerializer.Serialize(new { prompt = "Ringkas CV ini", attachedFileIds = new[] { fileId } }),
            System.Text.Encoding.UTF8, "application/json");
        var chatRes = await http.SendAsync(AuthReq(System.Net.Http.HttpMethod.Post, "/api/ai/chat", "dewi", chatBody));
        Assert.Equal(System.Net.HttpStatusCode.OK, chatRes.StatusCode, "POST /api/ai/chat succeeds");
        using var chatJson = JsonDocument.Parse(await chatRes.Content.ReadAsStringAsync());
        var convId = chatJson.RootElement.GetProperty("conversationId").GetString()!;
        var msgId = chatJson.RootElement.GetProperty("messageId").GetInt64();
        Assert.Equal("Jawaban API siap.", chatJson.RootElement.GetProperty("answer").GetString(), "returns assistant text");

        // 4. GET /api/ai/conversations & owner isolation.
        var listRes = await http.SendAsync(AuthReq(System.Net.Http.HttpMethod.Get, "/api/ai/conversations", "dewi"));
        Assert.Equal(System.Net.HttpStatusCode.OK, listRes.StatusCode, "GET /api/ai/conversations returns 200");
        var foreignRes = await http.SendAsync(AuthReq(System.Net.Http.HttpMethod.Get, $"/api/ai/conversations/{convId}", "andi"));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, foreignRes.StatusCode, "another user cannot read conversation");

        // 5. POST feedback & SSE streaming.
        var fbBody = new System.Net.Http.StringContent("{\"feedback\":1}", System.Text.Encoding.UTF8, "application/json");
        var fbRes = await http.SendAsync(AuthReq(System.Net.Http.HttpMethod.Post, $"/api/ai/conversations/{convId}/messages/{msgId}/feedback", "dewi", fbBody));
        Assert.Equal(System.Net.HttpStatusCode.NoContent, fbRes.StatusCode, "feedback endpoint returns 204");

        var streamBody = new System.Net.Http.StringContent(
            JsonSerializer.Serialize(new { prompt = "Lanjut", conversationId = convId }),
            System.Text.Encoding.UTF8, "application/json");
        var streamRes = await http.SendAsync(AuthReq(System.Net.Http.HttpMethod.Post, "/api/ai/chat/stream", "dewi", streamBody));
        Assert.Equal(System.Net.HttpStatusCode.OK, streamRes.StatusCode, "POST /api/ai/chat/stream succeeds");
        var sse = await streamRes.Content.ReadAsStringAsync();
        Assert.True(sse.Contains("event: text_delta") && sse.Contains("event: completed"), $"SSE events emitted: {sse}");

        // 6. DELETE /api/ai/conversations/{id}.
        var delRes = await http.SendAsync(AuthReq(System.Net.Http.HttpMethod.Delete, $"/api/ai/conversations/{convId}", "dewi"));
        Assert.Equal(System.Net.HttpStatusCode.NoContent, delRes.StatusCode, "DELETE /api/ai/conversations/{id} returns 204");
        await app.StopAsync();
    }
}
