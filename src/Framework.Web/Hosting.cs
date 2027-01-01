using System.Net;
using System.Net.Sockets;
using Framework.Documents;
using Framework.Email;
using Framework.Hooks;
using Framework.Expressions;
using Framework.Files;
using Framework.Dashboards;
using Framework.Reports;
using Framework.Api;
using Framework.Imports;
using Framework.Integrations;
using Framework.Navigation;
using Framework.Notifications;
using Framework.Observability;
using Framework.Presence;
using Framework.Preferences;
using Framework.Web.Integrations;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using Framework.Jobs;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Framework.Validation;
using Framework.Web.Printing;
using Framework.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Microsoft.Extensions.Configuration;

namespace Framework.Web;



internal sealed class DocumentHookLogger(ILogger<DocumentHookLogger> logger) : IDocHookLogger
{
    public void LogHookFailure(Exception exception, Type hookType, string docType, DocHookStage stage) =>
        logger.LogError(exception, "Document hook {HookName} failed for DocType {DocType} at stage {Stage}", hookType.FullName, docType, stage);
}

internal sealed class WebSchedulerLogger(ILogger<WebSchedulerLogger> logger) : ISchedulerLogger
{
    public void LogJobStarting(string jobName, string tenantId, DateTimeOffset scheduledTime) =>
        logger.LogInformation("Executing scheduled job {JobName} for tenant {TenantId} at {ScheduledTime}", jobName, tenantId, scheduledTime);

    public void LogJobCompleted(string jobName, string tenantId) =>
        logger.LogInformation("Completed scheduled job {JobName} for tenant {TenantId}", jobName, tenantId);

    public void LogJobFailed(Exception exception, string jobName, string tenantId) =>
        logger.LogError(exception, "Scheduled job {JobName} failed for tenant {TenantId}", jobName, tenantId);

    public void LogLockFailed(Exception exception, string jobName, string tenantId) =>
        logger.LogWarning(exception, "Failed to acquire lock for scheduled job {JobName} on tenant {TenantId}", jobName, tenantId);
}

/// <summary>User aktif pada scope (request API atau sirkuit Blazor).</summary>
public sealed class CurrentUser
{
    // Diisi dari klaim login (AuthenticationState) oleh komponen Routes; lihat ClaimsUserMapper.
    public UserContext? User { get; private set; }
    public string? ActiveModuleId { get; private set; }
    public event Action? Changed;
    public event Action? ModuleChanged;
    public event Action? ShortcutsChanged;
    public UserContext Required => User ?? throw new PermissionDeniedException("Not authenticated.");
    public void Set(UserContext? user) { User = user; Changed?.Invoke(); }
    public void NotifyShortcutsChanged() => ShortcutsChanged?.Invoke();
    public void SetActiveModule(string? moduleId)
    {
        if (ActiveModuleId == moduleId) return;
        ActiveModuleId = moduleId;
        ModuleChanged?.Invoke();
    }
}


/// <summary>Item menu tambahan di sidebar (mis. halaman Struktur Organisasi di grup HR).</summary>
/// <param name="Group">Nama grup menu; sama dengan Module DocType agar tampil di grup yang sama.</param>
/// <param name="RequiresReadOf">Opsional: hanya tampil bila pengguna boleh membaca DocType ini.</param>
public sealed record DeskMenuItem(string Group, string Title, string Href, string Icon = "file-text", string? RequiresReadOf = null, int Order = 100);

public sealed class FrogFrameworkOptions
{
    public List<DocTypeDef> DocTypes { get; } = [];
    public List<WorkflowDef> Workflows { get; } = [];
    /// <summary>Application dictionaries (*.translations.json); they win over the framework dictionaries.</summary>
    public List<Framework.Localization.TranslationFile> Translations { get; } = [];

