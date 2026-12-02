using Framework.Navigation;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

sealed partial class Tests
{
    private INavigationMenuStore NavMenus => sp.GetRequiredService<INavigationMenuStore>();

    [Test]
    public async Task NavigationMenu_DefaultSeeding_HasUniversalAndEssentialMenus()
    {
        var tenantId = "acme";
        var items = await NavMenus.ListAsync(tenantId, onlyActive: false);

        // Universal menu items: Home, Inbox, Dashboard, Reports (semua user punya)
        var beranda = items.FirstOrDefault(x => x.Href == "");
        Assert.True(beranda is not null && (beranda.Title == "Home" || beranda.Title == "Beranda") && beranda.AllowedRoles.Count == 0, "Home menu should be for all employees");

        var inbox = items.FirstOrDefault(x => x.Href == "inbox");
        Assert.True(inbox is not null && (inbox.Title == "Inbox" || inbox.Title == "Kotak masuk") && inbox.BadgeKey == NavigationMenuDefaults.BadgeInboxUnread && inbox.AllowedRoles.Count == 0, "Inbox should be for all employees");

        var dashboard = items.FirstOrDefault(x => x.Href == "dashboard");
        Assert.True(dashboard is not null && dashboard.Title == "Dashboard" && dashboard.AllowedRoles.Count == 0, "Dashboard should be for all employees");

        var reports = items.FirstOrDefault(x => x.Href == "reports");
        Assert.True(reports is not null && reports.Title == "Reports" && reports.AllowedRoles.Count == 0, "Reports should be for all employees");

        Assert.True(beranda.SortOrder < inbox.SortOrder && inbox.SortOrder < dashboard.SortOrder && dashboard.SortOrder < reports.SortOrder, "Universal menus should be ordered Home -> Inbox -> Dashboard -> Reports");

        // Menu Wajib Sistem: Metadata DocType, API Query, Kunci API, Pengguna
        var metadata = items.FirstOrDefault(x => x.Href == "admin/metadata");
        Assert.True(metadata is not null && metadata.IsSystem && metadata.AllowedRoles.Contains(UserContext.SystemManager), "Metadata DocType harus di-seed");

        var workflows = items.FirstOrDefault(x => x.Href == "admin/workflows");
        Assert.True(workflows is not null && workflows.IsSystem && workflows.AllowedRoles.Contains(UserContext.SystemManager), "Workflow harus di-seed untuk System Manager");

        var queryApis = items.FirstOrDefault(x => x.Href == "admin/query-apis");
        Assert.True(queryApis is not null && queryApis.IsSystem && queryApis.AllowedRoles.Contains(UserContext.SystemManager), "API Query harus di-seed");

        var apiKeys = items.FirstOrDefault(x => x.Href == "admin/api-keys");
        Assert.True(apiKeys is not null && apiKeys.IsSystem && apiKeys.AllowedRoles.Contains(UserContext.SystemManager), "Kunci API harus di-seed");

        var users = items.FirstOrDefault(x => x.Href == "admin/users");
        Assert.True(users is not null && users.IsSystem && users.AllowedRoles.Contains(UserContext.SystemManager), "Pengguna harus di-seed");

        var menuAdmin = items.FirstOrDefault(x => x.Href == "admin/menus");
        Assert.True(menuAdmin is not null && menuAdmin.IsSystem && menuAdmin.AllowedRoles.Contains(UserContext.SystemManager), "Kelola Menu harus di-seed");

        var scheduledJobs = items.FirstOrDefault(x => x.Href == "admin/jobs");
        Assert.True(scheduledJobs is not null && scheduledJobs.IsSystem && scheduledJobs.AllowedRoles.Contains(UserContext.SystemManager), "Scheduled Jobs harus di-seed");

        var widgets = items.FirstOrDefault(x => x.Href == "admin/widgets");
        Assert.True(widgets is not null && widgets.IsSystem && widgets.AllowedRoles.Contains(UserContext.SystemManager), "Widgets harus di-seed untuk System Manager");
        Assert.Equal("Metadata & Customization", widgets!.GroupName, "Widgets harus berada di grup Metadata & Customization");

        var dashboards = items.FirstOrDefault(x => x.Href == "admin/dashboards");
        Assert.True(dashboards is not null, "Dashboards admin menu harus ada");
        Assert.Equal("Metadata & Customization", dashboards!.GroupName, "Dashboards harus berada di grup Metadata & Customization");
        Assert.True(widgets.SortOrder < dashboards.SortOrder, "Widgets harus diletakkan di atas Dashboards");

        var reportTemplates = items.FirstOrDefault(x => x.Href == "admin/report-templates");
        Assert.True(reportTemplates is not null, "Excel/Word reports admin menu harus ada");
        Assert.Equal("Metadata & Customization", reportTemplates!.GroupName, "Excel/Word reports harus berada di grup Metadata & Customization");
        Assert.True(dashboards.SortOrder < reportTemplates.SortOrder, "Excel/Word reports harus diletakkan di bawah Dashboards");

        var errorLogs = items.FirstOrDefault(x => x.Href == "admin/error-logs");
        Assert.True(errorLogs is not null && errorLogs.IsSystem && errorLogs.AllowedRoles.Contains(UserContext.SystemManager), "Error Log harus di-seed");

        var masterApps = items.FirstOrDefault(x => x.Href == "admin/applications");
        var masterModules = items.FirstOrDefault(x => x.Href == "admin/modules");
        var navGroups = items.FirstOrDefault(x => x.Href == "admin/menu-groups");
        var navMenus = items.FirstOrDefault(x => x.Href == "admin/menus");
        Assert.True(masterApps is not null && masterApps.Title == "Applications" && masterApps.IsSystem && masterApps.AllowedRoles.Contains(UserContext.SystemManager), "Applications menu harus di-seed");
        Assert.True(masterModules is not null && masterModules.Title == "Workspace Modules" && masterApps!.SortOrder < masterModules.SortOrder, "Applications harus diletakkan di atas Workspace Modules");
        Assert.True(navGroups is not null && navGroups.Title == "Navigation Menu Groups", "Navigation Menu Groups harus di-seed");
        Assert.True(navMenus is not null && navMenus.Title == "Navigation Menus", "Navigation Menus harus di-seed");
        Assert.Equal("Integration & Settings", masterApps!.GroupName, "Applications harus berada di grup Integration & Settings");

        var apps = await NavMenus.ListApplicationsAsync(tenantId, onlyActive: false);
        Assert.True(apps.Select(a => a.Name).SequenceEqual(["HRM", "CRM", "Finance", "Accounting", "IT"]), "Default applications harus HRM, CRM, Finance, Accounting, IT");

        var modules = await NavMenus.ListModulesAsync(tenantId, onlyActive: false);
        var hrModule = modules.FirstOrDefault(m => m.Code == "HR");
        var hrmApp = apps.FirstOrDefault(a => a.Code == "HRM");
        Assert.True(hrModule is not null && hrModule.ApplicationId == hrmApp?.Id, "HR module harus memiliki parent HRM application");

        var crmModule = modules.FirstOrDefault(m => m.Code == "CRM");
        var crmApp = apps.FirstOrDefault(a => a.Code == "CRM");
        Assert.True(crmModule is not null && crmModule.ApplicationId == crmApp?.Id, "CRM module harus memiliki parent CRM application");

        var accModule = modules.FirstOrDefault(m => m.Code == "ACCOUNTING");
        var accApp = apps.FirstOrDefault(a => a.Code == "ACCOUNTING");
        Assert.True(accModule is not null && accModule.ApplicationId == accApp?.Id, "ACCOUNTING module harus memiliki parent Accounting application");
    }

