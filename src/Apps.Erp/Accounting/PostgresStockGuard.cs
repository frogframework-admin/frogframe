using Framework.Documents;
using Framework.Persistence;
using Framework.Persistence.PostgreSql;
using Npgsql;

namespace Apps.Erp.Accounting;

/// <summary>Stock guard versions in erp_stock_guard (migration 1004).</summary>
public sealed class PostgresStockGuard(NpgsqlDataSource db) : IStockGuard
{
    public async Task<IReadOnlyDictionary<string, long>> ReadAsync(string tenant, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT guard_key, version FROM erp_stock_guard WHERE tenant_id = $1");
        cmd.Parameters.AddWithValue(tenant);
        var map = new Dictionary<string, long>(StringComparer.Ordinal);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) map[r.GetString(0)] = r.GetInt64(1);
        return map;
    }
}

public sealed class PostgresStockGuardHandler : IPostgresUnitOfWorkExtensionHandler
{
    public bool CanHandle(UnitOfWorkExtension extension) => extension.Payload is StockGuardCheck;

    public async Task ApplyAsync(IReadOnlyList<UnitOfWorkExtension> extensions, NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        // Sorted, so that two postings that share several keys always lock them in the same order (no deadlock).
        var checks = extensions.SelectMany(x => ((StockGuardCheck)x.Payload).Expected.Select(e => (Tenant: x.Document.TenantId, e.Key, Expected: e.Value)))
            .DistinctBy(x => (x.Tenant, x.Key)).OrderBy(x => x.Tenant, StringComparer.Ordinal).ThenBy(x => x.Key, StringComparer.Ordinal);
        foreach (var (tenant, key, expected) in checks)
        {
            // Expected 0: insert must win. Otherwise the row must still have the version that was read. Waits for a
            // concurrent posting on the same key, then sees its new version and changes no row.
            var sql = expected == 0
                ? "INSERT INTO erp_stock_guard (tenant_id, guard_key, version) VALUES ($1, $2, 1) ON CONFLICT (tenant_id, guard_key) DO NOTHING"
                : "UPDATE erp_stock_guard SET version = version + 1 WHERE tenant_id = $1 AND guard_key = $2 AND version = $3";
            await using var cmd = new NpgsqlCommand(sql, connection, transaction);
            cmd.Parameters.AddWithValue(tenant);
            cmd.Parameters.AddWithValue(key);
            if (expected != 0) cmd.Parameters.AddWithValue(expected);
            if (await cmd.ExecuteNonQueryAsync(ct) != 1)
                throw new UnitOfWorkValidationException([new FieldError("items", StockGuardKeys.Conflict)]);
        }
    }
}
