using System.Text;
using System.Text.Json;
using Framework.Addons;
using Framework.Documents;
using Framework.Expressions;
using Framework.Files;
using Framework.Hooks;
using Framework.Jobs;
using Framework.Metadata;
using Framework.Navigation;
using Framework.Notifications;
using Framework.Persistence;
using Framework.Printing;
using Framework.Reports;
using Framework.Scripting;
using Framework.Scripting.Abstractions;
using Framework.Security;
using Framework.Validation;
using Microsoft.Extensions.DependencyInjection;

/// <summary>Add-ons: export, check, install, activation per tenant, upgrade with local changes, removal (docs/guides/add-ons.md).</summary>
sealed partial class Tests
{
    /// <summary>Metadata store that survives a "restart" and supports bundles.</summary>
    private sealed class AoMetadataStore : IMetadataVersionStore
    {
        public List<MetadataVersion> Versions { get; } = [];
        public List<WorkflowVersion> Workflows { get; } = [];
        public List<DocTypeCustomization> Overlays { get; } = [];
        public bool Fail { get; set; }
        public IReadOnlyList<MetadataVersion> LoadAll() => Versions.ToList();
        public IReadOnlyList<WorkflowVersion> LoadAllWorkflows() => Workflows.ToList();
        public IReadOnlyList<DocTypeCustomization> LoadAllCustomizations() => Overlays.Select(c => JsonSerializer.Deserialize<DocTypeCustomization>(MetadataJson.Serialize(c), MetadataJson.Options)!).ToList();
        public void SaveCustomization(DocTypeCustomization c) => Overlays.Add(c);
        private void Deprecate(string name) { for (var i = 0; i < Versions.Count; i++) if (Versions[i].DocType == name && Versions[i].Status == MetadataStatus.Published) Versions[i] = Versions[i] with { Status = MetadataStatus.Deprecated }; }
        private void DeprecateWf(string name) { for (var i = 0; i < Workflows.Count; i++) if (Workflows[i].Name == name && Workflows[i].Status == MetadataStatus.Published) Workflows[i] = Workflows[i] with { Status = MetadataStatus.Deprecated }; }
        public void Save(MetadataVersion v) { Deprecate(v.DocType); Versions.RemoveAll(x => x.DocType == v.DocType && x.Version == v.Version); Versions.Add(v); }
        public void SaveWorkflow(WorkflowVersion v) { DeprecateWf(v.Name); Workflows.RemoveAll(x => x.Name == v.Name && x.Version == v.Version); Workflows.Add(v); }
        public void SaveBundle(MetadataBundleSave b)
        {
            if (Fail) throw new IOException("database is gone");
            foreach (var w in b.Workflows) SaveWorkflow(w);
            foreach (var v in b.DocTypes) Save(v);
            foreach (var n in b.RetiredDocTypes) Deprecate(n);
            foreach (var n in b.RetiredWorkflows) DeprecateWf(n);
        }
    }

    private sealed class AoPolicy : IAddonInstallPolicy
    {
        public Task<bool> CanInstallAsync(UserContext user, CancellationToken ct = default) => Task.FromResult(user.Id == "platform");
    }

    private sealed class AoScripts : IAddonScriptRuntime
    {
        public IReadOnlyList<string> Validate(string code) => code.Contains("System.IO", StringComparison.Ordinal) ? ["System.IO is not allowed"] : [];
        public void Invalidate(string tenantId, string scriptId) { }
    }

    private sealed class AoHookLog : IDocHookLogger { public void LogHookFailure(Exception e, Type hook, string docType, DocHookStage stage) { } }

    /// <summary>One installation with two tenants. "platform" may install; "boss" administers one tenant; "clerk" is a normal user.</summary>
    private sealed class AoWorld : IAsyncDisposable
    {
        public AoMetadataStore Metadata { get; }
        public IAddonStore Store { get; }
        private readonly ServiceProvider _p;