    [Test]
    public async Task NavigationMenu_RoleVisibility_FiltersCorrectly()
    {
        var tenantId = "acme";
        var items = await NavMenus.ListAsync(tenantId, onlyActive: false);

        var employeeUser = U("dewi");
        var adminUser = U("admin");

        var empVisible = items.Where(m => m.IsVisibleFor(employeeUser)).ToList();
        var adminVisible = items.Where(m => m.IsVisibleFor(adminUser)).ToList();

        // Karyawan biasa bisa melihat Beranda, Inbox, Dashboard, Reports
        Assert.True(empVisible.Any(x => x.Href == ""), "Karyawan dapat melihat Beranda");
        Assert.True(empVisible.Any(x => x.Href == "inbox"), "Karyawan dapat melihat Kotak masuk");
        Assert.True(empVisible.Any(x => x.Href == "dashboard"), "Karyawan dapat melihat Dashboard");
        Assert.True(empVisible.Any(x => x.Href == "reports"), "Karyawan dapat melihat Reports");

        // Karyawan biasa TIDAK boleh melihat menu sistem admin
        Assert.True(!empVisible.Any(x => x.Href == "admin/metadata"), "Karyawan dilarang melihat Metadata DocType");
        Assert.True(!empVisible.Any(x => x.Href == "admin/workflows"), "Karyawan dilarang melihat Workflow admin");
        Assert.True(!empVisible.Any(x => x.Href == "query-apis"), "Karyawan dilarang melihat API Query");
        Assert.True(!empVisible.Any(x => x.Href == "admin/api-keys"), "Karyawan dilarang melihat Kunci API");
        Assert.True(!empVisible.Any(x => x.Href == "admin/users"), "Karyawan dilarang melihat Pengguna");
        Assert.True(!empVisible.Any(x => x.Href == "admin/widgets"), "Karyawan dilarang melihat Widgets admin");
        Assert.True(!empVisible.Any(x => x.Href == "admin/menus"), "Karyawan dilarang melihat Kelola Menu");
        Assert.True(!empVisible.Any(x => x.Href == "admin/jobs"), "Karyawan dilarang melihat Scheduled Jobs");
        Assert.True(!empVisible.Any(x => x.Href == "admin/error-logs"), "Karyawan dilarang melihat Error Log");

        // Admin dapat melihat semua menu
        Assert.True(adminVisible.Any(x => x.Href == "admin/metadata"), "Admin dapat melihat Metadata DocType");
        Assert.True(adminVisible.Any(x => x.Href == "admin/workflows"), "Admin dapat melihat Workflow");
        Assert.True(adminVisible.Any(x => x.Href == "admin/widgets"), "Admin dapat melihat Widgets");
        Assert.True(adminVisible.Any(x => x.Href == "admin/menus"), "Admin dapat melihat Kelola Menu");
        Assert.True(adminVisible.Any(x => x.Href == "admin/jobs"), "Admin dapat melihat Scheduled Jobs");
        Assert.True(adminVisible.Any(x => x.Href == "admin/error-logs"), "Admin dapat melihat Error Log");
    }

