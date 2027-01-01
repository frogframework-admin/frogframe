using System.Text.Json;
using Framework.Addons;
using Npgsql;
using NpgsqlTypes;

namespace Framework.Persistence.PostgreSql;

/// <summary>Add-ons in <c>frogframe_addons</c> and <c>frogframe_addon_tenants</c> (migration 055).</summary>
public sealed class PostgresAddonStore(NpgsqlDataSource db) : IAddonStore
{
    public async Task<IReadOnlyList<InstalledAddon>> ListAsync(CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand("SELECT id, status, hash, package::text, installed_at, updated_at, updated_by FROM frogframe_addons ORDER BY id");
        var list = new List<InstalledAddon>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new InstalledAddon
            {
                Id = r.GetString(0), Status = r.GetString(1), Hash = r.GetString(2),
                Package = JsonSerializer.Deserialize<AddonPackage>(r.GetString(3), AddonJson.Options)!,
                InstalledAt = r.GetFieldValue<DateTimeOffset>(4), UpdatedAt = r.GetFieldValue<DateTimeOffset>(5), UpdatedBy = r.GetString(6),
            });
        return list;
    }

    public async Task SaveAsync(InstalledAddon a, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand(
            "INSERT INTO frogframe_addons (id, version, status, hash, package, installed_at, updated_at, updated_by) VALUES ($1, $2, $3, $4, $5, $6, $7, $8) " +
            "ON CONFLICT (id) DO UPDATE SET version = EXCLUDED.version, status = EXCLUDED.status, hash = EXCLUDED.hash, package = EXCLUDED.package, " +
            "updated_at = EXCLUDED.updated_at, updated_by = EXCLUDED.updated_by");
        cmd.Parameters.AddWithValue(a.Id);
        cmd.Parameters.AddWithValue(a.Version);
        cmd.Parameters.AddWithValue(a.Status);
        cmd.Parameters.AddWithValue(a.Hash);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, JsonSerializer.Serialize(a.Package, AddonJson.Options));
        cmd.Parameters.AddWithValue(a.InstalledAt);
        cmd.Parameters.AddWithValue(a.UpdatedAt);
        cmd.Parameters.AddWithValue(a.UpdatedBy);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand("DELETE FROM frogframe_addons WHERE id = $1");
        cmd.Parameters.AddWithValue(id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TenantAddon>> ListTenantsAsync(CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand("SELECT addon_id, tenant_id, active, version, items::text, error, updated_at, updated_by FROM frogframe_addon_tenants ORDER BY tenant_id, addon_id");
        var list = new List<TenantAddon>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new TenantAddon
            {
                AddonId = r.GetString(0), TenantId = r.GetString(1), Active = r.GetBoolean(2), Version = r.GetString(3),
                Items = JsonSerializer.Deserialize<List<TenantAddonItem>>(r.GetString(4), AddonJson.Options) ?? [],
                Error = r.IsDBNull(5) ? null : r.GetString(5), UpdatedAt = r.GetFieldValue<DateTimeOffset>(6), UpdatedBy = r.GetString(7),
            });
        return list;
    }

    public async Task SaveTenantAsync(TenantAddon t, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand(
            "INSERT INTO frogframe_addon_tenants (addon_id, tenant_id, active, version, items, error, updated_at, updated_by) VALUES ($1, $2, $3, $4, $5, $6, $7, $8) " +
            "ON CONFLICT (addon_id, tenant_id) DO UPDATE SET active = EXCLUDED.active, version = EXCLUDED.version, items = EXCLUDED.items, error = EXCLUDED.error, " +
            "updated_at = EXCLUDED.updated_at, updated_by = EXCLUDED.updated_by");
        cmd.Parameters.AddWithValue(t.AddonId);
        cmd.Parameters.AddWithValue(t.TenantId);
        cmd.Parameters.AddWithValue(t.Active);
        cmd.Parameters.AddWithValue(t.Version);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, JsonSerializer.Serialize(t.Items, AddonJson.Options));
        cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)t.Error ?? DBNull.Value);
        cmd.Parameters.AddWithValue(t.UpdatedAt);
        cmd.Parameters.AddWithValue(t.UpdatedBy);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteTenantAsync(string addonId, string tenantId, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand("DELETE FROM frogframe_addon_tenants WHERE addon_id = $1 AND tenant_id = $2");
        cmd.Parameters.AddWithValue(addonId);
        cmd.Parameters.AddWithValue(tenantId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
