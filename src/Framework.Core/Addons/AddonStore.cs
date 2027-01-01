using System.Collections.Concurrent;
using System.Text.Json;
using Framework.Cluster;
using Framework.Metadata;
using Framework.Security;

namespace Framework.Addons;

public static class AddonStatus
{
    public const string Installed = "Installed";
    /// <summary>An installation or upgrade did not finish; installing the same package again completes it.</summary>
    public const string Installing = "Installing";
    /// <summary>A removal did not finish; removing again completes it.</summary>
    public const string Removing = "Removing";
}

/// <summary>An add-on of this installation (all tenants share its DocTypes and workflows).</summary>
public sealed record InstalledAddon
{
    public required string Id { get; init; }
    public required AddonPackage Package { get; init; }
    /// <summary>Fingerprint of the package, to recognize a changed file with an unchanged version number.</summary>
    public required string Hash { get; init; }
    public string Status { get; init; } = AddonStatus.Installed;
    public DateTimeOffset InstalledAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public string UpdatedBy { get; init; } = "";
    public string Version => Package.Version;
}

/// <summary>One item an add-on created in a tenant (a script, a menu, …).</summary>
public sealed record TenantAddonItem
{
    public required string Kind { get; init; }
    public required string Key { get; init; }
    public required string Name { get; init; }
    /// <summary>Fingerprint of what the add-on wrote. A different current value means someone changed the item here.</summary>
    public required string Hash { get; init; }
    /// <summary>Was switched on when the add-on was deactivated (restored when it is activated again).</summary>
    public bool Active { get; init; } = true;
    /// <summary>Taken away while the add-on is inactive; written again when it is activated.</summary>
    public bool Parked { get; init; }
}

/// <summary>State of an add-on in one tenant.</summary>
public sealed record TenantAddon
{
    public required string TenantId { get; init; }
    public required string AddonId { get; init; }
    public bool Active { get; init; }
    /// <summary>Package version whose items the tenant has.</summary>
    public string Version { get; init; } = "";
    public IReadOnlyList<TenantAddonItem> Items { get; init; } = [];
    /// <summary>Why the last upgrade of this tenant did not finish; null = fine.</summary>
    public string? Error { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public string UpdatedBy { get; init; } = "";
}

public interface IAddonStore
{
    Task<IReadOnlyList<InstalledAddon>> ListAsync(CancellationToken ct = default);
    Task SaveAsync(InstalledAddon addon, CancellationToken ct = default);
    /// <summary>Deletes the add-on and its tenant rows.</summary>
    Task DeleteAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<TenantAddon>> ListTenantsAsync(CancellationToken ct = default);
    Task SaveTenantAsync(TenantAddon state, CancellationToken ct = default);
    Task DeleteTenantAsync(string addonId, string tenantId, CancellationToken ct = default);
}

public sealed class InMemoryAddonStore : IAddonStore
{
    private readonly ConcurrentDictionary<string, string> _addons = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Addon, string Tenant), string> _tenants = new();

    // Stored as JSON, like the database: callers never share objects with the store.
    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, AddonJson.Options)!;

    public Task<IReadOnlyList<InstalledAddon>> ListAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<InstalledAddon>>(_addons.Values.Select(Read<InstalledAddon>).OrderBy(a => a.Id, StringComparer.Ordinal).ToList());
    public Task SaveAsync(InstalledAddon addon, CancellationToken ct = default) { _addons[addon.Id] = JsonSerializer.Serialize(addon, AddonJson.Options); return Task.CompletedTask; }
    public Task DeleteAsync(string id, CancellationToken ct = default)
    {
        _addons.TryRemove(id, out _);
        foreach (var k in _tenants.Keys.Where(k => k.Addon == id)) _tenants.TryRemove(k, out _);
        return Task.CompletedTask;
    }
    public Task<IReadOnlyList<TenantAddon>> ListTenantsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TenantAddon>>(_tenants.Values.Select(Read<TenantAddon>).OrderBy(t => t.TenantId, StringComparer.Ordinal).ToList());
    public Task SaveTenantAsync(TenantAddon state, CancellationToken ct = default) { _tenants[(state.AddonId, state.TenantId)] = JsonSerializer.Serialize(state, AddonJson.Options); return Task.CompletedTask; }
    public Task DeleteTenantAsync(string addonId, string tenantId, CancellationToken ct = default) { _tenants.TryRemove((addonId, tenantId), out _); return Task.CompletedTask; }
}

