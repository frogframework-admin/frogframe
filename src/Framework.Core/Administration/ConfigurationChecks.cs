using Framework.Metadata;
using Framework.Navigation;
using Framework.Security;

namespace Framework.Administration;

/// <summary>
/// Metadata against the tenant's masters: DocTypes and workflows that name a role or module missing from the role or
/// module list (they would be refused at the next publish), customizations an application update partly switched off,
/// and DocTypes without any permission rule (only administrators can use them).
/// </summary>
public sealed class MetadataAdminCheck(MetadataRegistry registry, IRoleStore roles, INavigationMenuStore navigation) : IAdminCheck
{
    public string Id => "metadata";

    public async Task<IReadOnlyList<AdminFinding>> RunAsync(UserContext admin, CancellationToken ct = default)
    {
        var findings = new List<AdminFinding>();
        var roleNames = (await roles.ListAsync(admin.TenantId, ct)).Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        var modules = (await navigation.ListModulesAsync(admin.TenantId, ct: ct))
            .Select(m => m.Code).Where(c => !string.IsNullOrWhiteSpace(c)).ToHashSet(StringComparer.Ordinal);

        // Recompiles the active metadata against the masters (CPU work under the registry lock): off the caller's thread.
        var issues = await Task.Run(() => registry.AuditAgainst(new MetadataScope(roleNames, modules)), ct);
        if (issues.Count > 0)
            findings.Add(new("metadata.master-mismatch", AdminArea.Metadata, AdminSeverity.Warning,
                "{0} metadata problems with the role or module list", issues.Count, "/admin/metadata",
                issues.Take(AdminCheckHelpers.MaxExamples).Select(e => $"{e.Source}: {e.Message}").ToList()));

        var snapshot = registry.Current;
        var docTypes = snapshot.DocTypes.Values.Where(d => !d.Def.IsChild).OrderBy(d => d.Name, StringComparer.Ordinal).ToList();

        var customizationIssues = docTypes.Where(d => registry.CustomizationWarnings(d.Name).Count > 0).ToList();
        if (customizationIssues.Count > 0)
            findings.Add(new("metadata.customization-warnings", AdminArea.Metadata, AdminSeverity.Warning,
                "{0} customized DocTypes need attention after an update", customizationIssues.Count, "/admin/metadata",
                AdminCheckHelpers.Examples(customizationIssues, d => d.Name)));

        var withoutPermissions = docTypes.Where(d => d.Def.Permissions.Count == 0).ToList();
        if (withoutPermissions.Count > 0)
            findings.Add(new("metadata.no-permissions", AdminArea.Metadata, AdminSeverity.Info,
                "{0} DocTypes have no permission rules (administrators only)", withoutPermissions.Count, "/admin/metadata",
                AdminCheckHelpers.Examples(withoutPermissions, d => d.Name)));

        return findings;
    }
}

/// <summary>
/// Workflow transitions that no active user can perform: none of the allowed roles is held by an active,
/// non-administrator user (directly or through a role group). Documents waiting in the transition's state can then only
/// be moved by an administrator.
/// </summary>
public sealed class WorkflowAdminCheck(IMetadataProvider metadata, IUserAccountRepository users) : IAdminCheck
{
    public string Id => "workflows";

    public async Task<IReadOnlyList<AdminFinding>> RunAsync(UserContext admin, CancellationToken ct = default)
    {
        var active = (await users.ListAsync(admin.TenantId, ct)).Where(u => u.IsActive).ToList();
        // Roles held by people who do the work. Administrators can act on every transition, but a workflow that only
        // an administrator can move is stuck in practice.
        var held = active.Where(u => !u.Roles.Any(AdminCheckHelpers.IsAdminRole))
            .SelectMany(u => RoleGroups.Expand(u.Roles)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var snapshot = metadata.Current;
        var orphaned = new List<string>();
        foreach (var wf in snapshot.Workflows.Values.OrderBy(w => w.Def.Name, StringComparer.Ordinal))
        {
            // Only workflows in use: attached to an existing DocType.
            if (wf.Def.DocType is not { Length: > 0 } docType || !snapshot.DocTypes.ContainsKey(docType)) continue;
            foreach (var t in wf.Transitions)
            {
                if (t.Def.AllowedRoles.Count == 0 || t.Def.AllowedRoles.Any(held.Contains)) continue;
                orphaned.Add($"{docType}: {t.Def.Action} ({string.Join(", ", t.Def.AllowedRoles)})");
            }
        }
        return orphaned.Count == 0
            ? []
            : [new AdminFinding("workflows.no-performer", AdminArea.Metadata, AdminSeverity.Warning,
                "{0} workflow transitions no active user can perform", orphaned.Count, "/admin/workflows",
                orphaned.Take(AdminCheckHelpers.MaxExamples).ToList())];
    }
}

/// <summary>
/// Navigation: active menu items that open a DocType which does not exist, items in a missing or inactive menu group,
/// items allowed to roles missing from the role list, and active modules without any active menu item.
/// </summary>
public sealed class MenuAdminCheck(INavigationMenuStore navigation, IMetadataProvider metadata, IRoleStore roles) : IAdminCheck
{
    public string Id => "menus";

