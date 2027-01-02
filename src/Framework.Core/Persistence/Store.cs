using System.Collections.Concurrent;
using System.Globalization;
using Framework.Documents;
using Framework.Expressions;
using Framework.Metadata;
using Framework.Security;

namespace Framework.Persistence;

// Kontrak store dibuat terstruktur (bukan string SQL) supaya implementasi PostgreSQL/SQL Server
// dapat menerjemahkannya menjadi query berparameter dari field/operator yang sudah di-allowlist.

public static class FilterOps
{
    /// <summary>"like" = contains (case-insensitive); "startswith" = prefix (case-sensitive, can use a prefix index).</summary>
    public static readonly IReadOnlySet<string> All = new HashSet<string> { "=", "!=", ">", ">=", "<", "<=", "like", "startswith", "in" };
}

/// <summary>Pola nama dokumen, mis. "PR-{YYYY}-{#####}" → prefix "PR-2026-", lebar 5, suffix "".</summary>
public static class NamingPattern
{
    public static (string Prefix, int Width, string Suffix) Parse(string pattern, string docType, DateTimeOffset now)
    {
        var hashStart = pattern.IndexOf("{#", StringComparison.Ordinal);
        var hashEnd = pattern.IndexOf('}', hashStart);
        var prefix = pattern[..hashStart].Replace("{YYYY}", now.ToString("yyyy")).Replace("{MM}", now.ToString("MM")).Replace("{doctype}", docType);
        return (prefix, hashEnd - hashStart - 1, pattern[(hashEnd + 1)..]);
    }
}

public sealed record FilterClause(string Field, string Op, object? Value);

public sealed record StoreQuery(
    string TenantId,
    string DocType,
    RowScope Scope,
    IReadOnlyList<FilterClause> Filters,
    string? Search,
    IReadOnlyList<string> SearchFields,
    IReadOnlyList<SortDef> Sort,
    int Skip,
    int Take)
{
    /// <summary>
    /// False when the caller needs only the rows (dashboards, home page, lookups): the store skips the second
    /// "count(*)" round trip and <see cref="QueryResult.Total"/> is the number of rows returned.
    /// </summary>
    public bool CountTotal { get; init; } = true;
}

/// <param name="TotalCapped">True bila jumlah sebenarnya melebihi <see cref="QueryLimits.CountCap"/> (Total = batas).</param>
public sealed record QueryResult(IReadOnlyList<Document> Items, int Total, bool TotalCapped = false);

public static class QueryLimits
{
    /// <summary>
    /// Menghitung total persis pada jutaan baris jauh lebih mahal daripada mengambil satu halaman. Di atas batas ini
    /// daftar menampilkan "10.000+" dan pengguna diarahkan memakai filter/pencarian.
    /// </summary>
    public const int CountCap = 10_000;
}

public interface IUnitOfWorkExtension { }

public interface IInMemoryUnitOfWorkExtensionHandler
{
    bool CanHandle(UnitOfWorkExtension extension);
    IReadOnlyList<Document> Plan(IReadOnlyList<UnitOfWorkExtension> extensions, IReadOnlyList<Document> documents, UnitOfWork uow);
}

public sealed class UnitOfWorkValidationException(IReadOnlyList<FieldError> errors)
    : Exception(string.Join("; ", errors.Select(e => e.Message)))
{
    public IReadOnlyList<FieldError> Errors { get; } = errors;
}

public sealed class UnitOfWork
{
    public List<(Document Doc, int? ExpectedVersion)> Upserts { get; } = [];
    public List<(string TenantId, string DocType, string Name, int ExpectedVersion, DateTimeOffset DeletedAt, string DeletedBy)> SoftDeletes { get; } = [];
    public List<(string TenantId, string DocType, string Name, int ExpectedVersion)> Restores { get; } = [];
    public List<(string TenantId, string DocType, string Name, int ExpectedVersion)> Deletes { get; } = [];
    public List<AuditEntry> Audits { get; } = [];
    public List<OutboxMessage> Outbox { get; } = [];
    public List<UnitOfWorkExtension> Extensions { get; } = [];
}

