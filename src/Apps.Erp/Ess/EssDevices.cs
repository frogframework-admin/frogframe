using System.Collections.Concurrent;
using Framework.Documents;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace Apps.Erp.Ess;

/// <summary>A phone registered for push notifications (table <c>ess_devices</c>).</summary>
/// <param name="Token">FCM registration token (Android) or APNs device token in hex (iOS).</param>
/// <param name="Platform"><c>android</c>, <c>ios</c> or <c>windows</c>.</param>
public sealed record EssDevice(
    string TenantId, string Token, string UserId, string Employee, string Platform,
    string? AppVersion, string? DeviceModel, DateTimeOffset RegisteredAt, DateTimeOffset LastSeenAt);

/// <summary>Registry of push devices. A token belongs to one user at a time.</summary>
public interface IEssDeviceStore
{
    /// <summary>Inserts the device, or moves an existing token to the given user and refreshes its details.</summary>
    Task UpsertAsync(EssDevice device, CancellationToken ct = default);

    /// <summary>Removes the token when it belongs to <paramref name="userId"/>. False when it was not registered to that user.</summary>
    Task<bool> RemoveAsync(string tenantId, string userId, string token, CancellationToken ct = default);

    Task<IReadOnlyList<EssDevice>> ListForUsersAsync(string tenantId, IReadOnlyCollection<string> userIds, CancellationToken ct = default);

    /// <summary>Removes tokens the push service reported as no longer valid (FCM UNREGISTERED, APNs 410).</summary>
    Task RemoveTokensAsync(string tenantId, IReadOnlyCollection<string> tokens, CancellationToken ct = default);
}

public sealed class InMemoryEssDeviceStore : IEssDeviceStore
{
    private readonly ConcurrentDictionary<(string Tenant, string Token), EssDevice> _devices = new();

    public Task UpsertAsync(EssDevice device, CancellationToken ct = default)
    {
        _devices.AddOrUpdate((device.TenantId, device.Token), device,
            (_, old) => device with { RegisteredAt = old.UserId == device.UserId ? old.RegisteredAt : device.RegisteredAt });
        return Task.CompletedTask;
    }

    public Task<bool> RemoveAsync(string tenantId, string userId, string token, CancellationToken ct = default) =>
        Task.FromResult(_devices.TryGetValue((tenantId, token), out var d) && d.UserId == userId
                        && _devices.TryRemove(new KeyValuePair<(string, string), EssDevice>((tenantId, token), d)));

