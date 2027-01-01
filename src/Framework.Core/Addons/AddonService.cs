using System.Text.RegularExpressions;
using Framework.Administration;
using Framework.Jobs;
using Framework.Metadata;
using Framework.Navigation;
using Framework.Notifications;
using Framework.Printing;
using Framework.Reports;
using Framework.Scripting;
using Framework.Scripting.Abstractions;
using Framework.Security;

namespace Framework.Addons;

/// <summary>Who may install, upgrade and remove add-ons: these change the metadata that all tenants share.</summary>
public interface IAddonInstallPolicy
{
    Task<bool> CanInstallAsync(UserContext user, CancellationToken ct = default);
}

/// <summary>Result of checking a package, before anything is changed.</summary>
public sealed record AddonCheck(AddonPackage Package, InstalledAddon? Current, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings, IReadOnlyList<MetadataChange> Changes)
{
    public bool Ok => Errors.Count == 0;
    public bool IsUpgrade => Current is not null;
    /// <summary>Contains changes that must be confirmed (fields removed, permissions changed, DocTypes taken out of use, …).</summary>
    public bool NeedsConfirmation => Changes.Any(c => c.Risk == ChangeRisk.Risky);
}

public enum AddonItemOutcome
{
    Created, Updated, Unchanged, Removed,
    /// <summary>The tenant already had it (for example a role with the same name); that one is used.</summary>
    Reused,
    /// <summary>Changed in this tenant after installation: left as it is.</summary>
    KeptLocalChange,
    /// <summary>Deleted in this tenant after installation: not created again.</summary>
    KeptDeleted,
    /// <summary>Should go, but something else uses it.</summary>
    StillInUse,
}

public sealed record AddonItemResult(string Kind, string Name, AddonItemOutcome Outcome, string? Detail = null);

public sealed record AddonTenantResult(string TenantId, IReadOnlyList<AddonItemResult> Items, string? Error = null);

/// <summary>An installed add-on as the current tenant sees it.</summary>
public sealed record AddonView(InstalledAddon Addon, TenantAddon? Here, IReadOnlyList<string> ActiveTenants);

/// <summary>
/// Installs, upgrades, activates and removes add-ons. Two levels: <b>installing</b> publishes the DocTypes and workflows
/// (shared by all tenants), <b>activating</b> opens them for one tenant and creates its roles, menus, scripts and reports.
/// </summary>
public sealed partial class AddonService
{
    private const string LockKey = "frogframe:addons";
    private const string Page = "/admin/addons";
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

    private readonly IAddonStore _store;
    private readonly AddonDirectory _directory;
    private readonly MetadataRegistry _registry;
    private readonly RoleCatalog _roles;
    private readonly INavigationMenuStore _navigation;
    private readonly IDistributedLock _locks;
    private readonly IAddonInstallPolicy _policy;
    private readonly TimeProvider _clock;
    private readonly AdminAuditLog? _audit;
    private readonly IAddonScriptRuntime? _scripts;
    private readonly IReadOnlyList<AddonItemKind> _kinds; // creation order; removal runs backwards

    public AddonService(IAddonStore store, AddonDirectory directory, MetadataRegistry registry, RoleCatalog roles, IRoleStore roleStore,
        INavigationMenuStore navigation, IServerScriptStore scriptStore, IAdHocReportStore reports, IReportTemplateStore templates, IPrintDesignStore designs,
        INotificationRuleStore rules, IDistributedLock locks, IAddonInstallPolicy policy, TimeProvider clock, AdminAuditLog? audit = null, IAddonScriptRuntime? scripts = null)
    {
        (_store, _directory, _registry, _roles, _navigation, _locks, _policy, _clock, _audit, _scripts) = (store, directory, registry, roles, navigation, locks, policy, clock, audit, scripts);
        _kinds =
        [
            new RoleItems(roleStore, roles), new ApplicationItems(navigation), new ModuleItems(navigation), new MenuGroupItems(navigation),
            new ReportItems(reports, clock), new ReportTemplateItems(templates, clock), new PrintFormatItems(designs, clock),
            new ScriptItems(scriptStore, scripts), new NotificationRuleItems(rules, clock), new MenuItems(navigation), // menus last: they make the rest visible
        ];
    }

    // ---------------- Access ----------------

    public Task<bool> CanInstallAsync(UserContext user, CancellationToken ct = default) => _policy.CanInstallAsync(user, ct);
    public static bool CanActivate(UserContext? user) => user?.Roles.Contains(UserContext.SystemManager) == true;