        public AoWorld(AoMetadataStore? metadata = null, IAddonStore? store = null)
        {
            (Metadata, Store) = (metadata ?? new(), store ?? new InMemoryAddonStore());
            var s = new ServiceCollection();
            s.AddLogging();
            s.AddSingleton(TimeProvider.System);
            foreach (var t in FieldTypeRegistry.BuiltIns()) s.AddSingleton(t);
            s.AddSingleton<IFieldTypeRegistry>(p => new FieldTypeRegistry(p.GetServices<IFieldType>()));
            s.AddSingleton(_ => FunctionRegistry.CreateDefault());
            s.AddSingleton<ExpressionEvaluator>();
            s.AddSingleton<MetadataCompiler>();
            s.AddSingleton(p => new MetadataRegistry(p.GetRequiredService<MetadataCompiler>(), [AoDoc("AoCustomer")], [], TimeProvider.System, Metadata));
            s.AddSingleton<IMetadataProvider>(p => p.GetRequiredService<MetadataRegistry>());
            s.AddSingleton<InMemoryDocumentStore>();
            s.AddSingleton<IDocumentStore>(p => p.GetRequiredService<InMemoryDocumentStore>());
            s.AddSingleton<IOutboxStore>(p => p.GetRequiredService<InMemoryDocumentStore>());
            s.AddSingleton<INotificationStore, InMemoryNotificationStore>();
            s.AddSingleton<IFileStore, InMemoryFileStore>();
            s.AddSingleton<INavigationMenuStore, InMemoryNavigationMenuStore>();
            s.AddSingleton<IRoleStore, InMemoryRoleStore>();
            s.AddSingleton<IUserAccountRepository, InMemoryUserAccountRepository>();
            s.AddSingleton<IServerScriptStore, InMemoryServerScriptStore>();
            s.AddSingleton<IAdHocReportStore, InMemoryAdHocReportStore>();
            s.AddSingleton<IReportTemplateStore, InMemoryReportTemplateStore>();
            s.AddSingleton<IPrintDesignStore, InMemoryPrintDesignStore>();
            s.AddSingleton<INotificationRuleStore, InMemoryNotificationRuleStore>();
            s.AddSingleton<IDistributedLock, InMemoryDistributedLock>();
            s.AddSingleton(Store);
            s.AddSingleton<AddonDirectory>();
            s.AddSingleton<IDocTypeAvailability>(p => p.GetRequiredService<AddonDirectory>());
            s.AddSingleton<IAddonInstallPolicy, AoPolicy>();
            s.AddSingleton<IAddonScriptRuntime, AoScripts>();
            s.AddSingleton<RoleCatalog>();
            s.AddSingleton<AddonService>();
            s.AddSingleton<AddonExporter>();
            s.AddSingleton<IPermissionService, PermissionService>();
            s.AddSingleton<DocumentEvaluator>();
            s.AddSingleton<IValidatorRegistry>(p => new ValidatorRegistry(p.GetServices<IFieldValidator>()));
            s.AddSingleton<ValidationEngine>();
            s.AddSingleton<WorkflowEngine>();
            s.AddSingleton<IDocumentHandlerRegistry>(p => new DocumentHandlerRegistry(p.GetServices<IDocumentHandler>()));
            s.AddSingleton<IDocHookLogger, AoHookLog>();
            s.AddSingleton<HookRunner>();
            s.AddSingleton<DocumentService>();
            _p = s.BuildServiceProvider();
        }

        public static async Task<AoWorld> StartAsync(AoMetadataStore? metadata = null, IAddonStore? store = null)
        {
            var w = new AoWorld(metadata, store);
            await w.Get<AddonDirectory>().StartAsync(w.Registry, _ => { });
            return w;
        }

        public T Get<T>() where T : notnull => _p.GetRequiredService<T>();
        public MetadataRegistry Registry => Get<MetadataRegistry>();
        public AddonService Addons => Get<AddonService>();
        public DocumentService Docs => Get<DocumentService>();
        public static UserContext User(string id, string tenant, params string[] roles) => new(id, id, tenant, roles.ToHashSet(), new Dictionary<string, string>());
        public UserContext Platform { get; } = User("platform", "one", UserContext.SystemManager);
        public UserContext BossTwo { get; } = User("boss", "two", UserContext.SystemManager);
        public async Task<ServerScriptDef?> Script(string tenant, string name) => (await Get<IServerScriptStore>().ListAsync(tenant)).SingleOrDefault(s => s.Name == name);
        public async Task<NavigationMenuItem?> Menu(string tenant, string title) => (await Get<INavigationMenuStore>().ListAsync(tenant)).SingleOrDefault(m => m.Title == title);
        public async Task<bool> Role(string tenant, string name) => await Get<IRoleStore>().GetByNameAsync(name, tenant) is not null;
        public ValueTask DisposeAsync() => _p.DisposeAsync();
    }

    private static DocTypeDef AoDoc(string name, params FieldDef[] extra) => new()
    {
        Name = name, Title = name, Version = 1, Module = "LOANS", Naming = new NamingDef { Pattern = name.ToUpperInvariant() + "-{#####}" },
        Fields = [new FieldDef { Name = "title", Type = "Data", Label = "Title", RequiredWhen = "true" }, .. extra],
        Permissions = [new PermissionDef { Role = UserContext.SystemManager, Actions = ["read", "create", "write", "delete", "report"], Scope = "all" }],
        ListView = new ListViewDef { TitleField = "title", SearchFields = ["name", "title"] },
    };