    public Task<IReadOnlyList<EssDevice>> ListForUsersAsync(string tenantId, IReadOnlyCollection<string> userIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<EssDevice>>(_devices.Values.Where(d => d.TenantId == tenantId && userIds.Contains(d.UserId)).ToList());

    public Task RemoveTokensAsync(string tenantId, IReadOnlyCollection<string> tokens, CancellationToken ct = default)
    {
        foreach (var t in tokens) _devices.TryRemove((tenantId, t), out _);
        return Task.CompletedTask;
    }
}

public sealed class PostgresEssDeviceStore(NpgsqlDataSource db) : IEssDeviceStore
{
    public async Task UpsertAsync(EssDevice d, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand(
            "INSERT INTO ess_devices (tenant_id, token, user_id, employee, platform, app_version, device_model, registered_at, last_seen_at) " +
            "VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$8) " +
            "ON CONFLICT (tenant_id, token) DO UPDATE SET " +
            "registered_at = CASE WHEN ess_devices.user_id = EXCLUDED.user_id THEN ess_devices.registered_at ELSE EXCLUDED.registered_at END, " +
            "user_id = EXCLUDED.user_id, employee = EXCLUDED.employee, platform = EXCLUDED.platform, " +
            "app_version = EXCLUDED.app_version, device_model = EXCLUDED.device_model, last_seen_at = EXCLUDED.last_seen_at");
        cmd.Parameters.AddWithValue(d.TenantId);
        cmd.Parameters.AddWithValue(d.Token);
        cmd.Parameters.AddWithValue(d.UserId);
        cmd.Parameters.AddWithValue(d.Employee);
        cmd.Parameters.AddWithValue(d.Platform);
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)d.AppVersion ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)d.DeviceModel ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.AddWithValue(d.LastSeenAt.ToUniversalTime());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool> RemoveAsync(string tenantId, string userId, string token, CancellationToken ct = default)
    {
        await using var cmd = db.CreateCommand("DELETE FROM ess_devices WHERE tenant_id = $1 AND user_id = $2 AND token = $3");
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(userId);
        cmd.Parameters.AddWithValue(token);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<IReadOnlyList<EssDevice>> ListForUsersAsync(string tenantId, IReadOnlyCollection<string> userIds, CancellationToken ct = default)
    {
        if (userIds.Count == 0) return [];
        await using var cmd = db.CreateCommand(
            "SELECT tenant_id, token, user_id, employee, platform, app_version, device_model, registered_at, last_seen_at " +
            "FROM ess_devices WHERE tenant_id = $1 AND user_id = ANY($2)");
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(userIds.ToArray());
        var list = new List<EssDevice>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new EssDevice(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6),
                r.GetFieldValue<DateTimeOffset>(7), r.GetFieldValue<DateTimeOffset>(8)));
        return list;
    }

    public async Task RemoveTokensAsync(string tenantId, IReadOnlyCollection<string> tokens, CancellationToken ct = default)
    {
        if (tokens.Count == 0) return;
        await using var cmd = db.CreateCommand("DELETE FROM ess_devices WHERE tenant_id = $1 AND token = ANY($2)");
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(tokens.ToArray());
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>
/// What the phone receives. <see cref="Type"/> and <see cref="RefId"/> tell the app where to go when the notification is
/// tapped (<c>leave_status</c>, <c>leave_approval</c>, <c>claim_status</c>, <c>claim_approval</c>, <c>approval</c>, <c>info</c>);
/// <see cref="DocType"/> and <see cref="DocName"/> identify the document.
/// </summary>
public sealed record EssPushMessage(string Title, string Body, string Type, string? RefId, string? DocType, string? DocName);

/// <summary>
/// Delivers a push message to devices (FCM HTTP v1 for Android, APNs for iOS). The default implementation only logs;
/// replace it with <c>services.AddSingleton&lt;IEssPushSender, YourSender&gt;()</c> once Firebase / Apple credentials are configured.
/// </summary>
public interface IEssPushSender
{
    /// <summary>Sends to every device. Returns the tokens the push service rejected as permanently invalid, so they can be removed.</summary>
    Task<IReadOnlyList<string>> SendAsync(IReadOnlyList<EssDevice> devices, EssPushMessage message, CancellationToken ct = default);
}

public sealed class LoggingEssPushSender(ILogger<LoggingEssPushSender> log) : IEssPushSender
{
    public Task<IReadOnlyList<string>> SendAsync(IReadOnlyList<EssDevice> devices, EssPushMessage message, CancellationToken ct = default)
    {
        log.LogInformation("ESS push (no sender configured): '{Title}' → {Count} device(s) [{Type} {DocType} {DocName}]",
            message.Title, devices.Count, message.Type, message.DocType, message.DocName);
        return Task.FromResult<IReadOnlyList<string>>([]);
    }
}

/// <summary>
/// Turns inbox notifications into pushes: finds the devices of the recipient and hands them to <see cref="IEssPushSender"/>.
/// Failures are logged and never propagate, so a push outage cannot block an approval.
/// </summary>
public sealed class EssPushDispatcher(IEssDeviceStore devices, IEssPushSender sender, ILogger<EssPushDispatcher> log)
{
    public async Task DispatchAsync(IEnumerable<Notification> notifications, CancellationToken ct = default)
    {
        foreach (var byTenant in notifications.GroupBy(n => n.TenantId))
        {
            try
            {
                var list = byTenant.ToList();
                var all = await devices.ListForUsersAsync(byTenant.Key, list.Select(n => n.UserId).Distinct().ToList(), ct);
                var dead = new List<string>();
                foreach (var n in list)
                {
                    var targets = all.Where(d => d.UserId == n.UserId).ToList();
                    if (targets.Count > 0) dead.AddRange(await sender.SendAsync(targets, ToMessage(n), ct));
                }
                if (dead.Count > 0) await devices.RemoveTokensAsync(byTenant.Key, dead, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "ESS push dispatch failed for tenant {Tenant}", byTenant.Key);
            }
        }
    }

    public static EssPushMessage ToMessage(Notification n) =>
        new(n.Subject, n.Body, TypeOf(n), n.DocName, n.DocType, n.DocName);

    /// <summary>Tap target for the app: the request owner's status page, or the approver's decision page.</summary>
    public static string TypeOf(Notification n)
    {
        var approval = n.Subject.Contains("awaits your approval", StringComparison.Ordinal);
        return n.DocType switch
        {
            "LeaveApplication" => approval ? "leave_approval" : "leave_status",
            "ExpenseClaim" => approval ? "claim_approval" : "claim_status",
            null or "" => "info",
            _ => approval ? "approval" : "info",
        };
    }
}
