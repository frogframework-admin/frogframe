using System.Text;
using System.Text.RegularExpressions;

namespace Framework.Assistant;

/// <summary>One searchable piece of a source document.</summary>
public sealed record AiChunk(int Index, string? Heading, string Content, string Hash);

/// <summary>A document ready to be written to the knowledge index.</summary>
public sealed record AiIndexedSource(
    string TenantId, string DocType, string Name, string Title, string Url, int DocVersion, string SourceHash,
    string? Owner, IReadOnlyList<AiChunk> Chunks);

/// <summary>A chunk found by a lexical search. The caller must still verify read access to the live document.</summary>
public sealed record AiKnowledgeHit(string DocType, string Name, string Title, string Url, string? Heading, string Content, double Score);

public sealed record AiIndexQueueItem(string TenantId, string DocType, string Name, string Action, string? OldName, int Attempts, DateTimeOffset EnqueuedAt);

/// <summary>A stored chunk that has no embedding yet for the active model.</summary>
public sealed record AiChunkToEmbed(long ChunkId, string TenantId, string Text);

public sealed record AiEmbeddingVector(long ChunkId, string TenantId, float[] Vector);

public static class AiIndexActions
{
    public const string Upsert = "upsert", Delete = "delete", Rename = "rename";
}

/// <summary>
/// Searchable copy of tenant documents the owner opted in with <c>"ai": { "index": true }</c> (plan M5, lexical first),
/// plus the queue that keeps it current. Rows hold text only; access is always re-checked against the live document.
/// </summary>
public interface IAiKnowledgeStore
{
    /// <summary>Writes the source and its chunks. Returns false when nothing changed (same hash) or the stored version is newer.</summary>
    Task<bool> UpsertAsync(AiIndexedSource source, CancellationToken ct = default);
    Task DeleteAsync(string tenantId, string docType, string name, CancellationToken ct = default);
    Task RenameAsync(string tenantId, string docType, string oldName, string newName, CancellationToken ct = default);
    /// <summary>
    /// Full-text search over one tenant. A source is a candidate when its DocType is in <paramref name="readableDocTypes"/>
    /// or its name is in <paramref name="sharedNames"/> (documents shared with the caller).
    /// </summary>
    Task<IReadOnlyList<AiKnowledgeHit>> SearchAsync(string tenantId, string query, IReadOnlyCollection<string> readableDocTypes,
        IReadOnlyCollection<(string DocType, string Name)> sharedNames, int candidates, CancellationToken ct = default);
    Task<int> CountSourcesAsync(string tenantId, CancellationToken ct = default);

    // ---- Vector search (plan M7). Stores without vector support keep these defaults and the assistant stays lexical-only. ----

    /// <summary>True when embeddings can be stored and searched (PostgreSQL with pgvector and migration 054, or the in-memory store).</summary>
    bool SupportsVectors => false;
    /// <summary>Chunks with no embedding for <paramref name="model"/> yet, oldest first.</summary>
    Task<IReadOnlyList<AiChunkToEmbed>> NextUnembeddedAsync(string model, int max, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AiChunkToEmbed>>([]);
    Task SaveEmbeddingsAsync(string model, IReadOnlyList<AiEmbeddingVector> vectors, CancellationToken ct = default) => Task.CompletedTask;
    /// <summary>
    /// Removes the embeddings of every other model, but only once every chunk has one for <paramref name="activeModel"/>, so the
    /// semantic leg never goes dark while a new model is being filled in (zero-downtime model switch). Returns the rows removed.
    /// </summary>
    Task<int> PurgeOtherModelsAsync(string activeModel, CancellationToken ct = default) => Task.FromResult(0);
    /// <summary>(embedded, total) chunk counts for a model.</summary>
    Task<(int Embedded, int Total)> EmbeddingCoverageAsync(string model, CancellationToken ct = default) => Task.FromResult((0, 0));
    /// <summary>Reciprocal Rank Fusion (k = 60) of the lexical and the semantic ranking, with the same access limits as <see cref="SearchAsync"/>.</summary>
    Task<IReadOnlyList<AiKnowledgeHit>> SearchHybridAsync(string tenantId, string query, float[] queryVector, string model,
        IReadOnlyCollection<string> readableDocTypes, IReadOnlyCollection<(string DocType, string Name)> sharedNames, int candidates, CancellationToken ct = default) =>
        SearchAsync(tenantId, query, readableDocTypes, sharedNames, candidates, ct);

    Task EnqueueAsync(string tenantId, string docType, string name, string action, string? oldName = null, CancellationToken ct = default);
    Task<IReadOnlyList<AiIndexQueueItem>> DequeueDueAsync(int max, DateTimeOffset now, CancellationToken ct = default);
    Task CompleteAsync(AiIndexQueueItem item, CancellationToken ct = default);
    Task FailAsync(AiIndexQueueItem item, string error, DateTimeOffset nextAttempt, CancellationToken ct = default);
}

public static partial class AiChunker
{
    public const int DefaultChunkChars = 1400;
    public const int DefaultOverlap = 200;
    public const int MaxChunks = 40;

