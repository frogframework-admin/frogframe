using System.Text.Json;
using System.Runtime.ExceptionServices;
using Framework.Documents;
using Framework.Metadata;
using Framework.Notifications;
using Framework.Persistence;
using Framework.Preferences;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using NpgsqlTypes;

namespace Framework.Persistence.PostgreSql;

/// <summary>
/// Store PostgreSQL untuk dokumen, audit, outbox, dan nomor seri. Satu CommitAsync = satu transaksi database:
/// dokumen, audit, dan event outbox tersimpan bersama atau tidak sama sekali (RFC §6, §12).
/// </summary>
public sealed class PostgresDocumentStore(NpgsqlDataSource db, IServiceProvider services) : IDocumentStore, IOutboxStore, IDatabaseHealthCheck, Framework.Mining.IAuditLogReader
{
    public string ProviderName => "postgresql";

    public async Task<bool> CheckHealthAsync(CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand("SELECT 1");
        var res = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return res is not null;
    }

    // IMetadataProvider di-resolve saat dipakai (bukan di konstruktor) karena MetadataRegistry sendiri
    // bergantung pada store metadata di database yang sama.
    private IMetadataProvider Metadata => services.GetRequiredService<IMetadataProvider>();

    private CompiledDocType? Meta(string docType) => Metadata.Current.TryGet(docType, out var m) ? m : null;

    private const string Columns =
        "d.tenant_id, d.doctype, d.name, d.owner, d.docstatus, d.workflow_state, d.created, d.modified, d.modified_by, " +
        "d.version, d.schema_version, d.workflow_version, d.amended_from, d.data::text, d.deleted_at, d.deleted_by";

    private Document ReadDocument(NpgsqlDataReader r)
    {
        var docType = r.GetString(1);
        return new Document
        {
            TenantId = r.GetString(0), DocType = docType, Name = r.GetString(2), Owner = r.GetString(3),
            DocStatus = r.GetInt16(4), WorkflowState = r.IsDBNull(5) ? null : r.GetString(5),
            Created = r.GetFieldValue<DateTimeOffset>(6), Modified = r.GetFieldValue<DateTimeOffset>(7), ModifiedBy = r.GetString(8),
            Version = r.GetInt32(9), SchemaVersion = r.GetInt32(10), WorkflowVersion = r.IsDBNull(11) ? null : r.GetInt32(11),
            AmendedFrom = r.IsDBNull(12) ? null : r.GetString(12),
            Data = JsonCodec.Read(r.GetString(13), Meta(docType), Meta),
            DeletedAt = r.IsDBNull(14) ? null : r.GetFieldValue<DateTimeOffset>(14),
            DeletedBy = r.IsDBNull(15) ? null : r.GetString(15),
        };
    }

    public async Task<Document?> GetAsync(string tenantId, string docType, string name, CancellationToken ct = default)
    {
        // Inside a save operation the same master is often read several times: read it once (DocumentReadScope).
        if (DocumentReadScope.TryGet(tenantId, docType, name, out var cached)) return cached;
        await using var cmd = db.CreateCommand($"SELECT {Columns} FROM frogframe_documents d WHERE d.tenant_id = $1 AND d.doctype = $2 AND d.name = $3 AND d.deleted_at IS NULL");
        cmd.Parameters.AddWithValue(tenantId); cmd.Parameters.AddWithValue(docType); cmd.Parameters.AddWithValue(name);
        Document? doc;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            doc = await r.ReadAsync(ct) ? ReadDocument(r) : null;
        DocumentReadScope.Remember(tenantId, docType, name, doc);
        return doc;
    }

    public async Task<Document?> GetDeletedAsync(string tenantId, string docType, string name, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand($"SELECT {Columns} FROM frogframe_documents d WHERE d.tenant_id = $1 AND d.doctype = $2 AND d.name = $3 AND d.deleted_at IS NOT NULL");
        cmd.Parameters.AddWithValue(tenantId); cmd.Parameters.AddWithValue(docType); cmd.Parameters.AddWithValue(name);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadDocument(r) : null;
    }

    public async Task<QueryResult> QueryAsync(StoreQuery q, CancellationToken ct = default)
    {
        var b = new SqlQueryBuilder(Meta(q.DocType));
        var where = new List<string>
        {
            $"d.tenant_id = {b.Param(q.TenantId, NpgsqlDbType.Text)}",
            $"d.doctype = {b.Param(q.DocType, NpgsqlDbType.Text)}",
            "d.deleted_at IS NULL",
            b.Scope(q.Scope)
        };
        where.AddRange(q.Filters.Select(b.Filter));
        if (!string.IsNullOrWhiteSpace(q.Search)) where.Add(b.Search(q.Search, q.SearchFields));
        var whereSql = string.Join(" AND ", where);
        var whereParamCount = b.Parameters.Count;
        var order = b.OrderBy(q.Sort);
        var skip = b.Param(q.Skip, NpgsqlDbType.Integer);
        var take = b.Param(q.Take, NpgsqlDbType.Integer);

        await using var conn = await db.OpenConnectionAsync(ct);
        var items = new List<Document>();
        await using (var cmd = new NpgsqlCommand($"SELECT {Columns} FROM frogframe_documents d WHERE {whereSql} ORDER BY {order} OFFSET {skip} LIMIT {take}", conn))
        {
            foreach (var p in b.Parameters) cmd.Parameters.Add(p.Clone());
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) items.Add(ReadDocument(r));
        }

        // Optimization: when fetching the first page (Skip == 0) and fewer rows than Take are returned,
        // the total count is simply items.Count — avoiding a second SQL query and 400+ index planner overhead.
        if ((q.Skip == 0 && items.Count < q.Take) || !q.CountTotal)
        {
            return new QueryResult(items, items.Count, false);
        }

