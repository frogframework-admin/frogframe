using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Framework.Metadata;
using Framework.Navigation;
using Framework.Notifications;
using Framework.Printing;
using Framework.Reports;
using Framework.Scripting;
using Framework.Scripting.Abstractions;
using Framework.Security;

namespace Framework.Addons;

/// <summary>What the script engine offers to add-ons (implemented in Framework.Web; null = scripts cannot be checked).</summary>
public interface IAddonScriptRuntime
{
    /// <summary>Compiler and sandbox errors of a script; empty = usable.</summary>
    IReadOnlyList<string> Validate(string code);
    /// <summary>Drops cached copies after a script changed (all nodes).</summary>
    void Invalidate(string tenantId, string scriptId);
}

/// <summary>An item as it is in the tenant now.</summary>
internal sealed record CurrentItem(string Hash, bool Active);

/// <summary>
/// One kind of tenant item (scripts, menus, …): how to read, write, switch off and remove it. Reading converts the stored
/// object to the package form, so its fingerprint can be compared with the package.
/// </summary>
internal abstract class AddonItemKind(string kind)
{
    public string Kind { get; } = kind;
    /// <summary>The stored object has an on/off switch. Items without one are taken away while the add-on is inactive.</summary>
    public virtual bool CanSwitch => false;
    /// <summary>Structure other things may hang on (roles, modules, menu groups): stays while the add-on is inactive.</summary>
    public virtual bool IsStructure => false;

    public abstract IEnumerable<(string Key, string Name, object Item)> From(AddonPackage package);
    public abstract Task<CurrentItem?> ReadAsync(string tenant, string id, string key, CancellationToken ct);
    public abstract Task WriteAsync(UserContext user, string id, object item, bool active, CancellationToken ct);
    public abstract Task RemoveAsync(string tenant, string id, CancellationToken ct);
    public virtual Task SetActiveAsync(string tenant, string id, bool active, CancellationToken ct) => Task.CompletedTask;

    /// <summary>The tenant already has this item from elsewhere and the add-on uses that one (a role with the same name).</summary>
    public virtual Task<bool> ExistsElsewhereAsync(string tenant, string id, object item, CancellationToken ct) => Task.FromResult(false);
    /// <summary>Why the item cannot be created in this tenant; null = fine.</summary>
    public virtual Task<string?> ConflictAsync(string tenant, string id, object item, CancellationToken ct) => Task.FromResult<string?>(null);
    /// <summary>Why the item must stay when the add-on goes; null = may be removed.</summary>
    public virtual Task<string?> InUseAsync(string tenant, string id, MetadataSnapshot metadata, CancellationToken ct) => Task.FromResult<string?>(null);

    /// <summary>
    /// Id of the stored object: always the same for tenant + add-on + item, so an interrupted installation can be repeated
    /// without creating doubles. Includes the tenant because some tables have the id alone as key.
    /// </summary>
    public static Guid IdOf(string tenant, string addon, string kind, string key) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{tenant}\n{addon}\n{kind}\n{key}")).AsSpan(0, 16));
}

internal sealed class RoleItems(IRoleStore roles, RoleCatalog catalog) : AddonItemKind("role")
{
    public override bool IsStructure => true;
    public override IEnumerable<(string, string, object)> From(AddonPackage p) => p.Roles.Select(r => (r.Name, r.Name, (object)r));
    public override async Task<CurrentItem?> ReadAsync(string tenant, string id, string key, CancellationToken ct) =>
        await roles.GetAsync(id, tenant, ct) is { } r ? new(AddonJson.Hash(new AddonRole(r.Name, r.Description)), true) : null;
    public override async Task WriteAsync(UserContext user, string id, object item, bool active, CancellationToken ct)
    {
        var r = (AddonRole)item;
        var now = await roles.GetAsync(id, user.TenantId, ct);
        await roles.SaveAsync(new RoleDef { Id = id, TenantId = user.TenantId, Name = r.Name, Description = r.Description, CreatedAt = now?.CreatedAt ?? default }, ct);
        catalog.Invalidate(user.TenantId);
    }
    public override async Task RemoveAsync(string tenant, string id, CancellationToken ct) { await roles.DeleteAsync(id, tenant, ct); catalog.Invalidate(tenant); }
    public override async Task<bool> ExistsElsewhereAsync(string tenant, string id, object item, CancellationToken ct) =>
        await roles.GetByNameAsync(((AddonRole)item).Name, tenant, ct) is { } r && r.Id != id;
    public override async Task<string?> InUseAsync(string tenant, string id, MetadataSnapshot metadata, CancellationToken ct) =>
        await roles.GetAsync(id, tenant, ct) is { } r ? await catalog.BlockingUseAsync(tenant, r.Name, metadata, ct) : null;
}