public sealed record UnitOfWorkExtension(Document Document, IUnitOfWorkExtension Payload);

/// <summary>
/// Everything a store needs to rename a document and follow every reference to it, in one transaction.
/// The audit entry and outbox event ride along so they commit with the rename rather than after it.
/// </summary>
/// <param name="NamingFieldName">
/// For a DocType named <c>field:x</c>, the name of that field. Its stored value is the name, and it is
/// read-only after the first save, so the rename has to carry it or the document contradicts itself.
/// </param>
public sealed record RenameCommand(
    string TenantId,
    string DocType,
    string OldName,
    string NewName,
    int ExpectedVersion,
    IReadOnlyList<DocTypeLinkDef> LinkDefs,
    string? NamingFieldName,
    string ModifiedBy,
    DateTimeOffset ModifiedAt,
    AuditEntry Audit,
    IReadOnlyList<OutboxMessage> Events);

/// <summary>What a rename touched. Counts are for the audit trail and the caller's summary, not control flow.</summary>
public sealed record RenameOutcome(int LinkedDocumentsUpdated, int SupportingRowsUpdated);

/// <summary>
/// Vetoes a rename that would corrupt something the document service cannot see. Implementations live with
/// the subsystem they protect — the accounting ledger registers one, because a posted voucher's name is
/// inside its hash chain.
/// </summary>
public interface IDocumentRenameGuard
{
    /// <summary>Returns a reason to refuse, or null to allow.</summary>
    Task<string?> VetoAsync(string tenantId, string docType, string name, CancellationToken ct = default);
}

public interface IDocumentStore
{
    Task<Document?> GetAsync(string tenantId, string docType, string name, CancellationToken ct = default);
    Task<QueryResult> QueryAsync(StoreQuery query, CancellationToken ct = default);
    Task<Document?> GetDeletedAsync(string tenantId, string docType, string name, CancellationToken ct = default);
    /// <summary>Documents in the Trash, newest first. <paramref name="deletedBefore"/> limits to entries moved there before that time.</summary>
    Task<QueryResult> QueryDeletedAsync(string tenantId, string? docType, string? search, int skip, int take, CancellationToken ct = default, DateTimeOffset? deletedBefore = null);
    Task<string> NextNameAsync(string tenantId, string docType, string pattern, DateTimeOffset now, CancellationToken ct = default);
    /// <summary>Menyimpan dokumen, audit, dan outbox secara atomik dengan pemeriksaan versi.</summary>
    Task CommitAsync(UnitOfWork uow, CancellationToken ct = default);
    Task<IReadOnlyList<AuditEntry>> GetAuditAsync(string tenantId, string docType, string name, CancellationToken ct = default);
    /// <summary>Mencari apakah ada dokumen aktif lain yang menaut ke dokumen target melalui field Link / child table.</summary>
    Task<DocumentLinkReference?> FindFirstLinkAsync(string tenantId, string targetDocType, string targetName, IReadOnlyList<DocTypeLinkDef> linkDefs, CancellationToken ct = default);
    /// <summary>
    /// Renames a document and rewrites every reference to it — Link fields in parent and child tables,
    /// <c>amended_from</c>, and the supporting tables keyed by document name — atomically.
    /// </summary>
    Task<RenameOutcome> RenameAsync(RenameCommand command, CancellationToken ct = default);
}

public interface IOutboxStore
{
    Task<IReadOnlyList<OutboxMessage>> FetchDueAsync(DateTimeOffset now, int max, CancellationToken ct = default);
    Task UpdateAsync(OutboxMessage message, CancellationToken ct = default);
    IReadOnlyList<OutboxMessage> Snapshot();
    /// <summary>Menghapus pesan yang SUDAH diproses sebelum waktu tertentu (dead-letter tidak dihapus). Mengembalikan jumlahnya.</summary>
    Task<int> PruneAsync(DateTimeOffset processedBefore, int max, CancellationToken ct = default);
    /// <summary>Menambahkan pesan baru ke outbox (misalnya pengiriman email atau notifikasi).</summary>
    Task EnqueueAsync(OutboxMessage message, CancellationToken ct = default);
}