        int total;
        // Hitungan dibatasi: berhenti memindai setelah CountCap+1 baris (jutaan baris tidak dihitung satu per satu).
        await using (var count = new NpgsqlCommand($"SELECT count(*) FROM (SELECT 1 FROM frogframe_documents d WHERE {whereSql} LIMIT {QueryLimits.CountCap + 1}) AS capped", conn))
        {
            // Query hitung hanya memakai parameter WHERE (bukan ORDER BY / OFFSET / LIMIT).
            foreach (var p in b.Parameters.Take(whereParamCount)) count.Parameters.Add(p.Clone());
            total = Convert.ToInt32(await count.ExecuteScalarAsync(ct));
        }
        var capped = total > QueryLimits.CountCap;
        if (capped) total = QueryLimits.CountCap;
        return new QueryResult(items, total, capped);
    }

    public async Task<QueryResult> QueryDeletedAsync(string tenantId, string? docType, string? search, int skip, int take, CancellationToken ct = default, DateTimeOffset? deletedBefore = null)
    {
        var where = new List<string> { "d.tenant_id = $1", "d.deleted_at IS NOT NULL" };
        var args = new List<object> { tenantId };
        if (!string.IsNullOrWhiteSpace(docType))
        {
            args.Add(docType.Trim());
            where.Add($"d.doctype = ${args.Count}");
        }
        if (deletedBefore is { } before)
        {
            args.Add(before);
            where.Add($"d.deleted_at < ${args.Count}");
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            args.Add($"%{search.Trim()}%");
            var idx = args.Count;
            where.Add($"(d.name ILIKE ${idx} OR d.doctype ILIKE ${idx} OR COALESCE(d.deleted_by, '') ILIKE ${idx})");
        }
        var whereSql = string.Join(" AND ", where);
        var safeSkip = Math.Max(0, skip);
        var safeTake = Math.Clamp(take, 1, 1000);

        await using var conn = await db.OpenConnectionAsync(ct);
        var items = new List<Document>();
        await using (var cmd = new NpgsqlCommand(
            $"SELECT {Columns} FROM frogframe_documents d WHERE {whereSql} ORDER BY d.deleted_at DESC, d.name ASC OFFSET {safeSkip} LIMIT {safeTake}", conn))
        {
            foreach (var a in args) cmd.Parameters.AddWithValue(a);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) items.Add(ReadDocument(r));
        }

        int total;
        await using (var count = new NpgsqlCommand(
            $"SELECT count(*) FROM (SELECT 1 FROM frogframe_documents d WHERE {whereSql} LIMIT {QueryLimits.CountCap + 1}) AS capped", conn))
        {
            foreach (var a in args) count.Parameters.AddWithValue(a);
            total = Convert.ToInt32(await count.ExecuteScalarAsync(ct));
        }
        var capped = total > QueryLimits.CountCap;
        if (capped) total = QueryLimits.CountCap;
        return new QueryResult(items, total, capped);
    }

    public async Task<string> NextNameAsync(string tenantId, string docType, string pattern, DateTimeOffset now, CancellationToken ct = default)
    {
        var (prefix, width, suffix) = NamingPattern.Parse(pattern, docType, now);
        // Atomik dan aman untuk banyak instance aplikasi.
        await using var cmd = db.CreateCommand(
            "INSERT INTO frogframe_series (tenant_id, doctype, prefix, current) VALUES ($1, $2, $3, 1) " +
            "ON CONFLICT (tenant_id, doctype, prefix) DO UPDATE SET current = frogframe_series.current + 1 RETURNING current");
        cmd.Parameters.AddWithValue(tenantId); cmd.Parameters.AddWithValue(docType); cmd.Parameters.AddWithValue(prefix);
        var next = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        return prefix + next.ToString(new string('0', width)) + suffix;
    }

    public async Task CommitAsync(UnitOfWork uow, CancellationToken ct = default)
    {
        // Never serve a cached read of a document this unit of work writes (whether or not the commit succeeds).
        DocumentReadScope.Forget(uow);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            var docTypes = uow.Upserts.Select(x => x.Doc.DocType)
                .Concat(uow.SoftDeletes.Select(x => x.DocType))
                .Concat(uow.Restores.Select(x => x.DocType))
                .Concat(uow.Deletes.Select(x => x.DocType)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            // Shared DocType locks (in a fixed order) and the published schema versions, in one round trip.
            var schemaVersions = await LockAndReadSchemaVersions(conn, tx, docTypes, ct);

            foreach (var (doc, expected) in uow.Upserts)
            {
                var activeVersion = schemaVersions[doc.DocType];
                if (doc.SchemaVersion != activeVersion)
                    throw new InvalidOperationException($"Schema dokumen versi {doc.SchemaVersion} tidak sesuai metadata aktif versi {activeVersion} untuk '{doc.DocType}'. Muat ulang aplikasi atau dokumen.");
                if (expected is null) await InsertDocument(conn, tx, doc, ct);
                else await UpdateDocument(conn, tx, doc, expected.Value, ct);
            }
            foreach (var (tenant, docType, name, expected, deletedAt, deletedBy) in uow.SoftDeletes)
            {
                await using var softDel = new NpgsqlCommand(
                    "UPDATE frogframe_documents SET deleted_at = $1, deleted_by = $2, version = version + 1 " +
                    "WHERE tenant_id = $3 AND doctype = $4 AND name = $5 AND version = $6 AND deleted_at IS NULL", conn, tx);
                softDel.Parameters.AddWithValue(deletedAt); softDel.Parameters.AddWithValue(deletedBy);
                softDel.Parameters.AddWithValue(tenant); softDel.Parameters.AddWithValue(docType); softDel.Parameters.AddWithValue(name); softDel.Parameters.AddWithValue(expected);
                if (await softDel.ExecuteNonQueryAsync(ct) == 0)
                    throw new ConcurrencyException(name, expected, await CurrentVersion(conn, tx, tenant, docType, name, ct));
            }
            foreach (var (tenant, docType, name, expected) in uow.Restores)
            {
                await using var restore = new NpgsqlCommand(
                    "UPDATE frogframe_documents SET deleted_at = NULL, deleted_by = NULL, version = version + 1 " +
                    "WHERE tenant_id = $1 AND doctype = $2 AND name = $3 AND version = $4 AND deleted_at IS NOT NULL", conn, tx);
                restore.Parameters.AddWithValue(tenant); restore.Parameters.AddWithValue(docType); restore.Parameters.AddWithValue(name); restore.Parameters.AddWithValue(expected);
                if (await restore.ExecuteNonQueryAsync(ct) == 0)
                    throw new ConcurrencyException(name, expected, await CurrentVersion(conn, tx, tenant, docType, name, ct));
            }
            foreach (var (tenant, docType, name, expected) in uow.Deletes)
            {
                await using var del = new NpgsqlCommand("DELETE FROM frogframe_documents WHERE tenant_id = $1 AND doctype = $2 AND name = $3 AND version = $4", conn, tx);
                del.Parameters.AddWithValue(tenant); del.Parameters.AddWithValue(docType); del.Parameters.AddWithValue(name); del.Parameters.AddWithValue(expected);
                if (await del.ExecuteNonQueryAsync(ct) == 0)
                    throw new ConcurrencyException(name, expected, await CurrentVersion(conn, tx, tenant, docType, name, ct));
            }

            var handlers = services.GetServices<IPostgresUnitOfWorkExtensionHandler>().ToList();
            var pendingExtensions = uow.Extensions.ToList();
            foreach (var handler in handlers)
            {
                var handled = pendingExtensions.Where(handler.CanHandle).ToList();
                if (handled.Count == 0) continue;
                await handler.ApplyAsync(handled, conn, tx, ct);
                pendingExtensions.RemoveAll(handled.Contains);
            }
            if (pendingExtensions.Count > 0)
                throw new InvalidOperationException($"No PostgreSQL handler is registered for unit-of-work extension '{pendingExtensions[0].Payload.GetType().Name}'.");

            // Audit entries and outbox events in one round trip.
            if (uow.Audits.Count + uow.Outbox.Count > 0)
            {
                await using var batch = new NpgsqlBatch(conn, tx);
                foreach (var a in uow.Audits)
                {
                    var ins = new NpgsqlBatchCommand(
                        "INSERT INTO frogframe_audit (tenant_id, doctype, doc_name, action, actor, at, changes, comment, from_state, to_state, workflow_version, schema_version) " +
                        "VALUES ($1,$2,$3,$4,$5,$6,$7::jsonb,$8,$9,$10,$11,$12)");
                    ins.Parameters.AddWithValue(a.TenantId); ins.Parameters.AddWithValue(a.DocType); ins.Parameters.AddWithValue(a.DocName);
                    ins.Parameters.AddWithValue(a.Action); ins.Parameters.AddWithValue(a.Actor); ins.Parameters.AddWithValue(a.At);
                    ins.Parameters.AddWithValue(JsonSerializer.Serialize(a.Changes));
                    ins.Parameters.AddWithValue((object?)a.Comment ?? DBNull.Value); ins.Parameters.AddWithValue((object?)a.FromState ?? DBNull.Value);
                    ins.Parameters.AddWithValue((object?)a.ToState ?? DBNull.Value); ins.Parameters.AddWithValue((object?)a.WorkflowVersion ?? DBNull.Value);
                    ins.Parameters.AddWithValue(a.SchemaVersion);
                    batch.BatchCommands.Add(ins);
                }
                foreach (var m in uow.Outbox)
                {
                    var ins = new NpgsqlBatchCommand(
                        "INSERT INTO frogframe_outbox (id, tenant_id, type, payload, idempotency_key, created_at) VALUES ($1,$2,$3,$4::jsonb,$5,$6) " +
                        "ON CONFLICT (idempotency_key) DO NOTHING");
                    ins.Parameters.AddWithValue(m.Id); ins.Parameters.AddWithValue(m.TenantId); ins.Parameters.AddWithValue(m.Type);
                    ins.Parameters.AddWithValue(JsonSerializer.Serialize(m.Payload)); ins.Parameters.AddWithValue(m.IdempotencyKey); ins.Parameters.AddWithValue(m.CreatedAt);
                    batch.BatchCommands.Add(ins);
                }
                await batch.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct); // constraint trigger keseimbangan GL berjalan di sini
        }
        catch (PostgresException ex)
        {
            await SafeRollbackAsync(tx);
            var translated = services.GetServices<IPostgresUnitOfWorkExtensionHandler>()
                .Select(handler => handler.TranslateException(ex)).FirstOrDefault(exception => exception is not null);
            if (translated is not null) ExceptionDispatchInfo.Capture(translated).Throw();
            throw;
        }
        catch
        {
            await SafeRollbackAsync(tx);
            throw;
        }
    }

    private static async Task SafeRollbackAsync(NpgsqlTransaction tx)
    {
        try
        {
            await tx.RollbackAsync(CancellationToken.None);
        }
        catch
        {
            // When the underlying stream times out or breaks, Npgsql disposes the transaction automatically;
            // swallowing rollback errors preserves the original exception for the caller.
        }
    }

    /// <summary>
    /// Takes the shared advisory lock of each DocType (same order as before: sorted), so a concurrent metadata publish
    /// waits, and reads each DocType's published schema version, all in one round trip. The server runs the
    /// statements in order, so every version is read after its lock is held.
    /// </summary>
    private static async Task<Dictionary<string, int>> LockAndReadSchemaVersions(NpgsqlConnection conn, NpgsqlTransaction tx, IReadOnlyList<string> docTypes, CancellationToken ct)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        if (docTypes.Count == 0) return result;
        await using var batch = new NpgsqlBatch(conn, tx);
        foreach (var docType in docTypes)
        {
            var lockCmd = new NpgsqlBatchCommand("SELECT pg_advisory_xact_lock_shared(hashtext('FrogFrame.doctype'), hashtext($1))");
            lockCmd.Parameters.AddWithValue(docType);
            var versionCmd = new NpgsqlBatchCommand("SELECT version FROM frogframe_metadata_versions WHERE doctype=$1 AND status='Published'");
            versionCmd.Parameters.AddWithValue(docType);
            batch.BatchCommands.Add(lockCmd);
            batch.BatchCommands.Add(versionCmd);
        }
        await using var r = await batch.ExecuteReaderAsync(ct);
        for (var i = 0; i < docTypes.Count; i++)
        {
            if (i > 0) await r.NextResultAsync(ct);   // lock result
            await r.NextResultAsync(ct);              // version result
            result[docTypes[i]] = await r.ReadAsync(ct) && !r.IsDBNull(0)
                ? r.GetInt32(0)
                : throw new InvalidOperationException($"Tidak ada metadata Published untuk DocType '{docTypes[i]}'.");
        }
        return result;
    }

    private static async Task InsertDocument(NpgsqlConnection conn, NpgsqlTransaction tx, Document d, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO frogframe_documents (tenant_id, doctype, name, owner, docstatus, workflow_state, created, modified, modified_by, version, schema_version, workflow_version, amended_from, data) " +
            "VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14::jsonb)", conn, tx);
        AddDocumentParams(cmd, d);
        try { await cmd.ExecuteNonQueryAsync(ct); }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new InvalidStateException($"Nama {d.Name} sudah dipakai");
        }
    }

    private static async Task UpdateDocument(NpgsqlConnection conn, NpgsqlTransaction tx, Document d, int expected, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "UPDATE frogframe_documents SET owner=$4, docstatus=$5, workflow_state=$6, created=$7, modified=$8, modified_by=$9, version=$10, " +
            "schema_version=$11, workflow_version=$12, amended_from=$13, data=$14::jsonb " +
            "WHERE tenant_id=$1 AND doctype=$2 AND name=$3 AND version=$15", conn, tx);
        AddDocumentParams(cmd, d);
        cmd.Parameters.AddWithValue(expected);
        if (await cmd.ExecuteNonQueryAsync(ct) == 0)
            throw new ConcurrencyException(d.Name, expected, await CurrentVersion(conn, tx, d.TenantId, d.DocType, d.Name, ct));
    }

    private static void AddDocumentParams(NpgsqlCommand cmd, Document d)
    {
        cmd.Parameters.AddWithValue(d.TenantId); cmd.Parameters.AddWithValue(d.DocType); cmd.Parameters.AddWithValue(d.Name);
        cmd.Parameters.AddWithValue(d.Owner); cmd.Parameters.AddWithValue((short)d.DocStatus);
        cmd.Parameters.AddWithValue((object?)d.WorkflowState ?? DBNull.Value);
        cmd.Parameters.AddWithValue(d.Created); cmd.Parameters.AddWithValue(d.Modified); cmd.Parameters.AddWithValue(d.ModifiedBy);
        cmd.Parameters.AddWithValue(d.Version); cmd.Parameters.AddWithValue(d.SchemaVersion);
        cmd.Parameters.AddWithValue((object?)d.WorkflowVersion ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)d.AmendedFrom ?? DBNull.Value);
        cmd.Parameters.AddWithValue(JsonCodec.Write(d.Data));
    }

    private static async Task<int> CurrentVersion(NpgsqlConnection conn, NpgsqlTransaction tx, string tenant, string docType, string name, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT version FROM frogframe_documents WHERE tenant_id=$1 AND doctype=$2 AND name=$3", conn, tx);
        cmd.Parameters.AddWithValue(tenant); cmd.Parameters.AddWithValue(docType); cmd.Parameters.AddWithValue(name);
        return await cmd.ExecuteScalarAsync(ct) is int v ? v : 0;
    }

    public async Task<IReadOnlyList<AuditEntry>> GetAuditAsync(string tenantId, string docType, string name, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand(
            "SELECT id, tenant_id, doctype, doc_name, action, actor, at, changes::text, comment, from_state, to_state, workflow_version, schema_version " +
            "FROM frogframe_audit WHERE tenant_id=$1 AND doctype=$2 AND doc_name=$3 ORDER BY id DESC");
        cmd.Parameters.AddWithValue(tenantId); cmd.Parameters.AddWithValue(docType); cmd.Parameters.AddWithValue(name);
        var list = new List<AuditEntry>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new AuditEntry
            {
                Id = r.GetInt64(0), TenantId = r.GetString(1), DocType = r.GetString(2), DocName = r.GetString(3),
                Action = r.GetString(4), Actor = r.GetString(5), At = r.GetFieldValue<DateTimeOffset>(6),
                Changes = JsonSerializer.Deserialize<List<FieldChange>>(r.GetString(7)) ?? [],
                Comment = r.IsDBNull(8) ? null : r.GetString(8), FromState = r.IsDBNull(9) ? null : r.GetString(9),
                ToState = r.IsDBNull(10) ? null : r.GetString(10), WorkflowVersion = r.IsDBNull(11) ? null : r.GetInt32(11),
                SchemaVersion = r.GetInt32(12),
            });
        return list;
    }

    public async Task<IReadOnlyList<AuditEntry>> ReadAuditAsync(string tenantId, string docType, IReadOnlyCollection<string> names,
        DateTimeOffset? from, int limit, CancellationToken ct = default)
    {
        if (names.Count == 0 || limit <= 0) return [];
        // Uses ix_audit_doctype_at (migration 046). Edits ("Diubah") are kept only for status-field mining; comments
        // and prints are never activities.
        await using var cmd = db.CreateCommand(
            "SELECT id, tenant_id, doctype, doc_name, action, actor, at, changes::text, comment, from_state, to_state, workflow_version, schema_version " +
            "FROM frogframe_audit WHERE tenant_id=$1 AND doctype=$2 AND doc_name = ANY($3) AND ($4::timestamptz IS NULL OR at >= $4) " +
            "AND action NOT IN ('Comment', 'Dicetak', 'Dihapus') ORDER BY at, id LIMIT $5");
        cmd.Parameters.AddWithValue(tenantId); cmd.Parameters.AddWithValue(docType);
        cmd.Parameters.Add(new NpgsqlParameter { Value = names.ToArray(), NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)from?.ToUniversalTime() ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.TimestampTz });
        cmd.Parameters.AddWithValue(limit);
        var list = new List<AuditEntry>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new AuditEntry
            {
                Id = r.GetInt64(0), TenantId = r.GetString(1), DocType = r.GetString(2), DocName = r.GetString(3),
                Action = r.GetString(4), Actor = r.GetString(5), At = r.GetFieldValue<DateTimeOffset>(6),
                Changes = JsonSerializer.Deserialize<List<FieldChange>>(r.GetString(7)) ?? [],
                Comment = r.IsDBNull(8) ? null : r.GetString(8), FromState = r.IsDBNull(9) ? null : r.GetString(9),
                ToState = r.IsDBNull(10) ? null : r.GetString(10), WorkflowVersion = r.IsDBNull(11) ? null : r.GetInt32(11),
                SchemaVersion = r.GetInt32(12),
            });
        return list;
    }

    public async Task<DocumentLinkReference?> FindFirstLinkAsync(
        string tenantId,
        string targetDocType,
        string targetName,
        IReadOnlyList<DocTypeLinkDef> linkDefs,
        CancellationToken ct = default)
    {
        if (linkDefs.Count == 0) return null;

        await using var conn = await db.OpenConnectionAsync(ct);

        foreach (var def in linkDefs)
        {
            string patternJson;
            if (!def.IsChildTable)
            {
                patternJson = JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    [def.FieldName] = targetName
                });
            }
            else
            {
                patternJson = JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    [def.TableFieldName!] = new[] { new Dictionary<string, string> { [def.FieldName] = targetName } }
                });
            }

            await using var cmd = new NpgsqlCommand(
                "SELECT doctype, name FROM frogframe_documents " +
                "WHERE tenant_id = $1 AND doctype = $2 AND docstatus != 2 AND deleted_at IS NULL " +
                "AND NOT (doctype = $3 AND name = $4) " +
                "AND data @> $5::jsonb " +
                "LIMIT 1", conn);

            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(def.LinkingDocType);
            cmd.Parameters.AddWithValue(targetDocType);
            cmd.Parameters.AddWithValue(targetName);
            cmd.Parameters.AddWithValue(patternJson);

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                var linkingDocType = reader.GetString(0);
                var linkingDocName = reader.GetString(1);
                return new DocumentLinkReference(linkingDocType, linkingDocName, def.FieldName, def.FieldLabel);
            }
        }

        return null;
    }

    /// <summary>
    /// Tables keyed by (tenant, doctype, document name) that must follow a rename.
    /// <para>
    /// Three tables that also store a document name are deliberately absent: <c>frogframe_webhook_deliveries</c>,
    /// <c>frogframe_server_script_runs</c> and <c>frogframe_auto_repeat_runs</c>. None of them records a
    /// doctype, so an update could only match on the name and would corrupt rows belonging to a different
    /// DocType that happens to use the same one. They are also append-only logs of what already happened —
    /// a webhook really was delivered carrying the old name, and rewriting that would falsify the record.
    /// </para>
    /// </summary>
    private static readonly (string Table, string DocTypeColumn, string NameColumn)[] RenameFollowTables =
    [
        ("frogframe_attachments",   "doctype",           "doc_name"),
        ("frogframe_files",         "doctype",           "doc_name"),
        ("frogframe_audit",         "doctype",           "doc_name"),
        ("frogframe_assignments",   "doctype",           "doc_name"),
        ("frogframe_bookmarks",     "doctype",           "doc_name"),
        ("frogframe_doc_follows",   "doctype",           "doc_name"),
        ("frogframe_doc_shares",    "doctype",           "doc_name"),
        ("frogframe_doc_tags",      "doctype",           "doc_name"),
        ("frogframe_notifications", "doctype",           "doc_name"),
        ("frogframe_auto_repeats",  "reference_doctype", "reference_docname"),
        ("frogframe_communications","reference_doctype", "reference_name")
    ];

    public async Task<RenameOutcome> RenameAsync(RenameCommand c, CancellationToken ct = default)
    {
        // A rename changes what BOTH names resolve to, so neither may survive in this operation's read cache.
        DocumentReadScope.Forget(c.TenantId, c.DocType, c.OldName);
        DocumentReadScope.Forget(c.TenantId, c.DocType, c.NewName);

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            // The document row. Matching on version takes the row lock and enforces optimistic concurrency
            // in one statement, so nothing can save over the document while its references are being rewritten.
            await using (var cmd = new NpgsqlCommand(
                "UPDATE frogframe_documents SET name = $1, version = version + 1, modified = $2, modified_by = $3 " +
                "WHERE tenant_id = $4 AND doctype = $5 AND name = $6 AND version = $7 AND deleted_at IS NULL", conn, tx))
            {
                cmd.Parameters.AddWithValue(c.NewName); cmd.Parameters.AddWithValue(c.ModifiedAt);
                cmd.Parameters.AddWithValue(c.ModifiedBy); cmd.Parameters.AddWithValue(c.TenantId);
                cmd.Parameters.AddWithValue(c.DocType); cmd.Parameters.AddWithValue(c.OldName);
                cmd.Parameters.AddWithValue(c.ExpectedVersion);
                if (await cmd.ExecuteNonQueryAsync(ct) == 0)
                    throw new ConcurrencyException(c.OldName, c.ExpectedVersion,
                        await CurrentVersion(conn, tx, c.TenantId, c.DocType, c.OldName, ct));
            }

            // A DocType named "field:x" keeps the name in that field as well. It is read-only after the first
            // save, so unless the rename carries it the document ends up disagreeing with its own key.
            if (c.NamingFieldName is not null)
            {
                await using var cmd = new NpgsqlCommand(
                    "UPDATE frogframe_documents SET data = jsonb_set(data, ARRAY[$1]::text[], to_jsonb($2::text)) " +
                    "WHERE tenant_id = $3 AND doctype = $4 AND name = $2", conn, tx);
                cmd.Parameters.AddWithValue(c.NamingFieldName); cmd.Parameters.AddWithValue(c.NewName);
                cmd.Parameters.AddWithValue(c.TenantId); cmd.Parameters.AddWithValue(c.DocType);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            var touched = new HashSet<(string DocType, string Name)>();

            // Amendment chains point at a document name but are not Link fields, so IncomingLinks never sees them.
            await using (var cmd = new NpgsqlCommand(
                "UPDATE frogframe_documents SET amended_from = $1 " +
                "WHERE tenant_id = $2 AND doctype = $3 AND amended_from = $4 RETURNING doctype, name", conn, tx))
            {
                cmd.Parameters.AddWithValue(c.NewName); cmd.Parameters.AddWithValue(c.TenantId);
                cmd.Parameters.AddWithValue(c.DocType); cmd.Parameters.AddWithValue(c.OldName);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) touched.Add((r.GetString(0), r.GetString(1)));
            }

            foreach (var def in c.LinkDefs)
            {
                // Unlike the delete check, cancelled and trashed documents ARE rewritten. The old name stops
                // existing, so any reference left behind becomes a dangling link — and a trashed document
                // carrying one cannot be restored, because restore verifies its links resolve.
                if (!def.IsChildTable)
                {
                    var pattern = JsonSerializer.Serialize(new Dictionary<string, string> { [def.FieldName] = c.OldName });
                    await using var cmd = new NpgsqlCommand(
                        "UPDATE frogframe_documents SET data = jsonb_set(data, ARRAY[$1]::text[], to_jsonb($2::text)) " +
                        "WHERE tenant_id = $3 AND doctype = $4 AND data @> $5::jsonb AND data->>$1 = $6 " +
                        "RETURNING doctype, name", conn, tx);
                    cmd.Parameters.AddWithValue(def.FieldName); cmd.Parameters.AddWithValue(c.NewName);
                    cmd.Parameters.AddWithValue(c.TenantId); cmd.Parameters.AddWithValue(def.LinkingDocType);
                    cmd.Parameters.AddWithValue(pattern); cmd.Parameters.AddWithValue(c.OldName);
                    await using var r = await cmd.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct)) touched.Add((r.GetString(0), r.GetString(1)));
                }
                else if (def.TableFieldName is not null)
                {
                    var pattern = JsonSerializer.Serialize(new Dictionary<string, object>
                    {
                        [def.TableFieldName] = new[] { new Dictionary<string, string> { [def.FieldName] = c.OldName } }
                    });
                    // WITH ORDINALITY plus the ORDER BY is load-bearing: child row order is meaningful, and
                    // jsonb_agg over an unordered subquery is free to return the rows rearranged.
                    await using var cmd = new NpgsqlCommand(
                        "UPDATE frogframe_documents SET data = jsonb_set(data, ARRAY[$1]::text[], (" +
                        "  SELECT jsonb_agg(CASE WHEN elem->>$2 = $3 " +
                        "                        THEN jsonb_set(elem, ARRAY[$2]::text[], to_jsonb($4::text)) " +
                        "                        ELSE elem END ORDER BY ord) " +
                        "    FROM jsonb_array_elements(data->$1) WITH ORDINALITY AS t(elem, ord))) " +
                        "WHERE tenant_id = $5 AND doctype = $6 AND jsonb_typeof(data->$1) = 'array' " +
                        "  AND data @> $7::jsonb RETURNING doctype, name", conn, tx);
                    cmd.Parameters.AddWithValue(def.TableFieldName); cmd.Parameters.AddWithValue(def.FieldName);
                    cmd.Parameters.AddWithValue(c.OldName); cmd.Parameters.AddWithValue(c.NewName);
                    cmd.Parameters.AddWithValue(c.TenantId); cmd.Parameters.AddWithValue(def.LinkingDocType);
                    cmd.Parameters.AddWithValue(pattern);
                    await using var r = await cmd.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct)) touched.Add((r.GetString(0), r.GetString(1)));
                }
            }

            var supporting = 0;
            foreach (var (table, docTypeCol, nameCol) in RenameFollowTables)
            {
                await using var cmd = new NpgsqlCommand(
                    $"UPDATE {table} SET {nameCol} = $1 WHERE tenant_id = $2 AND {docTypeCol} = $3 AND {nameCol} = $4",
                    conn, tx);
                cmd.Parameters.AddWithValue(c.NewName); cmd.Parameters.AddWithValue(c.TenantId);
                cmd.Parameters.AddWithValue(c.DocType); cmd.Parameters.AddWithValue(c.OldName);
                supporting += await cmd.ExecuteNonQueryAsync(ct);
            }

            await using (var batch = new NpgsqlBatch(conn, tx))
            {
                var a = c.Audit;
                var ins = new NpgsqlBatchCommand(
                    "INSERT INTO frogframe_audit (tenant_id, doctype, doc_name, action, actor, at, changes, comment, from_state, to_state, workflow_version, schema_version) " +
                    "VALUES ($1,$2,$3,$4,$5,$6,$7::jsonb,$8,$9,$10,$11,$12)");
                ins.Parameters.AddWithValue(a.TenantId); ins.Parameters.AddWithValue(a.DocType); ins.Parameters.AddWithValue(a.DocName);
                ins.Parameters.AddWithValue(a.Action); ins.Parameters.AddWithValue(a.Actor); ins.Parameters.AddWithValue(a.At);
                ins.Parameters.AddWithValue(JsonSerializer.Serialize(a.Changes));
                ins.Parameters.AddWithValue((object?)a.Comment ?? DBNull.Value); ins.Parameters.AddWithValue((object?)a.FromState ?? DBNull.Value);
                ins.Parameters.AddWithValue((object?)a.ToState ?? DBNull.Value); ins.Parameters.AddWithValue((object?)a.WorkflowVersion ?? DBNull.Value);
                ins.Parameters.AddWithValue(a.SchemaVersion);
                batch.BatchCommands.Add(ins);

                foreach (var m in c.Events)
                {
                    var evt = new NpgsqlBatchCommand(
                        "INSERT INTO frogframe_outbox (id, tenant_id, type, payload, idempotency_key, created_at) VALUES ($1,$2,$3,$4::jsonb,$5,$6) " +
                        "ON CONFLICT (idempotency_key) DO NOTHING");
                    evt.Parameters.AddWithValue(m.Id); evt.Parameters.AddWithValue(m.TenantId); evt.Parameters.AddWithValue(m.Type);
                    evt.Parameters.AddWithValue(JsonSerializer.Serialize(m.Payload)); evt.Parameters.AddWithValue(m.IdempotencyKey);
                    evt.Parameters.AddWithValue(m.CreatedAt);
                    batch.BatchCommands.Add(evt);
                }

                await batch.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return new RenameOutcome(touched.Count, supporting);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await SafeRollbackAsync(tx);
            // The pre-check in DocumentService covers the ordinary case; this catches the race where another
            // session takes the name in between, and a trashed document still holding the primary key.
            throw new InvalidStateException(
                $"{c.DocType} '{c.NewName}' already exists, or a document in the Trash still holds that name.");
        }
        catch
        {
            await SafeRollbackAsync(tx);
            throw;
        }
    }

    // ---------------- Outbox ----------------

    private const string OutboxColumns = "id, tenant_id, type, payload::text, idempotency_key, created_at, attempts, next_attempt_at, processed_at, last_error, dead_lettered";

    private static OutboxMessage ReadOutbox(NpgsqlDataReader r) => new()
    {
        Id = r.GetGuid(0), TenantId = r.GetString(1), Type = r.GetString(2),
        Payload = JsonSerializer.Deserialize<Dictionary<string, string?>>(r.GetString(3)) ?? new(),
        IdempotencyKey = r.GetString(4), CreatedAt = r.GetFieldValue<DateTimeOffset>(5), Attempts = r.GetInt32(6),
        NextAttemptAt = r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7),
        ProcessedAt = r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8),
        LastError = r.IsDBNull(9) ? null : r.GetString(9), DeadLettered = r.GetBoolean(10),
    };

    /// <summary>
    /// Mengklaim pesan yang jatuh tempo dengan FOR UPDATE SKIP LOCKED + kunci sementara (locked_until),
    /// sehingga beberapa instance worker tidak memproses pesan yang sama secara bersamaan.
    /// </summary>
    public async Task<IReadOnlyList<OutboxMessage>> FetchDueAsync(DateTimeOffset now, int max, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand(
            $"UPDATE frogframe_outbox SET locked_until = now() + interval '2 minutes' WHERE id IN (" +
            "SELECT id FROM frogframe_outbox WHERE processed_at IS NULL AND NOT dead_lettered " +
            "AND (next_attempt_at IS NULL OR next_attempt_at <= $1) AND (locked_until IS NULL OR locked_until < now()) " +
            $"ORDER BY created_at LIMIT $2 FOR UPDATE SKIP LOCKED) RETURNING {OutboxColumns}");
        cmd.Parameters.AddWithValue(now); cmd.Parameters.AddWithValue(max);
        var list = new List<OutboxMessage>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(ReadOutbox(r));
        return list.OrderBy(m => m.CreatedAt).ToList();
    }

    public async Task UpdateAsync(OutboxMessage m, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand(
            "UPDATE frogframe_outbox SET attempts=$2, next_attempt_at=$3, processed_at=$4, last_error=$5, dead_lettered=$6, locked_until=NULL WHERE id=$1");
        cmd.Parameters.AddWithValue(m.Id); cmd.Parameters.AddWithValue(m.Attempts);
        cmd.Parameters.AddWithValue((object?)m.NextAttemptAt ?? DBNull.Value); cmd.Parameters.AddWithValue((object?)m.ProcessedAt ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)m.LastError ?? DBNull.Value); cmd.Parameters.AddWithValue(m.DeadLettered);
        await cmd.ExecuteScalarAsync(ct);
    }

    public async Task<int> PruneAsync(DateTimeOffset processedBefore, int max, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand(
            "DELETE FROM frogframe_outbox WHERE id IN (SELECT id FROM frogframe_outbox WHERE processed_at < $1 AND NOT dead_lettered LIMIT $2)");
        cmd.Parameters.AddWithValue(processedBefore);
        cmd.Parameters.AddWithValue(max);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task EnqueueAsync(OutboxMessage m, CancellationToken ct = default)
    {
        await using var ins = db.CreateCommand(
            "INSERT INTO frogframe_outbox (id, tenant_id, type, payload, idempotency_key, created_at) VALUES ($1,$2,$3,$4::jsonb,$5,$6) " +
            "ON CONFLICT (idempotency_key) DO NOTHING");
        ins.Parameters.AddWithValue(m.Id);
        ins.Parameters.AddWithValue(m.TenantId);
        ins.Parameters.AddWithValue(m.Type);
        ins.Parameters.AddWithValue(JsonSerializer.Serialize(m.Payload));
        ins.Parameters.AddWithValue(m.IdempotencyKey);
        ins.Parameters.AddWithValue(m.CreatedAt);
        await ins.ExecuteNonQueryAsync(ct);
    }

    public IReadOnlyList<OutboxMessage> Snapshot()
    {
        using var cmd = db.CreateCommand($"SELECT {OutboxColumns} FROM frogframe_outbox ORDER BY created_at DESC LIMIT 200");
        using var r = cmd.ExecuteReader();
        var list = new List<OutboxMessage>();
        while (r.Read()) list.Add(ReadOutbox(r));
        return list;
    }
}