    [Test]
    public async Task NavigationMenu_CRUD_AddEditDelete()
    {
        var tenantId = "acme";
        var custom = new NavigationMenuItem
        {
            TenantId = tenantId,
            Title = "Portal Karyawan",
            Href = "portal",
            Icon = "globe",
            GroupName = "Eksternal",
            SortOrder = 50,
            AllowedRoles = [],
            IsActive = true,
            IsSystem = false
        };

        // Create
        await NavMenus.SaveAsync(custom);
        var loaded = await NavMenus.GetAsync(custom.Id, tenantId);
        Assert.True(loaded is not null && loaded.Title == "Portal Karyawan", "Menu custom berhasil disimpan");

        // Update
        loaded!.Title = "Portal Karyawan Updated";
        loaded.SortOrder = 55;
        await NavMenus.SaveAsync(loaded);
        var updated = await NavMenus.GetAsync(custom.Id, tenantId);
        Assert.True(updated is not null && updated.Title == "Portal Karyawan Updated" && updated.SortOrder == 55, "Menu custom berhasil diperbarui");

        // Delete custom
        await NavMenus.DeleteAsync(custom.Id, tenantId);
        var deleted = await NavMenus.GetAsync(custom.Id, tenantId);
        Assert.True(deleted is null, "Menu custom berhasil dihapus");

        // System menu cannot be deleted
        var all = await NavMenus.ListAsync(tenantId, onlyActive: false);
        var sysMenu = all.First(m => m.IsSystem);
        await Assert.Throws<InvalidOperationException>(() => NavMenus.DeleteAsync(sysMenu.Id, tenantId), "Menu sistem tidak boleh dihapus");
    }

