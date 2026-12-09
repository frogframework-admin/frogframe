using System.Reflection;
using BlazorBlueprint.Components;
using Framework.AppHost.Components;
using Framework.Localization;
using Framework.Metadata;
using Framework.Notifications;
using Framework.Persistence.PostgreSql;
using Framework.Security;
using Framework.Web;
using Framework.Web.Identity;
using Framework.Web.Layout;
using Framework.Web.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Framework.AppHost;

/// <summary>
/// Options of a FrogFrame host: where the metadata is, which assemblies hold pages, and the application's own steps
/// (extra endpoints, per-tenant initialization, demo data). Everything else (persistence, identity, security headers,
/// migrations, seeding of menus and roles, ...) is the same for every host.
/// </summary>
public sealed class FrogFrameHostOptions
{
    /// <summary>Folder with *.doctype.json, *.workflow.json and *.translations.json. Default: <c>{ContentRoot}/Metadata</c>.</summary>
    public string? MetadataPath { get; set; }

    /// <summary>
    /// Assemblies with routable components (<c>@page</c>) besides Framework.Web, for example the application assembly.
    /// The entry assembly is added automatically.
    /// </summary>
    public List<Assembly> PageAssemblies { get; } = [];

    /// <summary>Endpoints of the application (for example a mobile API), mapped after the framework API.</summary>
    public List<Action<WebApplication>> Endpoints { get; } = [];

    /// <summary>Runs once during startup initialization, after menus and roles are seeded (diagnostics, application data).</summary>
    public List<Func<WebApplication, CancellationToken, Task>> StartupTasks { get; } = [];

    /// <summary>Demo data per tenant, run in demo mode after the demo accounts are seeded. Failures are logged, not fatal.</summary>
    public List<Func<IServiceProvider, string, CancellationToken, Task>> DemoSeeders { get; } = [];
}

/// <summary>Page assemblies of the host, read by the router (<see cref="FrogFrameRoutes"/>).</summary>
public sealed class FrogFramePageAssemblies(IReadOnlyList<Assembly> additional)
{
    /// <summary>Assemblies routed in addition to Framework.Web.</summary>
    public IReadOnlyList<Assembly> Additional { get; } = additional;
}

/// <summary>
/// Builds and runs a FrogFrame web application. A host's Program.cs is:
/// <code>
/// var builder = FrogFrameHost.CreateBuilder(args);
/// builder.AddFrogFrameHost(o => o.PageAssemblies.Add(typeof(Program).Assembly));
/// builder.Services.AddMyApplication();                 // hooks, reports, navigation, roles ...
/// var app = builder.Build();
/// return await app.RunFrogFrameAsync(args);
/// </code>
/// See docs/guides/framework-standalone.md.
/// </summary>
public static class FrogFrameHost
{
    /// <summary>
    /// <see cref="WebApplication.CreateBuilder(string[])"/> with the FrogFrame defaults: migration switches kept away
    /// from configuration, secrets read from files, static web assets of the Razor class libraries.
    /// </summary>
    public static WebApplicationBuilder CreateBuilder(string[] args)
    {
        // The migration switches are not configuration: keep them away from the command-line configuration source,
        // which would otherwise read the next argument as their value.
        var builder = WebApplication.CreateBuilder(args.Where(a => !MigrationCommand.Requested([a])).ToArray());
        // Secrets as files (Docker/Kubernetes secrets, Key Vault or Vault CSI mounts): one file per setting, named like the
        // environment variable (ConnectionStrings__FrogFrame, Bootstrap__AdminPassword, ...). Values override other sources.
        // Folder: Secrets:Directory, default /run/secrets; a missing folder is ignored. See docs/guides/secrets.md.
        builder.Configuration.AddKeyPerFile(
            builder.Configuration["Secrets:Directory"] is { Length: > 0 } secretsDir ? secretsDir : "/run/secrets", optional: true);
        // Static assets of the Razor class libraries (BlazorBlueprint, Framework.Web) are also served when running from
        // source outside Development.
        builder.WebHost.UseStaticWebAssets();
        return builder;
    }