    public async Task<IReadOnlyList<AdminFinding>> RunAsync(UserContext admin, CancellationToken ct = default)
    {
        var tenant = admin.TenantId;
        var items = (await navigation.ListAsync(tenant, onlyActive: true, ct: ct)).OrderBy(i => i.Title, StringComparer.OrdinalIgnoreCase).ToList();
        var groups = (await navigation.ListGroupsAsync(tenant, ct: ct)).ToDictionary(g => g.Id, StringComparer.Ordinal);
        var modules = await navigation.ListModulesAsync(tenant, onlyActive: true, ct: ct);
        var roleNames = (await roles.ListAsync(tenant, ct)).Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var snapshot = metadata.Current;
        var findings = new List<AdminFinding>();

        void Add(string id, AdminSeverity severity, string title, IReadOnlyList<NavigationMenuItem> matches)
        {
            if (matches.Count > 0)
                findings.Add(new(id, AdminArea.Menus, severity, title, matches.Count, "/admin/menus",
                    AdminCheckHelpers.Examples(matches, i => $"{i.Title} ({i.Href})")));
        }

        Add("menus.missing-doctype", AdminSeverity.Warning, "{0} menu items open a DocType that does not exist",
            items.Where(i => DocTypeOf(i.Href) is { } dt && !snapshot.DocTypes.ContainsKey(dt)).ToList());

        Add("menus.missing-group", AdminSeverity.Warning, "{0} menu items are in a missing or inactive group",
            items.Where(i => !string.IsNullOrWhiteSpace(i.GroupId)
                             && (!groups.TryGetValue(i.GroupId, out var g) || !g.IsActive)).ToList());

        Add("menus.unknown-role", AdminSeverity.Warning, "{0} menu items are allowed to roles missing from the role list",
            items.Where(i => i.AllowedRoles.Any(r => !roleNames.Contains(r))).ToList());

        var usedModules = items.Where(i => i.GroupId is { } gid && groups.TryGetValue(gid, out var g) && g.IsActive)
            .Select(i => groups[i.GroupId!].ModuleId).ToHashSet(StringComparer.Ordinal);
        // The sidebar also lists the DocTypes of a module (DocType.Module = module code) without menu items.
        var docModules = snapshot.DocTypes.Values.Select(d => d.Def.Module).Where(c => !string.IsNullOrWhiteSpace(c))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var emptyModules = modules.Where(m => !usedModules.Contains(m.Id) && !docModules.Contains(m.Code))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (emptyModules.Count > 0)
            findings.Add(new("menus.empty-module", AdminArea.Menus, AdminSeverity.Info, "{0} active modules have no menu items",
                emptyModules.Count, "/admin/modules", AdminCheckHelpers.Examples(emptyModules, m => m.Name)));

        return findings;
    }

    /// <summary>The DocType a menu href opens (<c>app/{DocType}</c>, optionally with a sub-path or query), or null.</summary>
    public static string? DocTypeOf(string? href)
    {
        var h = (href ?? "").Trim().TrimStart('/');
        var q = h.IndexOfAny(['?', '#']);
        if (q >= 0) h = h[..q];
        if (!h.StartsWith("app/", StringComparison.OrdinalIgnoreCase)) return null;
        var segments = h.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length >= 2 ? Uri.UnescapeDataString(segments[1]) : null;
    }
}