    private async Task DemandInstallAsync(UserContext user, CancellationToken ct)
    {
        if (!await _policy.CanInstallAsync(user, ct))
            throw new PermissionDeniedException("Add-ons change metadata that every tenant of this installation shares. Only platform administrators can install, upgrade or remove them.");
    }

    private static void DemandActivate(UserContext user)
    {
        if (!CanActivate(user)) throw new PermissionDeniedException("Only a System Manager can manage add-ons.");
    }

    private async Task<IDisposable> LockAsync(CancellationToken ct) =>
        await _locks.TryAcquireAsync(LockKey, LockTimeout, ct) ?? throw new AddonException("Another administrator is changing add-ons at the moment. Try again in a minute.");

    // ---------------- Reading ----------------

    public async Task<IReadOnlyList<AddonView>> ListAsync(UserContext user, CancellationToken ct = default)
    {
        DemandActivate(user);
        var tenants = await _store.ListTenantsAsync(ct);
        var all = await _policy.CanInstallAsync(user, ct); // a tenant's administrator does not see which other companies use it
        return (await _store.ListAsync(ct)).OrderBy(a => a.Package.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(a => new AddonView(a, tenants.FirstOrDefault(t => t.AddonId == a.Id && t.TenantId == user.TenantId),
                tenants.Where(t => t.AddonId == a.Id && t.Active && (all || t.TenantId == user.TenantId)).Select(t => t.TenantId).ToList())).ToList();
    }

    public async Task<InstalledAddon> GetAsync(UserContext user, string id, CancellationToken ct = default)
    {
        DemandActivate(user);
        return await FindAsync(id, ct);
    }

    private async Task<InstalledAddon> FindAsync(string id, CancellationToken ct) =>
        (await _store.ListAsync(ct)).FirstOrDefault(a => a.Id == id) ?? throw new KeyNotFoundException($"Add-on '{id}' is not installed.");

    // ---------------- Check ----------------

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]{1,63}$")] private static partial Regex DocTypeRx();
    [GeneratedRegex(@"^[a-z0-9][a-z0-9_-]{0,62}$")] private static partial Regex ApiMethodRx();

    /// <summary>Checks a package completely and shows what installing it would change. Nothing is saved.</summary>
    public async Task<AddonCheck> CheckAsync(UserContext user, AddonPackage package, CancellationToken ct = default)
    {
        await DemandInstallAsync(user, ct);
        return await CheckCoreAsync(user, package, ct);
    }

    private async Task<AddonCheck> CheckCoreAsync(UserContext user, AddonPackage p, CancellationToken ct)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var installed = await _store.ListAsync(ct);
        var current = installed.FirstOrDefault(a => a.Id == p.Id);

        if (!AddonJson.IsValidId(p.Id)) errors.Add("Add-on id: 2–40 characters, lower-case letters, digits and hyphens, starting with a letter.");
        if (string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 120) errors.Add("Add-on name is required (at most 120 characters).");
        if (!AddonJson.IsValidVersion(p.Version)) errors.Add($"Version '{p.Version}' must look like 1.2.0.");
        foreach (var d in p.Dependencies.Where(d => !AddonJson.IsValidId(d.Id) || !AddonJson.IsValidVersion(d.MinVersion))) errors.Add($"Dependency '{d.Id}' {d.MinVersion} is not valid.");
        if (errors.Count > 0) return new(p, current, errors, warnings, []);

        // Version and dependencies
        if (current is { Status: AddonStatus.Removing }) errors.Add("This add-on is being removed. Finish the removal first.");
        else if (current is not null)
        {
            var order = AddonJson.ParseVersion(p.Version).CompareTo(AddonJson.ParseVersion(current.Version));
            if (order < 0) errors.Add($"Version {current.Version} is installed. An older version ({p.Version}) cannot replace it.");
            else if (order == 0 && AddonJson.Hash(p) != current.Hash && current.Status == AddonStatus.Installed)
                errors.Add($"Version {p.Version} is already installed with different content. Give the changed package a higher version number.");
        }
        foreach (var d in p.Dependencies)
        {
            if (d.Id == p.Id) errors.Add("An add-on cannot depend on itself.");
            else if (installed.FirstOrDefault(a => a.Id == d.Id && a.Status == AddonStatus.Installed) is not { } dep) errors.Add($"Requires the add-on '{d.Id}' ({d.MinVersion} or newer), which is not installed.");
            else if (AddonJson.ParseVersion(dep.Version) < AddonJson.ParseVersion(d.MinVersion)) errors.Add($"Requires the add-on '{d.Id}' {d.MinVersion} or newer; {dep.Version} is installed.");
        }