public interface IDatabaseHealthCheck
{
    string ProviderName => "database";
    Task<bool> CheckHealthAsync(CancellationToken ct = default);
}

/// <summary>
/// Told about every new inbox notification, after it was stored (an application uses it for push messages to phones).
/// A notification that was already in the inbox is not reported again. Called on the writer's thread, possibly inside a
/// save: implementations must return at once (queue the work) and must not throw.
/// </summary>
public interface INotificationListener
{
    void Added(Notification notification);
}

public interface INotificationStore
{
    /// <summary>Idempoten berdasarkan Id.</summary>
    void Add(Notification n);
    IReadOnlyList<Notification> ForUser(string tenantId, string userId);
    void MarkRead(string tenantId, string userId, Guid id);

    /// <summary>
    /// True when the store keeps the unread and archive changes below. A store written before they existed keeps the
    /// defaults: the Inbox then hides "mark as unread" and the archive.
    /// </summary>
    bool SupportsArchive => false;

    /// <summary>Marks a notification as unread again (Inbox "mark as unread").</summary>
    void MarkUnread(string tenantId, string userId, Guid id) =>
        throw new NotSupportedException("This notification store cannot mark notifications as unread.");

    /// <summary>
    /// Archives a notification (it leaves the Inbox and is marked read), or brings it back when <paramref name="at"/> is null.
    /// </summary>
    void SetArchived(string tenantId, string userId, Guid id, DateTimeOffset? at) =>
        throw new NotSupportedException("This notification store cannot archive notifications.");
}