    [GeneratedRegex(@"<(script|style)[^>]*>.*?</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ScriptBlocks();
    [GeneratedRegex(@"<\s*(br|/p|/div|/li|/h[1-6]|/tr)\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEnds();
    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();
    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex Spaces();
    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();

    /// <summary>Plain text from a rich text (HTML) field value.</summary>
    public static string StripHtml(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        var t = ScriptBlocks().Replace(html, " ");
        t = BlockEnds().Replace(t, "\n");
        t = Tags().Replace(t, " ");
        t = System.Net.WebUtility.HtmlDecode(t);
        t = Spaces().Replace(t, " ");
        t = BlankLines().Replace(t.Replace("\r", ""), "\n\n");
        return t.Trim();
    }

    /// <summary>
    /// Splits text into chunks of about <paramref name="size"/> characters that break at paragraph, line or sentence ends
    /// and overlap by <paramref name="overlap"/> characters so a sentence cut at a boundary is still found whole.
    /// </summary>
    public static IReadOnlyList<AiChunk> Chunk(string? heading, string? text, int size = DefaultChunkChars, int overlap = DefaultOverlap)
    {
        text = (text ?? "").Replace("\r", "").Trim();
        if (text.Length == 0) return [];
        size = Math.Max(200, size);
        overlap = Math.Clamp(overlap, 0, size / 2);
        var chunks = new List<AiChunk>();
        var start = 0;
        while (start < text.Length && chunks.Count < MaxChunks)
        {
            var end = Math.Min(text.Length, start + size);
            if (end < text.Length)
            {
                var cut = BreakPoint(text, start + size / 2, end);
                if (cut > start) end = cut;
            }
            var piece = text[start..end].Trim();
            if (piece.Length > 0) chunks.Add(new AiChunk(chunks.Count, heading, piece, Hash(piece)));
            if (end >= text.Length) break;
            start = Math.Max(end - overlap, start + 1);
        }
        return chunks;
    }

    private static int BreakPoint(string text, int from, int to)
    {
        foreach (var sep in new[] { "\n\n", "\n", ". ", "; ", " " })
        {
            var i = text.LastIndexOf(sep, to - 1, to - from, StringComparison.Ordinal);
            if (i >= from) return i + sep.Length;
        }
        return to;
    }

    public static string Hash(string text) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32].ToLowerInvariant();

    /// <summary>Alphanumeric lower-case terms of a query (at least 2 characters, at most 12), used to build the full-text query.</summary>
    public static IReadOnlyList<string> Terms(string? query) =>
        TermRegex().Matches((query ?? "").ToLowerInvariant()).Select(m => m.Value).Where(t => t.Length >= 2)
            .Distinct(StringComparer.Ordinal).Take(12).ToList();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex TermRegex();
}

/// <summary>In-memory knowledge store for development and tests. Scores by term frequency, heading hits count triple. Also supports vectors.</summary>
public sealed class InMemoryAiKnowledgeStore : IAiKnowledgeStore
{
    private sealed class Entry(long id, AiIndexedSource source, AiChunk chunk)
    {
        public long Id { get; } = id;
        public AiIndexedSource Source { get; } = source;
        public AiChunk Chunk { get; } = chunk;
        public string EmbedKey => Chunk.Hash + "|" + Chunk.Heading;
    }

    private readonly TimeProvider _clock;
    public InMemoryAiKnowledgeStore(TimeProvider? clock = null) => _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly Dictionary<(string, string, string), List<Entry>> _entries = new();
    private readonly Dictionary<(string, string, string), AiIndexedSource> _sources = new();
    // Embeddings are keyed by chunk content, so an unchanged chunk keeps its vector when its document is re-indexed.
    private readonly Dictionary<(string Key, string Model), float[]> _vectors = new();
    private readonly Dictionary<(string, string, string), (AiIndexQueueItem Item, DateTimeOffset Due)> _queue = new();
    private long _nextId;

    public bool SupportsVectors => true;

    public Task<bool> UpsertAsync(AiIndexedSource source, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var key = (source.TenantId, source.DocType, source.Name);
            if (_sources.TryGetValue(key, out var old) && (old.DocVersion > source.DocVersion || old.SourceHash == source.SourceHash))
                return Task.FromResult(false);
            _sources[key] = source;
            _entries[key] = source.Chunks.Select(c => new Entry(++_nextId, source, c)).ToList();
            return Task.FromResult(true);
        }
    }

    public Task DeleteAsync(string tenantId, string docType, string name, CancellationToken ct = default)
    {
        lock (_gate) { _sources.Remove((tenantId, docType, name)); _entries.Remove((tenantId, docType, name)); }
        return Task.CompletedTask;
    }

    public Task RenameAsync(string tenantId, string docType, string oldName, string newName, CancellationToken ct = default)
    {
        lock (_gate)
            if (_sources.Remove((tenantId, docType, oldName), out var s))
            {
                var renamed = s with { Name = newName };
                _sources[(tenantId, docType, newName)] = renamed;
                var old = _entries[(tenantId, docType, oldName)];
                _entries.Remove((tenantId, docType, oldName));
                _entries[(tenantId, docType, newName)] = old.Select(e => new Entry(e.Id, renamed, e.Chunk)).ToList();
            }
        return Task.CompletedTask;
    }

    private IEnumerable<Entry> Visible(string tenantId, IReadOnlyCollection<string> readable, IReadOnlyCollection<(string DocType, string Name)> shared) =>
        _entries.Values.SelectMany(l => l).Where(e => e.Source.TenantId == tenantId &&
            (readable.Contains(e.Source.DocType) || shared.Contains((e.Source.DocType, e.Source.Name))));

    private static List<(Entry Entry, double Score)> Lexical(IEnumerable<Entry> entries, IReadOnlyList<string> terms)
    {
        var hits = new List<(Entry, double)>();
        foreach (var e in entries)
        {
            var body = e.Chunk.Content.ToLowerInvariant();
            var head = ((e.Chunk.Heading ?? "") + " " + e.Source.Title).ToLowerInvariant();
            double score = 0;
            foreach (var t in terms)
            {
                if (body.Contains(t, StringComparison.Ordinal)) score += 1;
                if (head.Contains(t, StringComparison.Ordinal)) score += 3;
            }
            if (score > 0) hits.Add((e, score));
        }
        return hits.OrderByDescending(h => h.Item2).ToList();
    }

    private static AiKnowledgeHit ToHit(Entry e, double score) =>
        new(e.Source.DocType, e.Source.Name, e.Source.Title, e.Source.Url, e.Chunk.Heading, e.Chunk.Content, score);

    public Task<IReadOnlyList<AiKnowledgeHit>> SearchAsync(string tenantId, string query, IReadOnlyCollection<string> readableDocTypes,
        IReadOnlyCollection<(string DocType, string Name)> sharedNames, int candidates, CancellationToken ct = default)
    {
        var terms = AiChunker.Terms(query);
        if (terms.Count == 0) return Task.FromResult<IReadOnlyList<AiKnowledgeHit>>([]);
        lock (_gate)
            return Task.FromResult<IReadOnlyList<AiKnowledgeHit>>(
                Lexical(Visible(tenantId, readableDocTypes, sharedNames), terms).Take(candidates).Select(h => ToHit(h.Entry, h.Score)).ToList());
    }

    public Task<IReadOnlyList<AiKnowledgeHit>> SearchHybridAsync(string tenantId, string query, float[] queryVector, string model,
        IReadOnlyCollection<string> readableDocTypes, IReadOnlyCollection<(string DocType, string Name)> sharedNames, int candidates, CancellationToken ct = default)
    {
        var terms = AiChunker.Terms(query);
        lock (_gate)
        {
            var visible = Visible(tenantId, readableDocTypes, sharedNames).ToList();
            var fused = new Dictionary<long, (Entry Entry, double Score)>();
            void Add(Entry e, int rank) =>
                fused[e.Id] = (e, (fused.TryGetValue(e.Id, out var f) ? f.Score : 0) + 1.0 / (60 + rank));

            var lexical = terms.Count == 0 ? [] : Lexical(visible, terms).Take(candidates).ToList();
            for (var i = 0; i < lexical.Count; i++) Add(lexical[i].Entry, i + 1);

            var semantic = visible.Where(e => _vectors.ContainsKey((e.EmbedKey, model)))
                .Select(e => (Entry: e, Sim: Cosine(queryVector, _vectors[(e.EmbedKey, model)])))
                .OrderByDescending(x => x.Sim).Take(candidates).ToList();
            for (var i = 0; i < semantic.Count; i++) Add(semantic[i].Entry, i + 1);

            return Task.FromResult<IReadOnlyList<AiKnowledgeHit>>(fused.Values.OrderByDescending(x => x.Score).Take(candidates).Select(x => ToHit(x.Entry, x.Score)).ToList());
        }
    }

    private static double Cosine(float[] a, float[] b)
    {
        if (a.Length != b.Length) return -1;
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na == 0 || nb == 0 ? -1 : dot / Math.Sqrt(na * nb);
    }

    public Task<IReadOnlyList<AiChunkToEmbed>> NextUnembeddedAsync(string model, int max, CancellationToken ct = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<AiChunkToEmbed>>(_entries.Values.SelectMany(l => l)
                .Where(e => !_vectors.ContainsKey((e.EmbedKey, model))).OrderBy(e => e.Id).Take(max)
                .Select(e => new AiChunkToEmbed(e.Id, e.Source.TenantId, (e.Chunk.Heading is { Length: > 0 } h ? h + "\n" : "") + e.Chunk.Content)).ToList());
    }

    public Task SaveEmbeddingsAsync(string model, IReadOnlyList<AiEmbeddingVector> vectors, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var byId = _entries.Values.SelectMany(l => l).ToDictionary(e => e.Id);
            foreach (var v in vectors)
                if (byId.TryGetValue(v.ChunkId, out var e)) _vectors[(e.EmbedKey, model)] = v.Vector;
        }
        return Task.CompletedTask;
    }

    public Task<int> PurgeOtherModelsAsync(string activeModel, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_entries.Values.SelectMany(l => l).Any(e => !_vectors.ContainsKey((e.EmbedKey, activeModel)))) return Task.FromResult(0);
            var other = _vectors.Keys.Where(k => k.Model != activeModel).ToList();
            foreach (var k in other) _vectors.Remove(k);
            return Task.FromResult(other.Count);
        }
    }

