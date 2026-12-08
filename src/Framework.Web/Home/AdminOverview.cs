using System.Collections.Concurrent;
using Framework.Administration;
using Framework.Communication;
using Framework.Integrations;
using Framework.Jobs;
using Framework.Metadata;
using Framework.Navigation;
using Framework.Observability;
using Framework.Persistence;
using Framework.Preferences;
using Framework.Security;
using Framework.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Framework.Web.Home;

/// <summary>State of one system signal on the administrator's home page.</summary>
public enum AdminHealthState
{
    Ok,
    Warning,
    Critical,
    /// <summary>The signal could not be read (store unavailable, timeout).</summary>
    Unknown,
}

/// <summary>
/// One tile of the system status strip, for example "Scheduled jobs: 2 failed in 24 hours".
/// <paramref name="Label"/> and <paramref name="Summary"/> are English texts translated by the page; <paramref name="Summary"/>
/// may contain <c>{0}</c> for <paramref name="Count"/>.
/// </summary>
public sealed record AdminHealthSignal(string Id, string Label, string Icon, AdminHealthState State, string Summary, int Count = 0, string? Href = null);

/// <summary>One number of the configuration summary (DocTypes, workflows, users, ...).</summary>
public sealed record AdminInventoryItem(string Label, string Value, string Href);

/// <summary>
/// One entry of "Recent changes", for example "DocType Employee v14 published" by Budi. <paramref name="Text"/> is an
/// English template translated by the page, with <paramref name="Args"/> (names, versions; not translated).
/// <paramref name="By"/> is the person's name, "Application update" for a deployment, or null when unknown.
/// </summary>
public sealed record AdminChange(DateTimeOffset At, string Icon, string Text, IReadOnlyList<string> Args, string? By, string Href, string? Detail = null);

/// <summary>Tenants of the platform, for platform administrators (<c>Platform:Administrators</c>) only.</summary>
public sealed record AdminPlatformOverview(int Tenants, int Active, int Suspended, IReadOnlyList<AdminFinding> Findings);

/// <summary>Everything the administrator's home page shows, computed for one tenant.</summary>
public sealed record AdminOverview(
    IReadOnlyList<AdminHealthSignal> Health,
    IReadOnlyList<AdminFinding> Findings,
    IReadOnlyList<AdminInventoryItem> Inventory,
    IReadOnlyList<AdminChange> Changes,
    DateTimeOffset CheckedAt,
    AdminPlatformOverview? Platform = null)
{
    public int CriticalCount => Findings.Count(f => f.Severity == AdminSeverity.Critical)
                                + Health.Count(h => h.State == AdminHealthState.Critical);

    public int WarningCount => Findings.Count(f => f.Severity == AdminSeverity.Warning)
                               + Health.Count(h => h.State == AdminHealthState.Warning);
}