/// <summary>
/// Store in-memory untuk prototipe (strategi "tabel generik + payload", RFC §7A).
/// Satu lock global mensimulasikan transaksi serializable. Ganti dengan implementasi EF Core/Dapper untuk produksi.
/// </summary>
public sealed class InMemoryDocumentStore(IEnumerable<IInMemoryUnitOfWorkExtensionHandler>? extensionHandlers = null)
    : IDocumentStore, IOutboxStore, IDatabaseHealthCheck, Framework.Mining.IAuditLogReader
{
    private readonly IReadOnlyList<IInMemoryUnitOfWorkExtensionHandler> _extensionHandlers = extensionHandlers?.ToList() ?? [];
    public string ProviderName => "in-memory";
    public Task<bool> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(true);

    private readonly object _gate = new();
    private readonly Dictionary<(string Tenant, string DocType, string Name), Document> _docs = new();
    private readonly Dictionary<(string Tenant, string DocType, string Prefix), int> _series = new();
    private readonly List<AuditEntry> _audit = [];
    private readonly List<OutboxMessage> _outbox = [];
    private long _auditSeq;

    public Task<Document?> GetAsync(string tenantId, string docType, string name, CancellationToken ct = default)
    {
        lock (_gate) return Task.FromResult(_docs.TryGetValue((tenantId, docType, name), out var d) && d.DeletedAt is null ? d.Clone() : null);
    }

    public Task<Document?> GetDeletedAsync(string tenantId, string docType, string name, CancellationToken ct = default)
    {
        lock (_gate) return Task.FromResult(_docs.TryGetValue((tenantId, docType, name), out var d) && d.DeletedAt is not null ? d.Clone() : null);
    }

    public Task<QueryResult> QueryAsync(StoreQuery q, CancellationToken ct = default)
    {
        List<Document> rows;
        lock (_gate)
            rows = _docs.Values.Where(d => d.TenantId == q.TenantId && d.DocType == q.DocType && d.DeletedAt is null).Select(d => d.Clone()).ToList();

        IEnumerable<Document> result = rows.Where(d => MatchScope(d, q.Scope));
        foreach (var f in q.Filters) result = result.Where(d => Match(d.Get(f.Field), f.Op, f.Value));
        if (!string.IsNullOrWhiteSpace(q.Search))
            result = result.Where(d => q.SearchFields.Any(sf =>
                Convert.ToString(d.Get(sf), CultureInfo.InvariantCulture)?.Contains(q.Search, StringComparison.OrdinalIgnoreCase) == true));

        IOrderedEnumerable<Document>? ordered = null;
        foreach (var s in q.Sort)
        {
            Func<Document, object?> key = d => SortKey(d.Get(s.Field));
            var desc = s.Direction.Equals("desc", StringComparison.OrdinalIgnoreCase);
            ordered = ordered is null
                ? (desc ? result.OrderByDescending(key, Comparer.Instance) : result.OrderBy(key, Comparer.Instance))
                : (desc ? ordered.ThenByDescending(key, Comparer.Instance) : ordered.ThenBy(key, Comparer.Instance));
        }
        var list = (ordered ?? result).ToList();
        return Task.FromResult(new QueryResult(list.Skip(q.Skip).Take(q.Take).ToList(), list.Count));
    }

    public Task<QueryResult> QueryDeletedAsync(string tenantId, string? docType, string? search, int skip, int take, CancellationToken ct = default, DateTimeOffset? deletedBefore = null)
    {
        List<Document> rows;
        lock (_gate)
            rows = _docs.Values
                .Where(d => d.TenantId == tenantId && d.DeletedAt is not null && (string.IsNullOrEmpty(docType) || d.DocType == docType)
                            && (deletedBefore is null || d.DeletedAt < deletedBefore))
                .Select(d => d.Clone())
                .ToList();

        IEnumerable<Document> result = rows;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            result = result.Where(d =>
                d.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                d.DocType.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (d.DeletedBy?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        var ordered = result.OrderByDescending(d => d.DeletedAt).ThenBy(d => d.Name, StringComparer.Ordinal).ToList();
        return Task.FromResult(new QueryResult(ordered.Skip(Math.Max(0, skip)).Take(Math.Max(1, take)).ToList(), ordered.Count));
    }

    private static object? SortKey(object? v) => Values.IsNumber(v) ? Values.ToDecimal(v) : v;

    private sealed class Comparer : IComparer<object?>
    {
        public static readonly Comparer Instance = new();
        public int Compare(object? x, object? y)
        {
            if (x is null) return y is null ? 0 : -1;
            if (y is null) return 1;
            if (x is decimal a && y is decimal b) return a.CompareTo(b);
            return string.Compare(Convert.ToString(x, CultureInfo.InvariantCulture), Convert.ToString(y, CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
        }
    }

    private static bool MatchScope(Document d, RowScope scope) => scope switch
    {
        RowScope.AllRows => true,
        RowScope.AnyOf any => any.Conditions.Any(c => MatchesScopeValue(d.Get(c.Field), c.Value))
                              || any.SharedNames.Contains(d.Name, StringComparer.Ordinal),
        _ => false
    };

    private static bool MatchesScopeValue(object? val, string expected) => val switch
    {
        null => false,
        string s => s == expected,
        System.Collections.IEnumerable seq when val is not System.Text.Json.JsonElement =>
            seq.Cast<object?>().Any(x => Convert.ToString(x, CultureInfo.InvariantCulture) == expected),
        System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.Array } a =>
            a.EnumerateArray().Any(e => e.ValueKind == System.Text.Json.JsonValueKind.String && e.GetString() == expected),
        _ => Convert.ToString(val, CultureInfo.InvariantCulture) == expected,
    };

    private static bool Match(object? actual, string op, object? expected)
    {
        // Created and modified are exposed as "yyyy-MM-dd HH:mm:ss" (UTC); a filter on them carries the moment itself, like in PostgreSQL.
        if (expected is DateTimeOffset moment) expected = moment.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        try
        {
            return op switch
            {
                "=" => Values.AreEqual(actual, expected),
                "!=" => !Values.AreEqual(actual, expected),
                ">" => actual is not null && Values.Compare(actual, expected) > 0,
                ">=" => actual is not null && Values.Compare(actual, expected) >= 0,
                "<" => actual is not null && Values.Compare(actual, expected) < 0,
                "<=" => actual is not null && Values.Compare(actual, expected) <= 0,
                "like" => Convert.ToString(actual, CultureInfo.InvariantCulture)?.Contains(Convert.ToString(expected, CultureInfo.InvariantCulture) ?? "", StringComparison.OrdinalIgnoreCase) == true,
                "startswith" => Convert.ToString(actual, CultureInfo.InvariantCulture)?.StartsWith(Convert.ToString(expected, CultureInfo.InvariantCulture) ?? "", StringComparison.Ordinal) == true,
                "in" => expected is IEnumerable<object?> list && list.Any(x => Values.AreEqual(actual, x)),
                _ => false
            };
        }
        catch (ExpressionException) { return false; }
    }

    public Task<string> NextNameAsync(string tenantId, string docType, string pattern, DateTimeOffset now, CancellationToken ct = default)
    {
        var (prefix, width, suffix) = NamingPattern.Parse(pattern, docType, now);
        lock (_gate)
        {
            var key = (tenantId, docType, prefix);
            var next = _series.TryGetValue(key, out var n) ? n + 1 : 1;
            _series[key] = next;
            return Task.FromResult(prefix + next.ToString(new string('0', width)) + suffix);
        }
    }

    public Task CommitAsync(UnitOfWork uow, CancellationToken ct = default)
    {
        lock (_gate)
        {
            // Extension handlers (e.g. the ledger) must not see documents in the Trash.
            var documents = _docs.Values.Where(d => d.DeletedAt is null).ToDictionary(d => (d.TenantId, d.DocType, d.Name), d => d.Clone());
            foreach (var (doc, _) in uow.Upserts) documents[(doc.TenantId, doc.DocType, doc.Name)] = doc.Clone();
            foreach (var (tenant, docType, name, _) in uow.Deletes) documents.Remove((tenant, docType, name));

            var pendingExtensions = uow.Extensions.ToList();
            var extensionDocuments = new List<Document>();
            foreach (var handler in _extensionHandlers)
            {
                var handled = pendingExtensions.Where(handler.CanHandle).ToList();
                if (handled.Count == 0) continue;
                var planned = handler.Plan(handled, documents.Values.ToList(), uow);
                extensionDocuments.AddRange(planned);
                foreach (var doc in planned) documents[(doc.TenantId, doc.DocType, doc.Name)] = doc.Clone();
                pendingExtensions.RemoveAll(handled.Contains);
            }
            if (pendingExtensions.Count > 0)
                throw new InvalidOperationException($"No in-memory handler is registered for unit-of-work extension '{pendingExtensions[0].Payload.GetType().Name}'.");

            var upserts = uow.Upserts.Concat(extensionDocuments.Select(doc => (doc, (int?)null))).ToList();
            var stagedNames = new HashSet<(string TenantId, string DocType, string Name)>();
            // Fase 1: periksa semua prasyarat. Tidak ada perubahan bila satu pun gagal.
            foreach (var (doc, expected) in upserts)
            {
                var key = (doc.TenantId, doc.DocType, doc.Name);
                var exists = _docs.TryGetValue((doc.TenantId, doc.DocType, doc.Name), out var current);
                if (expected is null && (exists || !stagedNames.Add(key))) throw new InvalidStateException($"Name '{doc.Name}' is already in use.");
                if (expected is not null && (!exists || current!.Version != expected))
                    throw new ConcurrencyException(doc.Name, expected.Value, current?.Version ?? 0);
            }
            foreach (var (tenant, docType, name, expected, _, _) in uow.SoftDeletes)
            {
                if (!_docs.TryGetValue((tenant, docType, name), out var current) || current.DeletedAt is not null || current.Version != expected)
                    throw new ConcurrencyException(name, expected, current?.Version ?? 0);
            }
            foreach (var (tenant, docType, name, expected) in uow.Restores)
            {
                if (!_docs.TryGetValue((tenant, docType, name), out var current) || current.DeletedAt is null || current.Version != expected)
                    throw new ConcurrencyException(name, expected, current?.Version ?? 0);
            }
            foreach (var (tenant, docType, name, expected) in uow.Deletes)
            {
                if (!_docs.TryGetValue((tenant, docType, name), out var current) || current.Version != expected)
                    throw new ConcurrencyException(name, expected, current?.Version ?? 0);
            }
            // Fase 2: terapkan.
            foreach (var (doc, _) in upserts) _docs[(doc.TenantId, doc.DocType, doc.Name)] = doc.Clone();
            foreach (var (tenant, docType, name, expected, deletedAt, deletedBy) in uow.SoftDeletes)
            {
                var doc = _docs[(tenant, docType, name)];
                doc.DeletedAt = deletedAt;
                doc.DeletedBy = deletedBy;
                doc.Version = expected + 1;
            }
            foreach (var (tenant, docType, name, expected) in uow.Restores)
            {
                var doc = _docs[(tenant, docType, name)];
                doc.DeletedAt = null;
                doc.DeletedBy = null;
                doc.Version = expected + 1;
            }
            foreach (var (tenant, docType, name, _) in uow.Deletes) _docs.Remove((tenant, docType, name));
            foreach (var a in uow.Audits) _audit.Add(a with { Id = ++_auditSeq });
            _outbox.AddRange(uow.Outbox);
        }
        return Task.CompletedTask;
    }

    internal void TamperForTest(Func<Document, bool> match, Func<Document, Document?> change)
    {
        lock (_gate)
        {
            foreach (var (key, document) in _docs.Where(pair => match(pair.Value)).ToList())
            {
                _docs.Remove(key);
                if (change(document.Clone()) is { } updated) _docs[(updated.TenantId, updated.DocType, updated.Name)] = updated.Clone();
            }
        }
    }

    public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(string tenantId, string docType, string name, CancellationToken ct = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<AuditEntry>>(_audit
                .Where(a => a.TenantId == tenantId && a.DocType == docType && a.DocName == name)
                .OrderByDescending(a => a.Id).ToList());
    }

    public Task<IReadOnlyList<AuditEntry>> ReadAuditAsync(string tenantId, string docType, IReadOnlyCollection<string> names,
        DateTimeOffset? from, int limit, CancellationToken ct = default)
    {
        var wanted = names as IReadOnlySet<string> ?? names.ToHashSet(StringComparer.Ordinal);
        lock (_gate)
            return Task.FromResult<IReadOnlyList<AuditEntry>>(_audit
                .Where(a => a.TenantId == tenantId && a.DocType == docType && wanted.Contains(a.DocName) && (from is null || a.At >= from))
                .OrderBy(a => a.At).ThenBy(a => a.Id).Take(Math.Max(0, limit)).ToList());
    }

    public Task<DocumentLinkReference?> FindFirstLinkAsync(
        string tenantId,
        string targetDocType,
        string targetName,
        IReadOnlyList<DocTypeLinkDef> linkDefs,
        CancellationToken ct = default)
    {
        lock (_gate)
        {
            foreach (var def in linkDefs)
            {
                foreach (var doc in _docs.Values)
                {
                    if (doc.TenantId != tenantId) continue;
                    if (doc.DeletedAt is not null) continue;
                    if (doc.DocType != def.LinkingDocType) continue;
                    if (doc.DocStatus == DocStatus.Cancelled) continue;
                    if (doc.DocType == targetDocType && doc.Name == targetName) continue;

                    if (!def.IsChildTable)
                    {
                        if (doc.Data.TryGetValue(def.FieldName, out var val) &&
                            string.Equals(Convert.ToString(val, CultureInfo.InvariantCulture), targetName, StringComparison.Ordinal))
                        {
                            return Task.FromResult<DocumentLinkReference?>(
                                new DocumentLinkReference(doc.DocType, doc.Name, def.FieldName, def.FieldLabel));
                        }
                    }
                    else if (def.TableFieldName is not null && doc.Data.TryGetValue(def.TableFieldName, out var tableVal))
                    {
                        if (tableVal is IEnumerable<Dictionary<string, object?>> dictRows)
                        {
                            foreach (var row in dictRows)
                            {
                                if (row.TryGetValue(def.FieldName, out var val) &&
                                    string.Equals(Convert.ToString(val, CultureInfo.InvariantCulture), targetName, StringComparison.Ordinal))
                                {
                                    return Task.FromResult<DocumentLinkReference?>(
                                        new DocumentLinkReference(doc.DocType, doc.Name, def.FieldName, def.FieldLabel));
                                }
                            }
                        }
                        else if (tableVal is IEnumerable<object> objRows)
                        {
                            foreach (var obj in objRows)
                            {
                                if (obj is Dictionary<string, object?> r &&
                                    r.TryGetValue(def.FieldName, out var v) &&
                                    string.Equals(Convert.ToString(v, CultureInfo.InvariantCulture), targetName, StringComparison.Ordinal))
                                {
                                    return Task.FromResult<DocumentLinkReference?>(
                                        new DocumentLinkReference(doc.DocType, doc.Name, def.FieldName, def.FieldLabel));
                                }
                            }
                        }
                    }
                }
            }
            return Task.FromResult<DocumentLinkReference?>(null);
        }
    }

    public Task<RenameOutcome> RenameAsync(RenameCommand c, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var key = (c.TenantId, c.DocType, c.OldName);
            if (!_docs.TryGetValue(key, out var doc) || doc.DeletedAt is not null)
                throw new DocumentNotFoundException(c.DocType, c.OldName);
            if (doc.Version != c.ExpectedVersion)
                throw new ConcurrencyException(c.OldName, c.ExpectedVersion, doc.Version);
            if (_docs.ContainsKey((c.TenantId, c.DocType, c.NewName)))
                throw new InvalidStateException($"{c.DocType} '{c.NewName}' already exists.");

            var renamed = doc.Clone();
            renamed = new Document
            {
                DocType = renamed.DocType, Name = c.NewName, TenantId = renamed.TenantId, Owner = renamed.Owner,
                DocStatus = renamed.DocStatus, WorkflowState = renamed.WorkflowState, Created = renamed.Created,
                Modified = c.ModifiedAt, ModifiedBy = c.ModifiedBy, Version = renamed.Version + 1,
                SchemaVersion = renamed.SchemaVersion, WorkflowVersion = renamed.WorkflowVersion,
                AmendedFrom = renamed.AmendedFrom, Data = renamed.Data
            };
            // A field-named DocType stores the name in a field too; leaving it behind would make the
            // document disagree with its own key.
            if (c.NamingFieldName is not null) renamed.Data[c.NamingFieldName] = c.NewName;

            _docs.Remove(key);
            _docs[(c.TenantId, c.DocType, c.NewName)] = renamed;

            var touched = new HashSet<(string, string)>();
            foreach (var other in _docs.Values)
            {
                if (other.TenantId != c.TenantId || other.DeletedAt is not null) continue;

                // Amendment chains point at a document name but are not Link fields, so IncomingLinks misses them.
                if (other.DocType == c.DocType && other.AmendedFrom == c.OldName)
                {
                    other.AmendedFrom = c.NewName;
                    touched.Add((other.DocType, other.Name));
                }

                foreach (var def in c.LinkDefs)
                {
                    if (other.DocType != def.LinkingDocType) continue;
                    if (other.DocType == c.DocType && other.Name == c.NewName) continue;

                    if (!def.IsChildTable)
                    {
                        if (other.Data.TryGetValue(def.FieldName, out var val) &&
                            string.Equals(Convert.ToString(val, CultureInfo.InvariantCulture), c.OldName, StringComparison.Ordinal))
                        {
                            other.Data[def.FieldName] = c.NewName;
                            touched.Add((other.DocType, other.Name));
                        }
                    }
                    else if (def.TableFieldName is not null && other.Data.TryGetValue(def.TableFieldName, out var tableVal))
                    {
                        foreach (var row in Rows(tableVal))
                        {
                            if (row.TryGetValue(def.FieldName, out var v) &&
                                string.Equals(Convert.ToString(v, CultureInfo.InvariantCulture), c.OldName, StringComparison.Ordinal))
                            {
                                row[def.FieldName] = c.NewName;
                                touched.Add((other.DocType, other.Name));
                            }
                        }
                    }
                }
            }

            var supporting = 0;
            for (var i = 0; i < _audit.Count; i++)
            {
                if (_audit[i].TenantId == c.TenantId && _audit[i].DocType == c.DocType && _audit[i].DocName == c.OldName)
                {
                    _audit[i] = _audit[i] with { DocName = c.NewName };
                    supporting++;
                }
            }

            _audit.Add(c.Audit with { Id = ++_auditSeq });
            _outbox.AddRange(c.Events);
            return Task.FromResult(new RenameOutcome(touched.Count, supporting));
        }
    }

    /// <summary>Child rows arrive either already typed or as a plain object list, depending on how they were set.</summary>
    private static IEnumerable<Dictionary<string, object?>> Rows(object? tableValue) => tableValue switch
    {
        IEnumerable<Dictionary<string, object?>> typed => typed,
        IEnumerable<object> objects => objects.OfType<Dictionary<string, object?>>(),
        _ => []
    };

    public Task<IReadOnlyList<OutboxMessage>> FetchDueAsync(DateTimeOffset now, int max, CancellationToken ct = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<OutboxMessage>>(_outbox
                .Where(m => m.ProcessedAt is null && !m.DeadLettered && (m.NextAttemptAt is null || m.NextAttemptAt <= now))
                .OrderBy(m => m.CreatedAt).Take(max).ToList());
    }

    public Task UpdateAsync(OutboxMessage message, CancellationToken ct = default) => Task.CompletedTask; // objek sudah tersimpan by-reference

    public IReadOnlyList<OutboxMessage> Snapshot() { lock (_gate) return _outbox.ToList(); }

    public Task<int> PruneAsync(DateTimeOffset processedBefore, int max, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var old = _outbox.Where(m => m.ProcessedAt is { } p && p < processedBefore && !m.DeadLettered).Take(max).ToHashSet();
            _outbox.RemoveAll(old.Contains);
            return Task.FromResult(old.Count);
        }
    }

    public Task EnqueueAsync(OutboxMessage message, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!_outbox.Any(m => m.IdempotencyKey == message.IdempotencyKey))
                _outbox.Add(message);
        }
        return Task.CompletedTask;
    }
}