internal sealed class ApplicationItems(INavigationMenuStore nav) : AddonItemKind("application")
{
    public override bool IsStructure => true;
    public override IEnumerable<(string, string, object)> From(AddonPackage p) => p.Applications.Select(a => (a.Code, a.Name, (object)a));
    public static AddonApplication Of(NavigationApplication a) => new(a.Code, a.Name, a.Description, a.Icon, a.SortOrder, a.AllowedRoles.ToList());
    public override async Task<CurrentItem?> ReadAsync(string tenant, string id, string key, CancellationToken ct) =>
        await nav.GetApplicationAsync(id, tenant, ct) is { } a ? new(AddonJson.Hash(Of(a)), a.IsActive) : null;
    public override async Task WriteAsync(UserContext user, string id, object item, bool active, CancellationToken ct)
    {
        var a = (AddonApplication)item;
        var now = await nav.GetApplicationAsync(id, user.TenantId, ct);
        await nav.SaveApplicationAsync(new NavigationApplication { Id = id, TenantId = user.TenantId, Code = a.Code, Name = a.Name, Description = a.Description, Icon = a.Icon, SortOrder = a.SortOrder, AllowedRoles = [.. a.AllowedRoles], IsActive = now?.IsActive ?? true, CreatedAt = now?.CreatedAt ?? default }, ct);
    }
    public override Task RemoveAsync(string tenant, string id, CancellationToken ct) => nav.DeleteApplicationAsync(id, tenant, ct);
    public override async Task<bool> ExistsElsewhereAsync(string tenant, string id, object item, CancellationToken ct) =>
        (await nav.ListApplicationsAsync(tenant, ct: ct)).Any(a => a.Id != id && string.Equals(a.Code, ((AddonApplication)item).Code, StringComparison.OrdinalIgnoreCase));
    public override async Task<string?> InUseAsync(string tenant, string id, MetadataSnapshot metadata, CancellationToken ct) =>
        (await nav.ListModulesAsync(tenant, ct: ct)).FirstOrDefault(m => m.ApplicationId == id) is { } m ? $"contains the module {m.Name}" : null;
}

internal sealed class ModuleItems(INavigationMenuStore nav) : AddonItemKind("module")
{
    public override bool IsStructure => true;
    public override IEnumerable<(string, string, object)> From(AddonPackage p) => p.Modules.Select(m => (m.Code, m.Name, (object)m));
    public static AddonModule Of(NavigationModule m, IEnumerable<NavigationApplication> apps) =>
        new(m.Code, apps.FirstOrDefault(a => a.Id == m.ApplicationId)?.Code, m.Name, m.Description, m.Icon, m.SortOrder, m.AllowedRoles.ToList());
    public override async Task<CurrentItem?> ReadAsync(string tenant, string id, string key, CancellationToken ct) =>
        await nav.GetModuleAsync(id, tenant, ct) is { } m ? new(AddonJson.Hash(Of(m, await nav.ListApplicationsAsync(tenant, ct: ct))), m.IsActive) : null;
    public override async Task WriteAsync(UserContext user, string id, object item, bool active, CancellationToken ct)
    {
        var m = (AddonModule)item;
        var now = await nav.GetModuleAsync(id, user.TenantId, ct);
        var app = m.Application is null ? null : (await nav.ListApplicationsAsync(user.TenantId, ct: ct)).FirstOrDefault(a => string.Equals(a.Code, m.Application, StringComparison.OrdinalIgnoreCase));
        await nav.SaveModuleAsync(new NavigationModule { Id = id, TenantId = user.TenantId, Code = m.Code, ApplicationId = app?.Id, Name = m.Name, Description = m.Description, Icon = m.Icon, SortOrder = m.SortOrder, AllowedRoles = [.. m.AllowedRoles], IsActive = now?.IsActive ?? true, CreatedAt = now?.CreatedAt ?? default }, ct);
    }
    public override Task RemoveAsync(string tenant, string id, CancellationToken ct) => nav.DeleteModuleAsync(id, tenant, ct);
    public override async Task<bool> ExistsElsewhereAsync(string tenant, string id, object item, CancellationToken ct) =>
        (await nav.ListModulesAsync(tenant, ct: ct)).Any(m => m.Id != id && m.Code == ((AddonModule)item).Code);
    public override async Task<string?> InUseAsync(string tenant, string id, MetadataSnapshot metadata, CancellationToken ct)
    {
        if ((await nav.ListGroupsAsync(tenant, ct: ct)).FirstOrDefault(g => g.ModuleId == id) is { } g) return $"contains the menu group {g.Name}";
        var module = await nav.GetModuleAsync(id, tenant, ct);
        return metadata.DocTypes.Values.FirstOrDefault(d => d.Def.Module == module?.Code) is { } d ? $"is the module of {d.Title}" : null;
    }
}