/// <summary>
/// Computes the administrator's home page: system signals (database, jobs, outbox, webhooks, error log, e-mail
/// accounts), the findings of every registered <see cref="IAdminCheck"/>, and configuration counts. Every source fails
/// soft (a broken source shows as Unknown or is skipped), sources run in parallel, and the result is cached per tenant
/// for <see cref="CacheFor"/>.
/// </summary>
public sealed class AdminOverviewService(
    IServiceProvider services,
    IEnumerable<IAdminCheck> checks,
    IMetadataProvider metadata,
    TimeProvider clock,
    ILogger<AdminOverviewService>? log = null)
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SourceTimeout = TimeSpan.FromSeconds(10);

    private readonly IAdminCheck[] _checks = checks.GroupBy(c => c.Id).Select(g => g.Last()).ToArray();
    private readonly ConcurrentDictionary<string, AdminOverview> _cache = new(StringComparer.Ordinal);

    /// <summary>The overview for the admin's tenant; <paramref name="refresh"/> skips the cache.</summary>
    public async Task<AdminOverview> GetAsync(UserContext admin, bool refresh = false, CancellationToken ct = default)
    {
        if (!admin.IsAdmin) throw new UnauthorizedAccessException("Only administrators can read the administration overview.");
        var now = clock.GetUtcNow();
        var platformAdmin = services.GetService<Framework.Web.Tenancy.PlatformAdmins>()?.IsPlatformAdmin(admin) == true;
        var cacheKey = platformAdmin ? admin.TenantId + "\u0001platform" : admin.TenantId;
        if (!refresh && _cache.TryGetValue(cacheKey, out var cached) && now - cached.CheckedAt < CacheFor)
            return cached;

        var healthTask = HealthAsync(admin, now, ct);
        var findingsTask = FindingsAsync(admin, ct);
        var inventoryTask = InventoryAsync(admin, now, ct);
        var changesTask = ChangesAsync(admin, ct);
        var platformTask = platformAdmin ? PlatformAsync(admin, now, ct) : Task.FromResult<AdminPlatformOverview?>(null);
        var overview = new AdminOverview(await healthTask, await findingsTask, await inventoryTask, await changesTask, now, await platformTask);
        _cache[cacheKey] = overview;
        return overview;
    }

    /// <summary>Forgets the cached overview of a tenant (after a change the page should show at once).</summary>
    public void Invalidate(string tenantId)
    {
        _cache.TryRemove(tenantId, out _);
        _cache.TryRemove(tenantId + "\u0001platform", out _);
    }

    // ---------------------------------------------------------------- findings

    private async Task<IReadOnlyList<AdminFinding>> FindingsAsync(UserContext admin, CancellationToken ct)
    {
        var results = await Task.WhenAll(_checks.Select(async check =>
        {
            try
            {
                return await check.RunAsync(admin, ct).WaitAsync(SourceTimeout, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log?.LogWarning(ex, "Administration check {Check} failed", check.Id);
                return (IReadOnlyList<AdminFinding>)[new AdminFinding($"{check.Id}.failed", AdminArea.Other, AdminSeverity.Warning,
                    "A configuration check could not run ({0} check)", 1, "/admin/error-logs", [check.Id])];
            }
        }));
        return results.SelectMany(r => r)
            .OrderByDescending(f => f.Severity).ThenBy(f => f.Area).ThenByDescending(f => f.Count).ToList();
    }

    // ---------------------------------------------------------------- health

    private async Task<IReadOnlyList<AdminHealthSignal>> HealthAsync(UserContext admin, DateTimeOffset now, CancellationToken ct)
    {
        var tenant = admin.TenantId;
        var signals = await Task.WhenAll(
            Signal("database", "Database", "database", null, () => DatabaseAsync(ct)),
            Signal("jobs", "Scheduled jobs", "clock", "/admin/jobs", () => JobsAsync(tenant, now, ct)),
            Signal("outbox", "Outbox", "send", "/admin/outbox", () => OutboxAsync(tenant, now)),
            Signal("webhooks", "Webhooks", "webhook", "/admin/webhooks", () => WebhooksAsync(tenant, now, ct)),
            Signal("errors", "Error log", "bug", "/admin/error-logs", () => ErrorsAsync(tenant, ct)),
            Signal("email", "E-mail accounts", "mail", "/admin/email-accounts", () => EmailAsync(tenant, ct)));
        return signals.OfType<AdminHealthSignal>().ToList();

        async Task<AdminHealthSignal?> Signal(string id, string label, string icon, string? href,
            Func<Task<(AdminHealthState State, string Summary, int Count)?>> read)
        {
            try
            {
                var r = await read().WaitAsync(SourceTimeout, ct);
                return r is { } v ? new AdminHealthSignal(id, label, icon, v.State, v.Summary, v.Count, href) : null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log?.LogWarning(ex, "Administration signal {Signal} could not be read", id);
                return new AdminHealthSignal(id, label, icon, AdminHealthState.Unknown, "Not available", 0, href);
            }
        }
    }

    private async Task<(AdminHealthState, string, int)?> DatabaseAsync(CancellationToken ct)
    {
        if (services.GetService<SystemConnectivityService>() is not { } connectivity) return null;
        var s = await connectivity.EnsureCheckedAsync(TimeSpan.FromMinutes(1), ct);
        if (!s.IsDatabaseHealthy)
            return (s.DatabaseState == DependencyState.StartingUp ? AdminHealthState.Warning : AdminHealthState.Critical,
                s.DatabaseState == DependencyState.StartingUp ? "Starting up" : "Unreachable", 0);
        if (!s.IsObjectStorageHealthy) return (AdminHealthState.Warning, "File storage unreachable", 0);
        return (AdminHealthState.Ok, "Healthy", 0);
    }

    private async Task<(AdminHealthState, string, int)?> JobsAsync(string tenant, DateTimeOffset now, CancellationToken ct)
    {
        if (services.GetService<IScheduledJobLogStore>() is not { } jobs) return null;
        var since = now.AddHours(-24);
        var runs = (await jobs.GetRecentRunsAsync(tenant, 500, ct)).Where(r => r.StartedAt >= since).ToList();
        // A job whose latest run failed is still failing; one that failed earlier and then succeeded has recovered.
        var failing = runs.GroupBy(r => r.JobName)
            .Count(g => string.Equals(g.OrderByDescending(r => r.StartedAt).First().Status, "Failed", StringComparison.OrdinalIgnoreCase));
        var failedRuns = runs.Count(r => string.Equals(r.Status, "Failed", StringComparison.OrdinalIgnoreCase));
        if (failing > 0) return (AdminHealthState.Critical, "{0} jobs failing", failing);
        if (failedRuns > 0) return (AdminHealthState.Warning, "{0} failed runs in 24 hours", failedRuns);
        return (AdminHealthState.Ok, "No failures in 24 hours", 0);
    }

    private async Task<(AdminHealthState, string, int)?> OutboxAsync(string tenant, DateTimeOffset now)
    {
        if (services.GetService<IOutboxStore>() is not { } outbox) return null;
        // Snapshot is synchronous (recent messages only); keep it off the render thread.
        var messages = (await Task.Run(outbox.Snapshot)).Where(m => m.TenantId == tenant).ToList();
        var dead = messages.Count(m => m.DeadLettered);
        var stuck = messages.Count(m => !m.DeadLettered && m.ProcessedAt is null && m.CreatedAt < now.AddMinutes(-15));
        if (dead > 0) return (AdminHealthState.Critical, "{0} messages gave up", dead);
        if (stuck > 0) return (AdminHealthState.Warning, "{0} messages waiting over 15 minutes", stuck);
        return (AdminHealthState.Ok, "Flowing", 0);
    }

    private async Task<(AdminHealthState, string, int)?> WebhooksAsync(string tenant, DateTimeOffset now, CancellationToken ct)
    {
        if (services.GetService<IWebhookStore>() is not { } webhooks) return null;
        var active = await webhooks.ListAsync(tenant, onlyActive: true, ct: ct);
        if (active.Count == 0) return (AdminHealthState.Ok, "None configured", 0);
        var since = now.AddHours(-24);
        int dead = 0, failed = 0;
        foreach (var w in active.Take(25))
        {
            var deliveries = (await webhooks.ListDeliveriesAsync(tenant, w.Id, 50, ct)).Where(d => d.CreatedAt >= since).ToList();
            dead += deliveries.Count(d => d.Status == WebhookDeliveryStatus.Dead);
            failed += deliveries.Count(d => d.Status == WebhookDeliveryStatus.Failed);
        }
        if (dead > 0) return (AdminHealthState.Critical, "{0} deliveries gave up", dead);
        if (failed > 0) return (AdminHealthState.Warning, "{0} deliveries retrying", failed);
        return (AdminHealthState.Ok, "Delivering", 0);
    }

    private async Task<(AdminHealthState, string, int)?> ErrorsAsync(string tenant, CancellationToken ct)
    {
        if (services.GetService<IErrorLogStore>() is not { } errors) return null;
        var unseen = (await errors.GetRecentAsync(tenant, 100, ct)).Count(e => !e.Seen);
        return unseen > 0 ? (AdminHealthState.Warning, "{0} not reviewed", unseen) : (AdminHealthState.Ok, "Nothing new", 0);
    }

    private async Task<(AdminHealthState, string, int)?> EmailAsync(string tenant, CancellationToken ct)
    {
        if (services.GetService<IEmailAccountStore>() is not { } email) return null;
        var accounts = (await email.ListByTenantAsync(tenant, ct)).Where(a => a.IsActive).ToList();
        if (accounts.Count == 0) return null; // nothing to show when inbound e-mail is not used
        var failing = accounts.Count(a => !string.IsNullOrWhiteSpace(a.LastError));
        return failing > 0 ? (AdminHealthState.Warning, "{0} accounts failing", failing) : (AdminHealthState.Ok, "Receiving", 0);
    }

    // ---------------------------------------------------------------- recent changes

    /// <summary>Entries in "Recent changes".</summary>
    public const int MaxChanges = 10;

    /// <summary>At most this many entries of one kind, so a bulk import of users does not hide everything else.</summary>
    public const int MaxChangesPerKind = 4;

    private async Task<IReadOnlyList<AdminChange>> ChangesAsync(UserContext admin, CancellationToken ct)
    {
        try
        {
            return await ReadChangesAsync(admin, ct).WaitAsync(SourceTimeout, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log?.LogWarning(ex, "Recent changes for the administration home could not be read");
            return [];
        }
    }

    private async Task<IReadOnlyList<AdminChange>> ReadChangesAsync(UserContext admin, CancellationToken ct)
    {
        var tenant = admin.TenantId;
        IReadOnlyList<UserAccount> accounts = services.GetService<IUserAccountRepository>() is { } repo ? await repo.ListAsync(tenant, ct) : [];
        var names = accounts.ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.FullName) ? u.UserName : u.FullName, StringComparer.Ordinal);
        string? Who(string? id) => id switch
        {
            null or "" or "system" => null,
            "deploy" => "Application update",
            _ => names.GetValueOrDefault(id, id),
        };

        // (kind, change): kind limits how many entries of one sort are shown.
        var all = new List<(string Kind, AdminChange Change)>();
        if (services.GetService<MetadataRegistry>() is { } registry)
        {
            foreach (var d in registry.Current.DocTypes.Values.Where(d => !d.Def.IsChild))
            {
                foreach (var v in registry.History(d.Name).Where(v => v.PublishedBy != "system").TakeLast(3))
                    all.Add(("doctype", new(v.PublishedAt, "file-text", "DocType {0} v{1} published", [v.DocType, v.Version.ToString()],
                        Who(v.PublishedBy), $"/admin/metadata/{Uri.EscapeDataString(v.DocType)}")));
                foreach (var c in registry.CustomizationHistory(d.Name).TakeLast(2))
                    all.Add(("customization", new(c.Modified, "file-pen-line", "DocType {0} customized", [c.DocType],
                        Who(c.ModifiedBy), $"/admin/metadata/{Uri.EscapeDataString(c.DocType)}")));
            }
            foreach (var w in registry.Workflows)
                foreach (var v in registry.WorkflowHistory(w.Name).Where(v => v.PublishedBy != "system").TakeLast(3))
                    all.Add(("workflow", new(v.PublishedAt, "git-branch-plus", "Workflow {0} v{1} published", [v.Name, v.Version.ToString()],
                        Who(v.PublishedBy), $"/admin/workflows/{Uri.EscapeDataString(v.Name)}/editor")));
        }

        if (services.GetService<IApiKeyStore>() is { } keys)
        {
            foreach (var k in await keys.ListAsync(tenant, ct))
            {
                all.Add(("api-key", new(k.CreatedAt, "key-round", "API key {0} created", [k.Name], Who(k.CreatedBy), "/admin/api-keys")));
                if (k.RevokedAt is { } revoked)
                    all.Add(("api-key", new(revoked, "key-round", "API key {0} revoked", [k.Name], null, "/admin/api-keys")));
            }
        }

        foreach (var u in accounts)
            all.Add(("user", new(u.CreatedAt, "user-plus", "User {0} created", [u.UserName], null, "/admin/users")));

        // Changes recorded in the administration pages (who changed which user, role, menu, API key, tenant).
        // They replace the entries above that are derived from creation dates when both describe the same change.
        if (services.GetService<IAdminAuditStore>() is { } auditStore)
        {
            var audited = (await auditStore.ListAsync(tenant, 50, ct: ct))
                .Select(e => ("audit-" + e.Area, new AdminChange(e.At, AuditIcon(e.Area), e.Action, [e.Target],
                    string.IsNullOrWhiteSpace(e.ActorName) ? Who(e.ActorId) : e.ActorName, e.Href ?? "/", e.Detail)))
                .ToList();
            all.RemoveAll(x => !x.Kind.StartsWith("audit-", StringComparison.Ordinal) && audited.Any(a =>
                a.Item2.Text == x.Change.Text && a.Item2.Args.SequenceEqual(x.Change.Args) && (a.Item2.At - x.Change.At).Duration() < TimeSpan.FromMinutes(2)));
            all.AddRange(audited);
        }

        return all.Where(x => x.Change.At > DateTimeOffset.MinValue)
            .OrderByDescending(x => x.Change.At)
            .GroupBy(x => x.Kind).SelectMany(g => g.Take(MaxChangesPerKind))
            .Select(x => x.Change)
            .OrderByDescending(c => c.At)
            .Take(MaxChanges)
            .ToList();
    }

    private static string AuditIcon(AdminArea area) => area switch
    {
        AdminArea.Users => "users",
        AdminArea.Roles => "shield",
        AdminArea.Menus => "layout-grid",
        AdminArea.Api => "key-round",
        AdminArea.Tenants => "building",
        AdminArea.Metadata => "file-text",
        _ => "history",
    };

    // ---------------------------------------------------------------- tenants (platform administrators)

    /// <summary>Share of the user limit from which a tenant counts as near its limit.</summary>
    public const double UserLimitWarningShare = 0.9;
    public const int InactiveTenantDays = 30;

    private async Task<AdminPlatformOverview?> PlatformAsync(UserContext admin, DateTimeOffset now, CancellationToken ct)
    {
        if (services.GetService<Framework.Web.Tenancy.TenantAdminService>() is not { } tenantAdmin) return null;
        try
        {
            var rows = await tenantAdmin.ListAsync(admin, ct: ct).WaitAsync(SourceTimeout, ct);
            var findings = new List<AdminFinding>();
            void Add(string id, AdminSeverity severity, string title, IReadOnlyList<string> names)
            {
                if (names.Count > 0)
                    findings.Add(new(id, AdminArea.Tenants, severity, title, names.Count, "/platform/tenants", names.Take(3).ToList()));
            }

            Add("tenants.unregistered", AdminSeverity.Warning, "{0} tenants have data but are not registered",
                rows.Where(r => !r.Registered).Select(r => r.Tenant.Id).ToList());
            Add("tenants.user-limit", AdminSeverity.Warning, "{0} tenants are near their user limit",
                rows.Where(r => r.Tenant.Settings.MaxUsers is int max && max > 0 && r.Usage is { } u && u.ActiveUsers >= max * UserLimitWarningShare)
                    .Select(r => $"{r.Tenant.Id} ({r.Usage!.ActiveUsers}/{r.Tenant.Settings.MaxUsers})").ToList());
            Add("tenants.suspended", AdminSeverity.Info, "{0} tenants are suspended",
                rows.Where(r => r.Registered && !r.Tenant.IsActive).Select(r => r.Tenant.Id).ToList());
            Add("tenants.inactive", AdminSeverity.Info, "{0} active tenants without activity for 30 days",
                rows.Where(r => r.Tenant.IsActive && r.Usage is { LastActivity: { } last } && last < now.AddDays(-InactiveTenantDays))
                    .Select(r => r.Tenant.Id).ToList());

            return new AdminPlatformOverview(rows.Count, rows.Count(r => r.Tenant.IsActive), rows.Count(r => !r.Tenant.IsActive),
                findings.OrderByDescending(f => f.Severity).ToList());
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log?.LogWarning(ex, "Tenant overview for the administration home could not be read");
            return null;
        }
    }

    // ---------------------------------------------------------------- inventory

    private async Task<IReadOnlyList<AdminInventoryItem>> InventoryAsync(UserContext admin, DateTimeOffset now, CancellationToken ct)
    {
        var snapshot = metadata.Current;
        var items = new List<AdminInventoryItem>
        {
            new("DocTypes", snapshot.DocTypes.Values.Count(d => !d.Def.IsChild).ToString("N0"), "/admin/metadata"),
            new("Workflows", snapshot.Workflows.Count.ToString("N0"), "/admin/workflows"),
        };

        async Task Add(string label, string href, Func<Task<string>> value)
        {
            try { items.Add(new(label, await value().WaitAsync(SourceTimeout, ct), href)); }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log?.LogDebug(ex, "Administration inventory {Label} unavailable", label);
            }
        }

        await Add("Active users", "/admin/users", async () =>
        {
            var users = await services.GetRequiredService<IUserAccountRepository>().ListAsync(admin.TenantId, ct);
            return $"{users.Count(u => u.IsActive):N0} / {users.Count:N0}";
        });
        await Add("Roles", "/admin/roles", async () =>
            (await services.GetRequiredService<IRoleStore>().ListAsync(admin.TenantId, ct)).Count.ToString("N0"));
        await Add("Menu items", "/admin/menus", async () =>
            (await services.GetRequiredService<INavigationMenuStore>().ListAsync(admin.TenantId, onlyActive: true, ct: ct)).Count.ToString("N0"));
        await Add("Active API keys", "/admin/api-keys", async () =>
            (await services.GetRequiredService<IApiKeyStore>().ListAsync(admin.TenantId, ct))
                .Count(k => k.RevokedAt is null && (k.ExpiresAt is null || k.ExpiresAt > now)).ToString("N0"));
        return items;
    }
}