public sealed class PostgresNotificationStore(NpgsqlDataSource db, IEnumerable<INotificationListener>? listeners = null) : INotificationStore
{
    private readonly INotificationListener[] _listeners = listeners?.ToArray() ?? [];

    public void Add(Notification n)
    {
        using var cmd = db.CreateCommand(
            "INSERT INTO frogframe_notifications (id, tenant_id, user_id, subject, body, doctype, doc_name, at, read, archived_at, category) VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11) ON CONFLICT (id) DO NOTHING");
        cmd.Parameters.AddWithValue(n.Id); cmd.Parameters.AddWithValue(n.TenantId); cmd.Parameters.AddWithValue(n.UserId);
        cmd.Parameters.AddWithValue(n.Subject); cmd.Parameters.AddWithValue(n.Body);
        cmd.Parameters.AddWithValue((object?)n.DocType ?? DBNull.Value); cmd.Parameters.AddWithValue((object?)n.DocName ?? DBNull.Value);
        cmd.Parameters.AddWithValue(n.At); cmd.Parameters.AddWithValue(n.Read);
        cmd.Parameters.AddWithValue((object?)n.ArchivedAt ?? DBNull.Value); cmd.Parameters.AddWithValue((object?)n.Category ?? DBNull.Value);
        // ON CONFLICT DO NOTHING: 0 rows = the notification was already in the inbox.
        if (cmd.ExecuteNonQuery() == 0) return;
        foreach (var listener in _listeners) listener.Added(n);
    }

