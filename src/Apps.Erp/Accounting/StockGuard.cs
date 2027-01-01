using Framework.Documents;
using Framework.Persistence;

namespace Apps.Erp.Accounting;

/// <summary>
/// Optimistic lock for stock. A posting reads the version of each key (item + warehouse, or a source document) before it
/// calculates balances, and commits only if nobody changed those keys in the meantime. Two users can therefore never
/// issue the same units, whichever document type they use.
/// </summary>
public sealed record StockGuardCheck(IReadOnlyDictionary<string, long> Expected) : IUnitOfWorkExtension;

public interface IStockGuard
{
    /// <summary>Current version per key; keys that were never used are absent (version 0).</summary>
    Task<IReadOnlyDictionary<string, long>> ReadAsync(string tenant, CancellationToken ct);
}

public static class StockGuardKeys
{
    public const string InMemoryDocType = "_StockGuard";
    public const string Conflict = "Stock was changed by another user at the same moment. Try again.";
    public static string Bin(string item, string warehouse) => $"{item}\u001f{warehouse}";
    public static string Source(string docType, string name) => $"\u001f{docType}\u001f{name}";
}

/// <summary>In-memory versions: unit-of-work extensions can only add documents, so each version is one document and the count is the version.</summary>
public sealed class InMemoryStockGuard(IDocumentStore store) : IStockGuard
{
    public async Task<IReadOnlyDictionary<string, long>> ReadAsync(string tenant, CancellationToken ct) =>
        (await store.QueryAsync(new StoreQuery(tenant, StockGuardKeys.InMemoryDocType, Framework.Security.RowScope.All, [], null, [], [], 0, int.MaxValue) { CountTotal = false }, ct))
            .Items.GroupBy(KeyOf, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (long)g.Count(), StringComparer.Ordinal);

    internal static string KeyOf(Document d) => d.Data.GetValueOrDefault("key") as string ?? "";
}

public sealed class InMemoryStockGuardHandler : IInMemoryUnitOfWorkExtensionHandler
{
    public bool CanHandle(UnitOfWorkExtension extension) => extension.Payload is StockGuardCheck;

    public IReadOnlyList<Document> Plan(IReadOnlyList<UnitOfWorkExtension> extensions, IReadOnlyList<Document> documents, UnitOfWork uow)
    {
        var versions = documents.Where(d => d.DocType == StockGuardKeys.InMemoryDocType).GroupBy(d => (d.TenantId, Key: InMemoryStockGuard.KeyOf(d))).ToDictionary(g => g.Key, g => (long)g.Count());
        var result = new Dictionary<(string, string), Document>();
        foreach (var x in extensions)
            foreach (var (key, expected) in ((StockGuardCheck)x.Payload).Expected)
            {
                var tenant = x.Document.TenantId;
                if (result.ContainsKey((tenant, key))) continue; // several documents of one batch commit together
                var current = versions.GetValueOrDefault((tenant, key));
                if (current != expected) throw new UnitOfWorkValidationException([new FieldError("items", StockGuardKeys.Conflict)]);
                result[(tenant, key)] = new Document
                {
                    DocType = StockGuardKeys.InMemoryDocType, Name = Guid.NewGuid().ToString("N"), TenantId = tenant, Owner = "system", ModifiedBy = "system",
                    Created = DateTimeOffset.UtcNow, Modified = DateTimeOffset.UtcNow, Version = 1, Data = new() { ["key"] = key },
                };
            }
        return result.Values.ToList();
    }
}