    /// <summary>Registers the framework services of a host. Call it before the application's own registrations.</summary>
    public static FrogFrameHostOptions AddFrogFrameHost(this WebApplicationBuilder builder, Action<FrogFrameHostOptions>? configure = null)
    {
        var options = new FrogFrameHostOptions();
        configure?.Invoke(options);
        builder.Services.AddSingleton(options);

        var entry = Assembly.GetEntryAssembly();
        var pages = options.PageAssemblies
            .Append(entry)
            .OfType<Assembly>()
            .Where(a => a != typeof(DeskLayout).Assembly && a != typeof(FrogFrameHost).Assembly)
            .Distinct()
            .ToList();
        builder.Services.AddSingleton(new FrogFramePageAssemblies(pages));

        builder.Services.AddRazorComponents().AddInteractiveServerComponents();

        // UI: BlazorBlueprint (shadcn/ui components for Blazor) with Indonesian built-in texts.
        builder.Services.AddBlazorBlueprintComponents(configureLocalizer: BbIndonesian.Apply);

        // Metadata is loaded from the folder, compiled and validated at startup (fails fast when invalid).
        var metadataPath = options.MetadataPath ?? Path.Combine(builder.Environment.ContentRootPath, "Metadata");
        Directory.CreateDirectory(metadataPath);
        builder.Services.AddFrogFramework(o => o.LoadFrom(metadataPath));
        builder.Services.AddFrogFrameOpenTelemetry(builder.Configuration);

        // Storage: "InMemory" (default, data is lost on restart) or "PostgreSql" (durable).
        if (UsePostgres(builder.Configuration))
            // FrogFrame = application role (data operations). FrogFrameSchema (optional) = schema owner for migrations and
            // indexes; with this split the application role cannot alter or delete protected tables (deploy/sql/gl-roles.sql).
            builder.Services.AddFrogFrameworkPostgreSql(builder.Configuration.GetConnectionString("FrogFrame")
                ?? throw new InvalidOperationException("ConnectionStrings:FrogFrame is required when Persistence:Provider = PostgreSql"),
                builder.Configuration.GetConnectionString("FrogFrameSchema"));

        // File and attachment content: "Database" (default, bytea column) or "S3" (SeaweedFS/MinIO/Ceph/AWS S3, see
        // docs/guides/object-storage.md). Called AFTER the persistence provider because it wraps the registered file store.
        Framework.Storage.ObjectStorageSetup.AddFrogFrameObjectStorage(builder.Services, builder.Configuration);

        // Sign-in: ASP.NET Core Identity (cookie for browsers, bearer token for the API). Claims → UserContext.
        builder.Services.AddFrogFrameworkIdentity();
        // Optional single sign-on (Google / Microsoft Entra ID), enabled per provider by Authentication:* settings.
        // Two-factor authentication options: Security:TwoFactor. See docs/guides/two-factor-and-sso.md.
        builder.Services.AddFrogFrameworkSso(builder.Configuration);

        // Dashboard SQL: needs PostgreSQL + a read-only database user (deploy/sql/reporting-readonly-user.sql).
        if (UseReporting(builder.Configuration, out var readOnlyConnection))
            builder.Services.AddFrogFrameworkReporting(readOnlyConnection, o =>
            {
                o.ReadOnlyRole = builder.Configuration["Dashboard:ReadOnlyRole"] ?? "frogframe_ro";
                o.StatementTimeoutSeconds = builder.Configuration.GetValue("Dashboard:StatementTimeoutSeconds", 5);
                // Separate analytics instance (logical replica). Empty = the application database.
                o.AnalyticsConnectionString = builder.Configuration.GetConnectionString("FrogFrameAnalytics");
            });

        // Framework jobs.
        builder.Services.AddScheduledJob<NotificationRuleDateJob>();
        builder.Services.AddScheduledJob<Framework.Integrations.AutoRepeatJob>();
        builder.Services.AddScheduledJob<Framework.Scripting.ServerScriptScheduledJob>();
        builder.Services.AddScheduledJob<Framework.Communication.EmailAccountPollJob>();
        builder.Services.AddScheduledJob<Framework.Assignments.AssignmentReminderJob>();
        builder.Services.AddScheduledJob<Framework.Documents.TrashPurgeJob>();
        builder.Services.AddScheduledJob<Framework.Assistant.AiConversationRetentionJob>(); // assistant chats older than AI:RetentionDays
        builder.Services.AddScheduledJob<Framework.Web.AI.AiIndexBackfillJob>(); // re-queues documents opted in for assistant search
        builder.Services.AddScheduledJob<Framework.Web.Home.AdminDigestJob>(); // daily summary for administrators

        // Production HTTP hardening: forwarded headers & HSTS.
        builder.Services.AddFrogFrameHttpHardening(builder.Configuration);
        return options;
    }