    public IReadOnlyList<Notification> ForUser(string tenantId, string userId)
    {
        using var cmd = db.CreateCommand(
            "SELECT id, tenant_id, user_id, subject, body, doctype, doc_name, at, read, archived_at, category FROM frogframe_notifications WHERE tenant_id=$1 AND user_id=$2 ORDER BY at DESC LIMIT 200");
        cmd.Parameters.AddWithValue(tenantId); cmd.Parameters.AddWithValue(userId);
        using var r = cmd.ExecuteReader();
        var list = new List<Notification>();
        while (r.Read())
            list.Add(new Notification(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6), r.GetFieldValue<DateTimeOffset>(7), r.GetBoolean(8),
                r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9), r.IsDBNull(10) ? null : r.GetString(10)));
        return list;
    }

    public void MarkRead(string tenantId, string userId, Guid id)
    {
        using var cmd = db.CreateCommand("UPDATE frogframe_notifications SET read = true WHERE id=$1 AND tenant_id=$2 AND user_id=$3");
        cmd.Parameters.AddWithValue(id); cmd.Parameters.AddWithValue(tenantId); cmd.Parameters.AddWithValue(userId);
        cmd.ExecuteNonQuery();
    }

    public bool SupportsArchive => true;

    public void MarkUnread(string tenantId, string userId, Guid id)
    {
        using var cmd = db.CreateCommand("UPDATE frogframe_notifications SET read = false WHERE id=$1 AND tenant_id=$2 AND user_id=$3");
        cmd.Parameters.AddWithValue(id); cmd.Parameters.AddWithValue(tenantId); cmd.Parameters.AddWithValue(userId);
        cmd.ExecuteNonQuery();
    }

    public void SetArchived(string tenantId, string userId, Guid id, DateTimeOffset? at)
    {
        // Archiving also marks the notification read, so the unread badge never counts what the user put away.
        using var cmd = db.CreateCommand(at is null
            ? "UPDATE frogframe_notifications SET archived_at = NULL WHERE id=$1 AND tenant_id=$2 AND user_id=$3"
            : "UPDATE frogframe_notifications SET archived_at = $4, read = true WHERE id=$1 AND tenant_id=$2 AND user_id=$3");
        cmd.Parameters.AddWithValue(id); cmd.Parameters.AddWithValue(tenantId); cmd.Parameters.AddWithValue(userId);
        if (at is { } when) cmd.Parameters.AddWithValue(when);
        cmd.ExecuteNonQuery();
    }
}