/// <summary>
/// Which home page an administrator sees. Administrators who hold only administration roles get the administration
/// home; administrators who also hold business roles (an IT manager who approves requests) keep their work home and
/// can switch. The choice is saved per user (<see cref="ViewKey"/>).
/// </summary>
public static class AdminHomeMode
{
    /// <summary>User preference: "admin" or "work".</summary>
    public const string ViewKey = "home.view";

    public const string Admin = "admin";
    public const string Work = "work";

    /// <summary>True when every role of the user is an administration role or a role every user holds.</summary>
    public static bool IsAdministratorOnly(UserContext user) =>
        user.IsAdmin && user.Roles.All(r =>
            string.Equals(r, UserContext.SystemManager, StringComparison.OrdinalIgnoreCase)
            || string.Equals(r, UserContext.Administrator, StringComparison.OrdinalIgnoreCase)
            || string.Equals(r, RoleDefaults.DefaultMemberRole, StringComparison.OrdinalIgnoreCase)
            || string.Equals(r, "User", StringComparison.OrdinalIgnoreCase));

    /// <summary>True when <paramref name="user"/> should see the administration home now.</summary>
    public static async Task<bool> UseAdminHomeAsync(IUserPreferenceStore prefs, UserContext user, CancellationToken ct = default)
    {
        if (!user.IsAdmin) return false;
        var saved = await prefs.GetAsync<string>(user.TenantId, user.Id, ViewKey, ct);
        return saved switch
        {
            Admin => true,
            Work => false,
            _ => IsAdministratorOnly(user),
        };
    }

