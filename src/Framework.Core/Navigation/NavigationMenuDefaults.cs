using Framework.Security;

namespace Framework.Navigation;

/// <summary>
/// Default navigation seeded for every tenant (<see cref="INavigationMenuStore.EnsureDefaultMenusAsync"/>).
/// The framework itself only brings the universal items (Home, Inbox, Dashboard, Reports) and the Administration module.
/// Applications built on FrogFrame add their own applications, modules, menu groups and menu items with
/// <see cref="Register"/>; see docs/guides/framework-standalone.md.
/// </summary>
public static class NavigationMenuDefaults
{
    public const string BadgeInboxUnread = "inbox_unread";

    private static readonly object Gate = new();
    private static NavigationDefaultsContribution[] _contributions = [];
    private static Func<string, string>? _administrationApplicationId;

    // Modules
    public static string ModuleAdminId(string tenantId) => $"mod_{tenantId}_admin";
    /// <summary>Deprecated ANALYTICS module; only named so that old rows can be removed.</summary>
    public static string ModuleAnalyticsId(string tenantId) => $"mod_{tenantId}_analytics";

    // Legacy group IDs of the deprecated ANALYTICS module (only named so that old rows can be removed).
    public static string GroupUtamaId(string tenantId) => $"grp_{tenantId}_utama";
    public static string GroupLaporanId(string tenantId) => $"grp_{tenantId}_laporan";

    // Group IDs — ADMINISTRATION
    public static string GroupAdminSystemId(string tenantId) => $"grp_{tenantId}_admin_system";
    public static string GroupAdminMetadataId(string tenantId) => $"grp_{tenantId}_admin_metadata";
    public static string GroupAdminIntegrationsId(string tenantId) => $"grp_{tenantId}_admin_integrations";

    /// <summary>Framework application that holds the Administration module when no application provides one.</summary>
    public static string AppSystemId(string tenantId) => $"app_{tenantId}_system";

    /// <summary>Resolves the module matching a DocType's module code (case-insensitive).</summary>
    public static NavigationModule? ResolveModule(IEnumerable<NavigationModule> modules, string? code) =>
        string.IsNullOrWhiteSpace(code) ? null
        : modules.FirstOrDefault(m => string.Equals(m.Code, code.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Adds an application's default navigation (applications, modules, menu groups, menu items) to every tenant.
    /// Call it once at startup, before the menus are seeded. Registering the same <see cref="NavigationDefaultsContribution.Key"/>
    /// again replaces the earlier contribution, so the call is idempotent.
    /// </summary>
    public static void Register(NavigationDefaultsContribution contribution)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        ArgumentException.ThrowIfNullOrWhiteSpace(contribution.Key);
        lock (Gate)
        {
            var list = _contributions.Where(c => !string.Equals(c.Key, contribution.Key, StringComparison.OrdinalIgnoreCase)).ToList();
            list.Add(contribution);
            _contributions = [.. list];
        }
    }

    /// <summary>Contributions registered by applications, in registration order.</summary>
    public static IReadOnlyList<NavigationDefaultsContribution> Contributions => _contributions;

    /// <summary>
    /// Places the framework's Administration module in an application of the host (for example the ERP's IT application).
    /// Without it the framework seeds its own "System" application for the Administration module.
    /// </summary>
    public static void UseAdministrationApplication(Func<string, string> applicationId)
    {
        ArgumentNullException.ThrowIfNull(applicationId);
        lock (Gate) _administrationApplicationId = applicationId;
    }

    /// <summary>Application that holds the Administration module for <paramref name="tenantId"/>.</summary>
    public static string AdministrationApplicationId(string tenantId) =>
        _administrationApplicationId?.Invoke(tenantId) ?? AppSystemId(tenantId);

    /// <summary>Test support: removes every registered contribution and the Administration application override.</summary>
    public static void ResetRegistrations()
    {
        lock (Gate)
        {
            _contributions = [];
            _administrationApplicationId = null;
        }
    }

    public static IReadOnlyList<NavigationApplication> CreateDefaultApplications(string tenantId, DateTimeOffset now)
    {
        var list = new List<NavigationApplication>();
        foreach (var c in _contributions) list.AddRange(c.Applications(tenantId, now));
        if (_administrationApplicationId is null)
            list.Add(new() { Id = AppSystemId(tenantId), TenantId = tenantId, Code = "SYSTEM", Name = "System", Description = "System administration", Icon = "settings", SortOrder = 90, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now });
        return Distinct(list, a => a.Id);
    }

    public static IReadOnlyList<NavigationModule> CreateDefaultModules(string tenantId, DateTimeOffset now)
    {
        var list = new List<NavigationModule>();
        foreach (var c in _contributions) list.AddRange(c.Modules(tenantId, now));
        list.AddRange(AdministrationModules(tenantId, now));
        return Distinct(list, m => m.Id);
    }

    public static IReadOnlyList<NavigationMenuGroup> CreateDefaultGroups(string tenantId, DateTimeOffset now)
    {
        var list = new List<NavigationMenuGroup>();
        foreach (var c in _contributions) list.AddRange(c.Groups(tenantId, now));
        list.AddRange(AdministrationGroups(tenantId, now));
        return Distinct(list, g => g.Id);
    }

    public static IReadOnlyList<NavigationMenuItem> CreateDefaultItems(string tenantId, DateTimeOffset now)
    {
        var list = new List<NavigationMenuItem>(UniversalItems(tenantId, now));
        foreach (var c in _contributions) list.AddRange(c.Items(tenantId, now));
        list.AddRange(AdministrationItems(tenantId, now));
        return Distinct(list, i => i.Id);
    }

    // First definition of an ID wins (an application cannot replace a framework item by reusing its ID).
    private static List<T> Distinct<T>(IEnumerable<T> items, Func<T, string> id)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return items.Where(i => seen.Add(id(i))).ToList();
    }