    /// <summary>A loan module as an administrator would build it: two DocTypes that refer to each other, a table, a workflow, and items around them.</summary>
    private static AddonPackage AoPackage(string version = "1.0.0")
    {
        var row = AoDoc("AoLoanItem");
        (row.IsChild, row.Permissions, row.Module) = (true, [], null);
        var loan = AoDoc("AoLoan", new FieldDef { Name = "asset", Type = "Link", LinkTo = "AoAsset", Label = "Asset" }, new FieldDef { Name = "customer", Type = "Link", LinkTo = "AoCustomer", Label = "Customer" },
            new FieldDef { Name = "items", Type = "Table", ChildDocType = "AoLoanItem", Label = "Items" });
        loan.Permissions.Add(new PermissionDef { Role = "Loan Desk", Actions = ["read", "create", "write"], Scope = "all" });
        loan.Workflow = "AoLoanApproval";
        return new AddonPackage
        {
            Id = "asset-loans", Name = "Asset Loans", Version = version, RequiresDocTypes = ["AoCustomer"],
            DocTypes = [AoDoc("AoAsset", new FieldDef { Name = "last_loan", Type = "Link", LinkTo = "AoLoan", Label = "Last loan" }), loan, row],
            Workflows =
            [
                new WorkflowDef
                {
                    Name = "AoLoanApproval", DocType = "AoLoan", InitialState = "Draft", States = [new WorkflowStateDef { Name = "Draft" }, new WorkflowStateDef { Name = "Approved", DocStatus = 1 }],
                    Transitions = [new WorkflowTransitionDef { From = "Draft", To = "Approved", Action = "Approve", AllowedRoles = ["Loan Desk"] }],
                },
            ],
            Roles = [new("Loan Desk", "Handles asset loans")],
            Modules = [new("LOANS", null, "Loans", null, "package", 50, [])],
            MenuGroups = [new("LOANS", "Loans", "folder", 10)],
            Menus = [new("asset-loans", "LOANS", "Loans", "Asset loans", "app/AoLoan", "package", 10, ["Loan Desk"])],
            Scripts =
            [
                new("check-loan", "Check loan", ServerScriptType.DocEvent, "AoLoan", DocEventStage.BeforeValidate, null, null, [], null, null, "Log.Info(\"v1\");"),
                new("remind", "Remind", ServerScriptType.Scheduled, null, null, null, "0 7 * * *", [], null, null, "Log.Info(\"remind\");"),
            ],
            Reports = [new("open-loans", "Open loans", null, ["Loan Desk"], new AdHocReportDef { DocType = "AoLoan", Columns = ["title"] })],
            PrintFormats = [new("loan-form", new PrintFormatDesign { DocType = "AoLoan", Name = "Loan form", Format = new PrintFormatDef { TableColumns = new() { ["items"] = ["title"] } } })],
            NotificationRules = [new("new-loan", "New loan", "AoLoan", NotificationTrigger.OnCreate, null, null, null, NotificationChannel.InApp, NotificationReceiverType.Role, "Loan Desk", "New loan", "A loan was created")],
        };
    }

    private static Dictionary<string, object?> AoTitle(string t) => new() { ["title"] = t };

    [Test]
    public async Task Addon_is_closed_until_activated_and_only_opens_for_that_tenant()
    {
        await using var w = await AoWorld.StartAsync();
        Assert.True((await w.Addons.CheckAsync(w.Platform, AoPackage())).Ok, "package is valid: " + string.Join("; ", (await w.Addons.CheckAsync(w.Platform, AoPackage())).Errors));
        await w.Addons.InstallAsync(w.Platform, AoPackage(), false);
        Assert.True(w.Registry.Current.DocTypes.ContainsKey("AoLoan"), "DocType published");
        await Assert.Throws<PermissionDeniedException>(() => w.Docs.InsertAsync(w.Platform, "AoAsset", AoTitle("Laptop")), "installed but not active");
        Assert.Equal(null, await w.Script("one", "Check loan"), "no scripts before activation");

        var items = await w.Addons.ActivateAsync(w.Platform, "asset-loans");
        Assert.True(items.All(i => i.Outcome == AddonItemOutcome.Created), "all items created: " + string.Join(", ", items.Where(i => i.Outcome != AddonItemOutcome.Created)));
        await w.Docs.InsertAsync(w.Platform, "AoAsset", AoTitle("Laptop"));
        Assert.True((await w.Script("one", "Check loan"))!.IsActive, "script on");
        Assert.True((await w.Script("one", "Remind")) is { IsActive: false, RunAsUserId: null }, "scheduled script waits for a run-as user");
        Assert.True((await w.Menu("one", "Asset loans"))!.IsActive && await w.Role("one", "Loan Desk"), "menu and role");
        var clerk = AoWorld.User("clerk", "one", "Loan Desk");
        await w.Docs.InsertAsync(clerk, "AoLoan", AoTitle("Loan 1"));

        // The other tenant sees nothing, not even its administrator or a user with a role of that name
        foreach (var other in new[] { w.BossTwo, AoWorld.User("clerk2", "two", "Loan Desk"), UserContext.System("two") })
        {
            await Assert.Throws<PermissionDeniedException>(() => w.Docs.ListAsync(other, "AoLoan", new ListRequest([], null, null, null, 1, 20)), "closed for tenant two");
            await Assert.Throws<PermissionDeniedException>(() => w.Docs.InsertAsync(other, "AoAsset", AoTitle("x")), "no writing in tenant two");
        }
        Assert.True(await w.Menu("two", "Asset loans") is null && !await w.Role("two", "Loan Desk"), "no items in tenant two");
        Assert.True((await w.Addons.ListAsync(w.BossTwo)).Single() is { Here: null, ActiveTenants.Count: 0 }, "tenant two is not told who uses it");
        // ... and can still publish its own metadata, although the role of the add-on is unknown there
        Assert.True(w.Registry.Preview(AoDoc("AoOther"), w.Get<RoleCatalog>().Scope("two")).Valid, "publishing in tenant two works");

        await w.Addons.ActivateAsync(w.BossTwo, "asset-loans");
        Assert.Equal(0, (await w.Docs.ListAsync(w.BossTwo, "AoAsset", new ListRequest([], null, null, null, 1, 20))).Total, "tenant two starts empty");
    }