    /// <summary>
    /// Runs the application: the migration step (<c>--migrate-only</c>, <c>--migration-status</c>) or the web server with
    /// the FrogFrame pipeline, database initialization and seeding. Returns the process exit code.
    /// </summary>
    public static async Task<int> RunFrogFrameAsync(this WebApplication app, string[] args)
    {
        var options = app.Services.GetService<FrogFrameHostOptions>() ?? new FrogFrameHostOptions();
        var usePostgres = UsePostgres(app.Configuration);
        var useReporting = UseReporting(app.Configuration, out _);

        // Refuse to start with an unsafe configuration (e.g. demo accounts with a known password outside Development),
        // before anything is migrated or seeded. See Framework.Hosting.DeploymentChecks.
        Framework.Hosting.DeploymentChecks.ThrowIfInvalid(app.Environment.IsDevelopment(), k => app.Configuration[k]);
        var demoMode = Framework.Hosting.DemoMode.Resolve(app.Environment.IsDevelopment(), k => app.Configuration[k]);

        // Migration step, separate from serving requests: "--migrate-only" applies pending migrations and exits,
        // "--migration-status" lists them (exit code 2 when some are pending). The web server is not started.
        // See docs/guides/database-migrations.md.
        if (MigrationCommand.Requested(args))
        {
            if (!usePostgres)
            {
                Console.Error.WriteLine("Migrations need Persistence:Provider=PostgreSql.");
                return 1;
            }
            try
            {
                var exitCode = await MigrationCommand.RunAsync(app.Services.GetRequiredService<SchemaMigrator>(), args, Console.Out);
                // Database:AppRole: create/update the restricted runtime role and grant it access to the (new) tables.
                if (exitCode == 0 && args.Contains(MigrationCommand.MigrateOnly))
                    await app.Services.EnsureFrogFrameworkAppRoleAsync(app.Configuration["Database:AppRole"], app.Configuration["Database:AppRolePassword"]);
                return exitCode;
            }
            catch (Exception ex)
            {
                app.Logger.LogCritical(ex, "Database migration failed.");
                return 1;
            }
        }
        // Database:MigrateOnStartup=false: a separate migrate step applies migrations; this instance waits for it.
        var migrateOnStartup = app.Configuration.GetValue("Database:MigrateOnStartup", true);

        // 1. Reverse proxy forwarded headers (Docker, Traefik, Nginx, ALB)
        app.UseForwardedHeaders();

        // 2. Exception handling & HSTS
        if (!app.Environment.IsDevelopment())
        {
            app.UseFrogFrameExceptionHandler();
            app.UseHsts();
        }
        else
        {
            app.UseDeveloperExceptionPage();
        }

        // 404 & HTTP status code handling: re-execute to Blazor error pages
        app.UseStatusCodePagesWithReExecute("/error/{0}");

        // 3. Global security headers (nosniff, SAMEORIGIN, CSP, Referrer, Permissions)
        app.UseFrogFrameSecurityHeaders();
        // 4. Startup gate: serves a clear English status page while PostgreSQL migrations/initialization are waiting on startup.
        app.UseFrogFrameStartupGate();

        app.UseAuthentication();
        app.UseFrogFrameTenantStatus(); // suspended tenants: sign out / 403 (see /platform/tenants)
        // UI language per user (Indonesian/English: cookie → saved preference → Localization:DefaultLanguage).
        // Number and date formats stay Indonesian; storage and the API use invariant formats (yyyy-MM-dd, decimal point).
        app.UseFrogFrameLocalization();
        app.UseAuthorization();
        app.UseFrogFrameTwoFactorRequirement(); // Security:TwoFactor:RequiredForRoles (no-op when empty)
        app.UseFrogFramePasswordChangeRequirement(); // MustChangePassword (redirects to /account/password?required=1)
        app.UseRateLimiter(); // tiered limits: sign-in and password reset per IP; API read/write/heavy per user or key (docs/guides/rate-limiting.md)
        app.UseAntiforgery();
        app.MapStaticAssets();

        // Health checks liveness & readiness
        app.MapFrogFrameHealthChecks();
        app.MapFrogFrameworkApi();
        app.MapFrogFrameworkSso(); // /account/external/{provider} + callback (only providers that are configured)
        foreach (var map in options.Endpoints) map(app);

        var pages = app.Services.GetRequiredService<FrogFramePageAssemblies>();
        app.MapRazorComponents<FrogFrameApp>()
           .AddInteractiveServerRenderMode()
           .AddAdditionalAssemblies([typeof(DeskLayout).Assembly, .. pages.Additional]);

        var startupReadiness = app.Services.GetRequiredService<Framework.Persistence.StartupReadiness>();
        var connectivity = app.Services.GetRequiredService<Framework.Web.Services.SystemConnectivityService>();

        if (usePostgres)
        {
            startupReadiness.BeginDatabaseStartup("Waiting for the database to be ready...");
            connectivity.ReportDatabaseStartingUp();
        }

        await app.StartAsync();

        if (usePostgres)
        {
            _ = Task.Run(async () =>
            {
                var ct = app.Lifetime.ApplicationStopping;
                try
                {
                    await InitializeDatabaseAndSeedAsync(app, options, usePostgres, useReporting, migrateOnStartup, demoMode, ct);
                    startupReadiness.ReportDatabaseReady();
                    connectivity.ReportDatabaseHealthy();
                    app.Logger.LogInformation("Database initialization complete; application is ready.");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    startupReadiness.ReportDatabaseFailed(ex.Message);
                    connectivity.ReportException(ex);
                    app.Logger.LogCritical(ex, "Database initialization failed during startup.");
                }
            });
        }
        else
        {
            await InitializeDatabaseAndSeedAsync(app, options, usePostgres, useReporting, migrateOnStartup, demoMode, app.Lifetime.ApplicationStopping);
            startupReadiness.ReportDatabaseReady();
            connectivity.ReportDatabaseHealthy();
        }

        await app.WaitForShutdownAsync();
        return Environment.ExitCode;
    }