internal sealed class MenuGroupItems(INavigationMenuStore nav) : AddonItemKind("menu group")
{
    public override bool IsStructure => true;
    public static string KeyOf(string module, string name) => $"{module}/{name}";
    public override IEnumerable<(string, string, object)> From(AddonPackage p) => p.MenuGroups.Select(g => (KeyOf(g.Module, g.Name), g.Name, (object)g));
    public static AddonMenuGroup Of(NavigationMenuGroup g, IEnumerable<NavigationModule> modules) => new(modules.FirstOrDefault(m => m.Id == g.ModuleId)?.Code ?? "", g.Name, g.Icon, g.SortOrder);
    public override async Task<CurrentItem?> ReadAsync(string tenant, string id, string key, CancellationToken ct) =>
        await nav.GetGroupAsync(id, tenant, ct) is { } g ? new(AddonJson.Hash(Of(g, await nav.ListModulesAsync(tenant, ct: ct))), g.IsActive) : null;
    public override async Task WriteAsync(UserContext user, string id, object item, bool active, CancellationToken ct)
    {
        var g = (AddonMenuGroup)item;
        var now = await nav.GetGroupAsync(id, user.TenantId, ct);
        var module = (await nav.ListModulesAsync(user.TenantId, ct: ct)).FirstOrDefault(m => m.Code == g.Module) ?? throw new AddonException($"Module '{g.Module}' of menu group '{g.Name}' does not exist in this tenant.");
        await nav.SaveGroupAsync(new NavigationMenuGroup { Id = id, TenantId = user.TenantId, ModuleId = module.Id, Name = g.Name, Icon = g.Icon, SortOrder = g.SortOrder, IsActive = now?.IsActive ?? true, CreatedAt = now?.CreatedAt ?? default }, ct);
    }
    public override Task RemoveAsync(string tenant, string id, CancellationToken ct) => nav.DeleteGroupAsync(id, tenant, ct);

    public static async Task<NavigationMenuGroup?> FindAsync(INavigationMenuStore nav, string tenant, string moduleCode, string name, CancellationToken ct)
    {
        var modules = (await nav.ListModulesAsync(tenant, ct: ct)).Where(m => m.Code == moduleCode).Select(m => m.Id).ToHashSet();
        return (await nav.ListGroupsAsync(tenant, ct: ct)).FirstOrDefault(g => modules.Contains(g.ModuleId) && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));
    }
    public override async Task<bool> ExistsElsewhereAsync(string tenant, string id, object item, CancellationToken ct) =>
        await FindAsync(nav, tenant, ((AddonMenuGroup)item).Module, ((AddonMenuGroup)item).Name, ct) is { } g && g.Id != id;
    public override async Task<string?> InUseAsync(string tenant, string id, MetadataSnapshot metadata, CancellationToken ct) =>
        (await nav.ListAsync(tenant, ct: ct)).FirstOrDefault(m => m.GroupId == id) is { } m ? $"contains the menu {m.Title}" : null;
}