        // Ownership: an add-on never replaces something of the application, of another add-on or made here
        var snapshot = _registry.Current;
        foreach (var name in p.DocTypes.Select(d => d.Name))
        {
            if (!DocTypeRx().IsMatch(name)) errors.Add($"'{name}' is not a valid DocType name.");
            else if (_registry.IsFromFile(name)) errors.Add($"DocType '{name}' already belongs to the application.");
            else if (installed.FirstOrDefault(a => a.Id != p.Id && a.Package.DocTypes.Any(d => d.Name == name)) is { } other) errors.Add($"DocType '{name}' already belongs to the add-on '{other.Id}'.");
            else if (snapshot.DocTypes.ContainsKey(name) && current?.Package.DocTypes.Any(d => d.Name == name) != true) errors.Add($"DocType '{name}' already exists here and was not made by this add-on.");
        }
        foreach (var w in p.Workflows)
        {
            if (string.IsNullOrWhiteSpace(w.DocType) || p.DocTypes.All(d => d.Name != w.DocType)) errors.Add($"Workflow '{w.Name}' must belong to a DocType of this package.");
            if (installed.Any(a => a.Id != p.Id && a.Package.Workflows.Any(x => x.Name == w.Name)) || snapshot.Workflows.ContainsKey(w.Name) && current?.Package.Workflows.Any(x => x.Name == w.Name) != true)
                errors.Add($"Workflow '{w.Name}' already exists here and was not made by this add-on.");
        }
        foreach (var d in p.DocTypes.Where(d => d.DataMigration is not null)) errors.Add($"DocType '{d.Name}': a data migration plan cannot be part of an add-on.");
        foreach (var required in p.RequiresDocTypes.Where(r => !snapshot.DocTypes.ContainsKey(r) && p.DocTypes.All(d => d.Name != r))) errors.Add($"Requires the DocType '{required}', which does not exist here.");

        CheckItems(p, errors);

        // Compile everything together, exactly as it would become active
        IReadOnlyList<MetadataChange> changes = [];
        if (errors.Count == 0)
        {
            var (preview, next) = _registry.PreviewBundle(Bundle(p, current));
            errors.AddRange(preview.Errors.Select(e => e.ToString()));
            changes = preview.Changes;
            if (next is not null)
                foreach (var (what, docType) in p.Scripts.Where(s => s.DocType is not null).Select(s => ($"Script '{s.Name}'", s.DocType!)).Concat(p.Reports.Select(r => ($"Report '{r.Name}'", r.Definition.DocType)))
                             .Concat(p.PrintFormats.Select(f => ($"Print format '{f.Design.Name}'", f.Design.DocType))).Concat(p.NotificationRules.Select(r => ($"Notification rule '{r.Name}'", r.DocType))))
                    if (!next.DocTypes.ContainsKey(docType)) errors.Add($"{what} uses the DocType '{docType}', which does not exist.");
        }
        errors.AddRange(await TenantProblemsAsync(user, p, installed, ct));