/// <summary>
/// In-memory view of the add-ons for checks on every request: which add-on owns a DocType and in which tenants it is
/// active. Loaded at startup; every change refreshes it here at once and on the other nodes through the cluster bus.
/// </summary>
public sealed class AddonDirectory(IAddonStore store, IClusterBus? bus = null) : IDocTypeAvailability, IDisposable
{
    private sealed record State(IReadOnlyDictionary<string, string> DocTypeOwner, IReadOnlyDictionary<string, string> WorkflowOwner,
        IReadOnlySet<(string Tenant, string Addon)> Active, IReadOnlySet<string> Roles, IReadOnlySet<string> Modules);

    private static readonly State Empty = new(new Dictionary<string, string>(), new Dictionary<string, string>(), new HashSet<(string, string)>(), new HashSet<string>(), new HashSet<string>());
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile State _state = Empty;
    private IDisposable? _subscription;

    /// <summary>Raised after every refresh.</summary>
    public event Action? Changed;

    public string? OwnerOfDocType(string docType) => _state.DocTypeOwner.GetValueOrDefault(docType);
    public string? OwnerOfWorkflow(string workflow) => _state.WorkflowOwner.GetValueOrDefault(workflow);
    public IEnumerable<string> DocTypes => _state.DocTypeOwner.Keys;
    /// <summary>Roles that installed add-ons bring along.</summary>
    public IReadOnlySet<string> Roles => _state.Roles;
    public IReadOnlySet<string> ModuleCodes => _state.Modules;
    public bool IsActive(string tenantId, string addonId) => _state.Active.Contains((tenantId, addonId));

    public bool IsAvailable(string tenantId, string docType)
    {
        var s = _state;
        return !s.DocTypeOwner.TryGetValue(docType, out var owner) || s.Active.Contains((tenantId, owner));
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var addons = await store.ListAsync(ct).ConfigureAwait(false);
            var tenants = await store.ListTenantsAsync(ct).ConfigureAwait(false);
            var docs = new Dictionary<string, string>(StringComparer.Ordinal);
            var workflows = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var a in addons)
            {
                foreach (var d in a.Package.DocTypes) docs[d.Name] = a.Id;
                foreach (var w in a.Package.Workflows) workflows[w.Name] = a.Id;
            }
            _state = new State(docs, workflows, tenants.Where(t => t.Active).Select(t => (t.TenantId, t.AddonId)).ToHashSet(),
                addons.SelectMany(a => a.Package.Roles).Select(r => r.Name).ToHashSet(StringComparer.Ordinal),
                addons.SelectMany(a => a.Package.Modules).Select(m => m.Code).ToHashSet(StringComparer.Ordinal));
        }
        finally { _gate.Release(); }
        Changed?.Invoke();
    }

    /// <summary>Refreshes this node, then tells the others.</summary>
    public async Task RefreshAndPublishAsync(CancellationToken ct = default)
    {
        await RefreshAsync(ct).ConfigureAwait(false);
        bus?.Publish(ClusterTopics.Addons);
    }

    /// <summary>First load (before the application serves requests) and signals of the other nodes.</summary>
    public async Task StartAsync(MetadataRegistry registry, Action<Exception> onError, CancellationToken ct = default)
    {
        Changed += () => registry.SetPackageOwned(DocTypes);
        await RefreshAsync(ct).ConfigureAwait(false);
        if (bus is null) return;
        void Reload() => _ = Task.Run(async () => { try { await RefreshAsync().ConfigureAwait(false); } catch (Exception ex) { onError(ex); } });
        _subscription = bus.Subscribe(ClusterTopics.Addons, _ => Reload());
        bus.Reconnected += Reload;
    }

    public void Dispose() => _subscription?.Dispose();
}