    private static IReadOnlyList<NavigationModule> AdministrationModules(string tenantId, DateTimeOffset now) =>
    [
        new()
        {
            Id = ModuleAdminId(tenantId),
            TenantId = tenantId,
            ApplicationId = AdministrationApplicationId(tenantId),
            Code = "ADMINISTRATION",
            Name = "Administration",
            Description = "Manage users, roles, modules, menus, DocType metadata, and API integrations",
            Icon = "settings",
            SortOrder = 40,
            AllowedRoles = [UserContext.SystemManager, UserContext.Administrator],
            IsSystem = true,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        }
    ];

    private static IReadOnlyList<NavigationMenuGroup> AdministrationGroups(string tenantId, DateTimeOffset now) =>
    [
        // ADMINISTRATION
        new() { Id = GroupAdminSystemId(tenantId), TenantId = tenantId, ModuleId = ModuleAdminId(tenantId), Name = "System & Users", Icon = "shield-check", SortOrder = 10, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupAdminMetadataId(tenantId), TenantId = tenantId, ModuleId = ModuleAdminId(tenantId), Name = "Metadata & Customization", Icon = "code-xml", SortOrder = 20, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupAdminIntegrationsId(tenantId), TenantId = tenantId, ModuleId = ModuleAdminId(tenantId), Name = "Integration & Settings", Icon = "webhook", SortOrder = 30, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now }
    ];