    [Test]
    public async Task NavigationModuleAndGroup_SeedingRoleAccessAndCrud()
    {
        var tenantId = "acme";
        var modules = await NavMenus.ListModulesAsync(tenantId, onlyActive: false);
        var groups = await NavMenus.ListGroupsAsync(tenantId, onlyActive: false);

        Assert.True(modules.Count >= 4, "Default modules should be seeded");
        Assert.True(!modules.Any(m => m.Code == "ANALYTICS" || m.Name == "Analytics"), "Analytics module should be deleted");
        Assert.True(groups.Count >= 6, "Default menu groups should be seeded");

        var employeeUser = U("dewi");
        var adminUser = U("admin");

        var empModules = modules.Where(m => m.IsVisibleFor(employeeUser)).ToList();
        var adminModules = modules.Where(m => m.IsVisibleFor(adminUser)).ToList();

        Assert.True(!empModules.Any(m => m.Name == "Administration"), "Regular employee should not see Administration module");
        Assert.True(adminModules.Any(m => m.Name == "Administration"), "Admin should see Administration module");

        // Create custom module and group
        var customMod = new NavigationModule
        {
            TenantId = tenantId,
            Code = "FINANCE_CUSTOM",
            Name = "Finance Custom",
            Description = "Financial management",
            Icon = "wallet",
            SortOrder = 25,
            AllowedRoles = ["Finance"],
            IsActive = true,
            IsSystem = false
        };
        await NavMenus.SaveModuleAsync(customMod);

        var customGrp = new NavigationMenuGroup
        {
            TenantId = tenantId,
            ModuleId = customMod.Id,
            Name = "Buku Besar",
            Icon = "book",
            SortOrder = 10,
            IsActive = true,
            IsSystem = false
        };
        await NavMenus.SaveGroupAsync(customGrp);

        // Cannot delete module while it still has a group
        await Assert.Throws<InvalidOperationException>(() => NavMenus.DeleteModuleAsync(customMod.Id, tenantId), "Cannot delete module with child groups");

        await NavMenus.DeleteGroupAsync(customGrp.Id, tenantId);
        await NavMenus.DeleteModuleAsync(customMod.Id, tenantId);
        Assert.True(await NavMenus.GetModuleAsync(customMod.Id, tenantId) is null, "Custom module deleted after removing child groups");
    }

    [Test]
    public async Task NavigationMenu_AllErpDocTypesMapped_AndUsesGranularRoles()
    {
        var now = DateTimeOffset.UtcNow;
        var items = NavigationMenuDefaults.CreateDefaultItems("acme", now);
        var mappedHrefs = items.Select(i => i.Href).ToHashSet(StringComparer.OrdinalIgnoreCase);

        await using var provider = BuildErpProvider();
        var snapshot = provider.GetRequiredService<Framework.Metadata.IMetadataProvider>().Current;
        var unmapped = snapshot.DocTypes.Values
            .Where(d => !d.Def.IsChild && !mappedHrefs.Contains($"app/{d.Name}"))
            .Select(d => d.Name)
            .OrderBy(n => n)
            .ToList();
        Assert.Equal("", string.Join(", ", unmapped), "every non-child ERP DocType should be mapped in NavigationMenuDefaults");

        var broadGroups = Apps.Erp.ErpRoles.Groups.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var menuGroupUses = items
            .Where(i => i.AllowedRoles.Any(broadGroups.Contains))
            .Select(i => $"{i.Title}: {string.Join(",", i.AllowedRoles.Where(broadGroups.Contains))}")
            .ToList();
        Assert.Equal("", string.Join("; ", menuGroupUses), "default sidebar menus should use granular roles instead of broad role groups");
    }
}
