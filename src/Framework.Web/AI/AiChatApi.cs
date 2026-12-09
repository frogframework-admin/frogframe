using System.Text;
using System.Text.Json;
using Framework.Assistant;
using Framework.Imports;
using Framework.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Framework.Web.AI;

public sealed record AiChatRequest(
    string Prompt,
    string? ConversationId = null,
    string? CurrentUrl = null,
    IReadOnlyList<AiAssistantTurn>? History = null,
    IReadOnlyList<string>? AttachedFileIds = null);

public sealed record AiFeedbackRequest(int? Feedback);

/// <summary>
/// Authenticated HTTP endpoints for FrogFrame Assistant (<c>/api/ai/*</c>):
/// chat (JSON and SSE streaming), conversation history, feedback, file staging upload, and HITL proposal confirmation.
/// </summary>
public static class AiChatApi
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void Map(IEndpointRouteBuilder app)
    {
        var ai = app.MapGroup("/api/ai").RequireRateLimiting(ServiceCollectionExtensions.ApiRateLimit);

        // POST /api/ai/chat — single-turn or persistent conversation reply (non-streaming JSON).
        ai.MapPost("/chat", (HttpContext http, AiChatRequest body) => DocApi.RunAuthenticated(http, async (user, sp) =>
        {
            var svc = sp.GetRequiredService<AiAssistantService>();
            if (!svc.IsEnabled)
                return DocApi.ProblemResult(503, "AI unavailable", svc.DisabledReason ?? "AI is disabled.");

            try
            {
                if (svc.HasConversationStore && (body.History is null || body.History.Count == 0 || body.ConversationId is not null))
                {
                    AiCompleted? completed = null;
                    var text = new StringBuilder();
                    var proposals = new List<AiActionProposal>();
                    await foreach (var chunk in svc.AskStreamingAsync(
                        user, body.Prompt, body.CurrentUrl ?? "/", body.ConversationId, body.AttachedFileIds, http.RequestAborted))
                    {
                        switch (chunk)
                        {
                            case AiTextDelta d: text.Append(d.Text); break;
                            case AiProposalReady p: proposals.Add(p.Proposal); break;
                            case AiCompleted c: completed = c; break;
                        }
                    }
                    return Results.Ok(new
                    {
                        conversationId = completed?.ConversationId,
                        messageId = completed?.MessageId,
                        answer = text.ToString().Trim(),
                        proposals,
                        turnsUsed = completed?.TurnsUsed ?? 0,
                        compacted = completed?.Compacted ?? false,
                    });
                }

                var reply = await svc.AskAsync(
                    user, body.Prompt, body.CurrentUrl ?? "/", body.History, http.RequestAborted, body.AttachedFileIds);
                return Results.Ok(reply);
            }
            catch (AiUnavailableException ex) { return DocApi.ProblemResult(503, "AI unavailable", ex.Message); }
            catch (ArgumentException ex) { return DocApi.ProblemResult(400, "Invalid request", ex.Message); }
        }));

        // POST /api/ai/chat/stream — Server-Sent Events (text/event-stream) for token-by-token responses.
        ai.MapPost("/chat/stream", (HttpContext http, AiChatRequest body) => DocApi.RunAuthenticated(http, async (user, sp) =>
        {
            var svc = sp.GetRequiredService<AiAssistantService>();
            if (!svc.IsEnabled)
                return DocApi.ProblemResult(503, "AI unavailable", svc.DisabledReason ?? "AI is disabled.");
            if (!svc.HasConversationStore)
                return DocApi.ProblemResult(503, "Streaming unavailable", "Conversation store is not configured; use POST /api/ai/chat.");

            http.Response.ContentType = "text/event-stream; charset=utf-8";
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["X-Accel-Buffering"] = "no";

            async Task WriteEventAsync(string name, object payload)
            {
                var data = JsonSerializer.Serialize(payload, Json);
                await http.Response.WriteAsync($"event: {name}\ndata: {data}\n\n", http.RequestAborted);
                await http.Response.Body.FlushAsync(http.RequestAborted);
            }

            try
            {
                await foreach (var chunk in svc.AskStreamingAsync(
                    user, body.Prompt, body.CurrentUrl ?? "/", body.ConversationId, body.AttachedFileIds, http.RequestAborted))
                {
                    switch (chunk)
                    {
                        case AiToolStarted t:
                            await WriteEventAsync("tool_started", new { t.ToolName, t.Label });
                            break;
                        case AiTextDelta d:
                            await WriteEventAsync("text_delta", new { d.Text });
                            break;
                        case AiProposalReady p:
                            await WriteEventAsync("proposal", p.Proposal);
                            break;
                        case AiCompleted c:
                            await WriteEventAsync("completed", new { c.ConversationId, c.MessageId, c.TurnsUsed, c.Compacted });
                            break;
                    }
                }
            }
            catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested) { }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or AiUnavailableException)
            {
                await WriteEventAsync("error", new { message = ex.Message });
            }
            return Results.Empty;
        }));

        // GET /api/ai/conversations — list current user's saved chats.
        ai.MapGet("/conversations", (HttpContext http, int? take) => DocApi.RunAuthenticated(http, async (user, sp) =>
        {
            var store = sp.GetService<IAiConversationStore>();
            if (store is null) return Results.Ok(Array.Empty<AiConversation>());
            var list = await store.ListByUserAsync(user.TenantId, user.Id, Math.Clamp(take ?? 20, 1, 100), http.RequestAborted);
            return Results.Ok(list);
        }));

        // GET /api/ai/conversations/{id} — load one conversation with messages (owner-scoped).
        ai.MapGet("/conversations/{id}", (HttpContext http, string id) => DocApi.RunAuthenticated(http, async (user, sp) =>
        {
            var store = sp.GetService<IAiConversationStore>();
            if (store is null) return Results.NotFound();
            var chat = await store.GetWithMessagesAsync(user.TenantId, user.Id, id, http.RequestAborted);
            return chat is null ? Results.NotFound() : Results.Ok(chat);
        }));

        // DELETE /api/ai/conversations/{id} — delete one conversation (owner-scoped).
        ai.MapDelete("/conversations/{id}", (HttpContext http, string id) => DocApi.RunAuthenticated(http, async (user, sp) =>
        {
            var store = sp.GetService<IAiConversationStore>();
            if (store is null) return Results.NotFound();
            var deleted = await store.DeleteAsync(user.TenantId, user.Id, id, http.RequestAborted);
            return deleted ? Results.NoContent() : Results.NotFound();
        }));

        // POST /api/ai/conversations/{id}/messages/{messageId}/feedback — thumbs up (1), down (-1), or clear (null).
        ai.MapPost("/conversations/{id}/messages/{messageId:long}/feedback", (HttpContext http, string id, long messageId, AiFeedbackRequest body) =>
            DocApi.RunAuthenticated(http, async (user, sp) =>
            {
                var store = sp.GetService<IAiConversationStore>();
                if (store is null) return Results.NotFound();
                if (body.Feedback is not (null or -1 or 1))
                    return DocApi.ProblemResult(400, "Invalid feedback", "Feedback must be 1, -1, or null.");
                var ok = await store.SetFeedbackAsync(user.TenantId, user.Id, id, messageId, body.Feedback, http.RequestAborted);
                return ok ? Results.NoContent() : Results.NotFound();
            }));

        // POST /api/ai/files — upload .xlsx, .csv, .txt, .pdf or .docx into per-user chat staging.
        ai.MapPost("/files", (Delegate)((HttpContext http) => DocApi.RunAuthenticated(http, async (user, sp) =>
        {
            var staging = sp.GetService<IChatFileStagingStore>();
            if (staging is null) return DocApi.ProblemResult(503, "File staging unavailable", "Chat file staging is not enabled.");
            if (!http.Request.HasFormContentType)
                return DocApi.ProblemResult(400, "Multipart required", "Upload the file using multipart/form-data with field name 'file'.");

            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var upload = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (upload is null)
                return DocApi.ProblemResult(400, "No file", "Attach a file in form field 'file'.");

            var maxBytes = sp.GetService<ImportLimits>()?.MaxFileBytes ?? 10 * 1024 * 1024;
            if (upload.Length > maxBytes)
                return DocApi.ProblemResult(400, "File too large", $"The file is larger than {maxBytes / 1024 / 1024} MB.");

            using var ms = new MemoryStream();
            await upload.CopyToAsync(ms, http.RequestAborted);
            try
            {
                var staged = staging.AddUpload(user, upload.FileName, ms.ToArray());
                var descriptor = AiFileInspector.Describe(staged, maxBytes);
                return Results.Ok(new
                {
                    staged.FileId,
                    staged.FileName,
                    sizeBytes = staged.Content.Length,
                    staged.Url,
                    descriptor,
                });
            }
            catch (ArgumentException ex) { return DocApi.ProblemResult(400, "Invalid file", ex.Message); }
        }))).DisableAntiforgery();

        // POST /api/ai/proposals/{id}/apply — confirm and execute a pending HITL proposal (insert, update, or bulk import).
        ai.MapPost("/proposals/{id}/apply", (HttpContext http, string id) => DocApi.RunAuthenticated(http, async (user, sp) =>
        {
            var executor = sp.GetService<AiProposalExecutor>();
            if (executor is null) return DocApi.ProblemResult(503, "Proposals unavailable", "AI proposal executor is not configured.");
            var result = await executor.ApplyAsync(user, id, http.RequestAborted);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }));
    }
}