    private static IReadOnlyList<NavigationMenuItem> UniversalItems(string tenantId, DateTimeOffset now) =>
    [
            // ==================== Universal Navigation Items (All Users) ====================
            new() { Id = $"menu_{tenantId}_beranda", TenantId = tenantId, Title = "Home", Href = "", Icon = "house", GroupId = null, GroupName = "", SortOrder = 10, AllowedRoles = [], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_inbox", TenantId = tenantId, Title = "Inbox", Href = "inbox", Icon = "inbox", GroupId = null, GroupName = "", SortOrder = 20, AllowedRoles = [], IsSystem = true, IsActive = true, BadgeKey = BadgeInboxUnread, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_dashboard", TenantId = tenantId, Title = "Dashboard", Href = "dashboard", Icon = "layout-dashboard", GroupId = null, GroupName = "", SortOrder = 30, AllowedRoles = [], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_reports", TenantId = tenantId, Title = "Reports", Href = "reports", Icon = "chart-column", GroupId = null, GroupName = "", SortOrder = 40, AllowedRoles = [], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now }
    ];

    private static IReadOnlyList<NavigationMenuItem> AdministrationItems(string tenantId, DateTimeOffset now) =>
    [
            // ==================== ADMINISTRATION ====================
            // System & Users
            new() { Id = $"menu_{tenantId}_users", TenantId = tenantId, Title = "Users", Href = "admin/users", Icon = "users", GroupId = GroupAdminSystemId(tenantId), GroupName = "System & Users", SortOrder = 10, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_roles", TenantId = tenantId, Title = "User Roles", Href = "admin/roles", Icon = "shield-check", GroupId = GroupAdminSystemId(tenantId), GroupName = "System & Users", SortOrder = 20, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_scheduled_jobs", TenantId = tenantId, Title = "Scheduled Jobs", Href = "admin/jobs", Icon = "clock", GroupId = GroupAdminSystemId(tenantId), GroupName = "System & Users", SortOrder = 30, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_error_logs", TenantId = tenantId, Title = "Error Log", Href = "admin/error-logs", Icon = "triangle-alert", GroupId = GroupAdminSystemId(tenantId), GroupName = "System & Users", SortOrder = 40, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_admin_activity", TenantId = tenantId, Title = "Administration Activity", Href = "admin/admin-log", Icon = "history", GroupId = GroupAdminSystemId(tenantId), GroupName = "System & Users", SortOrder = 45, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Metadata & Customization
            new() { Id = $"menu_{tenantId}_metadata", TenantId = tenantId, Title = "DocType Metadata", Href = "admin/metadata", Icon = "settings-2", GroupId = GroupAdminMetadataId(tenantId), GroupName = "Metadata & Customization", SortOrder = 10, AllowedRoles = [UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_workflows", TenantId = tenantId, Title = "Workflows", Href = "admin/workflows", Icon = "git-branch", GroupId = GroupAdminMetadataId(tenantId), GroupName = "Metadata & Customization", SortOrder = 20, AllowedRoles = [UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_addons", TenantId = tenantId, Title = "Add-ons", Href = "admin/addons", Icon = "puzzle", GroupId = GroupAdminMetadataId(tenantId), GroupName = "Metadata & Customization", SortOrder = 25, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_server_scripts", TenantId = tenantId, Title = "Server Scripts", Href = "admin/server-scripts", Icon = "code-xml", GroupId = GroupAdminMetadataId(tenantId), GroupName = "Metadata & Customization", SortOrder = 30, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_auto_repeats", TenantId = tenantId, Title = "Auto Repeats", Href = "admin/auto-repeats", Icon = "repeat", GroupId = GroupAdminMetadataId(tenantId), GroupName = "Metadata & Customization", SortOrder = 40, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_widgets", TenantId = tenantId, Title = "Widgets", Href = "admin/widgets", Icon = "layout-grid", GroupId = GroupAdminMetadataId(tenantId), GroupName = "Metadata & Customization", SortOrder = 55, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_dashboards_admin", TenantId = tenantId, Title = "Dashboards", Href = "admin/dashboards", Icon = "layout-dashboard", GroupId = GroupAdminMetadataId(tenantId), GroupName = "Metadata & Customization", SortOrder = 60, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_report_templates", TenantId = tenantId, Title = "Excel/Word Reports", Href = "admin/report-templates", Icon = "file-spreadsheet", GroupId = GroupAdminMetadataId(tenantId), GroupName = "Metadata & Customization", SortOrder = 70, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_print_designs", TenantId = tenantId, Title = "Letterheads & Print Formats", Href = "admin/print-designs", Icon = "printer", GroupId = GroupAdminMetadataId(tenantId), GroupName = "Metadata & Customization", SortOrder = 75, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Integration & Settings
            new() { Id = $"menu_{tenantId}_query_apis", TenantId = tenantId, Title = "Query APIs", Href = "admin/query-apis", Icon = "braces", GroupId = GroupAdminIntegrationsId(tenantId), GroupName = "Integration & Settings", SortOrder = 10, AllowedRoles = [UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_api_keys", TenantId = tenantId, Title = "API Keys", Href = "admin/api-keys", Icon = "key-round", GroupId = GroupAdminIntegrationsId(tenantId), GroupName = "Integration & Settings", SortOrder = 20, AllowedRoles = [UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_webhooks", TenantId = tenantId, Title = "Webhooks", Href = "admin/webhooks", Icon = "webhook", GroupId = GroupAdminIntegrationsId(tenantId), GroupName = "Integration & Settings", SortOrder = 30, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_email_accounts", TenantId = tenantId, Title = "Email Accounts", Href = "admin/email-accounts", Icon = "mail", GroupId = GroupAdminIntegrationsId(tenantId), GroupName = "Integration & Settings", SortOrder = 40, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_notifications", TenantId = tenantId, Title = "Notification Rules", Href = "admin/notifications", Icon = "bell", GroupId = GroupAdminIntegrationsId(tenantId), GroupName = "Integration & Settings", SortOrder = 50, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_translations", TenantId = tenantId, Title = "Translations", Href = "admin/translations", Icon = "languages", GroupId = GroupAdminIntegrationsId(tenantId), GroupName = "Integration & Settings", SortOrder = 60, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_application_admin", TenantId = tenantId, Title = "Applications", Href = "admin/applications", Icon = "app-window", GroupId = GroupAdminIntegrationsId(tenantId), GroupName = "Integration & Settings", SortOrder = 65, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_module_admin", TenantId = tenantId, Title = "Workspace Modules", Href = "admin/modules", Icon = "boxes", GroupId = GroupAdminIntegrationsId(tenantId), GroupName = "Integration & Settings", SortOrder = 70, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_menu_group_admin", TenantId = tenantId, Title = "Navigation Menu Groups", Href = "admin/menu-groups", Icon = "folders", GroupId = GroupAdminIntegrationsId(tenantId), GroupName = "Integration & Settings", SortOrder = 80, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_menu_admin", TenantId = tenantId, Title = "Navigation Menus", Href = "admin/menus", Icon = "panel-left", GroupId = GroupAdminIntegrationsId(tenantId), GroupName = "Integration & Settings", SortOrder = 90, AllowedRoles = [UserContext.SystemManager, UserContext.Administrator], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now }
    ];
}