public sealed class PostgresNotificationRuleStore(NpgsqlDataSource db) : INotificationRuleStore
{
    public async Task<IReadOnlyList<NotificationRule>> ListAsync(string tenantId, string? docType = null, bool onlyActive = false, CancellationToken ct = default)
    {
        var sql = "SELECT id, tenant_id, name, doctype, trigger, trigger_field, days_offset, condition, channel, receiver_type, receiver_value, subject_template, message_template, is_active, created_at, modified_at FROM frogframe_notification_rules WHERE tenant_id = $1";
        if (onlyActive) sql += " AND is_active = true";
        if (!string.IsNullOrEmpty(docType)) sql += " AND doctype = $2";
        sql += " ORDER BY modified_at DESC";

        await using var cmd = db.CreateCommand(sql);
        cmd.Parameters.AddWithValue(tenantId);
        if (!string.IsNullOrEmpty(docType)) cmd.Parameters.AddWithValue(docType);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<NotificationRule>();
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(ReadRule(r));
        }
        return list;
    }

    public async Task<NotificationRule?> GetAsync(string tenantId, string id, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand("SELECT id, tenant_id, name, doctype, trigger, trigger_field, days_offset, condition, channel, receiver_type, receiver_value, subject_template, message_template, is_active, created_at, modified_at FROM frogframe_notification_rules WHERE tenant_id = $1 AND id = $2");
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(id);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            return ReadRule(r);
        }
        return null;
    }

    public async Task SaveAsync(NotificationRule rule, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand(@"
            INSERT INTO frogframe_notification_rules 
                (id, tenant_id, name, doctype, trigger, trigger_field, days_offset, condition, channel, receiver_type, receiver_value, subject_template, message_template, is_active, created_at, modified_at)
            VALUES 
                ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16)
            ON CONFLICT (id) DO UPDATE SET
                name = EXCLUDED.name,
                doctype = EXCLUDED.doctype,
                trigger = EXCLUDED.trigger,
                trigger_field = EXCLUDED.trigger_field,
                days_offset = EXCLUDED.days_offset,
                condition = EXCLUDED.condition,
                channel = EXCLUDED.channel,
                receiver_type = EXCLUDED.receiver_type,
                receiver_value = EXCLUDED.receiver_value,
                subject_template = EXCLUDED.subject_template,
                message_template = EXCLUDED.message_template,
                is_active = EXCLUDED.is_active,
                modified_at = EXCLUDED.modified_at");

        cmd.Parameters.AddWithValue(rule.Id);
        cmd.Parameters.AddWithValue(rule.TenantId);
        cmd.Parameters.AddWithValue(rule.Name);
        cmd.Parameters.AddWithValue(rule.DocType);
        cmd.Parameters.AddWithValue(rule.Trigger.ToString());
        cmd.Parameters.AddWithValue((object?)rule.TriggerField ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)rule.DaysOffset ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)rule.Condition ?? DBNull.Value);
        cmd.Parameters.AddWithValue(rule.Channel.ToString());
        cmd.Parameters.AddWithValue(rule.ReceiverType.ToString());
        cmd.Parameters.AddWithValue((object?)rule.ReceiverValue ?? DBNull.Value);
        cmd.Parameters.AddWithValue(rule.SubjectTemplate);
        cmd.Parameters.AddWithValue(rule.MessageTemplate);
        cmd.Parameters.AddWithValue(rule.IsActive);
        cmd.Parameters.AddWithValue(rule.CreatedAt);
        cmd.Parameters.AddWithValue(rule.ModifiedAt);

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string tenantId, string id, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand("DELETE FROM frogframe_notification_rules WHERE tenant_id = $1 AND id = $2");
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static NotificationRule ReadRule(NpgsqlDataReader r)
    {
        return new NotificationRule
        {
            Id = r.GetString(0),
            TenantId = r.GetString(1),
            Name = r.GetString(2),
            DocType = r.GetString(3),
            Trigger = Enum.Parse<NotificationTrigger>(r.GetString(4)),
            TriggerField = r.IsDBNull(5) ? null : r.GetString(5),
            DaysOffset = r.IsDBNull(6) ? null : r.GetInt32(6),
            Condition = r.IsDBNull(7) ? null : r.GetString(7),
            Channel = Enum.Parse<NotificationChannel>(r.GetString(8)),
            ReceiverType = Enum.Parse<NotificationReceiverType>(r.GetString(9)),
            ReceiverValue = r.IsDBNull(10) ? null : r.GetString(10),
            SubjectTemplate = r.GetString(11),
            MessageTemplate = r.GetString(12),
            IsActive = r.GetBoolean(13),
            CreatedAt = r.GetFieldValue<DateTimeOffset>(14),
            ModifiedAt = r.GetFieldValue<DateTimeOffset>(15)
        };
    }
}