internal sealed class MenuItems(INavigationMenuStore nav) : AddonItemKind("menu")
{
    public override bool CanSwitch => true;
    public override IEnumerable<(string, string, object)> From(AddonPackage p) => p.Menus.Select(m => (m.Key, m.Title, (object)m));
    public static AddonMenu Of(NavigationMenuItem m, string key, IEnumerable<NavigationMenuGroup> groups, IEnumerable<NavigationModule> modules)
    {
        var group = groups.FirstOrDefault(g => g.Id == m.GroupId);
        return new(key, modules.FirstOrDefault(x => x.Id == group?.ModuleId)?.Code ?? "", group?.Name ?? m.GroupName, m.Title, m.Href, m.Icon, m.SortOrder, m.AllowedRoles.ToList());
    }
    public override async Task<CurrentItem?> ReadAsync(string tenant, string id, string key, CancellationToken ct) =>
        await nav.GetAsync(id, tenant, ct) is { } m ? new(AddonJson.Hash(Of(m, key, await nav.ListGroupsAsync(tenant, ct: ct), await nav.ListModulesAsync(tenant, ct: ct))), m.IsActive) : null;
    public override async Task WriteAsync(UserContext user, string id, object item, bool active, CancellationToken ct)
    {
        var m = (AddonMenu)item;
        var now = await nav.GetAsync(id, user.TenantId, ct);
        var group = await MenuGroupItems.FindAsync(nav, user.TenantId, m.Module, m.Group, ct) ?? throw new AddonException($"Menu group '{m.Group}' of menu '{m.Title}' does not exist in module {m.Module}.");
        await nav.SaveAsync(new NavigationMenuItem { Id = id, TenantId = user.TenantId, Title = m.Title, Href = m.Href, Icon = m.Icon, GroupId = group.Id, GroupName = group.Name, SortOrder = m.SortOrder, AllowedRoles = [.. m.AllowedRoles], IsActive = active, CreatedAt = now?.CreatedAt ?? default }, ct);
    }
    public override Task RemoveAsync(string tenant, string id, CancellationToken ct) => nav.DeleteAsync(id, tenant, ct);
    public override async Task SetActiveAsync(string tenant, string id, bool active, CancellationToken ct)
    {
        if (await nav.GetAsync(id, tenant, ct) is not { } m) return;
        m.IsActive = active;
        await nav.SaveAsync(m, ct);
    }
}

internal sealed class ScriptItems(IServerScriptStore scripts, IAddonScriptRuntime? runtime) : AddonItemKind("script")
{
    public override bool CanSwitch => true;
    public override IEnumerable<(string, string, object)> From(AddonPackage p) => p.Scripts.Select(s => (s.Key, s.Name, (object)s));
    public static AddonScript Of(ServerScriptDef s, string key) =>
        new(key, s.Name, s.ScriptType, s.DocType, s.DocEvent, s.ApiMethod, s.CronExpr, s.AllowedRoles.ToList(), s.FormEvent, s.FormField, s.CurrentCode);
    public override async Task<CurrentItem?> ReadAsync(string tenant, string id, string key, CancellationToken ct) =>
        await scripts.GetAsync(tenant, id, ct) is { } s ? new(AddonJson.Hash(Of(s, key)), s.IsActive) : null;
    public override async Task WriteAsync(UserContext user, string id, object item, bool active, CancellationToken ct)
    {
        var s = (AddonScript)item;
        var now = await scripts.GetAsync(user.TenantId, id, ct);
        // A scheduled script needs a "run as" user, chosen in this tenant by its administrator. Until then it stays off.
        if (s.Type == ServerScriptType.Scheduled && string.IsNullOrWhiteSpace(now?.RunAsUserId)) active = false;
        await scripts.SaveAsync(new ServerScriptDef
        {
            Id = id, TenantId = user.TenantId, Name = s.Name, ScriptType = s.Type, DocType = s.DocType, DocEvent = s.DocEvent, ApiMethod = s.ApiMethod, CronExpr = s.CronExpr,
            RunAsUserId = s.Type == ServerScriptType.Scheduled ? now?.RunAsUserId : null, AllowedRoles = s.AllowedRoles, FormEvent = s.FormEvent, FormField = s.FormField,
            IsActive = active, Version = now?.Version ?? 1, CreatedAt = now?.CreatedAt ?? DateTimeOffset.UtcNow,
        }, s.Code, user.Id, ct);
        runtime?.Invalidate(user.TenantId, id);
    }
    public override async Task RemoveAsync(string tenant, string id, CancellationToken ct) { await scripts.DeleteAsync(tenant, id, ct); runtime?.Invalidate(tenant, id); }
    public override async Task SetActiveAsync(string tenant, string id, bool active, CancellationToken ct)
    {
        if (active && await scripts.GetAsync(tenant, id, ct) is { ScriptType: ServerScriptType.Scheduled, RunAsUserId: null or "" }) return;
        await scripts.SetActiveAsync(tenant, id, active, ct);
        runtime?.Invalidate(tenant, id);
    }
    public override async Task<string?> ConflictAsync(string tenant, string id, object item, CancellationToken ct) =>
        item is AddonScript { Type: ServerScriptType.Api } s && (await scripts.ListAsync(tenant, ct)).Any(x => x.Id != id && x.ScriptType == ServerScriptType.Api && string.Equals(x.ApiMethod, s.ApiMethod, StringComparison.OrdinalIgnoreCase))
            ? $"API method '{s.ApiMethod}' already exists in this tenant." : null;
}