    [Test]
    public async Task Addon_install_needs_the_metadata_policy()
    {
        await using var w = await AoWorld.StartAsync();
        await Assert.Throws<PermissionDeniedException>(() => w.Addons.InstallAsync(w.BossTwo, AoPackage(), true), "tenant administrator cannot install");
        await w.Addons.InstallAsync(w.Platform, AoPackage(), true);
        await Assert.Throws<PermissionDeniedException>(() => w.Addons.RemoveAsync(w.BossTwo, "asset-loans"), "nor remove");
        await Assert.Throws<PermissionDeniedException>(() => w.Addons.ActivateAsync(AoWorld.User("clerk", "two"), "asset-loans"), "normal user cannot activate");
    }

    [Test]
    public async Task Addon_check_refuses_conflicts_and_unsafe_content()
    {
        await using var w = await AoWorld.StartAsync();
        async Task Refused(AddonPackage p, string part, string what)
        {
            var check = await w.Addons.CheckAsync(w.Platform, p);
            Assert.True(check.Errors.Any(e => e.Contains(part, StringComparison.OrdinalIgnoreCase)), $"{what}: {string.Join(" | ", check.Errors)}");
            await Assert.Throws<AddonException>(() => w.Addons.InstallAsync(w.Platform, p, true), what);
        }
        var p = AoPackage();
        await Refused(p with { DocTypes = [.. p.DocTypes, AoDoc("AoCustomer")] }, "belongs to the application", "application DocType");
        w.Registry.Publish(AoDoc("AoLocal"), "admin", true);
        await Refused(p with { DocTypes = [.. p.DocTypes, AoDoc("AoLocal")] }, "not made by this add-on", "DocType made here");
        await Refused(p with { DocTypes = [p.DocTypes[0], p.DocTypes[2]], Workflows = [], Scripts = [], Reports = [], PrintFormats = [], NotificationRules = [] }, "AoLoan", "link to a missing DocType");
        await Refused(p with { RequiresDocTypes = ["AoNowhere"] }, "AoNowhere", "missing requirement");
        await Refused(p with { Dependencies = [new("base-addon", "1.0.0")] }, "base-addon", "missing dependency");
        await Refused(p with { Roles = [] }, "Loan Desk", "missing role");
        await Refused(p with { Modules = [], MenuGroups = [], Menus = [] }, "LOANS", "missing module");
        await Refused(p with { Scripts = [p.Scripts[0] with { Code = "System.IO.File.Delete(\"x\");" }] }, "not allowed", "sandbox");
        foreach (var href in new[] { "javascript:alert(1)", "//evil.example", " //evil.example", "http://plain.example", "\\\\evil", "java\tscript:x" })
            await Refused(p with { Menus = [p.Menus[0] with { Href = href }] }, "not allowed", "link " + href);
        await Refused(p with { NotificationRules = [p.NotificationRules[0] with { ReceiverType = NotificationReceiverType.SpecificUser, ReceiverValue = "budi" }] }, "one user", "user account");
        await Refused(p with { Version = "1.0" }, "1.2.0", "version");
        Assert.Equal(0, (await w.Store.ListAsync()).Count, "nothing was installed");
        Assert.True(!w.Registry.Current.DocTypes.ContainsKey("AoLoan"), "nothing was published");

        foreach (var text in new[] { "[]", "{}", "not json", "{\"format\":\"frogframe-addon\",\"formatVersion\":2}", "{\"format\":\"frogframe-addon\",\"formatVersion\":1,\"docTypes\":[null]}", "{\"format\":\"frogframe-addon\",\"formatVersion\":1,\"docTypes\":null}" })
            await Assert.Throws<AddonException>(() => { AddonJson.Read(Encoding.UTF8.GetBytes(text)); return Task.CompletedTask; }, "file " + text);
    }

