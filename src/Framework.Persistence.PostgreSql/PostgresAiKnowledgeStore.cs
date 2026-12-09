using Framework.Assistant;
using Npgsql;
using NpgsqlTypes;

namespace Framework.Persistence.PostgreSql;

/// <summary>
/// PostgreSQL full-text knowledge index (migration 053). Search uses an OR query over alphanumeric terms with ts_rank_cd,
/// restricted to the caller's readable DocTypes and the documents shared with the caller. The caller still verifies each hit
/// against the live document.
/// </summary>
public sealed class PostgresAiKnowledgeStore(NpgsqlDataSource db, TimeProvider clock) : IAiKnowledgeStore
{
    private const string SourceType = "doctype_doc";

    public async Task<bool> UpsertAsync(AiIndexedSource source, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        long? existingId = null;
        string? existingHash = null;
        int existingVersion = 0;
        await using (var q = new NpgsqlCommand(
            "SELECT id, source_hash, doc_version FROM frogframe_ai_sources WHERE tenant_id = $1 AND source_type = $2 AND source_doctype = $3 AND source_name = $4 FOR UPDATE", conn, tx))
        {
            q.Parameters.AddWithValue(source.TenantId);
            q.Parameters.AddWithValue(SourceType);
            q.Parameters.AddWithValue(source.DocType);
            q.Parameters.AddWithValue(source.Name);
            await using var r = await q.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct)) { existingId = r.GetInt64(0); existingHash = r.GetString(1); existingVersion = r.GetInt32(2); }
        }
        if (existingId is not null && (existingVersion > source.DocVersion || existingHash == source.SourceHash))
            return false; // out-of-order event or nothing changed

        long id;
        await using (var up = new NpgsqlCommand(
            "INSERT INTO frogframe_ai_sources (tenant_id, source_type, source_doctype, source_name, title, url, doc_version, source_hash, owner, status, indexed_at) " +
            "VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,'ready',$10) " +
            "ON CONFLICT (tenant_id, source_type, source_doctype, source_name) DO UPDATE SET title = EXCLUDED.title, url = EXCLUDED.url, " +
            "doc_version = EXCLUDED.doc_version, source_hash = EXCLUDED.source_hash, owner = EXCLUDED.owner, status = 'ready', last_error = NULL, indexed_at = EXCLUDED.indexed_at " +
            "RETURNING id", conn, tx))
        {
            up.Parameters.AddWithValue(source.TenantId);
            up.Parameters.AddWithValue(SourceType);
            up.Parameters.AddWithValue(source.DocType);
            up.Parameters.AddWithValue(source.Name);
            up.Parameters.AddWithValue(source.Title);
            up.Parameters.AddWithValue(source.Url);
            up.Parameters.AddWithValue(source.DocVersion);
            up.Parameters.AddWithValue(source.SourceHash);
            up.Parameters.AddWithValue((object?)source.Owner ?? DBNull.Value);
            up.Parameters.AddWithValue(clock.GetUtcNow());
            id = (long)(await up.ExecuteScalarAsync(ct))!;
        }

        // Keep chunks whose position, heading and text are unchanged: their embeddings stay valid and are not paid for twice.
        // Everything else is replaced (the generated tsv column is rebuilt by the database).
        var existing = new Dictionary<int, (string Hash, string? Heading)>();
        await using (var sel = new NpgsqlCommand("SELECT chunk_index, content_hash, heading FROM frogframe_ai_chunks WHERE source_id = $1", conn, tx))
        {
            sel.Parameters.AddWithValue(id);
            await using var r = await sel.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) existing[r.GetInt32(0)] = (r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2));
        }
        var unchanged = source.Chunks.Where(c => existing.TryGetValue(c.Index, out var e) && e.Hash == c.Hash && e.Heading == c.Heading).Select(c => c.Index).ToHashSet();
        var stale = existing.Keys.Where(i => !unchanged.Contains(i)).ToArray();
        if (stale.Length > 0)
        {
            await using var del = new NpgsqlCommand("DELETE FROM frogframe_ai_chunks WHERE source_id = $1 AND chunk_index = ANY($2)", conn, tx);
            del.Parameters.AddWithValue(id);
            del.Parameters.Add(new NpgsqlParameter { Value = stale, NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Integer });
            await del.ExecuteNonQueryAsync(ct);
        }
        foreach (var c in source.Chunks.Where(c => !unchanged.Contains(c.Index)))
        {
            await using var ins = new NpgsqlCommand(
                "INSERT INTO frogframe_ai_chunks (source_id, tenant_id, chunk_index, heading, content, content_hash) VALUES ($1,$2,$3,$4,$5,$6)", conn, tx);
            ins.Parameters.AddWithValue(id);
            ins.Parameters.AddWithValue(source.TenantId);
            ins.Parameters.AddWithValue(c.Index);
            ins.Parameters.AddWithValue((object?)c.Heading ?? DBNull.Value);
            ins.Parameters.AddWithValue(c.Content);
            ins.Parameters.AddWithValue(c.Hash);
            await ins.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task DeleteAsync(string tenantId, string docType, string name, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand("DELETE FROM frogframe_ai_sources WHERE tenant_id = $1 AND source_type = $2 AND source_doctype = $3 AND source_name = $4");
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(SourceType);
        cmd.Parameters.AddWithValue(docType);
        cmd.Parameters.AddWithValue(name);
        await cmd.ExecuteNonQueryAsync(ct); // chunks follow by ON DELETE CASCADE
    }

    public async Task RenameAsync(string tenantId, string docType, string oldName, string newName, CancellationToken ct = default)
    {
        // The following upsert rewrites the content; here only the identity moves, so a stale entry never survives under the old name.
        await DeleteAsync(tenantId, docType, newName, ct);
        await using var cmd = db.CreateCommand("UPDATE frogframe_ai_sources SET source_name = $5 WHERE tenant_id = $1 AND source_type = $2 AND source_doctype = $3 AND source_name = $4");
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(SourceType);
        cmd.Parameters.AddWithValue(docType);
        cmd.Parameters.AddWithValue(oldName);
        cmd.Parameters.AddWithValue(newName);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<AiKnowledgeHit>> SearchAsync(string tenantId, string query, IReadOnlyCollection<string> readableDocTypes,
        IReadOnlyCollection<(string DocType, string Name)> sharedNames, int candidates, CancellationToken ct = default)
    {
        var terms = AiChunker.Terms(query);
        if (terms.Count == 0 || (readableDocTypes.Count == 0 && sharedNames.Count == 0)) return [];
        var tsQuery = string.Join(" | ", terms); // terms are letters and digits only, so this is a safe tsquery

        const string sql = """
            SELECT s.source_doctype, s.source_name, s.title, s.url, c.heading, c.content,
                   ts_rank_cd(c.tsv, to_tsquery('simple', $2)) AS score
            FROM frogframe_ai_chunks c
            JOIN frogframe_ai_sources s ON s.id = c.source_id
            WHERE s.tenant_id = $1 AND s.status = 'ready'
              AND c.tsv @@ to_tsquery('simple', $2)
              AND (s.source_doctype = ANY($3) OR (s.source_doctype || E'\u001f' || s.source_name) = ANY($4))
            ORDER BY score DESC
            LIMIT $5
            """;
        await using var cmd = db.CreateCommand(sql);
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(tsQuery);
        cmd.Parameters.Add(new NpgsqlParameter { Value = readableDocTypes.ToArray(), NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text });
        cmd.Parameters.Add(new NpgsqlParameter { Value = sharedNames.Select(x => x.DocType + "\u001f" + x.Name).ToArray(), NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text });
        cmd.Parameters.AddWithValue(Math.Clamp(candidates, 1, 100));

        var hits = new List<AiKnowledgeHit>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            hits.Add(new AiKnowledgeHit(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.GetString(5), r.GetFloat(6)));
        return hits;
    }

    public async Task<int> CountSourcesAsync(string tenantId, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand("SELECT COUNT(*) FROM frogframe_ai_sources WHERE tenant_id = $1");
        cmd.Parameters.AddWithValue(tenantId);
        return (int)(long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    public async Task EnqueueAsync(string tenantId, string docType, string name, string action, string? oldName = null, CancellationToken ct = default)
    {
        // An update after a rename keeps the rename and the old name, so the old entry is still removed.
        await using var cmd = db.CreateCommand(
            "INSERT INTO frogframe_ai_index_queue (tenant_id, source_doctype, source_name, action, old_name, enqueued_at, attempts, next_attempt_at) " +
            "VALUES ($1,$2,$3,$4,$5,$6,0,$6) " +
            "ON CONFLICT (tenant_id, source_doctype, source_name) DO UPDATE SET " +
            "action = CASE WHEN frogframe_ai_index_queue.action = 'rename' AND EXCLUDED.action = 'upsert' THEN 'rename' ELSE EXCLUDED.action END, " +
            "old_name = COALESCE(EXCLUDED.old_name, frogframe_ai_index_queue.old_name), enqueued_at = EXCLUDED.enqueued_at, attempts = 0, " +
            "next_attempt_at = EXCLUDED.next_attempt_at, last_error = NULL");
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(docType);
        cmd.Parameters.AddWithValue(name);
        cmd.Parameters.AddWithValue(action);
        cmd.Parameters.AddWithValue((object?)oldName ?? DBNull.Value);
        cmd.Parameters.AddWithValue(clock.GetUtcNow());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<AiIndexQueueItem>> DequeueDueAsync(int max, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand(
            "SELECT tenant_id, source_doctype, source_name, action, old_name, attempts, enqueued_at FROM frogframe_ai_index_queue " +
            "WHERE next_attempt_at <= $1 ORDER BY enqueued_at LIMIT $2");
        cmd.Parameters.AddWithValue(now);
        cmd.Parameters.AddWithValue(Math.Clamp(max, 1, 200));
        var list = new List<AiIndexQueueItem>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new AiIndexQueueItem(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.GetInt32(5), r.GetFieldValue<DateTimeOffset>(6)));
        return list;
    }

    public async Task CompleteAsync(AiIndexQueueItem item, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand(
            "DELETE FROM frogframe_ai_index_queue WHERE tenant_id = $1 AND source_doctype = $2 AND source_name = $3 AND enqueued_at = $4");
        cmd.Parameters.AddWithValue(item.TenantId);
        cmd.Parameters.AddWithValue(item.DocType);
        cmd.Parameters.AddWithValue(item.Name);
        cmd.Parameters.AddWithValue(item.EnqueuedAt);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task FailAsync(AiIndexQueueItem item, string error, DateTimeOffset nextAttempt, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand(
            "UPDATE frogframe_ai_index_queue SET attempts = attempts + 1, last_error = $5, next_attempt_at = $6 " +
            "WHERE tenant_id = $1 AND source_doctype = $2 AND source_name = $3 AND enqueued_at = $4");
        cmd.Parameters.AddWithValue(item.TenantId);
        cmd.Parameters.AddWithValue(item.DocType);
        cmd.Parameters.AddWithValue(item.Name);
        cmd.Parameters.AddWithValue(item.EnqueuedAt);
        cmd.Parameters.AddWithValue(error.Length > 500 ? error[..500] : error);
        cmd.Parameters.AddWithValue(nextAttempt);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---------------------------------------------------------------- vectors (plan M7, needs migration 054 / enable-pgvector.sql)

    private bool? _vectors;
    private DateTimeOffset _vectorsCheckedAt;

    /// <summary>True when the embeddings table exists. A missing table is re-checked every minute, so enabling pgvector needs no restart.</summary>
    public bool SupportsVectors
    {
        get
        {
            var now = clock.GetUtcNow();
            if (_vectors == true || (_vectors == false && now - _vectorsCheckedAt < TimeSpan.FromMinutes(1))) return _vectors.Value;
            try
            {
                using var cmd = db.CreateCommand("SELECT to_regclass('frogframe_ai_embeddings') IS NOT NULL");
                _vectors = (bool)cmd.ExecuteScalar()!;
            }
            catch { _vectors = false; }
            _vectorsCheckedAt = now;
            return _vectors.Value;
        }
    }

    public async Task<IReadOnlyList<AiChunkToEmbed>> NextUnembeddedAsync(string model, int max, CancellationToken ct = default)
    {
        if (!SupportsVectors) return [];
        await using var cmd = db.CreateCommand(
            "SELECT c.id, c.tenant_id, coalesce(c.heading, ''), c.content FROM frogframe_ai_chunks c " +
            "WHERE NOT EXISTS (SELECT 1 FROM frogframe_ai_embeddings e WHERE e.chunk_id = c.id AND e.model = $1) ORDER BY c.id LIMIT $2");
        cmd.Parameters.AddWithValue(model);
        cmd.Parameters.AddWithValue(Math.Clamp(max, 1, 200));
        var list = new List<AiChunkToEmbed>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new AiChunkToEmbed(r.GetInt64(0), r.GetString(1), (r.GetString(2) is { Length: > 0 } h ? h + "\n" : "") + r.GetString(3)));
        return list;
    }

    /// <summary>pgvector's text form, "[0.1,0.2,...]", so no extra client plugin is needed.</summary>
    private static string VectorText(float[] v) =>
        "[" + string.Join(",", v.Select(x => x.ToString("R", System.Globalization.CultureInfo.InvariantCulture))) + "]";

    public async Task SaveEmbeddingsAsync(string model, IReadOnlyList<AiEmbeddingVector> vectors, CancellationToken ct = default)
    {
        if (!SupportsVectors || vectors.Count == 0) return;
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        foreach (var v in vectors)
        {
            // A chunk deleted while its text was being embedded simply has no row to attach to.
            await using var cmd = new NpgsqlCommand(
                "INSERT INTO frogframe_ai_embeddings (chunk_id, tenant_id, model, embedding) " +
                "SELECT c.id, c.tenant_id, $2, $3::vector FROM frogframe_ai_chunks c WHERE c.id = $1 ON CONFLICT (chunk_id, model) DO NOTHING", conn, tx);
            cmd.Parameters.AddWithValue(v.ChunkId);
            cmd.Parameters.AddWithValue(model);
            cmd.Parameters.AddWithValue(VectorText(v.Vector));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task<int> PurgeOtherModelsAsync(string activeModel, CancellationToken ct = default)
    {
        if (!SupportsVectors) return 0;
        await using var cmd = db.CreateCommand(
            "DELETE FROM frogframe_ai_embeddings WHERE model <> $1 AND NOT EXISTS " +
            "(SELECT 1 FROM frogframe_ai_chunks c WHERE NOT EXISTS (SELECT 1 FROM frogframe_ai_embeddings e WHERE e.chunk_id = c.id AND e.model = $1))");
        cmd.Parameters.AddWithValue(activeModel);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<(int Embedded, int Total)> EmbeddingCoverageAsync(string model, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand(SupportsVectors
            ? "SELECT (SELECT COUNT(*) FROM frogframe_ai_embeddings WHERE model = $1), (SELECT COUNT(*) FROM frogframe_ai_chunks)"
            : "SELECT 0::bigint, (SELECT COUNT(*) FROM frogframe_ai_chunks) WHERE $1::text IS NOT NULL");
        cmd.Parameters.AddWithValue(model);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ((int)r.GetInt64(0), (int)r.GetInt64(1)) : (0, 0);
    }

    /// <summary>
    /// Reciprocal Rank Fusion (k = 60) of the full-text and the cosine ranking. Both legs are cut to the best N BEFORE ranking
    /// (the plan's draft ranked first and limited later, which keeps arbitrary rows). Same access limits as the lexical search.
    /// </summary>
    public async Task<IReadOnlyList<AiKnowledgeHit>> SearchHybridAsync(string tenantId, string query, float[] queryVector, string model,
        IReadOnlyCollection<string> readableDocTypes, IReadOnlyCollection<(string DocType, string Name)> sharedNames, int candidates, CancellationToken ct = default)
    {
        if (!SupportsVectors) return await SearchAsync(tenantId, query, readableDocTypes, sharedNames, candidates, ct);
        if (readableDocTypes.Count == 0 && sharedNames.Count == 0) return [];
        var terms = AiChunker.Terms(query);
        var tsQuery = terms.Count == 0 ? "" : string.Join(" | ", terms);

        const string sql = """
            WITH allowed AS (
                SELECT s.id FROM frogframe_ai_sources s
                WHERE s.tenant_id = $1 AND s.status = 'ready'
                  AND (s.source_doctype = ANY($3) OR (s.source_doctype || E'\u001f' || s.source_name) = ANY($4))
            ),
            lexical AS (
                SELECT id, ROW_NUMBER() OVER (ORDER BY rank DESC) AS r_lex FROM (
                    SELECT c.id, ts_rank_cd(c.tsv, to_tsquery('simple', $2)) AS rank
                    FROM frogframe_ai_chunks c JOIN allowed a ON a.id = c.source_id
                    WHERE $2 <> '' AND c.tsv @@ to_tsquery('simple', $2)
                    ORDER BY rank DESC LIMIT $5
                ) t
            ),
            semantic AS (
                SELECT id, ROW_NUMBER() OVER (ORDER BY dist) AS r_vec FROM (
                    SELECT c.id, e.embedding <=> $7::vector AS dist
                    FROM frogframe_ai_embeddings e
                    JOIN frogframe_ai_chunks c ON c.id = e.chunk_id
                    JOIN allowed a ON a.id = c.source_id
                    WHERE e.model = $6
                    ORDER BY e.embedding <=> $7::vector LIMIT $5
                ) t
            ),
            fused AS (
                SELECT COALESCE(l.id, v.id) AS id,
                       (COALESCE(1.0::float8 / (60 + l.r_lex), 0.0::float8) + COALESCE(1.0::float8 / (60 + v.r_vec), 0.0::float8)) AS score
                FROM lexical l FULL OUTER JOIN semantic v ON l.id = v.id
            )
            SELECT s.source_doctype, s.source_name, s.title, s.url, c.heading, c.content, f.score::float8
            FROM fused f
            JOIN frogframe_ai_chunks c ON c.id = f.id
            JOIN frogframe_ai_sources s ON s.id = c.source_id
            ORDER BY f.score DESC
            LIMIT $5
            """;
        await using var cmd = db.CreateCommand(sql);
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(tsQuery);
        cmd.Parameters.Add(new NpgsqlParameter { Value = readableDocTypes.ToArray(), NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text });
        cmd.Parameters.Add(new NpgsqlParameter { Value = sharedNames.Select(x => x.DocType + "\u001f" + x.Name).ToArray(), NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text });
        cmd.Parameters.AddWithValue(Math.Clamp(candidates, 1, 100));
        cmd.Parameters.AddWithValue(model);
        cmd.Parameters.AddWithValue(VectorText(queryVector));

        var hits = new List<AiKnowledgeHit>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            hits.Add(new AiKnowledgeHit(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.GetString(5), r.GetDouble(6)));
        return hits;
    }
}