internal sealed class ReportItems(IAdHocReportStore reports, TimeProvider clock) : AddonItemKind("report")
{
    public override IEnumerable<(string, string, object)> From(AddonPackage p) => p.Reports.Select(r => (r.Key, r.Name, (object)r));
    public static AddonReport Of(SavedAdHocReport r, string key) => new(key, r.Name, r.Description, r.SharedWithRoles.ToList(), r.Definition);
    public override async Task<CurrentItem?> ReadAsync(string tenant, string id, string key, CancellationToken ct) =>
        await reports.GetAsync(tenant, Guid.Parse(id), ct) is { } r ? new(AddonJson.Hash(Of(r, key)), true) : null;
    public override async Task WriteAsync(UserContext user, string id, object item, bool active, CancellationToken ct)
    {
        var r = (AddonReport)item;
        var now = await reports.GetAsync(user.TenantId, Guid.Parse(id), ct);
        var at = clock.GetUtcNow();
        await reports.SaveAsync(new SavedAdHocReport
        {
            Id = Guid.Parse(id), TenantId = user.TenantId, Name = r.Name, Description = r.Description, Owner = now?.Owner ?? user.Id, SharedWithRoles = r.SharedWithRoles,
            Definition = r.Definition, CreatedAt = now?.CreatedAt ?? at, ModifiedAt = at, Version = (now?.Version ?? 0) + 1,
        }, now?.Version, ct);
    }
    public override Task RemoveAsync(string tenant, string id, CancellationToken ct) => reports.DeleteAsync(tenant, Guid.Parse(id), ct);
}

internal sealed class ReportTemplateItems(IReportTemplateStore templates, TimeProvider clock) : AddonItemKind("report template")
{
    public override IEnumerable<(string, string, object)> From(AddonPackage p) => p.ReportTemplates.Select(t => (t.Key, t.Name, (object)t));
    public static AddonReportTemplate Of(ReportTemplateDef t, byte[]? file, string key) => new(key, t.Name, t.Description, t.Config, t.TemplateFileName, Convert.ToBase64String(file ?? []));
    public override async Task<CurrentItem?> ReadAsync(string tenant, string id, string key, CancellationToken ct) =>
        await templates.GetAsync(tenant, id, ct) is { } t ? new(AddonJson.Hash(Of(t, await templates.GetFileAsync(tenant, id, ct), key)), true) : null;
    public override async Task WriteAsync(UserContext user, string id, object item, bool active, CancellationToken ct)
    {
        var t = (AddonReportTemplate)item;
        var now = await templates.GetAsync(user.TenantId, id, ct);
        var at = clock.GetUtcNow();
        await templates.SaveAsync(new ReportTemplateDef
        {
            Id = id, TenantId = user.TenantId, Name = t.Name, Description = t.Description, Config = t.Config, TemplateFileName = t.FileName,
            CreatedBy = now?.CreatedBy ?? user.Id, CreatedAt = now?.CreatedAt ?? at, UpdatedAt = at, Version = (now?.Version ?? 0) + 1,
        }, Convert.FromBase64String(t.FileBase64), ct);
    }
    public override Task RemoveAsync(string tenant, string id, CancellationToken ct) => templates.DeleteAsync(tenant, id, ct);
}