    [Test]
    public async Task Addon_upgrade_keeps_local_changes_and_custom_fields()
    {
        await using var w = await AoWorld.StartAsync();
        await w.Addons.InstallAsync(w.Platform, AoPackage(), false);
        await w.Addons.ActivateAsync(w.Platform, "asset-loans");
        await w.Addons.ActivateAsync(w.BossTwo, "asset-loans");
        var doc = await w.Docs.InsertAsync(w.Platform, "AoAsset", AoTitle("Laptop"));

        // Tenant one changes the script, switches off the menu and deletes the report; the installation adds a custom field.
        var scripts = w.Get<IServerScriptStore>();
        var mine = (await w.Script("one", "Check loan"))!;
        await scripts.SaveAsync(mine, "Log.Info(\"mine\");", "admin");
        var menu = (await w.Menu("one", "Asset loans"))!;
        menu.IsActive = false;
        await w.Get<INavigationMenuStore>().SaveAsync(menu);
        var reports = w.Get<IAdHocReportStore>();
        await reports.DeleteAsync("one", (await reports.ListAsync("one")).Single().Id);
        Assert.True(w.Registry.IsAppOwned("AoAsset"), "UI edits of an add-on DocType become a customization");
        var edited = Customizations.Clone(w.Registry.Current.Get("AoAsset").Def);
        edited.Fields.Add(new FieldDef { Name = "custom_color", Type = "Data", Label = "Color" });
        w.Registry.Publish(edited, "admin", true);

        var v2 = AoPackage("1.1.0");
        v2.DocTypes[0].Fields.Add(new FieldDef { Name = "serial", Type = "Data", Label = "Serial" });
        v2 = v2 with { Scripts = [v2.Scripts[0] with { Code = "Log.Info(\"v2\");" }], Menus = [v2.Menus[0] with { Title = "Loans of assets" }] };
        var check = await w.Addons.CheckAsync(w.Platform, v2);
        Assert.True(check.Ok && check.IsUpgrade && !check.NeedsConfirmation, "harmless upgrade: " + string.Join("; ", check.Errors));
        var results = await w.Addons.InstallAsync(w.Platform, v2, false);

        var fields = w.Registry.Current.Get("AoAsset").Def.Fields.Select(f => f.Name).ToList();
        Assert.True(fields.Contains("serial") && fields.Contains("custom_color"), "new field and custom field");
        AddonItemOutcome Of(string tenant, string kind, string name) => results.Single(r => r.TenantId == tenant).Items.Single(i => i.Kind == kind && i.Name == name).Outcome;
        Assert.Equal(AddonItemOutcome.KeptLocalChange, Of("one", "script", "Check loan"), "changed script kept");
        Assert.Equal("Log.Info(\"mine\");", (await w.Script("one", "Check loan"))!.CurrentCode, "own code");
        Assert.Equal(AddonItemOutcome.KeptDeleted, Of("one", "report", "Open loans"), "deleted report stays away");
        Assert.True((await w.Menu("one", "Loans of assets")) is { IsActive: false }, "menu updated, still switched off");
        Assert.True((await w.Menu("two", "Loans of assets")) is { IsActive: true }, "menu on in the other tenant");
        Assert.Equal("Log.Info(\"v2\");", (await w.Script("two", "Check loan"))!.CurrentCode, "other tenant updated");
        Assert.Equal(null, await w.Script("two", "Remind"), "dropped script removed");
        await w.Docs.GetAsync(w.Platform, "AoAsset", doc.Name);

        // Same version again: fine with the same content, refused with other content; older refused
        await w.Addons.InstallAsync(w.Platform, v2, false);
        await Assert.Throws<AddonException>(() => w.Addons.InstallAsync(w.Platform, v2 with { Description = "other" }, true), "same version, other content");
        await Assert.Throws<AddonException>(() => w.Addons.InstallAsync(w.Platform, AoPackage(), true), "downgrade");

        // Repair puts everything back
        await w.Addons.ActivateAsync(w.Platform, "asset-loans", overwriteLocalChanges: true);
        Assert.Equal("Log.Info(\"v2\");", (await w.Script("one", "Check loan"))!.CurrentCode, "script of the add-on");
        Assert.Equal(1, (await reports.ListAsync("one")).Count, "report is back");
    }

    [Test]
    public async Task Addon_deactivate_and_reactivate_keep_data_and_switches()
    {
        await using var w = await AoWorld.StartAsync();
        await w.Addons.InstallAsync(w.Platform, AoPackage(), false);
        await w.Addons.ActivateAsync(w.Platform, "asset-loans");
        var doc = await w.Docs.InsertAsync(w.Platform, "AoAsset", AoTitle("Laptop"));
        var rules = w.Get<INotificationRuleStore>();
        await rules.SaveAsync((await rules.ListAsync("one")).Single() with { IsActive = false }); // switched off by the administrator
        var remind = (await w.Script("one", "Remind"))!;
        await w.Get<IServerScriptStore>().SaveAsync(remind with { RunAsUserId = "robot", IsActive = true }, remind.CurrentCode, "admin");

        await w.Addons.DeactivateAsync(w.Platform, "asset-loans");
        await Assert.Throws<PermissionDeniedException>(() => w.Docs.GetAsync(w.Platform, "AoAsset", doc.Name), "closed");
        Assert.True((await w.Menu("one", "Asset loans")) is { IsActive: false } && (await w.Get<IServerScriptStore>().ListAsync("one")).All(s => !s.IsActive), "menu and scripts off");
        Assert.Equal(0, (await w.Get<IAdHocReportStore>().ListAsync("one")).Count, "report away");

        await w.Addons.ActivateAsync(w.Platform, "asset-loans");
        Assert.Equal("Laptop", (await w.Docs.GetAsync(w.Platform, "AoAsset", doc.Name)).Data["title"], "document is back");
        Assert.True((await w.Menu("one", "Asset loans"))!.IsActive && (await w.Script("one", "Check loan"))!.IsActive, "menu and script on again");
        Assert.True((await w.Script("one", "Remind")) is { IsActive: true, RunAsUserId: "robot" }, "scheduled script keeps its user");
        Assert.True((await rules.ListAsync("one")).Single() is { IsActive: false }, "rule stays off");
        Assert.Equal(1, (await w.Get<IAdHocReportStore>().ListAsync("one")).Count, "report back");
        Assert.True((await w.Addons.ActivateAsync(w.Platform, "asset-loans")).All(i => i.Outcome == AddonItemOutcome.Unchanged), "activating twice changes nothing");
    }

