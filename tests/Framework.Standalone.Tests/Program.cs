using System.Reflection;
using Framework.Administration;
using Framework.Documents;
using Framework.Jobs;
using Framework.Navigation;
using Framework.Persistence;
using Framework.Security;
using Framework.Web;
using Framework.Web.Home;
using Framework.Web.Identity;
using Framework.Web.Inbox;
using Framework.Web.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Small runner (same style as tests/Framework.Tests): every method marked [Test] runs on a fresh in-process framework
// without any application. Run: dotnet run --project tests/Framework.Standalone.Tests [test-name-filter]
var tests = typeof(StandaloneTests).GetMethods(BindingFlags.Public | BindingFlags.Instance)
    .Where(m => m.GetCustomAttribute<TestAttribute>() is not null).ToList();
var filter = args.FirstOrDefault();
int pass = 0, fail = 0;
foreach (var m in tests.Where(t => filter is null || t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
{
    // Static registries (navigation, roles, demo accounts) start empty for every test, as in a host without an application.
    NavigationMenuDefaults.ResetRegistrations();
    RoleDefaults.ResetRegistrations();
    DemoUsers.ResetRegistrations();
    try
    {
        await (Task)m.Invoke(new StandaloneTests(), null)!;
        Console.WriteLine($"  ✓ {m.Name.Replace('_', ' ')}");
        pass++;
    }
    catch (Exception ex)
    {
        var e = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
        Console.WriteLine($"  ✗ {m.Name.Replace('_', ' ')}\n      {e.GetType().Name}: {e.Message}");
        fail++;
    }
}
Console.WriteLine($"\n{pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;

[AttributeUsage(AttributeTargets.Method)]
sealed class TestAttribute : Attribute;

sealed class AssertionException(string message) : Exception(message);

static class Assert
{
    public static void True(bool condition, string message)
    {
        if (!condition) throw new AssertionException(message);
    }

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertionException($"{message} (expected: {expected}, actual: {actual})");
    }

    public static async Task ThrowsAsync<TException>(Func<Task> action, string message) where TException : Exception
    {
        try { await action(); }
        catch (TException) { return; }
        catch (Exception ex) { throw new AssertionException($"{message} (expected {typeof(TException).Name}, got {ex.GetType().Name}: {ex.Message})"); }
        throw new AssertionException($"{message} (expected {typeof(TException).Name}, nothing thrown)");
    }
}

sealed class StandaloneTests
{
    private const string Tenant = "solo";

    /// <summary>The framework assemblies must not reference any application assembly (Apps.*).</summary>
    [Test]
    public Task Framework_assemblies_do_not_reference_applications()
    {
        Assembly[] framework =
        [
            typeof(NavigationMenuDefaults).Assembly,                   // Framework.Core
            typeof(Framework.Scripting.ServerScriptScheduledJob).Assembly, // Framework.Scripting
            typeof(DeskSection).Assembly,                              // Framework.Web
            typeof(Framework.Persistence.PostgreSql.SchemaMigrator).Assembly, // Framework.Persistence.PostgreSql
            typeof(Framework.AppHost.FrogFrameHost).Assembly,          // Framework.AppHost
        ];
        var offenders = framework
            .SelectMany(a => a.GetReferencedAssemblies().Select(r => $"{a.GetName().Name} → {r.Name}"))
            .Where(s => s.Split(" → ")[1].StartsWith("Apps.", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.True(offenders.Count == 0, "framework assemblies reference applications: " + string.Join(", ", offenders));
        Assert.True(AppDomain.CurrentDomain.GetAssemblies().All(a => a.GetName().Name?.StartsWith("Apps.", StringComparison.OrdinalIgnoreCase) != true),
            "no application assembly is loaded in the framework-only process");
        return Task.CompletedTask;
    }

    /// <summary>Without an application the framework seeds only its own navigation: the universal items and Administration.</summary>
    [Test]
    public Task Default_navigation_is_framework_only()
    {
        var now = DateTimeOffset.UnixEpoch;
        var apps = NavigationMenuDefaults.CreateDefaultApplications(Tenant, now);
        var modules = NavigationMenuDefaults.CreateDefaultModules(Tenant, now);
        var items = NavigationMenuDefaults.CreateDefaultItems(Tenant, now);

        Assert.Equal("SYSTEM", string.Join(",", apps.Select(a => a.Code)), "only the framework's System application");
        Assert.Equal("ADMINISTRATION", string.Join(",", modules.Select(m => m.Code)), "only the Administration module");
        Assert.Equal(NavigationMenuDefaults.AppSystemId(Tenant), modules[0].ApplicationId, "Administration belongs to the System application");
        Assert.True(items.All(i => !i.Href.StartsWith("app/", StringComparison.OrdinalIgnoreCase)),
            "no menu item points at an application DocType: " + string.Join(", ", items.Where(i => i.Href.StartsWith("app/")).Select(i => i.Href)));
        Assert.True(items.Any(i => i.Href == "inbox") && items.Any(i => i.Href == "admin/metadata"), "universal and administration items are present");
        return Task.CompletedTask;
    }

    /// <summary>Applications add navigation through the registry; registering the same key replaces the contribution.</summary>
    [Test]
    public Task Applications_contribute_navigation()
    {
        var now = DateTimeOffset.UnixEpoch;
        NavigationMenuDefaults.Register(Contribution("Old title"));
        NavigationMenuDefaults.Register(Contribution("Notes"));
        NavigationMenuDefaults.UseAdministrationApplication(t => $"app_{t}_crm");

        var apps = NavigationMenuDefaults.CreateDefaultApplications(Tenant, now);
        var modules = NavigationMenuDefaults.CreateDefaultModules(Tenant, now);
        var items = NavigationMenuDefaults.CreateDefaultItems(Tenant, now);

        Assert.Equal("CRM", string.Join(",", apps.Select(a => a.Code)), "the application's app replaces the System application");
        Assert.Equal("CRM,ADMINISTRATION", string.Join(",", modules.Select(m => m.Code)), "application modules come before Administration");
        Assert.Equal($"app_{Tenant}_crm", modules.Single(m => m.Code == "ADMINISTRATION").ApplicationId, "Administration moved into the application");
        Assert.Equal(1, items.Count(i => i.Href == "app/Note"), "a re-registered contribution replaces the earlier one");
        Assert.Equal("Notes", items.Single(i => i.Href == "app/Note").Title, "the latest registration wins");
        return Task.CompletedTask;

        static NavigationDefaultsContribution Contribution(string title) => new()
        {
            Key = "sample",
            Applications = (t, n) => [new() { Id = $"app_{t}_crm", TenantId = t, Code = "CRM", Name = "CRM", Icon = "briefcase", SortOrder = 10, IsSystem = true, IsActive = true, CreatedAt = n, UpdatedAt = n }],
            Modules = (t, n) => [new() { Id = $"mod_{t}_crm", TenantId = t, ApplicationId = $"app_{t}_crm", Code = "CRM", Name = "CRM", Icon = "briefcase", SortOrder = 10, IsSystem = true, IsActive = true, CreatedAt = n, UpdatedAt = n }],
            Items = (t, n) => [new() { Id = $"menu_{t}_note", TenantId = t, Title = title, Href = "app/Note", Icon = "notebook-pen", GroupName = "", SortOrder = 10, IsSystem = true, IsActive = true, CreatedAt = n, UpdatedAt = n }],
        };
    }

    /// <summary>The framework seeds only its own roles; business roles and the member role come from the application.</summary>
    [Test]
    public Task Default_roles_are_framework_only()
    {
        var roles = RoleDefaults.CreateDefaultRoles(Tenant, DateTimeOffset.UnixEpoch).Select(r => r.Name).Order().ToList();
        Assert.Equal("Administrator,Manager,System Manager,User", string.Join(",", roles), "framework roles");
        Assert.Equal("User", RoleDefaults.DefaultMemberRole, "default member role");

        RoleDefaults.RegisterAppRoles([("Employee", "Internal company employee.")]);
        RoleDefaults.DefaultMemberRole = "Employee";
        var withApp = RoleDefaults.CreateDefaultRoles(Tenant, DateTimeOffset.UnixEpoch);
        Assert.Equal(RoleDefaults.RoleId(Tenant, "Employee"), withApp.Single(r => r.Name == "Employee").Id, "application roles get the stable role id");
        Assert.Equal("Employee", RoleDefaults.DefaultMemberRole, "an application can change the member role");
        return Task.CompletedTask;
    }

    /// <summary>The framework's only demo account is the administrator; applications add their personas.</summary>
    [Test]
    public Task Demo_accounts_are_framework_only()
    {
        Assert.Equal("admin", string.Join(",", DemoUsers.All.Select(p => p.Id)), "only the administrator");
        DemoUsers.Register([new DemoPersona("clerk", "clerk", "Clerk", "acme", "OPS", null, ["User"], "Clerk")]);
        DemoUsers.Register([new DemoPersona("admin", "admin", "Hijacked", "acme", "OPS", null, ["User"], "Hijacked")]);
        Assert.Equal("admin,clerk", string.Join(",", DemoUsers.All.Select(p => p.Id)), "application personas follow the administrator, which cannot be replaced");
        return Task.CompletedTask;
    }

    /// <summary>
    /// The framework runs on its own: services resolve, default menus and roles seed, a document can be saved and searched,
    /// and an application's link subtitle provider is used when registered.
    /// </summary>
    [Test]
    public async Task Framework_runs_without_an_application()
    {
        var dir = Directory.CreateTempSubdirectory("frogframe-standalone-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "Note.doctype.json"), """
            {
              "name": "Note", "version": 1, "title": "Note",
              "naming": { "pattern": "NOTE-{#####}" },
              "fields": [ { "name": "title", "type": "Data", "label": "Title", "requiredWhen": "true", "inListView": true } ],
              "listView": { "titleField": "title", "searchFields": ["name", "title"] },
              "permissions": [ { "role": "User", "actions": ["read", "create", "write"], "scope": "all" } ]
            }
            """);

            var services = new ServiceCollection();
            services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddFrogFramework(o => o.LoadFrom(dir.FullName));
            services.AddFrogFrameworkIdentity();
            services.AddSingleton<ILinkSubtitleProvider, NoteSubtitles>();
            await using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

            var nav = sp.GetRequiredService<INavigationMenuStore>();
            await nav.EnsureDefaultMenusAsync(Tenant);
            var modules = await nav.ListModulesAsync(Tenant);
            Assert.Equal("ADMINISTRATION", string.Join(",", modules.Select(m => m.Code)), "seeded modules");

            var roleStore = sp.GetRequiredService<IRoleStore>();
            await roleStore.EnsureDefaultRolesAsync(Tenant);
            var roles = (await roleStore.ListAsync(Tenant)).Select(r => r.Name).ToHashSet();
            Assert.True(roles.SetEquals(["Administrator", "System Manager", "User", "Manager"]), "seeded roles: " + string.Join(", ", roles));

            Assert.True(sp.GetService<IPersonDirectory>() is null, "no person directory without an application");
            var docs = sp.GetRequiredService<DocumentService>();
            var system = UserContext.System(Tenant);
            var saved = await docs.InsertAsync(system, "Note", new Dictionary<string, object?> { ["title"] = "Hello" });
            var pending = await docs.GetPendingApprovalAsync(system, saved);
            Assert.True(!pending.HasWorkflow, "a DocType without workflow has no approval");

            var options = await docs.SearchLinkAsync(system, "Note", "Hello");
            Assert.Equal(saved.Name, options.Single().Name, "link search finds the note");
            Assert.Equal("note subtitle", options.Single().Subtitle, "the registered subtitle provider is used");
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    /// <summary>The administration home shows only to administrators; those with business roles may switch.</summary>
    [Test]
    public Task Admin_home_is_for_administrators()
    {
        static UserContext U(params string[] roles) => new("u1", "User One", Tenant, roles.ToHashSet(), new Dictionary<string, string>());

        Assert.True(AdminHomeMode.IsAdministratorOnly(U(UserContext.SystemManager)), "a System Manager only is an administrator only");
        Assert.True(AdminHomeMode.IsAdministratorOnly(U(UserContext.Administrator, "User")), "the member role does not count as a business role");
        Assert.True(!AdminHomeMode.IsAdministratorOnly(U(UserContext.SystemManager, "Manager")), "an administrator with a business role keeps the work home");
        Assert.True(!AdminHomeMode.IsAdministratorOnly(U("User")), "a user is not an administrator");
        return Task.CompletedTask;
    }

    /// <summary>
    /// The administration overview lists configuration problems of users, roles and API keys, reads every system signal
    /// without failing on the in-memory stores, and refuses non-administrators.
    /// </summary>
    [Test]
    public async Task Admin_overview_reports_configuration_problems()
    {
        var dir = Directory.CreateTempSubdirectory("frogframe-admin-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "Note.doctype.json"), """
            { "name": "Note", "version": 1, "title": "Note", "fields": [ { "name": "title", "type": "Data", "label": "Title" } ],
              "permissions": [ { "role": "User", "actions": ["read"], "scope": "all" } ] }
            """);
            var services = new ServiceCollection();
            services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddFrogFramework(o => o.LoadFrom(dir.FullName));
            services.AddFrogFrameworkIdentity();
            await using var sp = services.BuildServiceProvider();

            var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
            await sp.GetRequiredService<IRoleStore>().EnsureDefaultRolesAsync(Tenant);
            var users = sp.GetRequiredService<IUserAccountRepository>();
            async Task<UserAccount> User(string name, Action<UserAccount> setup)
            {
                var u = new UserAccount
                {
                    Id = $"usr-{name}", UserName = name, NormalizedUserName = name.ToUpperInvariant(), FullName = name, TenantId = Tenant,
                    Roles = ["User"], CreatedAt = now, LastLoginAt = now,
                };
                setup(u);
                await users.CreateAsync(u);
                return u;
            }
            await User("root", u => u.Roles = [UserContext.SystemManager]);                    // administrator without 2FA
            await User("locked", u => u.LockoutEnd = now.AddHours(1));
            await User("nobody", u => u.Roles = []);
            await User("ghost", u => u.Roles = ["User", "Ghost Role"]);
            await User("sleeper", u => u.LastLoginAt = now.AddDays(-120));
            var leaver = await User("leaver", u => u.IsActive = false);

            var keys = sp.GetRequiredService<IApiKeyStore>();
            await keys.SaveAsync(new ApiKey { Id = "k1", TenantId = Tenant, UserId = leaver.Id, Name = "orphan", CreatedAt = now, ExpiresAt = now.AddDays(60), LastUsedAt = now });
            await keys.SaveAsync(new ApiKey { Id = "k2", TenantId = Tenant, UserId = "usr-root", Name = "soon", CreatedAt = now, ExpiresAt = now.AddDays(3), LastUsedAt = now });

            var overviewSvc = sp.GetRequiredService<AdminOverviewService>();
            var admin = UserContext.System(Tenant);
            var overview = await overviewSvc.GetAsync(admin);
            var ids = overview.Findings.Select(f => f.Id).ToHashSet();
            foreach (var expected in new[]
                     {
                         "users.admins-without-2fa", "users.locked", "users.without-role", "users.unused",
                         "roles.unknown-assigned", "api-keys.orphaned", "api-keys.expiring",
                     })
                Assert.True(ids.Contains(expected), $"finding {expected} is reported (got: {string.Join(", ", ids)})");
            Assert.True(!ids.Contains("users.must-change-password"), "no false finding");
            Assert.Equal(AdminSeverity.Critical, overview.Findings[0].Severity, "critical findings come first");
            Assert.True(overview.Findings.Single(f => f.Id == "roles.unknown-assigned").Examples!.Contains("Ghost Role"), "the unknown role is named");
            Assert.True(overview.Health.Count > 0 && overview.Health.All(h => h.State != AdminHealthState.Unknown),
                "every system signal is readable: " + string.Join(", ", overview.Health.Select(h => $"{h.Id}={h.State}")));
            Assert.True(overview.Inventory.Any(i => i.Label == "Active users" && i.Value == "5 / 6"), "inventory counts active users (5 of 6)");
            Assert.True(ReferenceEquals(overview, await overviewSvc.GetAsync(admin)), "the overview is cached");

            var refused = false;
            try { await overviewSvc.GetAsync(new UserContext("u", "U", Tenant, new HashSet<string> { "User" }, new Dictionary<string, string>())); }
            catch (UnauthorizedAccessException) { refused = true; }
            Assert.True(refused, "non-administrators cannot read the overview");
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Phase 2 checks: workflow transitions nobody can perform, DocTypes without permission rules, menu items that open a
    /// missing DocType or allow unknown roles, and the recent-changes feed.
    /// </summary>
    [Test]
    public async Task Admin_overview_checks_metadata_workflows_and_menus()
    {
        var dir = Directory.CreateTempSubdirectory("frogframe-admin2-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "Memo.doctype.json"), """
            { "name": "Memo", "version": 1, "title": "Memo", "workflow": "MemoFlow",
              "fields": [ { "name": "title", "type": "Data", "label": "Title" } ],
              "permissions": [ { "role": "User", "actions": ["read", "create", "write"], "scope": "all" } ] }
            """);
            File.WriteAllText(Path.Combine(dir.FullName, "Secret.doctype.json"), """
            { "name": "Secret", "version": 1, "title": "Secret", "fields": [ { "name": "title", "type": "Data", "label": "Title" } ], "permissions": [] }
            """);
            File.WriteAllText(Path.Combine(dir.FullName, "MemoFlow.workflow.json"), """
            { "name": "MemoFlow", "docType": "Memo", "version": 1, "initialState": "Draft",
              "states": [ { "name": "Draft", "docStatus": 0 }, { "name": "Waiting", "docStatus": 1 }, { "name": "Approved", "docStatus": 1 } ],
              "transitions": [
                { "from": "Draft", "to": "Waiting", "action": "Submit", "allowedRoles": ["User"] },
                { "from": "Waiting", "to": "Approved", "action": "Approve", "allowedRoles": ["Manager"] } ] }
            """);

            var services = new ServiceCollection();
            services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddFrogFramework(o => o.LoadFrom(dir.FullName));
            services.AddFrogFrameworkIdentity();
            await using var sp = services.BuildServiceProvider();

            var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
            await sp.GetRequiredService<IRoleStore>().EnsureDefaultRolesAsync(Tenant);
            var nav = sp.GetRequiredService<INavigationMenuStore>();
            await nav.EnsureDefaultMenusAsync(Tenant);
            await nav.SaveAsync(new NavigationMenuItem { Id = "m-gone", TenantId = Tenant, Title = "Gone", Href = "app/Gone", CreatedAt = now, UpdatedAt = now });
            await nav.SaveAsync(new NavigationMenuItem { Id = "m-memo", TenantId = Tenant, Title = "Memo", Href = "app/Memo", AllowedRoles = ["Ghost Role"], CreatedAt = now, UpdatedAt = now });
            await sp.GetRequiredService<IUserAccountRepository>().CreateAsync(new UserAccount
            {
                Id = "usr-clerk", UserName = "clerk", NormalizedUserName = "CLERK", FullName = "Clerk", TenantId = Tenant,
                Roles = ["User"], CreatedAt = now, LastLoginAt = now,
            });

            var overview = await sp.GetRequiredService<AdminOverviewService>().GetAsync(UserContext.System(Tenant));
            AdminFinding Finding(string id) => overview.Findings.SingleOrDefault(f => f.Id == id)
                ?? throw new AssertionException($"finding {id} is reported (got: {string.Join(", ", overview.Findings.Select(f => f.Id))})");

            Assert.True(Finding("workflows.no-performer").Examples!.Single().StartsWith("Memo: Approve"), "only the Manager transition has no performer");
            Assert.True(Finding("metadata.no-permissions").Examples!.Contains("Secret"), "DocType without permissions is named");
            Assert.True(Finding("menus.missing-doctype").Examples!.Single().Contains("app/Gone"), "menu item to a missing DocType");
            Assert.True(Finding("menus.unknown-role").Examples!.Single().StartsWith("Memo"), "menu item allowed to an unknown role");
            Assert.True(overview.Findings.All(f => !f.Id.EndsWith(".failed")), "every check ran");
            Assert.True(overview.Changes.Any(c => c.Text == "User {0} created" && c.Args[0] == "clerk"), "recent changes list the new user");
            Assert.Equal("app/Gone", MenuAdminCheck.DocTypeOf("/app/Gone/new?x=1") is { } d ? "app/" + d : null, "href parsing");
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Phase 3: administrative changes are recorded with a summary of what changed, appear in "Recent changes" (replacing
    /// the entry derived from the creation date), and the daily summary notifies administrators once per change of content.
    /// </summary>
    [Test]
    public async Task Admin_audit_and_daily_summary()
    {
        Assert.Equal("+HR, −Finance", AdminAuditDiff.Roles(["Finance", "User"], ["User", "HR"]), "role diff");

        var dir = Directory.CreateTempSubdirectory("frogframe-admin3-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "Note.doctype.json"), """
            { "name": "Note", "version": 1, "title": "Note", "fields": [ { "name": "title", "type": "Data", "label": "Title" } ],
              "permissions": [ { "role": "User", "actions": ["read"], "scope": "all" } ] }
            """);
            var services = new ServiceCollection();
            services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddFrogFramework(o => o.LoadFrom(dir.FullName));
            services.AddFrogFrameworkIdentity();
            await using var sp = services.BuildServiceProvider();

            var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
            await sp.GetRequiredService<IRoleStore>().EnsureDefaultRolesAsync(Tenant);
            var users = sp.GetRequiredService<IUserAccountRepository>();
            var root = new UserAccount
            {
                Id = "usr-root", UserName = "root", NormalizedUserName = "ROOT", FullName = "Root Admin", TenantId = Tenant,
                Roles = [UserContext.SystemManager], CreatedAt = now, LastLoginAt = now, // no two-factor: a critical finding
            };
            await users.CreateAsync(root);
            var clerk = new UserAccount
            {
                Id = "usr-clerk", UserName = "clerk", NormalizedUserName = "CLERK", FullName = "Clerk", TenantId = Tenant,
                Roles = ["User"], CreatedAt = now, LastLoginAt = now,
            };
            await users.CreateAsync(clerk);

            var actor = new UserContext("usr-root", "Root Admin", Tenant, new HashSet<string> { UserContext.SystemManager }, new Dictionary<string, string>());
            var audit = sp.GetRequiredService<AdminAuditLog>();
            await audit.UserCreatedAsync(actor, clerk);
            var before = clerk.Clone();
            clerk.Roles = ["User", "Manager"];
            clerk.IsActive = false;
            await audit.UserChangedAsync(actor, before, clerk);
            await audit.UserChangedAsync(actor, clerk, clerk.Clone()); // nothing changed: not recorded

            var log = await sp.GetRequiredService<IAdminAuditStore>().ListAsync(Tenant);
            Assert.Equal(2, log.Count, "two changes recorded");
            Assert.Equal("roles: +Manager; deactivated", log[0].Detail, "the newest entry says what changed");
            Assert.Equal("Root Admin", log[0].ActorName, "who changed it");

            var overview = await sp.GetRequiredService<AdminOverviewService>().GetAsync(UserContext.System(Tenant), refresh: true);
            var created = overview.Changes.Where(c => c.Text == "User {0} created" && c.Args[0] == "clerk").ToList();
            Assert.Equal(1, created.Count, "the recorded creation replaces the one derived from the creation date");
            Assert.Equal("Root Admin", created[0].By, "the recorded creation names who did it");
            Assert.True(overview.Changes.Any(c => c.Text == "User {0} changed" && c.Detail == "roles: +Manager; deactivated"), "the change is listed with its detail");

            // Daily summary: the administrator without two-factor is critical, so administrators are notified once.
            var job = new AdminDigestJob();
            ScheduledJobContext Context() => new()
            {
                TenantId = Tenant, SystemUser = UserContext.System(Tenant), Docs = sp.GetRequiredService<DocumentService>(),
                Services = sp, ScheduledTime = now,
            };
            await job.ExecuteAsync(Context(), CancellationToken.None);
            var inbox = sp.GetRequiredService<INotificationStore>();
            var notes = inbox.ForUser(Tenant, "usr-root");
            Assert.Equal(1, notes.Count, "the administrator got the summary");
            Assert.True(notes[0].Subject.StartsWith("Administration:") && notes[0].Body.Contains("two-factor"), "the summary lists the problem: " + notes[0].Body);
            Assert.Equal(0, inbox.ForUser(Tenant, "usr-clerk").Count, "non-administrators get nothing");

            await job.ExecuteAsync(Context(), CancellationToken.None);
            Assert.Equal(1, inbox.ForUser(Tenant, "usr-root").Count, "an unchanged summary is not sent again");
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Inbox: notifications without mentions (those stay on /mentions), "mark all as read" leaves mentions alone, folder
    /// counts, and the reading pane of a document (or null when it no longer exists).
    /// </summary>
    [Test]
    public async Task Inbox_folders_and_reading_pane()
    {
        var dir = Directory.CreateTempSubdirectory("frogframe-inbox-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "Note.doctype.json"), """
            { "name": "Note", "version": 1, "title": "Note", "fields": [
                { "name": "title", "type": "Data", "label": "Title", "inListView": true },
                { "name": "topic", "type": "Data", "label": "Topic", "inListView": true } ],
              "permissions": [ { "role": "User", "actions": ["read"], "scope": "all" } ] }
            """);
            var services = new ServiceCollection();
            services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddFrogFramework(o => o.LoadFrom(dir.FullName));
            services.AddFrogFrameworkIdentity();
            await using var sp = services.BuildServiceProvider();

            var system = UserContext.System(Tenant);
            var note = await sp.GetRequiredService<DocumentService>().InsertAsync(system, "Note",
                new Dictionary<string, object?> { ["title"] = "Hello", ["topic"] = "Budget" });

            var user = new UserContext("usr-a", "Ana", Tenant, new HashSet<string> { "User" }, new Dictionary<string, string>());
            var store = sp.GetRequiredService<INotificationStore>();
            var at = DateTimeOffset.UtcNow;
            store.Add(new Notification(Guid.NewGuid(), Tenant, "usr-a", "Note approved", "Your note was approved.", "Note", note.Name, at));
            store.Add(new Notification(Guid.NewGuid(), Tenant, "usr-a", "Maintenance tonight", "No document.", null, null, at.AddMinutes(-5)));
            store.Add(new Notification(Guid.NewGuid(), Tenant, "usr-a", "Budi mentioned you in Note " + note.Name, "@usr-a look", "Note", note.Name, at.AddMinutes(-1)));

            var inbox = sp.GetRequiredService<InboxService>();
            var list = inbox.Notifications(user);
            Assert.Equal(2, list.Count, "mentions are not in the Inbox");
            Assert.Equal("Note approved", list[0].Subject, "newest first");

            var counts = await inbox.CountsAsync(user, approvals: 0);
            Assert.Equal(2, counts.UnreadNotifications, "two unread notifications");
            Assert.Equal(1, counts.UnreadMentions, "one unread mention, counted for the link to /mentions");

            Assert.Equal(2, inbox.MarkAllRead(user), "both notifications marked");
            counts = await inbox.CountsAsync(user, approvals: 0);
            Assert.Equal(0, counts.UnreadNotifications, "nothing unread in the Inbox");
            Assert.Equal(1, counts.UnreadMentions, "the mention keeps its own state");

            var detail = await inbox.DetailAsync(user, "Note", note.Name);
            Assert.True(detail is not null, "the reading pane loads the document");
            Assert.True(detail!.Fields.Any(f => f.Label == "Topic" && f.Value == "Budget"), "the summary lists the list-view fields");
            Assert.Equal(0, detail.Actions.Count, "no workflow, no actions");
            Assert.True(await inbox.DetailAsync(user, "Note", "NOTE-MISSING") is null, "a deleted document gives no reading pane");

            // Phase 2: archive, mark as unread, categories.
            Assert.True(inbox.SupportsArchive, "the in-memory store keeps the archive");
            var approved = inbox.Notifications(user).Single(n => n.Subject == "Note approved");
            Assert.Equal(NotificationCategories.Document, NotificationCategories.Of(approved), "a notification without a category but with a document");
            Assert.Equal(NotificationCategories.System, NotificationCategories.Of(inbox.Notifications(user).Single(n => n.DocType is null)), "without a document: system");
            Assert.Equal(1, inbox.SetRead(user, [approved], read: false), "marked unread");
            Assert.Equal(1, (await inbox.CountsAsync(user, 0)).UnreadNotifications, "counted as unread again");

            Assert.Equal(1, inbox.SetArchived(user, [approved], archived: true), "archived");
            Assert.Equal(1, inbox.Notifications(user).Count, "an archived notification leaves the Inbox");
            var inArchive = inbox.Archived(user);
            Assert.Equal(1, inArchive.Count, "and is in the archive");
            Assert.True(inArchive[0].Read, "archiving marks it read");
            Assert.Equal(0, (await inbox.CountsAsync(user, 0)).UnreadNotifications, "the archive is not counted as unread");
            Assert.Equal(0, inbox.SetArchived(user, inArchive, archived: true), "archiving again changes nothing");
            Assert.Equal(1, inbox.SetArchived(user, inArchive, archived: false), "moved back");
            Assert.Equal(2, inbox.Notifications(user).Count, "back in the Inbox");

            store.Add(new Notification(Guid.NewGuid(), Tenant, "usr-a", "Leave approved", "Approved.", "Note", note.Name, at, Category: "leave"));
            InboxCategories.Register("leave", "Leave", "plane");
            try
            {
                var leave = inbox.Notifications(user).Single(n => n.Subject == "Leave approved");
                Assert.Equal("leave", NotificationCategories.Of(leave), "an application's category is kept");
                Assert.Equal("plane", InboxCategories.Describe("leave").Icon, "and shown with its registered icon");
                Assert.True(InboxCategories.All.Any(c => c.Key == "leave"), "registered categories are listed");
            }
            finally
            {
                InboxCategories.ResetRegistrations();
            }
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Inbox phase 3: muted categories leave the unread counts, saved views are validated and limited, and an
    /// out-of-office period with a delegate shows the delegator to the delegate only while it is active.
    /// </summary>
    [Test]
    public async Task Inbox_settings_views_and_delegation()
    {
        var dir = Directory.CreateTempSubdirectory("frogframe-inbox3-");
        try
        {
            var services = new ServiceCollection();
            services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddFrogFramework(o => o.LoadFrom(dir.FullName));
            services.AddFrogFrameworkIdentity();
            await using var sp = services.BuildServiceProvider();

            var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
            var accounts = sp.GetRequiredService<IUserAccountRepository>();
            foreach (var (id, name, active) in new[] { ("usr-ana", "Ana", true), ("usr-budi", "Budi", true), ("usr-old", "Old", false) })
                await accounts.CreateAsync(new UserAccount
                {
                    Id = id, UserName = id, NormalizedUserName = id.ToUpperInvariant(), FullName = name, TenantId = Tenant,
                    Roles = ["User"], CreatedAt = now, IsActive = active,
                });
            UserContext Ctx(string id, string name) => new(id, name, Tenant, new HashSet<string> { "User" }, new Dictionary<string, string>());
            var ana = Ctx("usr-ana", "Ana");
            var budi = Ctx("usr-budi", "Budi");

            var inbox = sp.GetRequiredService<InboxService>();
            var prefs = inbox.Preferences;
            var store = sp.GetRequiredService<INotificationStore>();
            store.Add(new Notification(Guid.NewGuid(), Tenant, ana.Id, "Task assigned", "Do it.", null, null, now, Category: NotificationCategories.Assignment));
            store.Add(new Notification(Guid.NewGuid(), Tenant, ana.Id, "Export ready", "Done.", null, null, now, Category: NotificationCategories.System));

            // Muted categories leave the unread counts (also the cached badge).
            Assert.Equal(2, (await inbox.CountsAsync(ana, 0)).UnreadNotifications, "both unread");
            await prefs.SetMutedAsync(ana, NotificationCategories.System, muted: true);
            Assert.Equal(1, (await inbox.CountsAsync(ana, 0)).UnreadNotifications, "the muted category is not counted");
            Assert.Equal(1, inbox.UnreadBadges(ana).Notifications, "nor in the sidebar badge");
            Assert.Equal(2, inbox.Notifications(ana).Count, "muted notifications are kept");
            await prefs.SetMutedAsync(ana, NotificationCategories.System, muted: false);
            Assert.Equal(2, inbox.UnreadBadges(ana).Notifications, "unmuted again");

            // Saved views.
            await prefs.SaveViewAsync(ana, new InboxSavedView { Name = " Unread tasks ", Folder = "notifications", Category = "assignment", OnlyUnread = true });
            var settings = await prefs.GetAsync(ana);
            Assert.Equal("Unread tasks", settings.Views.Single().Name, "the name is trimmed");
            await prefs.SaveViewAsync(ana, new InboxSavedView { Name = "unread TASKS", Folder = "archive" });
            Assert.Equal(1, (await prefs.GetAsync(ana)).Views.Count, "a view with the same name is replaced");
            await Assert.ThrowsAsync<ArgumentException>(() => prefs.SaveViewAsync(ana, new InboxSavedView { Name = "x", Folder = "spam" }), "unknown folder");
            await Assert.ThrowsAsync<ArgumentException>(() => prefs.SaveViewAsync(ana, new InboxSavedView { Name = "  " }), "empty name");
            for (var i = 2; i <= InboxPreferences.MaxViews; i++)
                await prefs.SaveViewAsync(ana, new InboxSavedView { Name = $"View {i}" });
            await Assert.ThrowsAsync<InvalidOperationException>(() => prefs.SaveViewAsync(ana, new InboxSavedView { Name = "One too many" }), "limit");

            // Out of office and delegation.
            var today = prefs.Today;
            await Assert.ThrowsAsync<ArgumentException>(() => prefs.SetOutOfOfficeAsync(ana, new InboxOutOfOffice { From = today, Until = today.AddDays(-1) }), "end before start");
            await Assert.ThrowsAsync<ArgumentException>(() => prefs.SetOutOfOfficeAsync(ana, new InboxOutOfOffice { From = today, Until = today, DelegateId = ana.Id }), "not to oneself");
            await Assert.ThrowsAsync<ArgumentException>(() => prefs.SetOutOfOfficeAsync(ana, new InboxOutOfOffice { From = today, Until = today, DelegateId = "usr-old" }), "not to an inactive user");

            await prefs.SetOutOfOfficeAsync(ana, new InboxOutOfOffice { From = today, Until = today.AddDays(3), DelegateId = budi.Id, Message = "On leave" });
            var delegators = await prefs.DelegatorsAsync(budi);
            Assert.Equal(1, delegators.Count, "Budi looks after Ana's approvals");
            Assert.Equal("Ana", delegators[0].User.FullName, "the delegator");
            Assert.Equal(0, (await prefs.DelegatorsAsync(ana)).Count, "Ana delegated, she is not a delegate");
            Assert.Equal(1, (await inbox.DelegatedAsync(budi, [])).Count, "the delegated queue of Ana (empty here) is listed");

            await prefs.SetOutOfOfficeAsync(ana, new InboxOutOfOffice { From = today.AddDays(2), Until = today.AddDays(3), DelegateId = budi.Id });
            Assert.Equal(0, (await prefs.DelegatorsAsync(budi)).Count, "a future period is not active yet");

            await prefs.SetOutOfOfficeAsync(ana, null);
            Assert.Equal(0, (await prefs.DelegatorsAsync(budi)).Count, "turned off");
            Assert.True(await sp.GetRequiredService<Framework.Preferences.IUserPreferenceStore>()
                .GetAsync<List<string>>(Tenant, budi.Id, InboxPreferences.DelegatorsKey) is null, "the delegate's index is cleaned up");
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private sealed class NoteSubtitles : ILinkSubtitleProvider
    {
        public bool AppliesTo(string docType) => docType == "Note";

        public Task<IReadOnlyDictionary<string, string?>> GetSubtitlesAsync(
            string tenantId, IReadOnlyList<Dictionary<string, object?>> items, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string?>>(
                items.ToDictionary(i => (string)i["name"]!, _ => (string?)"note subtitle"));
    }
}