    public static Task SaveAsync(IUserPreferenceStore prefs, UserContext user, bool admin, CancellationToken ct = default) =>
        prefs.SetAsync(user.TenantId, user.Id, ViewKey, admin ? Admin : Work, ct);
}

public static class AdminHomeServiceCollectionExtensions
{
    /// <summary>Adds a check to the administrator's home page (see <see cref="IAdminCheck"/>). A later check with the same id replaces the earlier one.</summary>
    public static IServiceCollection AddAdminCheck<TCheck>(this IServiceCollection services) where TCheck : class, IAdminCheck
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAdminCheck, TCheck>());
        return services;
    }

    /// <summary>The administrator's home page with the framework checks (users, roles, API keys, metadata, workflows, menus). Called by AddFrogFramework.</summary>
    internal static IServiceCollection AddFrogFrameAdminHome(this IServiceCollection services)
    {
        services.AddAdminCheck<UserAccountAdminCheck>();
        services.AddAdminCheck<RoleAdminCheck>();
        services.AddAdminCheck<ApiKeyAdminCheck>();
        services.AddAdminCheck<MetadataAdminCheck>();
        services.AddAdminCheck<WorkflowAdminCheck>();
        services.AddAdminCheck<MenuAdminCheck>();
        services.TryAddSingleton<IAdminAuditStore, InMemoryAdminAuditStore>();
        services.TryAddSingleton<AdminAuditLog>();
        services.TryAddSingleton<AdminOverviewService>();
        return services;
    }
}