    [Test]
    public async Task Addon_removal_is_guarded_and_documents_return_after_reinstall()
    {
        var metadata = new AoMetadataStore();
        var store = new InMemoryAddonStore();
        await using var w = await AoWorld.StartAsync(metadata, store);
        await w.Get<IRoleStore>().SaveAsync(new RoleDef { TenantId = "two", Name = "Loan Desk", Description = "ours" });
        await w.Addons.InstallAsync(w.Platform, AoPackage(), false);
        await w.Addons.ActivateAsync(w.Platform, "asset-loans");
        Assert.Equal(AddonItemOutcome.Reused, (await w.Addons.ActivateAsync(w.BossTwo, "asset-loans")).Single(i => i.Kind == "role").Outcome, "existing role is used");
        var doc = await w.Docs.InsertAsync(w.Platform, "AoAsset", AoTitle("Laptop"));
        await Assert.Throws<AddonException>(() => w.Addons.RemoveAsync(w.Platform, "asset-loans"), "still active");
        await w.Addons.DeactivateAsync(w.Platform, "asset-loans");
        await w.Addons.DeactivateAsync(w.BossTwo, "asset-loans");
        w.Registry.Publish(AoDoc("AoRepair", new FieldDef { Name = "asset", Type = "Link", LinkTo = "AoAsset", Label = "Asset" }), "admin", true);
        await Assert.Throws<AddonException>(() => w.Addons.RemoveAsync(w.Platform, "asset-loans"), "another DocType links to it");
        var free = AoDoc("AoRepair"); free.Version = 2;
        w.Registry.Publish(free, "admin", true);

        await w.Addons.RemoveAsync(w.Platform, "asset-loans");
        Assert.True(!w.Registry.Current.DocTypes.ContainsKey("AoAsset") && !w.Registry.Current.Workflows.ContainsKey("AoLoanApproval"), "metadata gone");
        Assert.True(!await w.Role("one", "Loan Desk") && await w.Role("two", "Loan Desk"), "own role removed, the tenant's role kept");
        Assert.True((await w.Get<INavigationMenuStore>().ListModulesAsync("one")).Any(m => m.Code == "LOANS"), "module stays: AoCustomer, a DocType of the application, uses it");
        Assert.Equal(0, (await store.ListTenantsAsync()).Count, "no tenant rows left");

        // After a restart the DocTypes are still gone
        await using (var again = await AoWorld.StartAsync(metadata, store)) Assert.True(!again.Registry.Current.DocTypes.ContainsKey("AoAsset"), "gone after restart");

        await w.Addons.InstallAsync(w.Platform, AoPackage(), true);
        await w.Addons.ActivateAsync(w.Platform, "asset-loans");
        Assert.Equal("Laptop", (await w.Docs.GetAsync(w.Platform, "AoAsset", doc.Name)).Data["title"], "document returns");
        await using var restarted = await AoWorld.StartAsync(metadata, store);
        Assert.True(restarted.Registry.Current.DocTypes.ContainsKey("AoAsset") && restarted.Registry.IsAppOwned("AoAsset"), "active and owned after restart");
        Assert.True(restarted.Get<AddonDirectory>().IsAvailable("one", "AoAsset") && !restarted.Get<AddonDirectory>().IsAvailable("two", "AoAsset"), "gate after restart");
    }

