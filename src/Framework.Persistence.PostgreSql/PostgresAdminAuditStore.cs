using Framework.Administration;
using Npgsql;
using NpgsqlTypes;

namespace Framework.Persistence.PostgreSql;

/// <summary>Administrative changes in <c>frogframe_admin_audit</c> (migration 050). Insert and read only.</summary>
public sealed class PostgresAdminAuditStore(NpgsqlDataSource db) : IAdminAuditStore
{
    public async Task AddAsync(AdminAuditEntry entry, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand(
            "INSERT INTO frogframe_admin_audit (id, tenant_id, at, actor_id, actor_name, area, action, target, detail, href) " +
            "VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10)");
        cmd.Parameters.AddWithValue(entry.Id);
        cmd.Parameters.AddWithValue(entry.TenantId);
        cmd.Parameters.AddWithValue(entry.At);
        cmd.Parameters.AddWithValue(entry.ActorId);
        cmd.Parameters.AddWithValue(entry.ActorName);
        cmd.Parameters.AddWithValue(entry.Area.ToString());
        cmd.Parameters.AddWithValue(entry.Action);
        cmd.Parameters.AddWithValue(entry.Target);
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)entry.Detail ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)entry.Href ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AdminAuditEntry>> ListAsync(string tenantId, int limit = 100, DateTimeOffset? before = null, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand(
            "SELECT id, tenant_id, at, actor_id, actor_name, area, action, target, detail, href FROM frogframe_admin_audit " +
            "WHERE tenant_id = $1 AND ($2::timestamptz IS NULL OR at < $2) ORDER BY at DESC LIMIT $3");
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)before ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.TimestampTz });
        cmd.Parameters.AddWithValue(Math.Clamp(limit, 1, 1000));

        var list = new List<AdminAuditEntry>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new AdminAuditEntry
            {
                Id = r.GetGuid(0),
                TenantId = r.GetString(1),
                At = r.GetFieldValue<DateTimeOffset>(2),
                ActorId = r.GetString(3),
                ActorName = r.GetString(4),
                Area = Enum.TryParse<AdminArea>(r.GetString(5), out var area) ? area : AdminArea.Other,
                Action = r.GetString(6),
                Target = r.GetString(7),
                Detail = r.IsDBNull(8) ? null : r.GetString(8),
                Href = r.IsDBNull(9) ? null : r.GetString(9),
            });
        }
        return list;
    }
}
