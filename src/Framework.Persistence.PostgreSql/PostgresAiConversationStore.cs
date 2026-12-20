using Framework.Assistant;
using Npgsql;

namespace Framework.Persistence.PostgreSql;

public sealed class PostgresAiConversationStore(NpgsqlDataSource db, TimeProvider clock) : IAiConversationStore
{
    private const string Columns = "id, tenant_id, user_id, title, summary, summary_up_to, turn_count, created_at, updated_at";

    private static AiConversation Read(NpgsqlDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4),
        r.GetInt32(5), r.GetInt32(6), r.GetFieldValue<DateTimeOffset>(7), r.GetFieldValue<DateTimeOffset>(8));

    private static NpgsqlCommand Cmd(NpgsqlDataSource db, string sql, params object?[] args)
    {
        var cmd = db.CreateCommand(sql);
        foreach (var a in args) cmd.Parameters.AddWithValue(a ?? DBNull.Value);
        return cmd;
    }

    public async Task<AiConversation> CreateAsync(string tenantId, string userId, string title, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var c = new AiConversation("conv_" + Guid.NewGuid().ToString("N")[..16], tenantId, userId, InMemoryAiConversationStore.Clip(title), null, 0, 0, now, now);
        await using var cmd = Cmd(db, "INSERT INTO frogframe_ai_conversations (id, tenant_id, user_id, title, created_at, updated_at) VALUES ($1,$2,$3,$4,$5,$5)",
            c.Id, tenantId, userId, c.Title, now);
        await cmd.ExecuteNonQueryAsync(ct);
        return c;
    }

    public async Task<IReadOnlyList<AiConversation>> ListByUserAsync(string tenantId, string userId, int take, CancellationToken ct = default)
    {
        await using var cmd = Cmd(db, $"SELECT {Columns} FROM frogframe_ai_conversations WHERE tenant_id = $1 AND lower(user_id) = lower($2) ORDER BY updated_at DESC LIMIT $3",
            tenantId, userId, Math.Clamp(take, 1, 100));
        var list = new List<AiConversation>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(Read(r));
        return list;
    }

    public async Task<AiConversationWithMessages?> GetWithMessagesAsync(string tenantId, string userId, string conversationId, CancellationToken ct = default)
    {
        AiConversation? header;
        await using (var cmd = Cmd(db, $"SELECT {Columns} FROM frogframe_ai_conversations WHERE id = $1 AND tenant_id = $2 AND lower(user_id) = lower($3)", conversationId, tenantId, userId))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            header = await r.ReadAsync(ct) ? Read(r) : null;
        if (header is null) return null;

        var messages = new List<AiStoredMessage>();
        await using var mc = Cmd(db, "SELECT id, seq, role, content, page_url, proposals_json, feedback, prompt_tokens, output_tokens, latency_ms, created_at " +
                                     "FROM frogframe_ai_messages WHERE conversation_id = $1 AND tenant_id = $2 ORDER BY seq", conversationId, tenantId);
        await using var mr = await mc.ExecuteReaderAsync(ct);
        while (await mr.ReadAsync(ct))
            messages.Add(new AiStoredMessage(mr.GetInt64(0), mr.GetInt32(1), mr.GetString(2), mr.GetString(3),
                mr.IsDBNull(4) ? null : mr.GetString(4), mr.IsDBNull(5) ? null : mr.GetString(5),
                mr.IsDBNull(6) ? null : mr.GetInt16(6), mr.IsDBNull(7) ? null : mr.GetInt32(7), mr.IsDBNull(8) ? null : mr.GetInt32(8),
                mr.IsDBNull(9) ? null : mr.GetInt32(9), mr.GetFieldValue<DateTimeOffset>(10)));
        return new AiConversationWithMessages(header, messages);
    }

    public async Task<AiStoredMessage?> AppendMessageAsync(string tenantId, string userId, string conversationId, string role, string content,
        string? pageUrl = null, string? proposalsJson = null, int? promptTokens = null, int? outputTokens = null, int? latencyMs = null, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        // One statement: only the owner's conversation gets a row, and seq is allocated atomically with it.
        await using var cmd = Cmd(db,
            "WITH owner AS (SELECT id FROM frogframe_ai_conversations WHERE id = $1 AND tenant_id = $2 AND lower(user_id) = lower($3) FOR UPDATE), " +
            "ins AS (INSERT INTO frogframe_ai_messages (conversation_id, tenant_id, seq, role, content, page_url, proposals_json, prompt_tokens, output_tokens, latency_ms, created_at) " +
            "SELECT o.id, $2, COALESCE((SELECT max(seq) FROM frogframe_ai_messages WHERE conversation_id = o.id), 0) + 1, $4::text, $5::text, $6::text, $7::text, $8::int, $9::int, $10::int, $11::timestamptz FROM owner o " +
            "RETURNING id, seq) " +
            "UPDATE frogframe_ai_conversations SET updated_at = $11, turn_count = (SELECT count(*) FROM frogframe_ai_messages WHERE conversation_id = $1 AND role = 'user') + CASE WHEN $4 = 'user' THEN 1 ELSE 0 END " +
            "WHERE id = $1 AND EXISTS (SELECT 1 FROM ins) RETURNING (SELECT id FROM ins), (SELECT seq FROM ins)",
            conversationId, tenantId, userId, role, content, pageUrl, proposalsJson, promptTokens, outputTokens, latencyMs, now);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new AiStoredMessage(r.GetInt64(0), r.GetInt32(1), role, content, pageUrl, proposalsJson, null, promptTokens, outputTokens, latencyMs, now);
    }

    public async Task<bool> UpdateSummaryAsync(string tenantId, string userId, string conversationId, string summary, int summaryUpTo, CancellationToken ct = default)
    {
        await using var cmd = Cmd(db, "UPDATE frogframe_ai_conversations SET summary = $4, summary_up_to = $5 WHERE id = $1 AND tenant_id = $2 AND lower(user_id) = lower($3)",
            conversationId, tenantId, userId, summary, summaryUpTo);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task<bool> SetFeedbackAsync(string tenantId, string userId, string conversationId, long messageId, int? feedback, CancellationToken ct = default)
    {
        if (feedback is not (null or -1 or 1)) return false;
        await using var cmd = Cmd(db,
            "UPDATE frogframe_ai_messages m SET feedback = $5 FROM frogframe_ai_conversations c " +
            "WHERE m.id = $4 AND m.role = 'assistant' AND m.conversation_id = c.id AND c.id = $1 AND c.tenant_id = $2 AND lower(c.user_id) = lower($3)",
            conversationId, tenantId, userId, messageId, feedback is null ? (object)DBNull.Value : (object)(short)feedback);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task<bool> DeleteAsync(string tenantId, string userId, string conversationId, CancellationToken ct = default)
    {
        await using var cmd = Cmd(db, "DELETE FROM frogframe_ai_conversations WHERE id = $1 AND tenant_id = $2 AND lower(user_id) = lower($3)", conversationId, tenantId, userId);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task<int> DeleteAllAsync(string tenantId, string userId, CancellationToken ct = default)
    {
        await using var cmd = Cmd(db, "DELETE FROM frogframe_ai_conversations WHERE tenant_id = $1 AND lower(user_id) = lower($2)", tenantId, userId);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> PurgeOlderThanAsync(string tenantId, DateTimeOffset cutoff, CancellationToken ct = default)
    {
        await using var cmd = Cmd(db, "DELETE FROM frogframe_ai_conversations WHERE tenant_id = $1 AND updated_at < $2", tenantId, cutoff);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<AiTokenUsageReport> GetTokenUsageReportAsync(string tenantId, DateTimeOffset? from = null, DateTimeOffset? to = null, string? userId = null, int recentTake = 100, CancellationToken ct = default)
    {
        var where = "WHERE m.tenant_id = $1 AND m.role = 'assistant' AND (m.prompt_tokens IS NOT NULL OR m.output_tokens IS NOT NULL) " +
                    "AND ($2::timestamptz IS NULL OR m.created_at >= $2) " +
                    "AND ($3::timestamptz IS NULL OR m.created_at < $3) " +
                    "AND ($4::text IS NULL OR lower(c.user_id) = lower($4))";
        var uFilter = string.IsNullOrWhiteSpace(userId) ? null : userId.Trim();

        AiTokenUsageSummary summary;
        await using (var cmd = Cmd(db,
            $"SELECT COALESCE(SUM(COALESCE(m.prompt_tokens, 0)), 0), COALESCE(SUM(COALESCE(m.output_tokens, 0)), 0), " +
            $"COUNT(*), COUNT(DISTINCT lower(c.user_id)), COALESCE(AVG(m.latency_ms), 0) " +
            $"FROM frogframe_ai_messages m JOIN frogframe_ai_conversations c ON c.id = m.conversation_id AND c.tenant_id = m.tenant_id {where}",
            tenantId, from, to, uFilter))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            await r.ReadAsync(ct);
            var pt = r.GetInt64(0);
            var ot = r.GetInt64(1);
            summary = new AiTokenUsageSummary(pt, ot, pt + ot, r.GetInt32(2), r.GetInt32(3), r.GetDouble(4));
        }

        var byUser = new List<AiTokenUsageByUser>();
        await using (var cmd = Cmd(db,
            $"SELECT MIN(c.user_id), COALESCE(SUM(COALESCE(m.prompt_tokens, 0)), 0) AS pt, " +
            $"COALESCE(SUM(COALESCE(m.output_tokens, 0)), 0) AS ot, COUNT(*), COALESCE(AVG(m.latency_ms), 0), MAX(m.created_at) " +
            $"FROM frogframe_ai_messages m JOIN frogframe_ai_conversations c ON c.id = m.conversation_id AND c.tenant_id = m.tenant_id {where} " +
            $"GROUP BY lower(c.user_id) ORDER BY (COALESCE(SUM(COALESCE(m.prompt_tokens, 0)), 0) + COALESCE(SUM(COALESCE(m.output_tokens, 0)), 0)) DESC",
            tenantId, from, to, uFilter))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                var pt = r.GetInt64(1);
                var ot = r.GetInt64(2);
                byUser.Add(new AiTokenUsageByUser(r.GetString(0), pt, ot, pt + ot, r.GetInt32(3), r.GetDouble(4), r.GetFieldValue<DateTimeOffset>(5)));
            }
        }

        var recent = new List<AiTokenUsageEntry>();
        await using (var cmd = Cmd(db,
            $"SELECT m.id, c.id, c.title, c.user_id, m.page_url, COALESCE(m.prompt_tokens, 0), COALESCE(m.output_tokens, 0), m.latency_ms, m.created_at " +
            $"FROM frogframe_ai_messages m JOIN frogframe_ai_conversations c ON c.id = m.conversation_id AND c.tenant_id = m.tenant_id {where} " +
            $"ORDER BY m.created_at DESC LIMIT $5",
            tenantId, from, to, uFilter, Math.Clamp(recentTake, 1, 500)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                var pt = r.GetInt32(5);
                var ot = r.GetInt32(6);
                recent.Add(new AiTokenUsageEntry(
                    r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
                    r.IsDBNull(4) ? null : r.GetString(4), pt, ot, pt + ot,
                    r.IsDBNull(7) ? null : r.GetInt32(7), r.GetFieldValue<DateTimeOffset>(8)));
            }
        }

        return new AiTokenUsageReport(summary, byUser, recent);
    }
}