    [Test]
    public async Task Addon_upgrade_that_drops_a_DocType_needs_confirmation_and_failures_leave_the_old_version()
    {
        await using var w = await AoWorld.StartAsync();
        await w.Addons.InstallAsync(w.Platform, AoPackage(), false);
        await w.Addons.ActivateAsync(w.Platform, "asset-loans");
        var small = AoPackage("2.0.0");
        small = small with { DocTypes = [AoDoc("AoAsset")], Workflows = [], Scripts = [], Reports = [], PrintFormats = [], NotificationRules = [], Menus = [small.Menus[0] with { Href = "app/AoAsset" }] };
        Assert.True((await w.Addons.CheckAsync(w.Platform, small)).NeedsConfirmation, "asks");
        await Assert.Throws<AddonException>(() => w.Addons.InstallAsync(w.Platform, small, false), "not confirmed");

        w.Metadata.Fail = true;
        await Assert.Throws<IOException>(() => w.Addons.InstallAsync(w.Platform, small, true), "database error");
        w.Metadata.Fail = false;
        var row = (await w.Store.ListAsync()).Single();
        Assert.True(row is { Version: "1.0.0", Status: AddonStatus.Installed } && w.Registry.Current.DocTypes.ContainsKey("AoLoan"), "old version intact");
        await w.Docs.InsertAsync(w.Platform, "AoLoan", AoTitle("still works"));

        // An upgrade that stopped halfway is completed by installing the same file again
        await w.Store.SaveAsync(row with { Status = AddonStatus.Installing, Package = small with { DocTypes = [.. small.DocTypes, .. row.Package.DocTypes.Skip(1)], Workflows = row.Package.Workflows } });
        await w.Addons.InstallAsync(w.Platform, small, true);
        Assert.True((await w.Store.ListAsync()).Single() is { Version: "2.0.0", Status: AddonStatus.Installed } && !w.Registry.Current.DocTypes.ContainsKey("AoLoan"), "completed");
        Assert.Equal(null, await w.Script("one", "Check loan"), "its script is gone");
    }

    [Test]
    public async Task Addon_tenant_error_does_not_stop_other_tenants()
    {
        await using var w = await AoWorld.StartAsync();
        await w.Addons.InstallAsync(w.Platform, AoPackage(), false);
        await w.Addons.ActivateAsync(w.Platform, "asset-loans");
        await w.Addons.ActivateAsync(w.BossTwo, "asset-loans");
        var scripts = w.Get<IServerScriptStore>();
        await scripts.SaveAsync(new ServerScriptDef { Id = "own", TenantId = "one", Name = "Own", ScriptType = ServerScriptType.Api, ApiMethod = "loan-count" }, "ctx.Result = 1;", "admin");
        await scripts.SaveAsync(new ServerScriptDef { Id = "own", TenantId = "two", Name = "Own", ScriptType = ServerScriptType.Api, ApiMethod = "loan-count" }, "ctx.Result = 1;", "admin");
        var v2 = AoPackage("1.1.0");
        v2 = v2 with { Scripts = [.. v2.Scripts, new("count", "Count", ServerScriptType.Api, null, null, "loan-count", null, [], null, null, "ctx.Result = 2;")] };
        await Assert.Throws<AddonException>(() => w.Addons.InstallAsync(w.Platform, v2, false), "conflict in the installer's own tenant is found before anything changes");
        await scripts.DeleteAsync("one", "own");
        var results = await w.Addons.InstallAsync(w.Platform, v2, false);
        Assert.True(results.Single(r => r.TenantId == "one").Error is null && results.Single(r => r.TenantId == "two").Error!.Contains("loan-count"), "one fine, two reported");
        Assert.True((await w.Addons.ListAsync(w.BossTwo)).Single().Here is { Active: true, Error: not null, Version: "1.0.0" }, "shown to tenant two");
        await scripts.DeleteAsync("two", "own");
        await w.Addons.ActivateAsync(w.BossTwo, "asset-loans");
        Assert.True((await w.Addons.ListAsync(w.BossTwo)).Single().Here is { Active: true, Error: null, Version: "1.1.0" } && await w.Script("two", "Count") is not null, "repaired");
    }