    public Task<(int Embedded, int Total)> EmbeddingCoverageAsync(string model, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var all = _entries.Values.SelectMany(l => l).ToList();
            return Task.FromResult((all.Count(e => _vectors.ContainsKey((e.EmbedKey, model))), all.Count));
        }
    }

    public Task<int> CountSourcesAsync(string tenantId, CancellationToken ct = default)
    {
        lock (_gate) return Task.FromResult(_sources.Keys.Count(k => k.Item1 == tenantId));
    }

    public Task EnqueueAsync(string tenantId, string docType, string name, string action, string? oldName = null, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var key = (tenantId, docType, name);
            // An update that follows a rename keeps the rename (and the old name) so the old entry is still removed.
            if (_queue.TryGetValue(key, out var queued))
            {
                if (queued.Item.Action == AiIndexActions.Rename && action == AiIndexActions.Upsert) action = AiIndexActions.Rename;
                oldName ??= queued.Item.OldName;
            }
            _queue[key] = (new AiIndexQueueItem(tenantId, docType, name, action, oldName, 0, _clock.GetUtcNow()), DateTimeOffset.MinValue);
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AiIndexQueueItem>> DequeueDueAsync(int max, DateTimeOffset now, CancellationToken ct = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<AiIndexQueueItem>>(_queue.Values.Where(q => q.Due <= now).Take(max).Select(q => q.Item).ToList());
    }

    public Task CompleteAsync(AiIndexQueueItem item, CancellationToken ct = default)
    {
        lock (_gate)
            if (_queue.TryGetValue((item.TenantId, item.DocType, item.Name), out var q) && q.Item.EnqueuedAt == item.EnqueuedAt)
                _queue.Remove((item.TenantId, item.DocType, item.Name)); // a newer event for the same document stays queued
        return Task.CompletedTask;
    }

    public Task FailAsync(AiIndexQueueItem item, string error, DateTimeOffset nextAttempt, CancellationToken ct = default)
    {
        lock (_gate)
            if (_queue.TryGetValue((item.TenantId, item.DocType, item.Name), out var q) && q.Item.EnqueuedAt == item.EnqueuedAt)
                _queue[(item.TenantId, item.DocType, item.Name)] = (item with { Attempts = item.Attempts + 1 }, nextAttempt);
        return Task.CompletedTask;
    }
}