    private static bool UsePostgres(IConfiguration configuration) =>
        string.Equals(configuration["Persistence:Provider"], "PostgreSql", StringComparison.OrdinalIgnoreCase);

    private static bool UseReporting(IConfiguration configuration, out string readOnlyConnection)
    {
        readOnlyConnection = configuration.GetConnectionString("FrogFrameReadOnly") ?? "";
        return UsePostgres(configuration) && !string.IsNullOrWhiteSpace(readOnlyConnection);
    }

    private static async Task InitializeDatabaseAndSeedAsync(WebApplication app, FrogFrameHostOptions options, bool usePostgres,
        bool useReporting, bool migrateOnStartup, Framework.Hosting.DemoMode.Settings demoMode, CancellationToken ct)
    {
        if (usePostgres)
        {
            if (migrateOnStartup)
            {
                await app.Services.MigrateFrogFrameworkDatabaseAsync(ct);
                await app.Services.EnsureFrogFrameworkAppRoleAsync(app.Configuration["Database:AppRole"], app.Configuration["Database:AppRolePassword"], ct);
            }
            else await app.Services.WaitForFrogFrameworkMigrationsAsync(
                TimeSpan.FromSeconds(app.Configuration.GetValue("Database:WaitForMigrationsSeconds", 600)), ct);
            // Database role segregation (docs/guides/database-roles.md): warn when requests run as a superuser or the table owner.
            try
            {
                var runtimeRole = await app.Services.InspectFrogFrameworkRuntimeRoleAsync(ct);
                if (!runtimeRole.IsSegregated)
                    app.Logger.Log(app.Environment.IsDevelopment() ? LogLevel.Information : LogLevel.Warning,
                        "The application connects to PostgreSQL as {Role} (superuser: {Super}, owns tables: {Owner}, can create objects: {Create}). " +
                        "Use a separate data-only role in production: see docs/guides/database-roles.md.",
                        runtimeRole.Role, runtimeRole.IsSuperuser, runtimeRole.OwnsSchemaTables, runtimeRole.CanCreateInSchema);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { app.Logger.LogWarning(ex, "Could not check the database role of the application"); }
            // Indexes from metadata are built in the background (CONCURRENTLY): startup does not wait for index builds on
            // large tables, and tables stay writable meanwhile. Updated automatically whenever metadata is published.
            _ = Task.Run(async () =>
            {
                try { await app.Services.SyncDocumentIndexesAsync(ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                catch (Exception ex) { app.Logger.LogError(ex, "Document index synchronization failed"); }
            }, ct);
        }
        // Reporting views are created from the active metadata (and refreshed automatically on every publish).
        if (useReporting)
        {
            await app.Services.SyncReportingSchemaAsync(ct);
            // Logs a warning when the read-only user is not ready. The application keeps running; dashboards show the message.
            _ = await app.Services.CheckReportingConnectionAsync(ct);
        }

        // Make sure the default menus and roles are seeded for the bootstrap tenant and the audited tenants.
        var auditTenants = app.Configuration.GetSection("Metadata:AuditTenants").Get<string[]>() ?? [];
        var tenantToSeed = app.Configuration["Bootstrap:TenantId"] ?? "acme";
        var allTenants = new HashSet<string>(auditTenants, StringComparer.OrdinalIgnoreCase) { tenantToSeed };
        try
        {
            // Tenants created at /platform/tenants (docs/guides/tenants.md).
            foreach (var t in await app.Services.GetRequiredService<Framework.Tenancy.ITenantStore>().ListAsync(ct))
                if (t.IsActive) allTenants.Add(t.Id);

            var navStore = app.Services.GetRequiredService<Framework.Navigation.INavigationMenuStore>();
            var roleStore = app.Services.GetRequiredService<IRoleStore>();
            foreach (var t in allTenants)
            {
                await navStore.EnsureDefaultMenusAsync(t, ct);
                await roleStore.EnsureDefaultRolesAsync(t, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            app.Logger.LogWarning(ex, "Initial seeding of navigation menus/roles failed");
        }

        // Application startup steps (e.g. the ERP warns about permissions that still name a role group).
        foreach (var task in options.StartupTasks)
            await task(app, ct);

        // Audit the metadata against the role and module masters of each monitored tenant (Metadata:AuditTenants).
        // Only logs; does not change metadata. Catches problems before they surface at the next publish.
        {
            var registry = app.Services.GetRequiredService<MetadataRegistry>();
            var catalog = app.Services.GetRequiredService<RoleCatalog>();
            foreach (var tenant in auditTenants)
            {
                foreach (var issue in registry.AuditAgainst(catalog.Scope(tenant)))
                    app.Logger.LogWarning("Metadata does not match the master data (tenant {Tenant}): {Source} › {Path}: {Message}",
                        tenant, issue.Source, issue.Path, issue.Message);
            }
        }

        // Initial account from the "Bootstrap" configuration (pilot / production).
        await BootstrapAdmin.EnsureAsync(app.Services, app.Configuration);

        // Demo users and sample data only in demo mode (always in Development; elsewhere only when explicitly allowed).
        if (demoMode.SeedData)
        {
            try
            {
                await Framework.Web.Services.DemoUsers.EnsureDemoUsersAsync(app.Services, demoMode.Password);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                app.Logger.LogWarning(ex, "Seeding the demo users failed");
            }
            foreach (var t in allTenants)
            {
                foreach (var seed in options.DemoSeeders)
                {
                    try
                    {
                        await seed(app.Services, t, ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        app.Logger.LogWarning(ex, "Seeding demo data failed for tenant {Tenant}", t);
                    }
                }
            }
        }
    }
}
