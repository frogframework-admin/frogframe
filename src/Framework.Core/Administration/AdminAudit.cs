using System.Collections.Concurrent;
using Framework.Security;
using Microsoft.Extensions.Logging;

namespace Framework.Administration;

/// <summary>
/// One administrative change: who changed which user, role, menu, API key or tenant, when, and what changed.
/// <see cref="Action"/> is an English text with <c>{0}</c> for <see cref="Target"/> (translated when shown);
/// <see cref="Detail"/> is a short summary of the change (role names, old → new), not translated.
/// </summary>
public sealed record AdminAuditEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string TenantId { get; init; }
    public required DateTimeOffset At { get; init; }
    public required string ActorId { get; init; }
    public string ActorName { get; init; } = "";
    public required AdminArea Area { get; init; }
    public required string Action { get; init; }
    public required string Target { get; init; }
    public string? Detail { get; init; }
    /// <summary>Page of the changed item, for links (for example <c>/admin/users</c>).</summary>
    public string? Href { get; init; }
}

/// <summary>Append-only log of administrative changes (PostgreSQL: <c>frogframe_admin_audit</c>, the runtime role cannot change or delete rows).</summary>
public interface IAdminAuditStore
{
    Task AddAsync(AdminAuditEntry entry, CancellationToken ct = default);

    /// <summary>Newest first; <paramref name="before"/> pages back in time.</summary>
    Task<IReadOnlyList<AdminAuditEntry>> ListAsync(string tenantId, int limit = 100, DateTimeOffset? before = null, CancellationToken ct = default);
}

/// <summary>In-memory log (development and tests): newest <see cref="MaxPerTenant"/> entries per tenant.</summary>
public sealed class InMemoryAdminAuditStore : IAdminAuditStore
{
    public const int MaxPerTenant = 5000;
    private readonly ConcurrentDictionary<string, List<AdminAuditEntry>> _byTenant = new(StringComparer.Ordinal);

    public Task AddAsync(AdminAuditEntry entry, CancellationToken ct = default)
    {
        var list = _byTenant.GetOrAdd(entry.TenantId, _ => []);
        lock (list)
        {
            list.Add(entry);
            if (list.Count > MaxPerTenant) list.RemoveRange(0, list.Count - MaxPerTenant);
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AdminAuditEntry>> ListAsync(string tenantId, int limit = 100, DateTimeOffset? before = null, CancellationToken ct = default)
    {
        if (!_byTenant.TryGetValue(tenantId, out var list)) return Task.FromResult<IReadOnlyList<AdminAuditEntry>>([]);
        lock (list)
            // Newest first; entries with the same time in reverse order of recording (the last one first).
            return Task.FromResult<IReadOnlyList<AdminAuditEntry>>(Enumerable.Reverse(list)
                .Where(e => before is null || e.At < before)
                .OrderByDescending(e => e.At).Take(Math.Clamp(limit, 1, 1000)).ToList());
    }
}

/// <summary>
/// Records administrative changes made in the administration pages. Never throws: a failure to record is logged and the
/// change itself stands (the change was already saved when this is called).
/// </summary>
public sealed class AdminAuditLog(IAdminAuditStore store, TimeProvider clock, ILogger<AdminAuditLog>? log = null)
{
    public async Task RecordAsync(UserContext actor, AdminArea area, string action, string target, string? detail = null, string? href = null,
        CancellationToken ct = default)
    {
        try
        {
            await store.AddAsync(new AdminAuditEntry
            {
                TenantId = actor.TenantId,
                At = clock.GetUtcNow(),
                ActorId = actor.Id,
                ActorName = actor.FullName,
                Area = area,
                Action = action,
                Target = target,
                Detail = string.IsNullOrWhiteSpace(detail) ? null : detail.Length > 1000 ? detail[..1000] + "…" : detail,
                Href = href,
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.LogWarning(ex, "Administrative change could not be recorded: {Actor} {Action} {Target}", actor.Id, action, target);
        }
    }

    public Task UserCreatedAsync(UserContext actor, UserAccount account) =>
        RecordAsync(actor, AdminArea.Users, "User {0} created", account.UserName, $"roles: {string.Join(", ", account.Roles)}", "/admin/users");

    /// <summary>Records what an administrator changed on an account; nothing when no audited field changed.</summary>
    public Task UserChangedAsync(UserContext actor, UserAccount? before, UserAccount after)
    {
        var detail = AdminAuditDiff.User(before, after);
        return detail is null ? Task.CompletedTask
            : RecordAsync(actor, AdminArea.Users, "User {0} changed", after.UserName, detail, "/admin/users");
    }

    public Task UserActionAsync(UserContext actor, UserAccount account, string action) =>
        RecordAsync(actor, AdminArea.Users, action, account.UserName, null, "/admin/users");
}

/// <summary>Short summaries of what changed, for <see cref="AdminAuditEntry.Detail"/>.</summary>
public static class AdminAuditDiff
{
    /// <summary>Role, status, name, e-mail, department and person-link changes of an account; null when none.</summary>
    public static string? User(UserAccount? before, UserAccount after)
    {
        if (before is null) return $"roles: {string.Join(", ", after.Roles)}";
        var parts = new List<string>();
        if (Roles(before.Roles, after.Roles) is { } roles) parts.Add($"roles: {roles}");
        if (before.IsActive != after.IsActive) parts.Add(after.IsActive ? "activated" : "deactivated");
        Field(parts, "name", before.FullName, after.FullName);
        Field(parts, "user name", before.UserName, after.UserName);
        Field(parts, "e-mail", before.Email, after.Email);
        Field(parts, "department", before.Department, after.Department);
        Field(parts, "person", before.EmployeeId, after.EmployeeId);
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    /// <summary>"+Added, −Removed" of two role lists; null when equal.</summary>
    public static string? Roles(IEnumerable<string> before, IEnumerable<string> after)
    {
        var b = before.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var a = after.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changes = a.Where(r => !b.Contains(r)).Order(StringComparer.OrdinalIgnoreCase).Select(r => "+" + r)
            .Concat(b.Where(r => !a.Contains(r)).Order(StringComparer.OrdinalIgnoreCase).Select(r => "−" + r)).ToList();
        return changes.Count == 0 ? null : string.Join(", ", changes);
    }

    /// <summary>Adds "label: old → new" when the values differ (empty shown as "—").</summary>
    public static void Field(List<string> parts, string label, string? before, string? after)
    {
        if (string.Equals(before ?? "", after ?? "", StringComparison.Ordinal)) return;
        parts.Add($"{label}: {(string.IsNullOrEmpty(before) ? "—" : before)} → {(string.IsNullOrEmpty(after) ? "—" : after)}");
    }
}