public sealed class InMemoryNotificationStore(IEnumerable<INotificationListener>? listeners = null) : INotificationStore
{
    private readonly ConcurrentDictionary<Guid, Notification> _items = new();
    private readonly INotificationListener[] _listeners = listeners?.ToArray() ?? [];

    public void Add(Notification n)
    {
        if (!_items.TryAdd(n.Id, n)) return;
        foreach (var listener in _listeners) listener.Added(n);
    }

    public IReadOnlyList<Notification> ForUser(string tenantId, string userId) =>
        _items.Values.Where(n => n.TenantId == tenantId && n.UserId == userId).OrderByDescending(n => n.At).ToList();

    public void MarkRead(string tenantId, string userId, Guid id)
    {
        if (_items.TryGetValue(id, out var n) && n.TenantId == tenantId && n.UserId == userId)
            _items[id] = n with { Read = true };
    }

    public bool SupportsArchive => true;

    public void MarkUnread(string tenantId, string userId, Guid id)
    {
        if (_items.TryGetValue(id, out var n) && n.TenantId == tenantId && n.UserId == userId)
            _items[id] = n with { Read = false };
    }

    public void SetArchived(string tenantId, string userId, Guid id, DateTimeOffset? at)
    {
        if (_items.TryGetValue(id, out var n) && n.TenantId == tenantId && n.UserId == userId)
            _items[id] = at is null ? n with { ArchivedAt = null } : n with { ArchivedAt = at, Read = true };
    }
}