        if (current is not null)
            foreach (var w in current.Package.Workflows.Where(w => p.Workflows.Any(x => x.Name == w.Name) && snapshot.Workflows.ContainsKey(w.Name) && !_registry.IsActiveWorkflow(w)))
                warnings.Add($"Workflow '{w.Name}' was changed here. The upgrade replaces it with the version of the add-on (the old one stays in the version history).");
        if (p.Scripts.Count > 0) warnings.Add($"Contains {p.Scripts.Count} script(s) that run on this server. Install add-ons only from someone you trust.");
        if (p.Scripts.Any(s => s.Type == ServerScriptType.Scheduled)) warnings.Add("Scheduled scripts stay off until an administrator chooses the user they run as (Server Scripts).");
        return new(p, current, errors.Distinct().ToList(), warnings, changes);
    }

    private void CheckItems(AddonPackage p, List<string> errors)
    {
        foreach (var kind in _kinds)
        {
            var items = kind.From(p).ToList();
            foreach (var dup in items.GroupBy(i => i.Key, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)) errors.Add($"The package contains the {kind.Kind} '{dup.Key}' more than once.");
            foreach (var i in items.Where(i => string.IsNullOrWhiteSpace(i.Key) || i.Key.Length > 160 || string.IsNullOrWhiteSpace(i.Name) || i.Name.Length > 128)) errors.Add($"The package contains a {kind.Kind} without a valid name.");
        }
        foreach (var d in p.DocTypes.GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)) errors.Add($"The package contains the DocType '{d.Key}' more than once.");
        foreach (var w in p.Workflows.GroupBy(w => w.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)) errors.Add($"The package contains the workflow '{w.Key}' more than once.");
        foreach (var code in p.Modules.Select(m => m.Code).Concat(p.Applications.Select(a => a.Code)))
            try { if (NavigationModule.NormalizeCode(code) != code) errors.Add($"Module code '{code}' must be written in capitals."); }
            catch (ArgumentException) { errors.Add($"'{code}' is not a valid module code."); }
        foreach (var m in p.Modules.Where(m => m.Application is not null && p.Applications.All(a => a.Code != m.Application))) errors.Add($"Module '{m.Code}' refers to the application '{m.Application}', which is not in the package.");
        foreach (var g in p.MenuGroups.Where(g => p.Modules.All(m => m.Code != g.Module))) errors.Add($"Menu group '{g.Name}' refers to the module '{g.Module}', which is not in the package.");
        foreach (var m in p.Menus)
        {
            if (p.MenuGroups.All(g => g.Module != m.Module || !string.Equals(g.Name, m.Group, StringComparison.OrdinalIgnoreCase))) errors.Add($"Menu '{m.Title}' refers to a menu group that is not in the package.");
            // Only pages of this application or https links: a menu must not carry script (javascript:) or a foreign host in disguise (//host).
            if (string.IsNullOrWhiteSpace(m.Href) || m.Href.Any(char.IsControl) || m.Href.Contains('\\') || m.Href.TrimStart().StartsWith("//", StringComparison.Ordinal)
                || (m.Href.Split('/', '?', '#')[0].Contains(':') && !m.Href.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                errors.Add($"Menu '{m.Title}' has a link that is not allowed: {m.Href}");
        }
        foreach (var s in p.Scripts)
        {
            var missing = s.Type switch
            {
                ServerScriptType.DocEvent when string.IsNullOrWhiteSpace(s.DocType) || s.DocEvent is null => "a DocType and an event",
                ServerScriptType.Form when string.IsNullOrWhiteSpace(s.DocType) || s.FormEvent is null => "a DocType and a form event",
                ServerScriptType.Api when s.ApiMethod is null || !ApiMethodRx().IsMatch(s.ApiMethod) => "a valid API method name",
                ServerScriptType.Scheduled when string.IsNullOrWhiteSpace(s.CronExpr) => "a schedule",
                _ => null,
            };
            if (missing is not null) errors.Add($"Script '{s.Name}' needs {missing}.");
            if (_scripts is not null) errors.AddRange(_scripts.Validate(s.Code).Take(5).Select(e => $"Script '{s.Name}': {e}"));
        }
        foreach (var dup in p.Scripts.Where(s => s.Type == ServerScriptType.Api).GroupBy(s => s.ApiMethod, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)) errors.Add($"API method '{dup.Key}' is used by more than one script.");
        foreach (var t in p.ReportTemplates)
        {
            if (!Convert.TryFromBase64String(t.FileBase64, new byte[t.FileBase64.Length], out var length) || length == 0) errors.Add($"Report template '{t.Name}' has no usable template file.");
            var (error, _) = ReportTemplateService.DetectParameters(t.Config.Sql, t.Config.HeaderSql, t.Config.Parameters);
            if (error is not null) errors.Add($"Report template '{t.Name}': {error}");
        }
        foreach (var r in p.NotificationRules.Where(r => r.ReceiverType == NotificationReceiverType.SpecificUser)) errors.Add($"Notification rule '{r.Name}' is addressed to one user account; that cannot be part of an add-on.");
    }

    /// <summary>What stands in the way in the user's own tenant: missing roles or modules, names already taken.</summary>
    private async Task<List<string>> TenantProblemsAsync(UserContext user, AddonPackage p, IReadOnlyList<InstalledAddon> installed, CancellationToken ct)
    {
        var problems = new List<string>();
        var known = (await _roles.NamesAsync(user.TenantId, ct)).Concat(p.Roles.Select(r => r.Name)).Concat(DependenciesOf(p, installed).SelectMany(d => d.Package.Roles).Select(r => r.Name)).ToHashSet(StringComparer.Ordinal);
        var missing = p.ReferencedRoles().Where(r => !known.Contains(r)).Order().ToList();
        if (missing.Count > 0) problems.Add($"Uses roles that are neither in the package nor in this tenant: {string.Join(", ", missing)}.");
        var modules = (await _navigation.ListModulesAsync(user.TenantId, ct: ct)).Select(m => m.Code).Concat(p.Modules.Select(m => m.Code)).Concat(DependenciesOf(p, installed).SelectMany(d => d.Package.Modules).Select(m => m.Code)).ToHashSet(StringComparer.Ordinal);
        foreach (var d in p.DocTypes.Where(d => !d.IsChild && (string.IsNullOrWhiteSpace(d.Module) || !modules.Contains(d.Module)))) problems.Add($"DocType '{d.Name}' uses the module '{d.Module}', which is neither in the package nor in this tenant.");
        foreach (var kind in _kinds)
            foreach (var (key, _, item) in kind.From(p))
                if (await kind.ConflictAsync(user.TenantId, Id(user.TenantId, p.Id, kind, key), item, ct) is { } conflict) problems.Add(conflict);
        return problems;
    }

    private static IEnumerable<InstalledAddon> DependenciesOf(AddonPackage p, IReadOnlyList<InstalledAddon> installed) => installed.Where(a => p.Dependencies.Any(d => d.Id == a.Id));

    private static MetadataBundle Bundle(AddonPackage next, InstalledAddon? current) => new(next.DocTypes, next.Workflows)
    {
        RetireDocTypes = current?.Package.DocTypes.Select(d => d.Name).Where(n => next.DocTypes.All(d => d.Name != n)).ToList() ?? [],
        RetireWorkflows = current?.Package.Workflows.Select(w => w.Name).Where(n => next.Workflows.All(w => w.Name != n)).ToList() ?? [],
    };

    // ---------------- Install / upgrade ----------------

    /// <summary>
    /// Installs the package or upgrades the installed version, then brings every tenant where it is active up to date.
    /// Items someone changed in a tenant are kept. Installing the same version again repairs an interrupted installation.
    /// </summary>
    public async Task<IReadOnlyList<AddonTenantResult>> InstallAsync(UserContext user, AddonPackage package, bool confirmChanges, CancellationToken ct = default)
    {
        await DemandInstallAsync(user, ct);
        using var _ = await LockAsync(ct);
        var check = await CheckCoreAsync(user, package, ct);
        if (!check.Ok) throw new AddonException(string.Join("\n", check.Errors));
        if (check.NeedsConfirmation && !confirmChanges) throw new AddonException("This version changes permissions or removes something. Confirm the changes first.");

        var now = _clock.GetUtcNow();
        var current = check.Current;
        // First record who owns the DocTypes (they stay closed for tenants without the add-on), then publish them. The old
        // DocTypes stay in the record until the new version is active, so that an interrupted upgrade knows what to remove.
        var installing = new InstalledAddon
        {
            Id = package.Id, Package = package, Hash = AddonJson.Hash(package), Status = AddonStatus.Installing, InstalledAt = current?.InstalledAt ?? now, UpdatedAt = now, UpdatedBy = user.Id,
        };
        var bridge = current is null ? installing : installing with
        {
            Package = package with
            {
                DocTypes = [.. package.DocTypes, .. current.Package.DocTypes.Where(d => package.DocTypes.All(x => x.Name != d.Name))],
                Workflows = [.. package.Workflows, .. current.Package.Workflows.Where(w => package.Workflows.All(x => x.Name != w.Name))],
            },
        };
        await _store.SaveAsync(bridge, ct);
        await _directory.RefreshAndPublishAsync(ct);
        try
        {
            _registry.PublishBundle(Bundle(package, current), user.Id, acknowledgeRisk: true);
        }
        catch
        {
            // Nothing was published: back to the situation before.
            if (current is null) await _store.DeleteAsync(package.Id, CancellationToken.None);
            else await _store.SaveAsync(current, CancellationToken.None);
            await _directory.RefreshAndPublishAsync(CancellationToken.None);
            throw;
        }
        var addon = installing with { Status = AddonStatus.Installed };
        await _store.SaveAsync(addon, ct);
        await _directory.RefreshAndPublishAsync(ct);
        await AuditAsync(user, current is null ? "Installed the add-on {0}" : "Upgraded the add-on {0}", addon, current is null ? package.Version : $"{current.Version} → {package.Version}");

        var results = new List<AddonTenantResult>();
        foreach (var t in (await _store.ListTenantsAsync(ct)).Where(t => t.AddonId == addon.Id && t.Active))
            results.Add(await UpdateTenantAsync(t.TenantId == user.TenantId ? user : UserContext.System(t.TenantId), addon, t, overwrite: false, ct));
        return results;
    }

    /// <summary>One tenant that fails does not stop the others; its error is stored and shown on the add-on page of that tenant.</summary>
    private async Task<AddonTenantResult> UpdateTenantAsync(UserContext actor, InstalledAddon addon, TenantAddon state, bool overwrite, CancellationToken ct)
    {
        try
        {
            return new(state.TenantId, await ApplyAsync(actor, addon, state, overwrite, activate: false, ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var saved = (await _store.ListTenantsAsync(ct)).First(t => t.AddonId == addon.Id && t.TenantId == state.TenantId);
            await _store.SaveTenantAsync(saved with { Error = ex.Message, UpdatedAt = _clock.GetUtcNow() }, ct);
            return new(state.TenantId, [], ex.Message);
        }
    }

    // ---------------- Activate / deactivate (one tenant) ----------------

    /// <summary>
    /// Opens the add-on for the user's tenant and creates its items there. Also used to repair or refresh them;
    /// <paramref name="overwriteLocalChanges"/> puts back items that were changed or deleted in this tenant.
    /// </summary>
    public async Task<IReadOnlyList<AddonItemResult>> ActivateAsync(UserContext user, string id, bool overwriteLocalChanges = false, CancellationToken ct = default)
    {
        DemandActivate(user);
        using var _ = await LockAsync(ct);
        var installed = await _store.ListAsync(ct);
        var addon = installed.FirstOrDefault(a => a.Id == id) ?? throw new KeyNotFoundException($"Add-on '{id}' is not installed.");
        if (addon.Status != AddonStatus.Installed) throw new AddonException("The installation of this add-on is not finished. Install or remove it again first.");
        var tenants = await _store.ListTenantsAsync(ct);
        var inactive = addon.Package.Dependencies.Where(d => !tenants.Any(t => t.AddonId == d.Id && t.TenantId == user.TenantId && t.Active)).Select(d => d.Id).ToList();
        if (inactive.Count > 0) throw new AddonException($"Activate these add-ons first: {string.Join(", ", inactive)}.");
        var problems = await TenantProblemsAsync(user, addon.Package, installed, ct);
        if (problems.Count > 0) throw new AddonException(string.Join("\n", problems));

        var state = tenants.FirstOrDefault(t => t.AddonId == id && t.TenantId == user.TenantId) ?? new TenantAddon { TenantId = user.TenantId, AddonId = id };
        var results = await ApplyAsync(user, addon, state, overwriteLocalChanges, activate: true, ct);
        await _directory.RefreshAndPublishAsync(ct);
        await AuditAsync(user, state.Active ? "Refreshed the add-on {0}" : "Activated the add-on {0}", addon, addon.Version);
        return results;
    }

    /// <summary>Closes the add-on for the user's tenant. Documents and local changes are kept.</summary>
    public async Task DeactivateAsync(UserContext user, string id, CancellationToken ct = default)
    {
        DemandActivate(user);
        using var _ = await LockAsync(ct);
        var addon = await FindAsync(id, ct);
        var tenants = await _store.ListTenantsAsync(ct);
        if (tenants.FirstOrDefault(t => t.AddonId == id && t.TenantId == user.TenantId) is not { Active: true } state) return;
        var dependents = (await _store.ListAsync(ct)).Where(a => a.Package.Dependencies.Any(d => d.Id == id) && tenants.Any(t => t.AddonId == a.Id && t.TenantId == user.TenantId && t.Active)).Select(a => a.Package.Name).ToList();
        if (dependents.Count > 0) throw new AddonException($"Still needed by: {string.Join(", ", dependents)}. Deactivate these first.");

        // Close the DocTypes first: from here on nothing of the add-on can be used, even if a later step fails.
        state = state with { Active = false, UpdatedAt = _clock.GetUtcNow(), UpdatedBy = user.Id };
        await _store.SaveTenantAsync(state, ct);
        await _directory.RefreshAndPublishAsync(ct);

        var items = new List<TenantAddonItem>();
        foreach (var item in state.Items)
        {
            var kind = Kind(item.Kind);
            var itemId = Id(user.TenantId, id, kind, item.Key);
            var now = kind is null || kind.IsStructure ? null : await kind.ReadAsync(user.TenantId, itemId, item.Key, ct);
            if (kind is null || now is null) { items.Add(item); continue; }
            if (kind.CanSwitch)
            {
                if (now.Active) await kind.SetActiveAsync(user.TenantId, itemId, false, ct);
                items.Add(item with { Active = now.Active });
            }
            else if (now.Hash == item.Hash)
            {
                await kind.RemoveAsync(user.TenantId, itemId, ct);
                items.Add(item with { Parked = true });
            }
            else items.Add(item); // changed here: stays in place, its DocType is closed anyway
        }
        await _store.SaveTenantAsync(state with { Items = items }, ct);
        await AuditAsync(user, "Deactivated the add-on {0}", addon, addon.Version);
    }

    // Brings the tenant's items in line with the package. Safe to repeat after an interruption: ids are fixed, and progress
    // is saved even when a step fails.
    private async Task<IReadOnlyList<AddonItemResult>> ApplyAsync(UserContext user, InstalledAddon addon, TenantAddon state, bool overwrite, bool activate, CancellationToken ct)
    {
        var tenant = user.TenantId;
        var results = new List<AddonItemResult>();
        var known = state.Items.ToDictionary(i => (i.Kind, i.Key));
        var items = new Dictionary<(string Kind, string Key), TenantAddonItem>(known);
        var finished = false;
        try
        {
            foreach (var kind in _kinds)
                foreach (var (key, name, item) in kind.From(addon.Package))
                {
                    ct.ThrowIfCancellationRequested();
                    var id = Id(tenant, addon.Id, kind, key);
                    var hash = AddonJson.Hash(item);
                    var before = known.GetValueOrDefault((kind.Kind, key));
                    var now = await kind.ReadAsync(tenant, id, key, ct);
                    if (now is null && before is null && await kind.ExistsElsewhereAsync(tenant, id, item, ct)) { results.Add(new(kind.Kind, name, AddonItemOutcome.Reused)); continue; }

                    // While the add-on is active, a switch set by an administrator is respected; after a pause the remembered one returns.
                    var active = before is null || (state.Active && now is not null ? now.Active : before.Active);
                    var entry = new TenantAddonItem { Kind = kind.Kind, Key = key, Name = name, Hash = hash, Active = active };
                    AddonItemOutcome outcome;
                    if (now is null && before is { Parked: false } && !overwrite) (outcome, entry) = (AddonItemOutcome.KeptDeleted, before);
                    else if (now is not null && now.Hash != hash && now.Hash != before?.Hash && !overwrite) (outcome, entry) = (AddonItemOutcome.KeptLocalChange, (before ?? entry) with { Active = active });
                    else if (now is null || now.Hash != hash)
                    {
                        if (now is null && await kind.ConflictAsync(tenant, id, item, ct) is { } conflict) throw new AddonException(conflict);
                        await kind.WriteAsync(user, id, item, active, ct);
                        outcome = now is null ? AddonItemOutcome.Created : AddonItemOutcome.Updated;
                    }
                    else outcome = AddonItemOutcome.Unchanged;
                    if (kind.CanSwitch && now is not null && outcome is AddonItemOutcome.Unchanged or AddonItemOutcome.KeptLocalChange && now!.Active != active)
                        await kind.SetActiveAsync(tenant, id, active, ct);
                    items[(kind.Kind, key)] = entry;
                    results.Add(new(kind.Kind, name, outcome));
                }

            // Items the new version no longer has
            var wanted = _kinds.SelectMany(k => k.From(addon.Package).Select(i => (k.Kind, i.Key))).ToHashSet();
            results.AddRange(await RemoveItemsAsync(tenant, addon.Id, known.Values.Where(i => !wanted.Contains((i.Kind, i.Key))), items, keepLocalChanges: true, ct));
            finished = true;
        }
        finally
        {
            await _store.SaveTenantAsync(state with
            {
                Active = state.Active || (activate && finished), Version = finished ? addon.Version : state.Version, Items = [.. items.Values],
                Error = finished ? null : state.Error, UpdatedAt = _clock.GetUtcNow(), UpdatedBy = user.Id,
            }, CancellationToken.None);
        }
        return results;
    }

    private async Task<List<AddonItemResult>> RemoveItemsAsync(string tenant, string addonId, IEnumerable<TenantAddonItem> remove, Dictionary<(string, string), TenantAddonItem> items, bool keepLocalChanges, CancellationToken ct)
    {
        var results = new List<AddonItemResult>();
        var list = remove.ToList();
        foreach (var kind in _kinds.Reverse())
            foreach (var item in list.Where(i => i.Kind == kind.Kind))
            {
                var id = Id(tenant, addonId, kind, item.Key);
                var now = await kind.ReadAsync(tenant, id, item.Key, ct);
                if (now is not null)
                {
                    // Local changes survive an upgrade that drops the item; it then belongs to the tenant.
                    if (keepLocalChanges && now.Hash != item.Hash) { items.Remove((item.Kind, item.Key)); results.Add(new(item.Kind, item.Name, AddonItemOutcome.KeptLocalChange)); continue; }
                    var reason = await kind.InUseAsync(tenant, id, _registry.Current, ct);
                    if (reason is null)
                        try { await kind.RemoveAsync(tenant, id, ct); }
                        catch (InvalidOperationException ex) { reason = ex.Message; }
                    if (reason is not null) { items.Remove((item.Kind, item.Key)); results.Add(new(item.Kind, item.Name, AddonItemOutcome.StillInUse, reason)); continue; }
                }
                items.Remove((item.Kind, item.Key));
                results.Add(new(item.Kind, item.Name, AddonItemOutcome.Removed));
            }
        return results;
    }

    // ---------------- Remove ----------------

    /// <summary>
    /// Removes the add-on from the installation: its items in every tenant (including changed ones) and its DocTypes.
    /// Documents stay in the database and are readable again when the add-on is installed again. Refused while a tenant
    /// still uses it or another DocType links to one of its DocTypes.
    /// </summary>
    public async Task<IReadOnlyList<AddonTenantResult>> RemoveAsync(UserContext user, string id, CancellationToken ct = default)
    {
        await DemandInstallAsync(user, ct);
        using var _ = await LockAsync(ct);
        var addon = await FindAsync(id, ct);
        var tenants = (await _store.ListTenantsAsync(ct)).Where(t => t.AddonId == id).ToList();
        if (tenants.Where(t => t.Active).Select(t => t.TenantId).ToList() is { Count: > 0 } active) throw new AddonException($"Still active in: {string.Join(", ", active)}. Deactivate it there first.");
        if ((await _store.ListAsync(ct)).Where(a => a.Package.Dependencies.Any(d => d.Id == id)).Select(a => a.Package.Name).ToList() is { Count: > 0 } dependents) throw new AddonException($"Still needed by: {string.Join(", ", dependents)}.");
        var retire = new MetadataBundle([], []) { RetireDocTypes = addon.Package.DocTypes.Select(d => d.Name).ToList(), RetireWorkflows = addon.Package.Workflows.Select(w => w.Name).ToList() };
        var (preview, _) = _registry.PreviewBundle(retire);
        if (!preview.Valid) throw new AddonException("Other DocTypes still use this add-on:\n" + string.Join("\n", preview.Errors));

        await _store.SaveAsync(addon with { Status = AddonStatus.Removing, UpdatedAt = _clock.GetUtcNow(), UpdatedBy = user.Id }, ct);
        _registry.PublishBundle(retire, user.Id, acknowledgeRisk: true);
        var results = new List<AddonTenantResult>();
        foreach (var t in tenants)
        {
            var items = t.Items.ToDictionary(i => (i.Kind, i.Key));
            results.Add(new(t.TenantId, await RemoveItemsAsync(t.TenantId, id, t.Items, items, keepLocalChanges: false, ct)));
            await _store.DeleteTenantAsync(id, t.TenantId, ct);
        }
        await _store.DeleteAsync(id, ct);
        await _directory.RefreshAndPublishAsync(ct);
        await AuditAsync(user, "Removed the add-on {0}", addon, addon.Version);
        return results;
    }

    // ---------------- Helpers ----------------

    private AddonItemKind? Kind(string kind) => _kinds.FirstOrDefault(k => k.Kind == kind);
    private static string Id(string tenant, string addon, AddonItemKind? kind, string key) => AddonItemKind.IdOf(tenant, addon, kind?.Kind ?? "", key).ToString("N");

    private Task AuditAsync(UserContext user, string action, InstalledAddon addon, string detail) =>
        _audit?.RecordAsync(user, AdminArea.Metadata, action, $"{addon.Package.Name} ({addon.Id})", detail, Page, CancellationToken.None) ?? Task.CompletedTask;
}