    [Test]
    public async Task Addon_export_round_trip_to_another_installation()
    {
        await using var source = await AoWorld.StartAsync();
        var p = AoPackage();
        // Build the module by hand in the source installation, with ids of its own
        await source.Get<IRoleStore>().SaveAsync(new RoleDef { TenantId = "one", Name = "Loan Desk", Description = "Handles asset loans" });
        source.Registry.PublishBundle(new MetadataBundle(p.DocTypes, p.Workflows), "admin", true);
        var nav = source.Get<INavigationMenuStore>();
        await nav.SaveModuleAsync(new NavigationModule { Id = "m1", TenantId = "one", Code = "LOANS", Name = "Loans" });
        await nav.SaveGroupAsync(new NavigationMenuGroup { Id = "g1", TenantId = "one", ModuleId = "m1", Name = "Loans" });
        await nav.SaveAsync(new NavigationMenuItem { Id = "n1", TenantId = "one", Title = "Asset loans", Href = "app/AoLoan", GroupId = "g1", GroupName = "Loans" });
        await source.Get<IServerScriptStore>().SaveAsync(new ServerScriptDef { Id = "s1", TenantId = "one", Name = "Nightly", ScriptType = ServerScriptType.Scheduled, CronExpr = "0 1 * * *", RunAsUserId = "budi" }, "Log.Info(\"x\");", "admin");
        await source.Get<IServerScriptStore>().SaveAsync(new ServerScriptDef { Id = "s2", TenantId = "one", Name = "Check loan", DocType = "AoLoan", DocEvent = DocEventStage.BeforeValidate }, "Log.Info(\"y\");", "admin");

        var exporter = source.Get<AddonExporter>();
        Assert.True(exporter.ExportableDocTypes(source.Platform).All(d => d.Name != "AoCustomer"), "application DocTypes are not offered");
        var candidates = await exporter.CandidatesAsync(source.Platform);
        Assert.True(candidates.Single(c => c.Name == "Asset loans").DocTypes.SequenceEqual(["AoLoan"]) && candidates.All(c => c.Kind != "menu" || c.Name == "Asset loans"), "menu tied to its DocType, system menus left out");
        await Assert.Throws<AddonException>(() => exporter.ExportAsync(source.Platform, new() { Id = "x-y", Name = "x", DocTypes = ["AoCustomer"] }), "application DocType");
        var export = await exporter.ExportAsync(source.Platform, new() { Id = "asset-loans", Name = "Asset Loans", DocTypes = ["AoLoan", "AoAsset"], Items = candidates.Select(c => $"{c.Kind}:{c.Id}").ToList() });
        Assert.True(export.Package.DocTypes.Any(d => d.Name == "AoLoanItem") && export.Package.Workflows.Count == 1 && export.Package.Roles.Single().Name == "Loan Desk" && export.Package.Modules.Single().Code == "LOANS", "table, workflow, role and module follow");
        Assert.True(export.Package.RequiresDocTypes.SequenceEqual(["AoCustomer"]), "names what the target needs");
        var file = AddonJson.Write(export.Package);
        Assert.True(!Encoding.UTF8.GetString(file).Contains("budi"), "no user account in the file");
        Assert.Equal(AddonJson.Hash(export.Package), AddonJson.Hash(AddonJson.Read(file)), "file reads back identical");

        // PostgreSQL's jsonb returns properties in another order; that is not a change
        static System.Text.Json.Nodes.JsonNode? Reversed(System.Text.Json.Nodes.JsonNode? n) => n switch
        {
            System.Text.Json.Nodes.JsonObject o => new System.Text.Json.Nodes.JsonObject(o.Reverse().Select(x => KeyValuePair.Create(x.Key, Reversed(x.Value)))),
            System.Text.Json.Nodes.JsonArray a => new System.Text.Json.Nodes.JsonArray(a.Select(Reversed).ToArray()),
            _ => n?.DeepClone(),
        };
        foreach (var package in new[] { export.Package, AoPackage() })
            Assert.Equal(AddonJson.Hash(package), AddonJson.Hash(JsonSerializer.Deserialize<AddonPackage>(Reversed(JsonSerializer.SerializeToNode(package, AddonJson.Options))!.ToJsonString(), AddonJson.Options)!), "order of properties does not matter");

        await using var target = await AoWorld.StartAsync();
        await target.Addons.InstallAsync(target.Platform, AddonJson.Read(file), false);
        await target.Addons.ActivateAsync(target.Platform, "asset-loans");
        await target.Docs.InsertAsync(AoWorld.User("clerk", "one", "Loan Desk"), "AoLoan", AoTitle("Loan"));
        Assert.True((await target.Menu("one", "Asset loans"))!.GroupName == "Loans" && (await target.Script("one", "Check loan"))!.IsActive, "menu and script arrived");
        await Assert.Throws<AddonException>(() => target.Get<AddonExporter>().ExportAsync(target.Platform, new() { Id = "copy", Name = "copy", DocTypes = ["AoLoan"] }), "an installed add-on is not exported as one's own");
    }

    [Test]
    public async Task Addon_example_file_installs_and_fits_the_erp()
    {
        var p = AddonJson.Read(File.ReadAllBytes(Path.Combine(FindRepoRoot(), "docs", "examples", "asset-loans-1.0.0.addon.json")));
        await using var w = await AoWorld.StartAsync();
        var check = await w.Addons.CheckAsync(w.Platform, p);
        Assert.True(check.Ok, "example is valid: " + string.Join("; ", check.Errors));
        await w.Addons.InstallAsync(w.Platform, p, false);
        await w.Addons.ActivateAsync(w.Platform, p.Id);
        var desk = AoWorld.User("desk", "one", "Loan Desk");
        var laptop = await w.Docs.InsertAsync(desk, "LoanAsset", new Dictionary<string, object?> { ["asset_name"] = "Laptop" });
        var loan = await w.Docs.InsertAsync(desk, "LoanRequest", new Dictionary<string, object?>
        {
            ["borrower"] = "Sari", ["loan_date"] = "2026-12-28", ["due_date"] = "2027-01-04", ["items"] = new List<Dictionary<string, object?>> { new() { ["asset"] = laptop.Name } },
        });
        loan = await w.Docs.RunActionAsync(desk, "LoanRequest", loan.Name, "Hand over", loan.Version, null);
        loan = await w.Docs.RunActionAsync(desk, "LoanRequest", loan.Name, "Return", loan.Version, null);
        Assert.Equal("Returned", loan.WorkflowState, "whole workflow");

        await using var erp = BuildErpProvider();
        var (preview, _) = erp.GetRequiredService<MetadataRegistry>().PreviewBundle(new MetadataBundle(p.DocTypes, p.Workflows));
        Assert.True(preview.Valid, "no clash with the ERP: " + string.Join("; ", preview.Errors));
    }
}