public sealed class PostgresUserPreferenceStore(NpgsqlDataSource db) : IUserPreferenceStore
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<T?> GetAsync<T>(string tenantId, string userId, string key, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand("SELECT pref_value::text FROM frogframe_user_preferences WHERE tenant_id = $1 AND user_id = $2 AND pref_key = $3");
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(userId);
        cmd.Parameters.AddWithValue(key);

        var val = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (val is null or DBNull) return default;

        var json = (string)val;
        return JsonSerializer.Deserialize<T>(json, JsonOpts);
    }

    public async Task SetAsync<T>(string tenantId, string userId, string key, T value, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(value, JsonOpts);
        await using var cmd = db.CreateCommand(@"
            INSERT INTO frogframe_user_preferences (tenant_id, user_id, pref_key, pref_value, updated_at)
            VALUES ($1, $2, $3, $4::jsonb, $5)
            ON CONFLICT (tenant_id, user_id, pref_key) DO UPDATE SET
                pref_value = EXCLUDED.pref_value,
                updated_at = EXCLUDED.updated_at");
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(userId);
        cmd.Parameters.AddWithValue(key);
        cmd.Parameters.AddWithValue(json);
        cmd.Parameters.AddWithValue(DateTimeOffset.UtcNow);

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string tenantId, string userId, string key, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand("DELETE FROM frogframe_user_preferences WHERE tenant_id = $1 AND user_id = $2 AND pref_key = $3");
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(userId);
        cmd.Parameters.AddWithValue(key);

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

public sealed class PostgresMetadataVersionStore(NpgsqlDataSource db) : IMetadataVersionStore, IAtomicDocTypeMigrationPublisher
{
    public DataMigrationPreviewResult PreviewMigration(CompiledDocType source, CompiledDocType target, int maxDocuments)
    {
        if (maxDocuments <= 0 || target.Def.DataMigration is not { } plan || plan.FromVersion != source.Version)
            return new(false, 0, "Rencana migrasi tidak cocok dengan metadata sumber aktif.");

        using var conn = db.OpenConnection();
        using var tx = conn.BeginTransaction();
        try
        {
            LockDocType(conn, tx, target.Name);
            using (var active = new NpgsqlCommand("SELECT version FROM frogframe_metadata_versions WHERE doctype=$1 AND status='Published' FOR SHARE", conn, tx))
            {
                active.Parameters.AddWithValue(target.Name);
                if (active.ExecuteScalar() is not int activeVersion || activeVersion != source.Version)
                    throw new InvalidOperationException("Metadata aktif berubah. Muat ulang draft sebelum dry-run.");
            }

            var count = 0;
            using (var select = new NpgsqlCommand(
                "SELECT tenant_id, doctype, name, owner, docstatus, workflow_state, created, modified, modified_by, version, schema_version, workflow_version, amended_from, data::text " +
                "FROM frogframe_documents WHERE doctype=$1 ORDER BY tenant_id, name LIMIT $2 FOR UPDATE", conn, tx))
            {
                select.Parameters.AddWithValue(target.Name);
                select.Parameters.AddWithValue(maxDocuments + 1);
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    var schemaVersion = reader.GetInt32(10);
                    if (schemaVersion != source.Version)
                        throw new InvalidOperationException($"Dokumen {reader.GetString(2)} memiliki schema versi {schemaVersion}; hanya versi {source.Version} yang dapat dimigrasikan.");
                    var document = new Document
                    {
                        TenantId = reader.GetString(0), DocType = reader.GetString(1), Name = reader.GetString(2), Owner = reader.GetString(3),
                        DocStatus = reader.GetInt16(4), WorkflowState = reader.IsDBNull(5) ? null : reader.GetString(5),
                        Created = reader.GetFieldValue<DateTimeOffset>(6), Modified = reader.GetFieldValue<DateTimeOffset>(7), ModifiedBy = reader.GetString(8),
                        Version = reader.GetInt32(9), SchemaVersion = schemaVersion,
                        WorkflowVersion = reader.IsDBNull(11) ? null : reader.GetInt32(11), AmendedFrom = reader.IsDBNull(12) ? null : reader.GetString(12),
                        Data = JsonCodec.Read(reader.GetString(13), source, _ => null)
                    };
                    DocTypeDataMigrator.Transform(document, target, plan.Operations, "dry-run", DateTimeOffset.UtcNow);
                    count++;
                }
            }
            if (count > maxDocuments) throw new InvalidOperationException($"Migrasi dibatasi maksimal {maxDocuments} dokumen.");
            tx.Commit();
            return new(true, count);
        }
        catch (Exception ex)
        {
            tx.Rollback();
            return new(false, 0, ex.Message);
        }
    }

    public IReadOnlyList<MetadataVersion> LoadAll()
    {
        using var cmd = db.CreateCommand("SELECT doctype, version, definition::text, status, published_by, published_at, changes::text FROM frogframe_metadata_versions ORDER BY doctype, version");
        using var r = cmd.ExecuteReader();
        var list = new List<MetadataVersion>();
        while (r.Read())
            list.Add(new MetadataVersion(r.GetString(0), r.GetInt32(1), MetadataJson.ParseDocType(r.GetString(2)),
                Enum.Parse<MetadataStatus>(r.GetString(3)), r.GetString(4), r.GetFieldValue<DateTimeOffset>(5),
                JsonSerializer.Deserialize<List<MetadataChange>>(r.GetString(6)) ?? []));
        return list;
    }

    public void Save(MetadataVersion v)
    {
        using var conn = db.OpenConnection();
        using var tx = conn.BeginTransaction();
        LockDocType(conn, tx, v.DocType);
        SavePublishedVersion(conn, tx, v);
        tx.Commit();
    }

    public DataMigrationResult MigrateAndPublish(MetadataVersion version, CompiledDocType source, CompiledDocType target,
        int expectedDocuments, int maxDocuments)
    {
        if (maxDocuments <= 0 || expectedDocuments < 0 || expectedDocuments > maxDocuments)
            throw new ArgumentOutOfRangeException(nameof(expectedDocuments));
        if (target.Def.DataMigration is not { } plan || plan.FromVersion != source.Version || target.Version != version.Version)
            throw new InvalidOperationException("Rencana migrasi tidak cocok dengan versi sumber dan target.");

        using var conn = db.OpenConnection();
        using var tx = conn.BeginTransaction();
        try
        {
            LockDocType(conn, tx, version.DocType);
            using (var active = new NpgsqlCommand("SELECT version FROM frogframe_metadata_versions WHERE doctype=$1 AND status='Published' FOR UPDATE", conn, tx))
            {
                active.Parameters.AddWithValue(version.DocType);
                if (active.ExecuteScalar() is not int activeVersion || activeVersion != source.Version)
                    throw new InvalidOperationException("Metadata aktif berubah sejak dry-run. Jalankan ulang dry-run.");
            }

            var documents = new List<Document>();
            using (var select = new NpgsqlCommand(
                "SELECT tenant_id, doctype, name, owner, docstatus, workflow_state, created, modified, modified_by, version, schema_version, workflow_version, amended_from, data::text " +
                "FROM frogframe_documents WHERE doctype=$1 ORDER BY tenant_id, name LIMIT $2 FOR UPDATE", conn, tx))
            {
                select.Parameters.AddWithValue(version.DocType);
                select.Parameters.AddWithValue(maxDocuments + 1);
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    var schemaVersion = reader.GetInt32(10);
                    if (schemaVersion != source.Version)
                        throw new InvalidOperationException($"Dokumen {reader.GetString(2)} memiliki schema versi {schemaVersion}; hanya versi {source.Version} yang dapat dimigrasikan.");
                    documents.Add(new Document
                    {
                        TenantId = reader.GetString(0), DocType = reader.GetString(1), Name = reader.GetString(2), Owner = reader.GetString(3),
                        DocStatus = reader.GetInt16(4), WorkflowState = reader.IsDBNull(5) ? null : reader.GetString(5),
                        Created = reader.GetFieldValue<DateTimeOffset>(6), Modified = reader.GetFieldValue<DateTimeOffset>(7), ModifiedBy = reader.GetString(8),
                        Version = reader.GetInt32(9), SchemaVersion = schemaVersion,
                        WorkflowVersion = reader.IsDBNull(11) ? null : reader.GetInt32(11), AmendedFrom = reader.IsDBNull(12) ? null : reader.GetString(12),
                        Data = JsonCodec.Read(reader.GetString(13), source, _ => null)
                    });
                }
            }

            if (documents.Count > maxDocuments)
                throw new InvalidOperationException($"Migrasi dibatasi maksimal {maxDocuments} dokumen; tidak ada perubahan yang disimpan.");
            if (documents.Count != expectedDocuments)
                throw new InvalidOperationException("Jumlah dokumen berubah sejak dry-run. Jalankan ulang dry-run sebelum publish.");

            foreach (var document in documents)
            {
                var (migrated, changes) = DocTypeDataMigrator.Transform(document, target, plan.Operations, version.PublishedBy, version.PublishedAt);
                using (var update = new NpgsqlCommand(
                    "UPDATE frogframe_documents SET modified=$4, modified_by=$5, version=$6, schema_version=$7, data=$8::jsonb " +
                    "WHERE tenant_id=$1 AND doctype=$2 AND name=$3 AND version=$9", conn, tx))
                {
                    update.Parameters.AddWithValue(migrated.TenantId); update.Parameters.AddWithValue(migrated.DocType); update.Parameters.AddWithValue(migrated.Name);
                    update.Parameters.AddWithValue(migrated.Modified); update.Parameters.AddWithValue(migrated.ModifiedBy);
                    update.Parameters.AddWithValue(migrated.Version); update.Parameters.AddWithValue(migrated.SchemaVersion);
                    update.Parameters.AddWithValue(JsonCodec.Write(migrated.Data)); update.Parameters.AddWithValue(document.Version);
                    if (update.ExecuteNonQuery() != 1) throw new InvalidOperationException($"Dokumen {document.Name} berubah selama migrasi.");
                }
                using var audit = new NpgsqlCommand(
                    "INSERT INTO frogframe_audit (tenant_id, doctype, doc_name, action, actor, at, changes, schema_version) " +
                    "VALUES ($1,$2,$3,'Migrate',$4,$5,$6::jsonb,$7)", conn, tx);
                audit.Parameters.AddWithValue(migrated.TenantId); audit.Parameters.AddWithValue(migrated.DocType); audit.Parameters.AddWithValue(migrated.Name);
                audit.Parameters.AddWithValue(version.PublishedBy); audit.Parameters.AddWithValue(version.PublishedAt);
                audit.Parameters.AddWithValue(JsonSerializer.Serialize(changes)); audit.Parameters.AddWithValue(migrated.SchemaVersion);
                audit.ExecuteNonQuery();
            }

            SavePublishedVersion(conn, tx, version);
            tx.Commit();
            return new DataMigrationResult(documents.Count);
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    private static void LockDocType(NpgsqlConnection conn, NpgsqlTransaction tx, string docType)
    {
        using var cmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtext('FrogFrame.doctype'), hashtext($1))", conn, tx);
        cmd.Parameters.AddWithValue(docType);
        cmd.ExecuteScalar();
    }

    private static void SavePublishedVersion(NpgsqlConnection conn, NpgsqlTransaction tx, MetadataVersion v)
    {
        using (var dep = new NpgsqlCommand("UPDATE frogframe_metadata_versions SET status = 'Deprecated' WHERE doctype = $1 AND status = 'Published'", conn, tx))
        {
            dep.Parameters.AddWithValue(v.DocType);
            dep.ExecuteNonQuery();
        }
        using (var ins = new NpgsqlCommand(
            "INSERT INTO frogframe_metadata_versions (doctype, version, definition, status, published_by, published_at, changes) VALUES ($1,$2,$3::jsonb,$4,$5,$6,$7::jsonb) " +
            "ON CONFLICT (doctype, version) DO UPDATE SET definition = EXCLUDED.definition, status = EXCLUDED.status, published_by = EXCLUDED.published_by, published_at = EXCLUDED.published_at, changes = EXCLUDED.changes", conn, tx))
        {
            ins.Parameters.AddWithValue(v.DocType); ins.Parameters.AddWithValue(v.Version);
            ins.Parameters.AddWithValue(MetadataJson.Serialize(v.Def)); ins.Parameters.AddWithValue(v.Status.ToString());
            ins.Parameters.AddWithValue(v.PublishedBy); ins.Parameters.AddWithValue(v.PublishedAt);
            ins.Parameters.AddWithValue(JsonSerializer.Serialize(v.Changes));
            ins.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<DocTypeCustomization> LoadAllCustomizations()
    {
        using var cmd = db.CreateCommand("SELECT definition::text FROM frogframe_customizations ORDER BY doctype, version");
        using var r = cmd.ExecuteReader();
        var list = new List<DocTypeCustomization>();
        while (r.Read())
            list.Add(JsonSerializer.Deserialize<DocTypeCustomization>(r.GetString(0), MetadataJson.Options)!);
        return list;
    }

    public void SaveCustomization(DocTypeCustomization c)
    {
        using var cmd = db.CreateCommand(
            "INSERT INTO frogframe_customizations (doctype, version, definition, modified_by, modified_at) VALUES ($1,$2,$3::jsonb,$4,$5)");
        cmd.Parameters.AddWithValue(c.DocType); cmd.Parameters.AddWithValue(c.Version);
        cmd.Parameters.AddWithValue(MetadataJson.Serialize(c)); cmd.Parameters.AddWithValue(c.ModifiedBy); cmd.Parameters.AddWithValue(c.Modified);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<WorkflowVersion> LoadAllWorkflows()
    {
        using var cmd = db.CreateCommand("SELECT name, doctype, version, definition::text, status, published_by, published_at, changes::text FROM frogframe_workflow_versions ORDER BY name, version");
        using var r = cmd.ExecuteReader();
        var list = new List<WorkflowVersion>();
        while (r.Read())
            list.Add(new WorkflowVersion(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetInt32(2), MetadataJson.ParseWorkflow(r.GetString(3)),
                Enum.Parse<MetadataStatus>(r.GetString(4)), r.GetString(5), r.GetFieldValue<DateTimeOffset>(6),
                JsonSerializer.Deserialize<List<MetadataChange>>(r.GetString(7)) ?? []));
        return list;
    }

    public void SaveWorkflow(WorkflowVersion v)
    {
        using var conn = db.OpenConnection();
        using var tx = conn.BeginTransaction();
        SaveWorkflow(conn, tx, v);
        tx.Commit();
    }

    /// <summary>Add-on install, upgrade or removal: all versions and retirements in one transaction.</summary>
    public void SaveBundle(MetadataBundleSave bundle)
    {
        using var conn = db.OpenConnection();
        using var tx = conn.BeginTransaction();
        // Always lock in the same order, so two bundles cannot deadlock.
        foreach (var name in bundle.DocTypes.Select(v => v.DocType).Concat(bundle.RetiredDocTypes).Distinct().Order(StringComparer.Ordinal))
            LockDocType(conn, tx, name);
        foreach (var w in bundle.Workflows) SaveWorkflow(conn, tx, w);
        foreach (var v in bundle.DocTypes) SavePublishedVersion(conn, tx, v);
        Retire(conn, tx, "UPDATE frogframe_metadata_versions SET status = 'Deprecated' WHERE doctype = ANY($1) AND status = 'Published'", bundle.RetiredDocTypes);
        Retire(conn, tx, "UPDATE frogframe_workflow_versions SET status = 'Deprecated' WHERE name = ANY($1) AND status = 'Published'", bundle.RetiredWorkflows);
        tx.Commit();
    }

    private static void Retire(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, IReadOnlyList<string> names)
    {
        if (names.Count == 0) return;
        using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue(names.ToArray());
        cmd.ExecuteNonQuery();
    }

    private static void SaveWorkflow(NpgsqlConnection conn, NpgsqlTransaction tx, WorkflowVersion v)
    {
        using (var dep = new NpgsqlCommand("UPDATE frogframe_workflow_versions SET status = 'Deprecated' WHERE name = $1 AND status = 'Published'", conn, tx))
        {
            dep.Parameters.AddWithValue(v.Name);
            dep.ExecuteNonQuery();
        }
        using (var ins = new NpgsqlCommand(
            "INSERT INTO frogframe_workflow_versions (name, doctype, version, definition, status, published_by, published_at, changes) VALUES ($1,$2,$3,$4::jsonb,$5,$6,$7,$8::jsonb) " +
            "ON CONFLICT (name, version) DO UPDATE SET doctype = EXCLUDED.doctype, definition = EXCLUDED.definition, status = EXCLUDED.status, published_by = EXCLUDED.published_by, published_at = EXCLUDED.published_at, changes = EXCLUDED.changes", conn, tx))
        {
            ins.Parameters.AddWithValue(v.Name); ins.Parameters.AddWithValue((object?)v.DocType ?? DBNull.Value); ins.Parameters.AddWithValue(v.Version);
            ins.Parameters.AddWithValue(MetadataJson.Serialize(v.Def)); ins.Parameters.AddWithValue(v.Status.ToString());
            ins.Parameters.AddWithValue(v.PublishedBy); ins.Parameters.AddWithValue(v.PublishedAt);
            ins.Parameters.AddWithValue(JsonSerializer.Serialize(v.Changes));
            ins.ExecuteNonQuery();
        }
    }
}

public static class PostgreSqlServiceCollectionExtensions
{
    /// <summary>
    /// Connection pool size per application instance when the connection string sets none (Npgsql's own default is
    /// 100, the same as PostgreSQL's default max_connections). A short save opens several brief connections; under a
    /// burst of users, a smaller pool lets requests queue for a moment instead of overloading the database server or
    /// failing with "too many clients". Measured with tests/Framework.Tests/WriteBench.cs: see docs/guides/performance.md.
    /// Set "Maximum Pool Size" in the connection string to change it.
    /// </summary>
    public const int DefaultMaxPoolSize = 30;

    /// <summary>Applies <see cref="DefaultMaxPoolSize"/> unless the connection string sets a maximum pool size.</summary>
    public static string WithPoolDefaults(string connectionString)
    {
        var raw = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connectionString };
        var explicitPool = raw.Keys.Cast<string>().Any(k =>
            k.Replace(" ", "", StringComparison.Ordinal).Equals("MaximumPoolSize", StringComparison.OrdinalIgnoreCase)
            || k.Replace(" ", "", StringComparison.Ordinal).Equals("MaxPoolSize", StringComparison.OrdinalIgnoreCase));
        if (explicitPool) return connectionString;
        return new NpgsqlConnectionStringBuilder(connectionString) { MaxPoolSize = DefaultMaxPoolSize }.ConnectionString;
    }

    /// <summary>Membangun indeks dari metadata (CONCURRENTLY). Aman dijalankan di latar belakang saat startup.</summary>
    public static Task SyncDocumentIndexesAsync(this IServiceProvider services, CancellationToken ct = default) =>
        services.GetService<DocumentIndexSync>()?.SyncAsync(ct) ?? Task.CompletedTask;

    /// <summary>
    /// Mengganti penyimpanan in-memory dengan PostgreSQL. Boleh dipanggil sebelum atau sesudah AddFrogFramework.
    /// Jalankan <see cref="MigrateFrogFrameworkDatabaseAsync"/> saat startup sebelum aplikasi melayani request.
    /// </summary>
    /// <param name="schemaConnectionString">
    /// Opsional: koneksi PEMILIK skema untuk DDL (migrasi, sinkronisasi indeks). Bila diisi, <paramref name="connectionString"/>
    /// sebaiknya peran app tanpa hak UPDATE/DELETE pada buku besar (lihat deploy/sql/gl-roles.sql). Kosong = satu koneksi.
    /// </param>
    public static IServiceCollection AddFrogFrameworkPostgreSql(this IServiceCollection services, string connectionString, string? schemaConnectionString = null)
    {
        services.AddSingleton(_ => NpgsqlDataSource.Create(WithPoolDefaults(connectionString)));
        services.AddSingleton(sp => new SchemaDataSource(string.IsNullOrWhiteSpace(schemaConnectionString)
            ? sp.GetRequiredService<NpgsqlDataSource>() : NpgsqlDataSource.Create(WithPoolDefaults(schemaConnectionString)), owns: !string.IsNullOrWhiteSpace(schemaConnectionString)));
        services.AddSingleton<PostgresDocumentStore>();
        services.Replace(ServiceDescriptor.Singleton<IDocumentStore>(sp => sp.GetRequiredService<PostgresDocumentStore>()));
        services.Replace(ServiceDescriptor.Singleton<IOutboxStore>(sp => sp.GetRequiredService<PostgresDocumentStore>()));
        services.Replace(ServiceDescriptor.Singleton<IDatabaseHealthCheck>(sp => sp.GetRequiredService<PostgresDocumentStore>()));
        // Multi-node: sinyal antar node lewat LISTEN/NOTIFY (metadata, cache role, presence).
        services.AddSingleton<PostgresClusterBus>();
        services.Replace(ServiceDescriptor.Singleton<Framework.Cluster.IClusterBus>(sp => sp.GetRequiredService<PostgresClusterBus>()));
        services.AddHostedService(sp => sp.GetRequiredService<PostgresClusterBus>());
        services.Replace(ServiceDescriptor.Singleton<INotificationStore, PostgresNotificationStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Assignments.IAssignmentStore, PostgresAssignmentStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Sharing.IDocShareStore, PostgresDocShareStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Social.IDocSocialStore, PostgresDocSocialStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Tasks.IBackgroundTaskStore, PostgresBackgroundTaskStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Reports.IAdHocReportStore, PostgresAdHocReportStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Printing.IPrintDesignStore, PostgresPrintDesignStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Notifications.INotificationRuleStore, PostgresNotificationRuleStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Integrations.IWebhookStore, PostgresWebhookStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Integrations.IAutoRepeatStore, PostgresAutoRepeatStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Scripting.IServerScriptStore, PostgresServerScriptStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Communication.IEmailAccountStore, PostgresEmailAccountStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Communication.ICommunicationStore, PostgresCommunicationStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Preferences.IUserPreferenceStore, PostgresUserPreferenceStore>());
        services.Replace(ServiceDescriptor.Singleton<IMetadataVersionStore, PostgresMetadataVersionStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Security.IUserAccountRepository, PostgresUserAccountRepository>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Files.IFileStore, PostgresFileStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Files.IAttachmentStore, PostgresAttachmentStore>());
        // Object storage (Storage:Provider = S3): isi file lama dipindah dari database bila Storage:MigrateExisting = true.
        services.AddHostedService<PostgresBlobMigrationWorker>();
        services.AddSingleton<DocumentIndexSync>();
        services.Replace(ServiceDescriptor.Singleton<Framework.Security.IApiKeyStore, PostgresApiKeyStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Api.IQueryApiStore, PostgresQueryApiStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Imports.IImportLogStore, PostgresImportLogStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Navigation.INavigationMenuStore, PostgresNavigationMenuStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Security.IRoleStore, PostgresRoleStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Jobs.IDistributedLock, PostgresDistributedLock>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Jobs.ITenantProvider, PostgresTenantProvider>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Tenancy.ITenantStore, PostgresTenantStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Addons.IAddonStore, PostgresAddonStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Jobs.IScheduledJobLogStore, PostgresScheduledJobLogStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Observability.IErrorLogStore, PostgresErrorLogStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Administration.IAdminAuditStore, PostgresAdminAuditStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Assistant.IAiConversationStore, PostgresAiConversationStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Assistant.IAiKnowledgeStore, PostgresAiKnowledgeStore>());
        services.Replace(ServiceDescriptor.Singleton<Framework.Localization.ITranslationStore, PostgresTranslationStore>());
        services.AddDataProtection()
            .SetApplicationName("FrogFrame");
        services.AddSingleton<Microsoft.AspNetCore.DataProtection.Repositories.IXmlRepository, PostgresXmlRepository>();
        services.AddOptions<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>()
            .Configure<Microsoft.AspNetCore.DataProtection.Repositories.IXmlRepository>((options, repo) =>
            {
                options.XmlRepository = repo;
            });
        services.AddSingleton<SchemaMigrator>();
        return services;
    }

    public static Task MigrateFrogFrameworkDatabaseAsync(this IServiceProvider services, CancellationToken ct = default) =>
        services.GetRequiredService<SchemaMigrator>().MigrateAsync(ct);

    /// <summary>Migrations not applied yet (version, name), in order.</summary>
    public static Task<IReadOnlyList<(int Version, string Name)>> PendingFrogFrameworkMigrationsAsync(this IServiceProvider services, CancellationToken ct = default) =>
        services.GetRequiredService<SchemaMigrator>().PendingAsync(ct);

    /// <summary>Waits until a separate migrate step has applied every migration; see <see cref="SchemaMigrator.WaitUntilMigratedAsync"/>.</summary>
    public static Task WaitForFrogFrameworkMigrationsAsync(this IServiceProvider services, TimeSpan timeout, CancellationToken ct = default) =>
        services.GetRequiredService<SchemaMigrator>().WaitUntilMigratedAsync(timeout, ct);
}
