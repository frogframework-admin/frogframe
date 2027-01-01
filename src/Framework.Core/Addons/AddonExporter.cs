using System.Text;
using System.Text.Json;
using Framework.Metadata;
using Framework.Navigation;
using Framework.Notifications;
using Framework.Printing;
using Framework.Reports;
using Framework.Scripting;
using Framework.Security;

namespace Framework.Addons;

/// <summary>Something that can go into a package. <see cref="DocTypes"/>: the DocTypes it works with (used to preselect it).</summary>
public sealed record AddonCandidate(string Kind, string Id, string Name, string? Detail, IReadOnlyList<string> DocTypes);

/// <summary>What to put into the package. Child tables, workflows and roles follow by themselves.</summary>
public sealed record AddonExportRequest
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "1.0.0";
    public string? Publisher { get; init; }
    public string? Description { get; init; }
    public IReadOnlyCollection<string> DocTypes { get; init; } = [];
    /// <summary>Ids of the other candidates, as "kind:id".</summary>
    public IReadOnlyCollection<string> Items { get; init; } = [];
}

/// <summary>The package and what the author should know about it (things left out, things the target installation needs).</summary>
public sealed record AddonExport(AddonPackage Package, IReadOnlyList<string> Notes);

/// <summary>Makes a package of a module that was built in the administration pages of the user's tenant.</summary>
public sealed class AddonExporter(MetadataRegistry registry, AddonDirectory directory, IAddonStore store, IRoleStore roles, INavigationMenuStore navigation, IServerScriptStore scripts,
    IAdHocReportStore reports, IReportTemplateStore templates, IPrintDesignStore designs, INotificationRuleStore rules)
{
    public const string Script = "script", Report = "report", Template = "template", PrintFormat = "print", Rule = "rule", Menu = "menu";
    private static readonly JsonSerializerOptions PrintJson = new(JsonSerializerDefaults.Web);

    private static void Demand(UserContext user)
    {
        if (!AddonService.CanActivate(user)) throw new PermissionDeniedException("Only a System Manager can export add-ons.");
    }

    /// <summary>DocTypes made in this installation: not from the application's files and not from another add-on.</summary>
    public IReadOnlyList<DocTypeDef> ExportableDocTypes(UserContext user)
    {
        Demand(user);
        return registry.Current.DocTypes.Values.Where(d => !registry.IsAppOwned(d.Name)).Select(d => d.Def).OrderBy(d => d.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Scripts, reports, menus, … of the user's tenant.</summary>
    public async Task<IReadOnlyList<AddonCandidate>> CandidatesAsync(UserContext user, CancellationToken ct = default)
    {
        Demand(user);
        var t = user.TenantId;
        var list = new List<AddonCandidate>();
        list.AddRange((await navigation.ListAsync(t, ct: ct)).Where(m => !m.IsSystem).Select(m => new AddonCandidate(Menu, m.Id, m.Title, m.Href, DocTypesOfLink(m.Href))));
        list.AddRange((await scripts.ListAsync(t, ct)).Select(s => new AddonCandidate(Script, s.Id, s.Name, s.ScriptType.ToString(), s.DocType is null ? [] : [s.DocType])));
        list.AddRange((await reports.ListAsync(t, ct)).Select(r => new AddonCandidate(Report, r.Id.ToString(), r.Name, r.Definition.DocType, [r.Definition.DocType])));
        list.AddRange((await templates.ListAsync(t, ct)).Select(r => new AddonCandidate(Template, r.Id, r.Name, r.TemplateFileName, [])));
        list.AddRange((await designs.ListAsync(t, PrintDesignService.FormatKind, null, ct)).Select(f => new AddonCandidate(PrintFormat, f.Id.ToString(), f.Name, f.DocType, f.DocType is null ? [] : [f.DocType])));
        list.AddRange((await rules.ListAsync(t, ct: ct)).Where(r => r.ReceiverType != NotificationReceiverType.SpecificUser).Select(r => new AddonCandidate(Rule, r.Id, r.Name, r.DocType, [r.DocType])));
        return list.OrderBy(c => c.Kind, StringComparer.Ordinal).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // A menu of a DocType points to /app/{DocType} (or a page below it).
    private List<string> DocTypesOfLink(string href) =>
        href.Split('/', '?', '#').Where(s => registry.Current.DocTypes.ContainsKey(s)).Take(1).ToList();

    public async Task<AddonExport> ExportAsync(UserContext user, AddonExportRequest request, CancellationToken ct = default)
    {
        Demand(user);
        if (!AddonJson.IsValidId(request.Id)) throw new AddonException("Add-on id: 2–40 characters, lower-case letters, digits and hyphens, starting with a letter.");
        if (string.IsNullOrWhiteSpace(request.Name)) throw new AddonException("Add-on name is required.");
        AddonJson.ParseVersion(request.Version);
        var t = user.TenantId;
        var notes = new List<string>();
        var snapshot = registry.Current;

        // DocTypes with their child tables and workflows
        var docTypes = new SortedDictionary<string, DocTypeDef>(StringComparer.Ordinal);
        var queue = new Queue<string>(request.DocTypes);
        var external = new SortedSet<string>(StringComparer.Ordinal);
        while (queue.TryDequeue(out var name))
        {
            if (docTypes.ContainsKey(name)) continue;
            if (!snapshot.TryGet(name, out var meta)) throw new AddonException($"DocType '{name}' does not exist.");
            if (registry.IsAppOwned(name)) throw new AddonException($"DocType '{name}' belongs to {(directory.OwnerOfDocType(name) is { } o ? $"the add-on '{o}'" : "the application")} and cannot be exported.");
            var def = Customizations.Clone(meta.Def);
            def.Version = 1; // the target installation numbers its own versions
            def.DataMigration = null;
            docTypes[name] = def;
            foreach (var child in def.Fields.Select(f => f.ChildDocType).OfType<string>().Where(c => c.Length > 0))
                if (registry.IsAppOwned(child)) external.Add(child); else queue.Enqueue(child);
        }
        external.UnionWith(docTypes.Values.SelectMany(d => d.Fields).Select(f => f.LinkTo).OfType<string>().Where(l => l.Length > 0 && !docTypes.ContainsKey(l)));
        foreach (var own in external.Where(e => !registry.IsAppOwned(e))) notes.Add($"A field links to the DocType '{own}', which was made here but is not in the package. Add it, or the package will not install elsewhere.");
        var addons = await store.ListAsync(ct);
        var dependencies = external.Select(directory.OwnerOfDocType).OfType<string>().Distinct().Order(StringComparer.Ordinal).Select(o => new AddonDependency(o, addons.First(a => a.Id == o).Version)).ToList();
        var requires = external.Where(e => directory.OwnerOfDocType(e) is null).ToList();
        if (requires.Where(registry.IsAppOwned).ToList() is { Count: > 0 } core) notes.Add($"The target installation must have these DocTypes: {string.Join(", ", core)}.");
        var workflows = registry.Workflows.Where(w => docTypes.Values.Any(d => d.Workflow == w.Name))
            .Select(w => { var c = MetadataJson.ParseWorkflow(MetadataJson.Serialize(w)); c.Version = 1; return c; }).OrderBy(w => w.Name, StringComparer.Ordinal).ToList();

        bool Wanted(string kind, string id) => request.Items.Contains($"{kind}:{id}");
        var keys = new Keys();

        // Navigation: the chosen menus with the groups, modules and applications above them, and the modules of the DocTypes
        var allModules = await navigation.ListModulesAsync(t, ct: ct);
        var allGroups = await navigation.ListGroupsAsync(t, ct: ct);
        var allApps = await navigation.ListApplicationsAsync(t, ct: ct);
        var menus = (await navigation.ListAsync(t, ct: ct)).Where(m => Wanted(Menu, m.Id)).OrderBy(m => m.SortOrder).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();
        foreach (var m in menus.Where(m => allGroups.All(g => g.Id != m.GroupId)).ToList()) { menus.Remove(m); notes.Add($"Menu '{m.Title}' is not in a menu group and was left out."); }
        var groups = allGroups.Where(g => menus.Any(m => m.GroupId == g.Id)).ToList();
        var modules = allModules.Where(m => groups.Any(g => g.ModuleId == m.Id) || docTypes.Values.Any(d => d.Module == m.Code)).ToList();
        var apps = allApps.Where(a => modules.Any(m => m.ApplicationId == a.Id)).ToList();

        var package = new AddonPackage
        {
            Id = request.Id, Name = request.Name.Trim(), Version = request.Version, Publisher = Blank(request.Publisher), Description = Blank(request.Description),
            Dependencies = dependencies, RequiresDocTypes = requires, DocTypes = [.. docTypes.Values], Workflows = workflows,
            Applications = apps.Select(ApplicationItems.Of).ToList(), Modules = modules.Select(m => ModuleItems.Of(m, apps)).ToList(),
            MenuGroups = groups.Select(g => MenuGroupItems.Of(g, modules)).ToList(), Menus = menus.Select(m => MenuItems.Of(m, keys.Next(Menu, m.Title), groups, modules)).ToList(),
            Scripts = (await scripts.ListAsync(t, ct)).Where(s => Wanted(Script, s.Id)).OrderBy(s => s.Name, StringComparer.Ordinal).ThenBy(s => s.Id, StringComparer.Ordinal).Select(s => ScriptItems.Of(s, keys.Next(Script, s.Name))).ToList(),
            Reports = (await reports.ListAsync(t, ct)).Where(r => Wanted(Report, r.Id.ToString())).OrderBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.Id).Select(r => ReportItems.Of(r, keys.Next(Report, r.Name))).ToList(),
            PrintFormats = (await designs.ListAsync(t, PrintDesignService.FormatKind, null, ct)).Where(f => Wanted(PrintFormat, f.Id.ToString())).OrderBy(f => f.DocType, StringComparer.Ordinal).ThenBy(f => f.Name, StringComparer.Ordinal)
                .Select(f => PrintFormatItems.Of(f, keys.Next(PrintFormat, $"{f.DocType}-{f.Name}"))).ToList(),
            NotificationRules = (await rules.ListAsync(t, ct: ct)).Where(r => Wanted(Rule, r.Id) && r.ReceiverType != NotificationReceiverType.SpecificUser).OrderBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).Select(r => NotificationRuleItems.Of(r, keys.Next(Rule, r.Name))).ToList(),
        };
        var files = new List<AddonReportTemplate>();
        foreach (var r in (await templates.ListAsync(t, ct)).Where(r => Wanted(Template, r.Id)).OrderBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal))
            files.Add(ReportTemplateItems.Of(r, await templates.GetFileAsync(t, r.Id, ct), keys.Next(Template, r.Name)));
        package = package with { ReportTemplates = files };

        // Roles made in this tenant travel with the package; roles of the application must exist in the target.
        var referenced = package.ReferencedRoles();
        var ownRoles = (await roles.ListAsync(t, ct)).Where(r => referenced.Contains(r.Name)).ToList();
        package = package with { Roles = ownRoles.Where(r => !r.IsSystem && dependencies.All(d => addons.First(a => a.Id == d.Id).Package.Roles.All(x => x.Name != r.Name))).OrderBy(r => r.Name, StringComparer.Ordinal).Select(r => new AddonRole(r.Name, r.Description)).ToList() };

        if (package.DocTypes.Count + package.Scripts.Count + package.Reports.Count + package.ReportTemplates.Count + package.Menus.Count + package.PrintFormats.Count + package.NotificationRules.Count == 0)
            throw new AddonException("Choose at least one DocType or item.");
        if (package.Scripts.Any(s => s.Type == Scripting.Abstractions.ServerScriptType.Scheduled)) notes.Add("Scheduled scripts are exported without the user they run as; it is chosen after installation.");
        if (package.Scripts.Any(s => s.Code.Contains("password", StringComparison.OrdinalIgnoreCase) || s.Code.Contains("secret", StringComparison.OrdinalIgnoreCase))) notes.Add("A script mentions a password or secret. Check that no secret is written in the code before you share the file.");
        return new(package, notes);
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>
    /// Readable, unique keys from names. A key identifies the item in later versions, so renaming an item between two
    /// versions counts as removing the old one and adding a new one.
    /// </summary>
    private sealed class Keys
    {
        private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);

        public string Next(string kind, string name)
        {
            var sb = new StringBuilder();
            foreach (var c in name.ToLowerInvariant()) if (char.IsAsciiLetterOrDigit(c)) sb.Append(c); else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
            var slug = sb.ToString().Trim('-');
            if (slug.Length > 80) slug = slug[..80].Trim('-');
            if (slug.Length == 0) slug = kind;
            var key = slug;
            for (var n = 2; !_used.Add($"{kind}:{key}"); n++) key = $"{slug}-{n}";
            return key;
        }
    }
}