internal sealed class PrintFormatItems(IPrintDesignStore designs, TimeProvider clock) : AddonItemKind("print format")
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web); // same as PrintDesignService
    public override IEnumerable<(string, string, object)> From(AddonPackage p) => p.PrintFormats.Select(f => (f.Key, $"{f.Design.DocType}: {f.Design.Name}", (object)Portable(f)));
    /// <summary>Which format is the default, and the letterhead, are choices of the tenant: they are not part of the package.</summary>
    private static AddonPrintFormat Portable(AddonPrintFormat f) => f with { Design = f.Design with { IsDefault = false, Letterhead = null } };
    public static AddonPrintFormat Of(PrintDesignRecord r, string key) => Portable(new(key, JsonSerializer.Deserialize<PrintFormatDesign>(r.Json, Json)!));
    public override async Task<CurrentItem?> ReadAsync(string tenant, string id, string key, CancellationToken ct) =>
        await designs.GetAsync(tenant, Guid.Parse(id), ct) is { } r ? new(AddonJson.Hash(Of(r, key)), true) : null;
    public override async Task WriteAsync(UserContext user, string id, object item, bool active, CancellationToken ct)
    {
        var design = ((AddonPrintFormat)item).Design;
        var guid = Guid.Parse(id);
        var now = await designs.GetAsync(user.TenantId, guid, ct);
        var isDefault = now?.IsDefault ?? !(await designs.ListAsync(user.TenantId, PrintDesignService.FormatKind, design.DocType, ct)).Any(d => d.IsDefault);
        var letterhead = now is null ? null : JsonSerializer.Deserialize<PrintFormatDesign>(now.Json, Json)!.Letterhead;
        await designs.SaveAsync(new PrintDesignRecord(guid, user.TenantId, PrintDesignService.FormatKind, design.DocType, design.Name, isDefault,
            JsonSerializer.Serialize(design with { IsDefault = isDefault, Letterhead = letterhead }, Json), (now?.Version ?? 0) + 1, clock.GetUtcNow(), user.Id), now?.Version, ct);
    }
    public override Task RemoveAsync(string tenant, string id, CancellationToken ct) => designs.DeleteAsync(tenant, Guid.Parse(id), ct);
    public override async Task<string?> ConflictAsync(string tenant, string id, object item, CancellationToken ct)
    {
        var d = ((AddonPrintFormat)item).Design;
        return (await designs.ListAsync(tenant, PrintDesignService.FormatKind, d.DocType, ct)).Any(x => x.Id != Guid.Parse(id) && string.Equals(x.Name, d.Name, StringComparison.OrdinalIgnoreCase))
            ? $"{d.DocType} already has a print format named '{d.Name}' in this tenant." : null;
    }
}

internal sealed class NotificationRuleItems(INotificationRuleStore rules, TimeProvider clock) : AddonItemKind("notification rule")
{
    public override bool CanSwitch => true;
    public override IEnumerable<(string, string, object)> From(AddonPackage p) => p.NotificationRules.Select(r => (r.Key, r.Name, (object)r));
    public static AddonNotificationRule Of(NotificationRule r, string key) =>
        new(key, r.Name, r.DocType, r.Trigger, r.TriggerField, r.DaysOffset, r.Condition, r.Channel, r.ReceiverType, r.ReceiverValue, r.SubjectTemplate, r.MessageTemplate);
    public override async Task<CurrentItem?> ReadAsync(string tenant, string id, string key, CancellationToken ct) =>
        await rules.GetAsync(tenant, id, ct) is { } r ? new(AddonJson.Hash(Of(r, key)), r.IsActive) : null;
    public override async Task WriteAsync(UserContext user, string id, object item, bool active, CancellationToken ct)
    {
        var r = (AddonNotificationRule)item;
        var now = await rules.GetAsync(user.TenantId, id, ct);
        var at = clock.GetUtcNow();
        await rules.SaveAsync(new NotificationRule
        {
            Id = id, TenantId = user.TenantId, Name = r.Name, DocType = r.DocType, Trigger = r.Trigger, TriggerField = r.TriggerField, DaysOffset = r.DaysOffset, Condition = r.Condition,
            Channel = r.Channel, ReceiverType = r.ReceiverType, ReceiverValue = r.ReceiverValue, SubjectTemplate = r.SubjectTemplate, MessageTemplate = r.MessageTemplate,
            IsActive = active, CreatedAt = now?.CreatedAt ?? at, ModifiedAt = at,
        }, ct);
    }
    public override Task RemoveAsync(string tenant, string id, CancellationToken ct) => rules.DeleteAsync(tenant, id, ct);
    public override async Task SetActiveAsync(string tenant, string id, bool active, CancellationToken ct)
    {
        if (await rules.GetAsync(tenant, id, ct) is { } r) await rules.SaveAsync(r with { IsActive = active }, ct);
    }
}