    /// <summary>Memuat *.doctype.json, *.workflow.json dan *.translations.json dari folder.</summary>
    public FrogFrameworkOptions LoadFrom(string directory)
    {
        foreach (var f in Directory.GetFiles(directory, "*.doctype.json").Order())
            DocTypes.Add(MetadataJson.ParseDocType(File.ReadAllText(f)));
        foreach (var f in Directory.GetFiles(directory, "*.workflow.json").Order())
            Workflows.Add(MetadataJson.ParseWorkflow(File.ReadAllText(f)));
        foreach (var f in Directory.GetFiles(directory, "*.translations.json").Order())
            Translations.Add(Framework.Localization.TranslationFile.Parse(File.ReadAllText(f), Path.GetFileName(f)));
        return this;
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFrogFramework(this IServiceCollection services, Action<FrogFrameworkOptions> configure)
    {
        var options = new FrogFrameworkOptions();
        configure(options);

        services.TryAddSingleton(TimeProvider.System);
        foreach (var t in FieldTypeRegistry.BuiltIns()) services.AddSingleton(t);
        // Password fields are encrypted with ASP.NET Data Protection (keys persisted by the host, e.g. PostgresDataProtection).
        // AddDataProtection uses TryAdd, so a host that configures key persistence later keeps its settings.
        Microsoft.Extensions.DependencyInjection.DataProtectionServiceCollectionExtensions.AddDataProtection(services);
        services.AddSingleton<IFieldType>(sp => new PasswordFieldType(new DocumentPasswordProtector(
            sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>())));
        services.AddSingleton<IFieldTypeRegistry>(sp => new FieldTypeRegistry(sp.GetServices<IFieldType>()));
        services.AddSingleton(_ => FunctionRegistry.CreateDefault());
        services.AddSingleton<ExpressionEvaluator>();
        services.AddSingleton<MetadataCompiler>();
        services.AddSingleton(sp => new MetadataRegistry(sp.GetRequiredService<MetadataCompiler>(), options.DocTypes, options.Workflows,
            sp.GetRequiredService<TimeProvider>(), sp.GetService<IMetadataVersionStore>()));
        services.AddSingleton<IMetadataProvider>(sp => sp.GetRequiredService<MetadataRegistry>());

        // Penyimpanan default in-memory. TryAdd → provider lain (mis. AddFrogFrameworkPostgreSql) bisa menggantinya
        // tanpa bergantung urutan pemanggilan.
        services.TryAddSingleton<InMemoryDocumentStore>();
        services.TryAddSingleton<IDocumentStore>(sp => sp.GetRequiredService<InMemoryDocumentStore>());
        services.TryAddSingleton<IOutboxStore>(sp => sp.GetRequiredService<InMemoryDocumentStore>());
        services.TryAddSingleton<IDatabaseHealthCheck>(sp => sp.GetRequiredService<InMemoryDocumentStore>());
        services.TryAddSingleton<INotificationStore, InMemoryNotificationStore>();
        services.TryAddSingleton<NotificationLiveFeed>();
        services.TryAddSingleton<INotificationLiveFeed>(sp => sp.GetRequiredService<NotificationLiveFeed>());
        services.TryAddSingleton<OutboxWakeSignal>();
        services.AddSignalR();
        services.AddHostedService<Framework.Web.Notifications.SignalRNotificationBridge>();
        services.TryAddSingleton<IFileStore, InMemoryFileStore>();
        services.TryAddSingleton<IAttachmentStore, InMemoryAttachmentStore>();
        services.AddSingleton<AttachmentService>();
        // Access-checked reads of field files and attachments for downloads and the preview dialog.
        services.TryAddSingleton<Framework.Web.Services.FileAccessService>();
        services.TryAddSingleton<IDocumentPresenceService, DocumentPresenceService>();
        services.TryAddSingleton<INotificationRuleStore, InMemoryNotificationRuleStore>();
        services.AddSingleton<NotificationRuleEngine>();
        services.AddSingleton<IEventHandler, NotificationRuleEventHandler>();
        services.AddSingleton<IEventHandler, Framework.Documents.CommentMentionNotifier>();
        services.TryAddSingleton<Framework.Assignments.IAssignmentStore, Framework.Assignments.InMemoryAssignmentStore>();
        services.TryAddSingleton(sp => new Framework.Assignments.AssignmentNotificationOptions(
            sp.GetService<IConfiguration>()?.GetValue("Assignments:SendEmail", false) ?? false));
        services.AddSingleton<Framework.Assignments.AssignmentService>();
        services.AddSingleton<IEventHandler, Framework.Assignments.AssignmentNotifier>();
        services.AddSingleton<IEventHandler, Framework.Assignments.AssignmentDocumentCleanupHandler>();
        // Row sharing (frogframe_doc_shares): per-document read / write / share grants from the form.
        services.TryAddSingleton<Framework.Sharing.IDocShareStore, Framework.Sharing.InMemoryDocShareStore>();
        services.AddSingleton<Framework.Sharing.DocShareService>();
        // Tags, bookmarks, follow (followers are notified of changes by DocFollowNotifier).
        services.TryAddSingleton<Framework.Social.IDocSocialStore, Framework.Social.InMemoryDocSocialStore>();
        services.AddSingleton<Framework.Social.DocSocialService>();
        services.AddSingleton<IEventHandler, Framework.Social.DocFollowNotifier>();
        services.AddSingleton<IEventHandler, Framework.Sharing.DocShareCleanupHandler>();
        // Trash: documents stay restorable for Trash:RetentionDays (default 30, 0 = keep) before TrashPurgeJob deletes them.
        services.TryAddSingleton(sp => new Framework.Documents.TrashRetentionOptions
        {
            RetentionDays = sp.GetService<IConfiguration>()?.GetValue("Trash:RetentionDays", 30) ?? 30
        });
        // Ad-hoc report builder (/reports/builder): saved reports in frogframe_adhoc_reports.
        services.TryAddSingleton<Framework.Reports.IAdHocReportStore, Framework.Reports.InMemoryAdHocReportStore>();
        services.AddSingleton<Framework.Reports.AdHocReportService>();
        // Print designer (/admin/print-designs): letterheads and print formats in frogframe_print_designs.
        services.TryAddSingleton<Framework.Printing.IPrintDesignStore, Framework.Printing.InMemoryPrintDesignStore>();
        services.AddSingleton<Framework.Printing.PrintDesignService>();
        services.TryAddSingleton<IUserPreferenceStore, InMemoryUserPreferenceStore>();
        // Multi-bahasa (Indonesia/Inggris): kamus framework + aplikasi + terjemahan per tenant.
        Framework.Localization.LocalizationSetup.AddFrogFrameLocalization(services, options.Translations);

        // Email outgoing: SMTP jika dikonfigurasi, InMemory untuk dev/test
        services.TryAddSingleton<IEmailSender>(sp =>
        {
            var cfg = sp.GetService<IConfiguration>();
            var smtpHost = cfg?["Email:SmtpHost"];
            if (cfg is not null && !string.IsNullOrWhiteSpace(smtpHost))
            {
                var opts = new SmtpEmailOptions
                {
                    Host = smtpHost,
                    Port = cfg.GetValue("Email:SmtpPort", 25),
                    EnableSsl = cfg.GetValue("Email:EnableSsl", false),
                    UserName = cfg["Email:SmtpUser"],
                    Password = cfg["Email:SmtpPassword"],
                    FromAddress = cfg["Email:FromAddress"] ?? "noreply@frogframe.local",
                    FromDisplayName = cfg["Email:FromDisplayName"] ?? "FrogFrame"
                };
                return new SmtpEmailSender(opts);
            }
            return new InMemoryEmailSender();
        });
        services.TryAddSingleton<IEmailQueue, OutboxEmailQueue>();
        services.AddSingleton<IEventHandler, OutboxEmailHandler>();
        // Dashboard SQL: default tidak tersedia (butuh PostgreSQL + koneksi read-only; lihat AddFrogFrameworkReporting).
        services.TryAddSingleton<IWidgetStore, InMemoryWidgetStore>();
        services.TryAddSingleton<IReportingQueryExecutor, UnavailableReportingExecutor>();
        // Template laporan Excel/Word: memakai eksekutor read-only yang sama dengan dashboard.
        services.TryAddSingleton<IReportTemplateStore, InMemoryReportTemplateStore>();
        // API integrasi: kunci API + method kustom + batas laju per kunci/pengguna.
        services.TryAddSingleton<IApiKeyStore, InMemoryApiKeyStore>();
        services.AddSingleton<ApiKeyService>();
        // Public URL for email links (password reset). Sourced from App:PublicBaseUrl, not the Host header.
        services.TryAddSingleton(sp => new PublicUrlResolver(
            sp.GetService<IConfiguration>()?[PublicUrlOptions.ConfigKey],
            allowRequestFallback: sp.GetService<IHostEnvironment>()?.IsDevelopment() ?? false));
        // Automation identity & secret protection (Phase 3 foundations).
        services.TryAddSingleton<IUserAccountRepository, InMemoryUserAccountRepository>();
        services.TryAddSingleton<IAutomationIdentity, AutomationIdentity>();
        services.TryAddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        services.AddSingleton<ApiMethodRegistry>();
        services.TryAddSingleton<IQueryApiStore, InMemoryQueryApiStore>();
        services.AddSingleton<QueryApiService>();
        // Impor Excel/CSV ke DocType (lewat DocumentService yang sama dengan form).
        services.TryAddSingleton<IImportLogStore, InMemoryImportLogStore>();
        // Navigasi menu sidebar dinamis.
        services.TryAddSingleton<INavigationMenuStore, InMemoryNavigationMenuStore>();
        // Master roles pengguna.
        services.TryAddSingleton<IRoleStore, InMemoryRoleStore>();
        // Add-ons: packages of DocTypes, workflows, scripts, reports and menus, switched on per tenant (docs/guides/add-ons.md).
        // Registered before the workers below: which DocTypes are open for which tenant must be known before anything runs.
        Framework.Web.Addons.AddonServiceCollectionExtensions.AddFrogFrameworkAddons(services);
        services.AddSingleton<RoleCatalog>(); // satu sumber nama role (master) untuk editor, publish, dan akun
        // Multi-node: tanpa PostgreSQL hanya satu node (sinyal tidak dikirim). Lihat docs/guides/multi-node.md.
        services.TryAddSingleton<Framework.Cluster.IClusterBus, Framework.Cluster.LocalClusterBus>();
        services.AddHostedService(sp => new Framework.Cluster.ClusterSync(
            sp.GetRequiredService<Framework.Cluster.IClusterBus>(),
            sp.GetRequiredService<MetadataRegistry>(),
            () => new MetadataRegistry(sp.GetRequiredService<MetadataCompiler>(), options.DocTypes, options.Workflows,
                sp.GetRequiredService<TimeProvider>(), sp.GetService<IMetadataVersionStore>()),
            sp.GetRequiredService<RoleCatalog>(),
            sp.GetRequiredService<IRoleStore>(),
            sp.GetRequiredService<INavigationMenuStore>(),
            sp.GetService<IDocumentPresenceService>() as DocumentPresenceService,
            sp.GetRequiredService<ILogger<Framework.Cluster.ClusterSync>>(),
            sp.GetService<NotificationLiveFeed>()));
        services.AddSingleton(sp =>
        {
            var cfg = sp.GetService<IConfiguration>();
            return new ImportLimits
            {
                MaxRows = cfg?.GetValue("Import:MaxRows", 10_000) ?? 10_000,
                MaxFileBytes = (cfg?.GetValue("Import:MaxFileMb", 10) ?? 10) * 1024L * 1024L,
            };
        });
        services.AddSingleton<DataImportService>();
        // Background tasks (long imports, bulk actions): queued by users, run by BackgroundTaskWorker, followed on /jobs.
        services.TryAddSingleton<Framework.Tasks.IBackgroundTaskStore, Framework.Tasks.InMemoryBackgroundTaskStore>();
        services.AddSingleton<Framework.Tasks.BackgroundTaskSignal>();
        services.AddSingleton<Framework.Tasks.BackgroundTaskService>();
        services.AddSingleton<Framework.Tasks.BackgroundTaskRunner>();
        services.AddSingleton<Framework.Tasks.IBackgroundTaskHandler, Framework.Tasks.DataImportTaskHandler>();
        services.AddSingleton<Framework.Tasks.IBackgroundTaskHandler, Framework.Tasks.BulkActionTaskHandler>();
        services.AddHostedService<BackgroundTaskWorker>();
        services.AddRateLimiter(o =>
        {
            // Tiers (see RateLimitTiers and docs/guides/rate-limiting.md): sign-in and password reset per client IP for
            // the whole app; API reads, writes and heavy queries per user or API key, each with its own budget.
            o.GlobalLimiter = RateLimitTiers.CreateGlobalLimiter();
            o.AddPolicy(ApiRateLimit, RateLimitTiers.ApiPolicy);
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (ctx, ct) =>
            {
                var http = ctx.HttpContext;
                var retry = ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var after) ? (int)Math.Ceiling(after.TotalSeconds) : 60;
                http.Response.Headers.RetryAfter = Math.Max(1, retry).ToString(System.Globalization.CultureInfo.InvariantCulture);
                var tier = RateLimitTiers.Classify(http, http.RequestServices.GetService<IConfiguration>()).Tier;
                http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("Framework.Web.RateLimiting")
                    .LogWarning("Rate limit ({Tier}) exceeded for {Path} from {Ip}", tier, http.Request.Path, http.Connection.RemoteIpAddress);
                if (http.Request.Path.StartsWithSegments("/api"))
                    await http.Response.WriteAsJsonAsync(new { title = "Too many requests", detail = $"The per-minute limit for {tier.ToString().ToLowerInvariant()} requests was exceeded. Try again in {retry} seconds.", status = 429, tier = tier.ToString().ToLowerInvariant() }, ct);
                else
                {
                    http.Response.ContentType = "text/plain; charset=utf-8";
                    await http.Response.WriteAsync($"Too many attempts from your network. Please wait {retry} seconds and try again.", ct);
                }
            };
        });
        services.AddSingleton<ReportDownloads>();
        services.AddSingleton(sp =>
        {
            var cfg = sp.GetService<IConfiguration>();
            return new ReportTemplateService(sp.GetRequiredService<IReportTemplateStore>(), sp.GetRequiredService<IReportingQueryExecutor>(), sp.GetRequiredService<TimeProvider>(),
                new ReportLimits
                {
                    MaxRowsExcel = cfg?.GetValue("Reports:MaxRowsExcel", 50_000) ?? 50_000,
                    MaxRowsWord = cfg?.GetValue("Reports:MaxRowsWord", 5_000) ?? 5_000,
                    StatementTimeout = TimeSpan.FromSeconds(cfg?.GetValue("Reports:StatementTimeoutSeconds", 30) ?? 30),
                });
        });
        services.AddSingleton(sp =>
        {
            var cfg = sp.GetService<IConfiguration>();
            return new DashboardService(sp.GetRequiredService<IWidgetStore>(), sp.GetRequiredService<IReportingQueryExecutor>(),
                sp.GetRequiredService<TimeProvider>(), cfg?.GetValue("Dashboard:PreviewLimit", 100) ?? 100, cfg?.GetValue("Dashboard:WidgetRowLimit", 1000) ?? 1000);
        });
        services.AddSingleton<FileService>();

        services.AddSingleton<IPermissionService, PermissionService>();
        services.AddSingleton<DocumentEvaluator>();
        services.AddSingleton<IValidatorRegistry>(sp => new ValidatorRegistry(sp.GetServices<IFieldValidator>()));
        services.AddSingleton<ValidationEngine>();
        services.AddSingleton<WorkflowEngine>();
        services.AddSingleton<DocumentApprovalService>();
        services.AddSingleton<IDocumentHandlerRegistry>(sp => new DocumentHandlerRegistry(sp.GetServices<IDocumentHandler>()));
        services.TryAddSingleton<IDocHookLogger, DocumentHookLogger>();
        services.AddSingleton<HookRunner>();
        services.AddSingleton<DocumentService>();
        // Home page (/): panels and "Create new" shortcuts registered by applications, plus the approval queue and KPIs.
        // Tenant registry: status (suspend) and settings per tenant, managed at /platform/tenants.
        Framework.Web.Tenancy.TenancyServiceCollectionExtensions.AddFrogFrameworkTenancy(services);
        services.AddSingleton<Framework.Web.Home.HomeRegistry>();
        services.AddSingleton<Framework.Web.Home.HomeFeed>();
        services.AddSingleton<Framework.Web.Inbox.InboxPreferences>();
        services.TryAddSingleton<Framework.Web.Inbox.IInboxSenderResolver, Framework.Web.Inbox.DefaultInboxSenderResolver>();
        services.AddSingleton<Framework.Web.Inbox.InboxService>();
        // Administrator's home page: system signals, configuration checks (IAdminCheck), configuration counts.
        Framework.Web.Home.AdminHomeServiceCollectionExtensions.AddFrogFrameAdminHome(services);
        services.AddSingleton<OutboxProcessor>();
        services.AddSingleton<ReportService>();
        services.AddHostedService<OutboxWorker>();
        // Company document search (plan Rev. 3, M5): opted-in DocTypes (metadata ai.index) -> queue -> full-text index.
        // In memory unless a database store replaces it. The handler only writes queue rows; the worker reads and indexes.
        services.TryAddSingleton<Framework.Assistant.IAiKnowledgeStore>(sp => new Framework.Assistant.InMemoryAiKnowledgeStore(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IEventHandler, Framework.Web.AI.AiIndexEventHandler>();
        services.AddSingleton<Framework.Web.AI.AiIndexer>();
        services.AddHostedService<Framework.Web.AI.AiIndexWorker>();
        // Semantic search (plan M7): idle unless AI:RagEnabled, AI:EmbeddingDeployment and pgvector are all in place.
        services.AddSingleton<Framework.Web.AI.AiEmbeddingIndexer>();
        services.AddHostedService<Framework.Web.AI.AiEmbeddingWorker>();
        services.AddHostedService<FileOrphanWorker>(); // pembersihan file yang tidak pernah ditautkan

        // Outbound Webhooks (Phase 3 Workstream A)
        services.TryAddSingleton<IWebhookStore, InMemoryWebhookStore>();
        services.AddSingleton(sp => new WebhookService(
            sp.GetRequiredService<IWebhookStore>(),
            sp.GetRequiredService<IMetadataProvider>(),
            sp.GetRequiredService<FunctionRegistry>(),
            sp.GetRequiredService<ISecretProtector>(),
            isDevelopment: sp.GetService<IHostEnvironment>()?.IsDevelopment() ?? false,
            allowedPrivateHosts: sp.GetService<IConfiguration>()?.GetSection("Webhooks:AllowedPrivateHosts").Get<string[]>()));
        services.AddSingleton<WebhookEventHandler>();
        services.AddSingleton<IEventHandler>(sp => sp.GetRequiredService<WebhookEventHandler>());
        services.AddSingleton<WebhookDispatcher>();
        services.AddHostedService<WebhookDeliveryWorker>();

        // Auto Repeat (Phase 3 Workstream B)
        services.TryAddSingleton<IAutoRepeatStore, InMemoryAutoRepeatStore>();
        services.AddSingleton<AutoRepeatService>();

        // Server Scripting (Phase 3 Workstream C)
        services.TryAddSingleton<Framework.Scripting.IServerScriptStore, Framework.Scripting.InMemoryServerScriptStore>();
        services.TryAddSingleton<Framework.Scripting.IScriptingSwitch>(sp => new ConfigurationScriptingSwitch(
            sp.GetService<IConfiguration>(), sp.GetService<IHostEnvironment>()));
        services.AddSingleton<Framework.Scripting.ServerScriptExecutionService>();
        services.AddSingleton<Framework.Hooks.IServerScriptHookRunner, Framework.Scripting.ServerScriptHookRunner>();

        // AI designer & assistant knowledge base on Microsoft Agent Framework + Azure OpenAI. Off unless AI:Enabled.
        services.TryAddSingleton(_ => new Framework.Web.AI.AiKnowledgeIndex());
        services.TryAddSingleton(_ => new Framework.Web.AI.AiErrorCatalog());
        // Role-scoped knowledge (plan Rev. 3, M1): live DocType catalog + build-time business logic vault (rules/logic-vault.json).
        services.TryAddSingleton(_ => new Framework.Web.AI.AiLogicVault());
        services.TryAddSingleton(sp => new Framework.Web.AI.AiDocTypeCatalog(
            sp.GetRequiredService<MetadataRegistry>(),
            sp.GetRequiredService<IPermissionService>(),
            sp.GetService<Framework.Web.AI.AiKnowledgeIndex>()));
        services.TryAddSingleton<Framework.Web.AI.IAiSwitch>(sp => new Framework.Web.AI.ConfigurationAiSwitch(sp.GetService<IConfiguration>()));
        services.TryAddSingleton<Framework.Web.AI.IAiChatClientProvider>(sp => new Framework.Web.AI.AzureOpenAiChatClientProvider(
            sp.GetService<IConfiguration>(), sp.GetRequiredService<Framework.Web.AI.IAiSwitch>(), sp.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()));
        services.TryAddSingleton<Framework.Web.AI.AiRequestRateLimiter>();
        // Human-in-the-loop writes (plan Rev. 3, M2): policy, pending proposals, click-only executor, daily token quota.
        services.TryAddSingleton<Framework.Web.AI.AiQuotaService>(sp => new Framework.Web.AI.AiQuotaService(
            sp.GetRequiredService<TimeProvider>(), sp.GetService<IConfiguration>()));
        services.TryAddSingleton<Framework.Web.AI.AiWritePolicy>();
        // Saved chats (plan Rev. 3, M4): in memory unless a database store replaces it; retention is AI:RetentionDays.
        services.TryAddSingleton<Framework.Assistant.IAiConversationStore>(sp => new Framework.Assistant.InMemoryAiConversationStore(sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(sp => new Framework.Assistant.AiConversationRetentionOptions
        {
            RetentionDays = Framework.Web.AI.AiOptions.From(sp.GetService<IConfiguration>()).RetentionDays,
        });
        services.TryAddSingleton<Framework.Web.AI.AiProposalStore>();
        // Bulk import and chat file staging (plan Rev. 3, M3): uploads and generated files live in server memory for 2 hours.
        services.TryAddSingleton<Framework.Web.AI.IChatFileStagingStore>(sp => new Framework.Web.AI.ChatFileStagingStore(
            sp.GetRequiredService<TimeProvider>(), sp.GetService<Framework.Imports.ImportLimits>()));
        services.TryAddSingleton<Framework.Web.AI.AiProposalExecutor>();
        services.TryAddScoped<Framework.Web.AI.AiProposalSink>();
        services.AddSingleton(sp => new Framework.Web.AI.AiAssistantService(
            sp.GetRequiredService<Framework.Web.AI.IAiChatClientProvider>(),
            sp.GetRequiredService<Framework.Web.AI.IAiSwitch>(),
            sp.GetService<IConfiguration>(),
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<Framework.Web.AI.AiRequestRateLimiter>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<Framework.Web.AI.AiAssistantService>>(),
            sp.GetRequiredService<Framework.Web.AI.AiQuotaService>(),
            sp.GetService<Framework.Assistant.IAiConversationStore>()));
        services.AddSingleton<Framework.Web.AI.AiDraftValidator>();
        services.AddSingleton(sp => new Framework.Web.AI.AiDesignerService(
            sp.GetRequiredService<Framework.Web.AI.IAiChatClientProvider>(),
            sp.GetRequiredService<Framework.Web.AI.IAiSwitch>(),
            sp.GetService<IConfiguration>(),
            sp.GetRequiredService<MetadataRegistry>(),
            sp.GetRequiredService<RoleCatalog>(),
            sp.GetRequiredService<IFieldTypeRegistry>(),
            sp.GetRequiredService<Framework.Web.AI.AiDraftValidator>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<Framework.Web.AI.AiDesignerService>>(),
            sp.GetRequiredService<Framework.Web.AI.AiRequestRateLimiter>()));

        // Inbound Email & Communication (Phase 3 Workstream D)
        services.TryAddSingleton<Framework.Communication.IEmailAccountStore, Framework.Communication.InMemoryEmailAccountStore>();
        services.TryAddSingleton<Framework.Communication.ICommunicationStore, Framework.Communication.InMemoryCommunicationStore>();
        services.AddSingleton<Framework.Communication.CommunicationService>();
        services.TryAddSingleton<Framework.Communication.IMailboxReader, Framework.Communication.MailKitMailboxReader>();
        services.AddSingleton<Framework.Communication.InboundEmailProcessor>();

        services.AddHttpClient(WebhookDispatcher.HttpClientName, (sp, client) =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
        }).ConfigurePrimaryHttpMessageHandler(sp =>
        {
            var config = sp.GetService<IConfiguration>();
            var allowedHosts = config?.GetSection("Webhooks:AllowedPrivateHosts").Get<string[]>() ?? [];
            return new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                ConnectCallback = async (context, token) =>
                {
                    var host = context.DnsEndPoint.Host;
                    var port = context.DnsEndPoint.Port;
                    var addresses = await Dns.GetHostAddressesAsync(host, token);
                    if (!allowedHosts.Contains(host, StringComparer.OrdinalIgnoreCase))
                    {
                        foreach (var ip in addresses)
                        {
                            if (WebhookUrlValidator.IsPrivateOrLoopback(ip))
                                throw new InvalidOperationException($"SSRF blocked: connection to private/loopback IP {ip} is disallowed.");
                        }
                    }
                    var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    await socket.ConnectAsync(addresses, port, token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
            };
        });

        // Background Scheduler
        services.TryAddSingleton<ISchedulerLogger, WebSchedulerLogger>();
        services.TryAddSingleton<IDistributedLock, InMemoryDistributedLock>();
        services.TryAddSingleton<ITenantProvider, DefaultTenantProvider>();
        services.TryAddSingleton<IScheduledJobLogStore, InMemoryScheduledJobLogStore>();
        services.TryAddSingleton<IErrorLogStore, InMemoryErrorLogStore>();
        services.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider, Framework.Web.Observability.ErrorLogLoggerProvider>();
        services.AddSingleton<ScheduledJobRunner>();
        services.AddHostedService<SchedulerWorker>();

        services.AddScoped<CurrentUser>();
        services.AddScoped<GlobalSearchService>();
        services.TryAddSingleton<StartupReadiness>();
        services.TryAddSingleton<SystemConnectivityService>();

        // Cetak & PDF
        services.TryAddSingleton<ILetterheadProvider, ConfigLetterheadProvider>();
        services.TryAddSingleton<IPdfRenderer, ChromiumPdfRenderer>();
        services.AddSingleton<PrintService>();
        services.AddSingleton<PrintHtmlRenderer>();
        services.AddHostedService<PrintWarmupWorker>();
        return services;
    }

    public static IServiceCollection AddDocHandler<T>(this IServiceCollection s) where T : class, IDocumentHandler => s.AddSingleton<IDocumentHandler, T>();
    public static IServiceCollection AddDocHook<TDoc, THook>(this IServiceCollection s) where THook : class =>
        s.AddSingleton<THook>().AddSingleton<IDocHookRegistration>(sp => new DocHookRegistration<TDoc, THook>(sp.GetRequiredService<THook>()));
    public static IServiceCollection AddFormAction<TDoc, TAction>(this IServiceCollection s) where TAction : class, Framework.Actions.IFormAction<TDoc> =>
        s.AddSingleton<Framework.Actions.IFormAction, TAction>();
    public static IServiceCollection AddFieldValidator<T>(this IServiceCollection s) where T : class, IFieldValidator => s.AddSingleton<IFieldValidator, T>();
    public static IServiceCollection AddEventHandler<T>(this IServiceCollection s) where T : class, IEventHandler => s.AddSingleton<IEventHandler, T>();
    public static IServiceCollection AddReport<T>(this IServiceCollection s) where T : class, IReportProvider => s.AddSingleton<IReportProvider, T>();
    public static IServiceCollection AddFieldType<T>(this IServiceCollection s) where T : class, IFieldType => s.AddSingleton<IFieldType, T>();
    public static IServiceCollection AddDeskMenuItem(this IServiceCollection s, DeskMenuItem item) => s.AddSingleton(item);
    /// <summary>Membuka method C# sebagai API: POST /api/method/{nama}.</summary>
    public static IServiceCollection AddApiMethod<T>(this IServiceCollection s) where T : class, IApiMethod => s.AddSingleton<IApiMethod, T>();
    public static IServiceCollection AddScheduledJob<TJob>(this IServiceCollection s) where TJob : class, IScheduledJob
    {
        s.TryAddSingleton<IDistributedLock, InMemoryDistributedLock>();
        s.TryAddSingleton<ITenantProvider, DefaultTenantProvider>();
        s.TryAddSingleton<IScheduledJobLogStore, InMemoryScheduledJobLogStore>();
        s.AddSingleton<IScheduledJob, TJob>();
        return s;
    }

    /// <summary>
    /// Configures OpenTelemetry metrics and activity tracing for FrogFrame.
    /// If OpenTelemetry:OtlpEndpoint or OTEL_EXPORTER_OTLP_ENDPOINT is configured, exports to that collector.
    /// Besides the FrogFrame meter it collects the meters the alert rules and the reference dashboard rely on
    /// (deploy/observability, docs/guides/observability-alerting.md):
    /// <list type="bullet">
    /// <item><c>Microsoft.AspNetCore.Hosting</c>: <c>http.server.request.duration</c> (error rate, p95 latency).</item>
    /// <item><c>Microsoft.AspNetCore.Server.Kestrel</c>: active and queued connections.</item>
    /// <item><c>Npgsql</c>: connection pool usage, pending requests and pool timeouts.</item>
    /// </list>
    /// </summary>
    public static IServiceCollection AddFrogFrameOpenTelemetry(this IServiceCollection services, IConfiguration? config = null)
    {
        var otlpEndpoint = config?["OpenTelemetry:OtlpEndpoint"] 
            ?? Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT");
        // service.name becomes the "job" label in Prometheus; the dashboard and alerts group by it.
        var serviceName = config?["OpenTelemetry:ServiceName"] is { Length: > 0 } configured ? configured
            : Environment.GetEnvironmentVariable("OTEL_SERVICE_NAME") is { Length: > 0 } fromEnv ? fromEnv
            : TelemetryMeters.DefaultServiceName;

        var otel = services.AddOpenTelemetry();
        otel.ConfigureResource(resource => resource.AddService(serviceName, serviceVersion: FrogFrameTelemetry.Version));

        otel.WithTracing(tracing =>
        {
            tracing.AddSource(FrogFrameTelemetry.SourceName);
            tracing.AddSource(TelemetryMeters.Npgsql);
            if (!string.IsNullOrEmpty(otlpEndpoint))
            {
                tracing.AddOtlpExporter(opt => opt.Endpoint = new Uri(otlpEndpoint));
            }
        });

        otel.WithMetrics(metrics =>
        {
            metrics.AddMeter(TelemetryMeters.All);
            if (!string.IsNullOrEmpty(otlpEndpoint))
            {
                metrics.AddOtlpExporter(opt => opt.Endpoint = new Uri(otlpEndpoint));
            }
        });

        return services;
    }
    public const string ApiRateLimit = "frogframe-api";
}

public sealed class OutboxWorker(
    OutboxProcessor processor,
    ILogger<OutboxWorker> log,
    IConfiguration? config = null,
    OutboxWakeSignal? wakeSignal = null,
    StartupReadiness? startup = null) : BackgroundService
{
    /// <summary>Masa simpan pesan yang sudah diproses (Outbox:RetentionDays, default 7). Dead-letter tidak dihapus.</summary>
    private TimeSpan Retention => TimeSpan.FromDays(Math.Max(1, config?.GetValue("Outbox:RetentionDays", 7) ?? 7));
    private DateTimeOffset _nextPrune = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (startup is not null && !await startup.WaitForDatabaseReadyAsync(stoppingToken)) return;

        var pollInterval = TimeSpan.FromMilliseconds(750);
        while (!stoppingToken.IsCancellationRequested)
        {
            if (wakeSignal is not null)
                await wakeSignal.WaitAsync(pollInterval, stoppingToken);
            else
                await Task.Delay(pollInterval, stoppingToken);

            if (stoppingToken.IsCancellationRequested) break;
            if (DateTimeOffset.UtcNow >= _nextPrune)
            {
                _nextPrune = DateTimeOffset.UtcNow.AddHours(1);
                try
                {
                    var pruned = await processor.PruneAsync(Retention, stoppingToken);
                    if (pruned > 0) log.LogInformation("Outbox: {Count} pesan lama dihapus (retensi {Days} hari)", pruned, Retention.TotalDays);
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Retensi outbox gagal"); }
            }
            try
            {
                var r = await processor.ProcessDueAsync(stoppingToken);
                if (r.Failed + r.DeadLettered > 0)
                    log.LogWarning("Outbox: {Processed} diproses, {Failed} dijadwalkan ulang, {Dead} dead-letter", r.Processed, r.Failed, r.DeadLettered);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Outbox worker gagal");
            }
        }
    }
}

/// <summary>
/// Runs queued background tasks: Tasks:Workers loops (default 2) per instance, woken when a task is queued and
/// polling every few seconds otherwise (tasks queued on other instances); every minute it marks tasks of stopped
/// workers as Interrupted and deletes finished tasks older than 14 days.
/// </summary>
public sealed class BackgroundTaskWorker(
    Framework.Tasks.BackgroundTaskRunner runner,
    Framework.Tasks.BackgroundTaskSignal signal,
    ILogger<BackgroundTaskWorker> log,
    IConfiguration? config = null,
    StartupReadiness? startup = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (startup is not null && !await startup.WaitForDatabaseReadyAsync(stoppingToken)) return;
        var workers = Math.Clamp(config?.GetValue("Tasks:Workers", 2) ?? 2, 1, 16);
        var poll = TimeSpan.FromSeconds(Math.Clamp(config?.GetValue("Tasks:PollIntervalSeconds", 3) ?? 3, 1, 60));
        var loops = Enumerable.Range(0, workers).Select(_ => Task.Run(async () =>
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var ran = false;
                try { ran = await runner.RunNextAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex) { log.LogError(ex, "Background task worker error"); }
                if (!ran) await signal.WaitAsync(poll, stoppingToken);
            }
        }, stoppingToken)).ToList();
        loops.Add(Task.Run(async () =>
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await runner.MaintainAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex) { log.LogError(ex, "Background task maintenance error"); }
                try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); } catch (OperationCanceledException) { break; }
            }
        }, stoppingToken));
        try { await Task.WhenAll(loops); } catch (OperationCanceledException) { }
    }
}

public sealed class SchedulerWorker(
    ScheduledJobRunner runner,
    TimeProvider clock,
    ILogger<SchedulerWorker> log,
    IConfiguration? config = null,
    StartupReadiness? startup = null) : BackgroundService
{
    private TimeSpan Interval => TimeSpan.FromSeconds(Math.Max(5, config?.GetValue("Scheduler:PollIntervalSeconds", 15) ?? 15));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (startup is not null && !await startup.WaitForDatabaseReadyAsync(stoppingToken)) return;

        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var now = clock.GetUtcNow();
                var result = await runner.RunDueJobsAsync(now, stoppingToken);
                if (result.Executed > 0 || result.Failed > 0)
                {
                    log.LogInformation("Scheduler: {Executed} executed, {Failed} failed, {Skipped} locked",
                        result.Executed, result.Failed, result.SkippedLocked);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Scheduler worker encountered an error");
            }
        }
    }
}

/// <summary>
/// Menghapus file yang diunggah tetapi tidak pernah ditautkan ke dokumen (mis. dokumen tidak disimpan).
/// Files:OrphanHours (default 24) = umur minimum; Files:PruneEveryHours (default 6) = jarak pembersihan.
/// </summary>
public sealed class FileOrphanWorker(IFileStore files, TimeProvider clock, ILogger<FileOrphanWorker> log, IConfiguration? config = null,
    StartupReadiness? startup = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (startup is not null && !await startup.WaitForDatabaseReadyAsync(stoppingToken)) return;

        var every = TimeSpan.FromHours(Math.Max(1, config?.GetValue("Files:PruneEveryHours", 6) ?? 6));
        var keep = TimeSpan.FromHours(Math.Max(1, config?.GetValue("Files:OrphanHours", 24) ?? 24));
        using var timer = new PeriodicTimer(every);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                int n;
                var total = 0;
                do { n = await files.PruneOrphansAsync(clock.GetUtcNow() - keep, stoppingToken); total += n; } while (n == 500);
                if (total > 0) log.LogInformation("File yatim dihapus: {Count}", total);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Pembersihan file yatim gagal");
            }
        }
    }
}
