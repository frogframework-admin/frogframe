using Framework.Navigation;
using Framework.Security;

namespace Apps.Erp;

/// <summary>
/// Default navigation of the ERP application: the HRM, CRM, Finance, Accounting and IT applications, their modules
/// (Core, HR, Procurement, Accounting, Finance, CRM, Stock, Manufacturing, Case Management, ITSM), menu groups and menu items.
/// Registered with <see cref="NavigationMenuDefaults.Register"/> by <see cref="ErpRegistration.AddErpFoundation"/>; the
/// framework seeds it for every tenant next to its own Administration module. IDs are unchanged from the time these
/// defaults lived in the framework, so existing databases keep their rows.
/// </summary>
public static class ErpNavigation
{
    /// <summary>Key of the ERP contribution in the framework navigation registry.</summary>
    public const string ContributionKey = "erp";

    // Modules
    public static string ModuleCoreId(string tenantId) => $"mod_{tenantId}_core";
    public static string ModuleHrId(string tenantId) => $"mod_{tenantId}_hr";
    public static string ModuleProcurementId(string tenantId) => $"mod_{tenantId}_procurement";
    public static string ModuleAccountingId(string tenantId) => $"mod_{tenantId}_accounting";
    public static string ModuleFinanceId(string tenantId) => $"mod_{tenantId}_finance";
    public static string ModuleCrmId(string tenantId) => $"mod_{tenantId}_crm";
    public static string ModuleStockId(string tenantId) => $"mod_{tenantId}_stock";
    public static string ModuleManufacturingId(string tenantId) => $"mod_{tenantId}_manufacturing";
    public static string ModuleItsmId(string tenantId) => $"mod_{tenantId}_itsm";
    public static string ModuleCaseId(string tenantId) => $"mod_{tenantId}_case";

    // Legacy group IDs (no longer seeded; kept so code that cleans up old rows can name them)
    public static string GroupHrId(string tenantId) => $"grp_{tenantId}_hr";
    public static string GroupPengadaanId(string tenantId) => $"grp_{tenantId}_pengadaan";
    public static string GroupMasterId(string tenantId) => $"grp_{tenantId}_master";
    public static string GroupSistemId(string tenantId) => $"grp_{tenantId}_sistem";

    // Modern Group IDs — CORE
    public static string GroupCorePartiesId(string tenantId) => $"grp_{tenantId}_core_parties";
    public static string GroupCoreItemsId(string tenantId) => $"grp_{tenantId}_core_items";
    public static string GroupCoreSettingsId(string tenantId) => $"grp_{tenantId}_core_settings";
    public static string GroupCoreProcessesId(string tenantId) => $"grp_{tenantId}_core_processes";

    // Modern Group IDs — HR
    public static string GroupHrEmployeesId(string tenantId) => $"grp_{tenantId}_hr_employees";
    public static string GroupHrOrgJobDesignId(string tenantId) => $"grp_{tenantId}_hr_org_job_design";
    public static string GroupHrAttendanceId(string tenantId) => $"grp_{tenantId}_hr_attendance";
    public static string GroupHrLeaveId(string tenantId) => $"grp_{tenantId}_hr_leave";
    public static string GroupHrShiftRosterId(string tenantId) => $"grp_{tenantId}_hr_shift_roster";
    public static string GroupHrShiftSetupId(string tenantId) => $"grp_{tenantId}_hr_shift_setup";
    public static string GroupHrPayrollId(string tenantId) => $"grp_{tenantId}_hr_payroll";
    public static string GroupHrRecruitmentId(string tenantId) => $"grp_{tenantId}_hr_recruitment";
    public static string GroupHrPerformanceId(string tenantId) => $"grp_{tenantId}_hr_performance";
    public static string GroupHrTalentId(string tenantId) => $"grp_{tenantId}_hr_talent";
    public static string GroupHrSetupId(string tenantId) => $"grp_{tenantId}_hr_setup";

    // Modern Group IDs — PROCUREMENT
    public static string GroupProcOrdersId(string tenantId) => $"grp_{tenantId}_proc_orders";
    public static string GroupProcReceiptsId(string tenantId) => $"grp_{tenantId}_proc_receipts";

    // Modern Group IDs — ACCOUNTING
    public static string GroupAccGlId(string tenantId) => $"grp_{tenantId}_acc_gl";
    public static string GroupAccBudgetId(string tenantId) => $"grp_{tenantId}_acc_budget";
    public static string GroupAccAssetsId(string tenantId) => $"grp_{tenantId}_acc_assets";
    public static string GroupAccClosingId(string tenantId) => $"grp_{tenantId}_acc_closing";

    // Modern Group IDs — FINANCE
    public static string GroupFinInvoicesId(string tenantId) => $"grp_{tenantId}_fin_invoices";
    public static string GroupFinPayablesId(string tenantId) => $"grp_{tenantId}_fin_payables";
    public static string GroupFinBankingId(string tenantId) => $"grp_{tenantId}_fin_banking";
    public static string GroupFinTaxId(string tenantId) => $"grp_{tenantId}_fin_tax";
    public static string GroupFinAssetsId(string tenantId) => $"grp_{tenantId}_fin_assets";
    public static string GroupFinEmployeeId(string tenantId) => $"grp_{tenantId}_fin_employee";
    public static string GroupFinSetupId(string tenantId) => $"grp_{tenantId}_fin_setup";

    // Modern Group IDs — CRM
    public static string GroupCrmPipelineId(string tenantId) => $"grp_{tenantId}_crm_pipeline";
    public static string GroupCrmCustomersId(string tenantId) => $"grp_{tenantId}_crm_customers";
    public static string GroupCrmSettingsId(string tenantId) => $"grp_{tenantId}_crm_settings";
    public static string GroupCrmSetupId(string tenantId) => $"grp_{tenantId}_crm_setup";

    // Modern Group IDs — STOCK
    public static string GroupStockOpsId(string tenantId) => $"grp_{tenantId}_stock_ops";
    public static string GroupStockMasterId(string tenantId) => $"grp_{tenantId}_stock_master";
    public static string GroupStockOutboundId(string tenantId) => $"grp_{tenantId}_stock_outbound";
    public static string GroupStockPlanningId(string tenantId) => $"grp_{tenantId}_stock_planning";
    public static string GroupStockQualityId(string tenantId) => $"grp_{tenantId}_stock_quality";

    // Modern Group IDs — MANUFACTURING
    public static string GroupMfgProductionId(string tenantId) => $"grp_{tenantId}_mfg_production";
    public static string GroupMfgSetupId(string tenantId) => $"grp_{tenantId}_mfg_setup";

    // Modern Group IDs — Case Management
    public static string GroupCaseWorkId(string tenantId) => $"grp_{tenantId}_case_work";
    public static string GroupCaseSetupId(string tenantId) => $"grp_{tenantId}_case_setup";

    // Modern Group IDs — ITSM
    public static string GroupItsmServiceDeskId(string tenantId) => $"grp_{tenantId}_itsm_service_desk";
    public static string GroupItsmChangeId(string tenantId) => $"grp_{tenantId}_itsm_change";
    public static string GroupItsmKnowledgeId(string tenantId) => $"grp_{tenantId}_itsm_knowledge";
    public static string GroupItsmCmdbId(string tenantId) => $"grp_{tenantId}_itsm_cmdb";
    public static string GroupItsmSetupId(string tenantId) => $"grp_{tenantId}_itsm_setup";

    public static string AppHrmId(string tenantId) => $"app_{tenantId}_hrm";
    public static string AppCrmId(string tenantId) => $"app_{tenantId}_crm";
    public static string AppFinanceId(string tenantId) => $"app_{tenantId}_finance";
    public static string AppAccountingId(string tenantId) => $"app_{tenantId}_accounting";
    public static string AppItId(string tenantId) => $"app_{tenantId}_it";

    /// <summary>Adds the ERP navigation to the framework defaults. Idempotent.</summary>
    public static void Register()
    {
        NavigationMenuDefaults.Register(new NavigationDefaultsContribution
        {
            Key = ContributionKey,
            Applications = CreateApplications,
            Modules = CreateModules,
            Groups = CreateGroups,
            Items = CreateItems,
        });
        // The Administration module has always been part of the IT application in the ERP.
        NavigationMenuDefaults.UseAdministrationApplication(AppItId);
    }

    public static IReadOnlyList<NavigationApplication> CreateApplications(string tenantId, DateTimeOffset now) =>
    [
        new() { Id = AppHrmId(tenantId), TenantId = tenantId, Code = "HRM", Name = "HRM", Description = "Human Resource Management", Icon = "users", SortOrder = 10, AllowedRoles = [], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = AppCrmId(tenantId), TenantId = tenantId, Code = "CRM", Name = "CRM", Description = "Customer Relationship Management", Icon = "briefcase", SortOrder = 20, AllowedRoles = [], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = AppFinanceId(tenantId), TenantId = tenantId, Code = "FINANCE", Name = "Finance", Description = "Finance Management", Icon = "wallet", SortOrder = 30, AllowedRoles = [], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = AppAccountingId(tenantId), TenantId = tenantId, Code = "ACCOUNTING", Name = "Accounting", Description = "Accounting & General Ledger", Icon = "calculator", SortOrder = 40, AllowedRoles = [], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = AppItId(tenantId), TenantId = tenantId, Code = "IT", Name = "IT", Description = "Information Technology", Icon = "laptop", SortOrder = 50, AllowedRoles = [], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now }
    ];

    public static IReadOnlyList<NavigationModule> CreateModules(string tenantId, DateTimeOffset now) =>
    [
        new()
        {
            Id = ModuleCoreId(tenantId),
            TenantId = tenantId,
            ApplicationId = AppItId(tenantId),
            Code = "CORE",
            Name = "Core",
            Description = "Master data, companies, parties, and business processes",
            Icon = "database",
            SortOrder = 5,
            AllowedRoles = [],
            IsSystem = true,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        },
        new()
        {
            Id = ModuleHrId(tenantId),
            TenantId = tenantId,
            ApplicationId = AppHrmId(tenantId),
            Code = "HR",
            Name = "Human Resources",
            Description = "Employee records, attendance, payroll, and recruitment",
            Icon = "users",
            SortOrder = 10,
            AllowedRoles = [],
            IsSystem = true,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        },
        new()
        {
            Id = ModuleProcurementId(tenantId),
            TenantId = tenantId,
            ApplicationId = AppFinanceId(tenantId),
            Code = "PROCUREMENT",
            Name = "Procurement",
            Description = "Purchase requests, orders, and supplier receipts",
            Icon = "shopping-cart",
            SortOrder = 20,
            AllowedRoles = ["Employee", "Procurement-Admin", "Procurement-Buyer", "Procurement-Receiving", "Stock-Keeper", "Finance-Payable", "Accounting-Audit", UserContext.SystemManager],
            IsSystem = true,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        },
        new()
        {
            Id = ModuleAccountingId(tenantId),
            TenantId = tenantId,
            ApplicationId = AppAccountingId(tenantId),
            Code = "ACCOUNTING",
            Name = "Accounting",
            Description = "Chart of accounts, budgets, fixed assets, periods, and general ledger",
            Icon = "calculator",
            SortOrder = 25,
            AllowedRoles = ["Accounting-Admin", "Accounting-General-Ledger", "Accounting-Fixed-Assets", "Accounting-Budget-Costing", "Accounting-Closing", "Accounting-Audit", "Finance-Admin", "IT-Asset-Manager", UserContext.SystemManager],
            IsSystem = true,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        },
        new()
        {
            Id = ModuleFinanceId(tenantId),
            TenantId = tenantId,
            ApplicationId = AppFinanceId(tenantId),
            Code = "FINANCE",
            Name = "Finance",
            Description = "Invoicing, payments, banking, taxation, and employee claims",
            Icon = "landmark",
            SortOrder = 26,
            AllowedRoles = ["Employee", "Finance-Admin", "Finance-Cashier", "Finance-Receivable", "Finance-Payable", "Finance-Treasury", "Finance-Tax", "Accounting-Admin", "Accounting-General-Ledger", "Accounting-Audit", UserContext.SystemManager],
            IsSystem = true,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        },
        new()
        {
            Id = ModuleCrmId(tenantId),
            TenantId = tenantId,
            ApplicationId = AppCrmId(tenantId),
            Code = "CRM",
            Name = "CRM",
            Description = "Leads, opportunities, quotations, sales orders, and customer relations",
            Icon = "briefcase",
            SortOrder = 27,
            AllowedRoles = ["CRM-Admin", "CRM-Lead-Management", "CRM-Sales", "CRM-Marketing", "Finance-Admin", "Finance-Receivable", "Finance-Payable", "Accounting-Audit", UserContext.SystemManager],
            IsSystem = true,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        },
        new()
        {
            Id = ModuleStockId(tenantId),
            TenantId = tenantId,
            ApplicationId = AppFinanceId(tenantId),
            Code = "STOCK",
            Name = "Stock",
            Description = "Warehouses, stock movements, and inventory reconciliation",
            Icon = "boxes",
            SortOrder = 28,
            AllowedRoles = ["Stock-Admin", "Stock-Keeper", "Stock-Opname", "Procurement-Admin", "Procurement-Buyer", "Procurement-Receiving", "Accounting-Admin", "Accounting-Audit", UserContext.SystemManager],
            IsSystem = true,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        },
        // Hidden until a tenant switches manufacturing on (Supply Chain Settings, Scm.SyncNavigationAsync).
        new()
        {
            Id = ModuleManufacturingId(tenantId),
            TenantId = tenantId,
            ApplicationId = AppFinanceId(tenantId),
            Code = "MANUFACTURING",
            Name = "Manufacturing",
            Description = "Bills of materials, work orders, and production",
            Icon = "factory",
            SortOrder = 29,
            AllowedRoles = ["Manufacturing-Admin", "Manufacturing-Operator", "Stock-Admin", "Accounting-Audit", UserContext.SystemManager],
            IsSystem = true,
            IsActive = false,
            CreatedAt = now,
            UpdatedAt = now
        },
        new()
        {
            Id = ModuleCaseId(tenantId),
            TenantId = tenantId,
            ApplicationId = AppCrmId(tenantId),
            Code = "CASE",
            Name = "Case Management",
            Description = "Customer and employee cases: complaints, inquiries and claims, with teams, SLAs, escalation and approvals",
            Icon = "message-square",
            SortOrder = 29,
            // Open to everyone: employees raise their own cases; menus are filtered per role.
            AllowedRoles = [],
            IsSystem = true,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        },
        new()
        {
            Id = ModuleItsmId(tenantId),
            TenantId = tenantId,
            ApplicationId = AppItId(tenantId),
            Code = "ITSM",
            Name = "IT Service Management",
            Description = "Incidents, service requests, problems, changes, knowledge, CMDB, and IT assets",
            Icon = "life-buoy",
            SortOrder = 30,
            // Open to everyone: employees report incidents and request IT services; menus are filtered per role.
            AllowedRoles = [],
            IsSystem = true,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        },
    ];

    public static IReadOnlyList<NavigationMenuGroup> CreateGroups(string tenantId, DateTimeOffset now) =>
    [
        // CORE
        new() { Id = GroupCorePartiesId(tenantId), TenantId = tenantId, ModuleId = ModuleCoreId(tenantId), Name = "Company & Parties", Icon = "building", SortOrder = 10, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupCoreItemsId(tenantId), TenantId = tenantId, ModuleId = ModuleCoreId(tenantId), Name = "Product Catalog", Icon = "tag", SortOrder = 20, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupCoreSettingsId(tenantId), TenantId = tenantId, ModuleId = ModuleCoreId(tenantId), Name = "Settings & Regional", Icon = "sliders-horizontal", SortOrder = 30, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupCoreProcessesId(tenantId), TenantId = tenantId, ModuleId = ModuleCoreId(tenantId), Name = "Business Processes", Icon = "workflow", SortOrder = 40, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

        // HR
        new() { Id = GroupHrOrgJobDesignId(tenantId), TenantId = tenantId, ModuleId = ModuleHrId(tenantId), Name = "Organization and Job Design", Icon = "folder-tree", SortOrder = 10, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupHrRecruitmentId(tenantId), TenantId = tenantId, ModuleId = ModuleHrId(tenantId), Name = "Recruitment", Icon = "user-check", SortOrder = 20, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupHrEmployeesId(tenantId), TenantId = tenantId, ModuleId = ModuleHrId(tenantId), Name = "Personnel Management", Icon = "users", SortOrder = 30, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupHrAttendanceId(tenantId), TenantId = tenantId, ModuleId = ModuleHrId(tenantId), Name = "Attendance & Daily Tracking", Icon = "clock", SortOrder = 40, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupHrLeaveId(tenantId), TenantId = tenantId, ModuleId = ModuleHrId(tenantId), Name = "Leave & Time Off", Icon = "calendar-days", SortOrder = 50, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupHrShiftRosterId(tenantId), TenantId = tenantId, ModuleId = ModuleHrId(tenantId), Name = "Roster Operations", Icon = "calendar-range", SortOrder = 60, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupHrShiftSetupId(tenantId), TenantId = tenantId, ModuleId = ModuleHrId(tenantId), Name = "Shift Setup", Icon = "sliders-horizontal", SortOrder = 65, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupHrPayrollId(tenantId), TenantId = tenantId, ModuleId = ModuleHrId(tenantId), Name = "Payroll & Compensation", Icon = "wallet", SortOrder = 70, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupHrPerformanceId(tenantId), TenantId = tenantId, ModuleId = ModuleHrId(tenantId), Name = "Performance & Goals", Icon = "target", SortOrder = 80, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupHrTalentId(tenantId), TenantId = tenantId, ModuleId = ModuleHrId(tenantId), Name = "Talent & Learning", Icon = "award", SortOrder = 85, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupHrSetupId(tenantId), TenantId = tenantId, ModuleId = ModuleHrId(tenantId), Name = "HR Setup", Icon = "settings", SortOrder = 90, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

        // PROCUREMENT
        new() { Id = GroupProcOrdersId(tenantId), TenantId = tenantId, ModuleId = ModuleProcurementId(tenantId), Name = "Purchasing", Icon = "shopping-cart", SortOrder = 10, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupProcReceiptsId(tenantId), TenantId = tenantId, ModuleId = ModuleProcurementId(tenantId), Name = "Receiving & Invoicing", Icon = "receipt", SortOrder = 20, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

        // ACCOUNTING
        new() { Id = GroupAccGlId(tenantId), TenantId = tenantId, ModuleId = ModuleAccountingId(tenantId), Name = "General Ledger", Icon = "book-open", SortOrder = 10, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupAccBudgetId(tenantId), TenantId = tenantId, ModuleId = ModuleAccountingId(tenantId), Name = "Budget & Costing", Icon = "target", SortOrder = 20, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupAccAssetsId(tenantId), TenantId = tenantId, ModuleId = ModuleAccountingId(tenantId), Name = "Fixed Assets", Icon = "layers", SortOrder = 30, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupAccClosingId(tenantId), TenantId = tenantId, ModuleId = ModuleAccountingId(tenantId), Name = "Periods & Closing", Icon = "calendar-check", SortOrder = 40, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

        // FINANCE
        new() { Id = GroupFinInvoicesId(tenantId), TenantId = tenantId, ModuleId = ModuleFinanceId(tenantId), Name = "Receivables (AR)", Icon = "file-spreadsheet", SortOrder = 10, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupFinPayablesId(tenantId), TenantId = tenantId, ModuleId = ModuleFinanceId(tenantId), Name = "Payables (AP)", Icon = "receipt", SortOrder = 15, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupFinBankingId(tenantId), TenantId = tenantId, ModuleId = ModuleFinanceId(tenantId), Name = "Payments & Treasury", Icon = "landmark", SortOrder = 20, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupFinTaxId(tenantId), TenantId = tenantId, ModuleId = ModuleFinanceId(tenantId), Name = "Taxation", Icon = "percent", SortOrder = 30, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupFinEmployeeId(tenantId), TenantId = tenantId, ModuleId = ModuleFinanceId(tenantId), Name = "Employee Claims", Icon = "receipt-text", SortOrder = 40, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupFinSetupId(tenantId), TenantId = tenantId, ModuleId = ModuleFinanceId(tenantId), Name = "Finance Setup", Icon = "settings", SortOrder = 50, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

        // CRM
        new() { Id = GroupCrmPipelineId(tenantId), TenantId = tenantId, ModuleId = ModuleCrmId(tenantId), Name = "Sales Pipeline", Icon = "trending-up", SortOrder = 10, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupCrmCustomersId(tenantId), TenantId = tenantId, ModuleId = ModuleCrmId(tenantId), Name = "Customers & Contracts", Icon = "handshake", SortOrder = 20, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupCrmSettingsId(tenantId), TenantId = tenantId, ModuleId = ModuleCrmId(tenantId), Name = "Commissions", Icon = "badge-percent", SortOrder = 30, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupCrmSetupId(tenantId), TenantId = tenantId, ModuleId = ModuleCrmId(tenantId), Name = "CRM Setup", Icon = "settings-2", SortOrder = 40, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

        // STOCK
        new() { Id = GroupStockOpsId(tenantId), TenantId = tenantId, ModuleId = ModuleStockId(tenantId), Name = "Inventory Operations", Icon = "boxes", SortOrder = 10, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupStockMasterId(tenantId), TenantId = tenantId, ModuleId = ModuleStockId(tenantId), Name = "Warehouses & Catalog", Icon = "warehouse", SortOrder = 20, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupStockOutboundId(tenantId), TenantId = tenantId, ModuleId = ModuleStockId(tenantId), Name = "Delivery & Returns", Icon = "truck", SortOrder = 12, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupStockPlanningId(tenantId), TenantId = tenantId, ModuleId = ModuleStockId(tenantId), Name = "Stock Planning", Icon = "calendar-clock", SortOrder = 14, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupStockQualityId(tenantId), TenantId = tenantId, ModuleId = ModuleStockId(tenantId), Name = "Quality & Traceability", Icon = "badge-check", SortOrder = 16, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

        // MANUFACTURING
        new() { Id = GroupMfgProductionId(tenantId), TenantId = tenantId, ModuleId = ModuleManufacturingId(tenantId), Name = "Production", Icon = "factory", SortOrder = 10, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupMfgSetupId(tenantId), TenantId = tenantId, ModuleId = ModuleManufacturingId(tenantId), Name = "Production Setup", Icon = "settings-2", SortOrder = 20, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

        // Case Management
        new() { Id = GroupCaseWorkId(tenantId), TenantId = tenantId, ModuleId = ModuleCaseId(tenantId), Name = "Cases", Icon = "message-square", SortOrder = 10, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupCaseSetupId(tenantId), TenantId = tenantId, ModuleId = ModuleCaseId(tenantId), Name = "Case Setup", Icon = "settings-2", SortOrder = 20, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

        // ITSM
        new() { Id = GroupItsmServiceDeskId(tenantId), TenantId = tenantId, ModuleId = ModuleItsmId(tenantId), Name = "IT Service Desk", Icon = "life-buoy", SortOrder = 10, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupItsmChangeId(tenantId), TenantId = tenantId, ModuleId = ModuleItsmId(tenantId), Name = "IT Change & Problem", Icon = "git-pull-request", SortOrder = 20, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupItsmKnowledgeId(tenantId), TenantId = tenantId, ModuleId = ModuleItsmId(tenantId), Name = "IT Knowledge", Icon = "book-open", SortOrder = 30, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupItsmCmdbId(tenantId), TenantId = tenantId, ModuleId = ModuleItsmId(tenantId), Name = "CMDB & IT Assets", Icon = "server", SortOrder = 40, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        new() { Id = GroupItsmSetupId(tenantId), TenantId = tenantId, ModuleId = ModuleItsmId(tenantId), Name = "IT Service Levels & Setup", Icon = "settings-2", SortOrder = 50, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
    ];

    public static IReadOnlyList<NavigationMenuItem> CreateItems(string tenantId, DateTimeOffset now)
    {
        string[] allIt = ["IT-Admin", "IT-Service-Desk", "IT-Problem-Manager", "IT-Change-Manager", "IT-Asset-Manager", "IT-Configuration-Manager", "IT-Knowledge-Manager", UserContext.SystemManager];

        return
        [
            // ==================== CORE ====================
            // Company & Parties
            new() { Id = $"menu_{tenantId}_company", TenantId = tenantId, Title = "Company", Href = "app/Company", Icon = "building", GroupId = GroupCorePartiesId(tenantId), GroupName = "Company & Parties", SortOrder = 10, AllowedRoles = ["Finance-Admin", "Accounting-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_customer", TenantId = tenantId, Title = "Customer", Href = "app/Customer", Icon = "users", GroupId = GroupCorePartiesId(tenantId), GroupName = "Company & Parties", SortOrder = 20, AllowedRoles = ["CRM-Admin", "CRM-Lead-Management", "CRM-Sales", "Finance-Admin", "Finance-Receivable", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_customer_group", TenantId = tenantId, Title = "Customer Group", Href = "app/CustomerGroup", Icon = "folder-tree", GroupId = GroupCorePartiesId(tenantId), GroupName = "Company & Parties", SortOrder = 25, AllowedRoles = ["CRM-Admin", "Finance-Admin", "Finance-Receivable", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_vendor", TenantId = tenantId, Title = "Supplier", Href = "app/Vendor", Icon = "truck", GroupId = GroupCorePartiesId(tenantId), GroupName = "Company & Parties", SortOrder = 30, AllowedRoles = ["Procurement-Admin", "Procurement-Buyer", "Finance-Admin", "Finance-Payable", "Finance-Treasury", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_vendor_group", TenantId = tenantId, Title = "Supplier Group", Href = "app/VendorGroup", Icon = "folder-tree", GroupId = GroupCorePartiesId(tenantId), GroupName = "Company & Parties", SortOrder = 35, AllowedRoles = ["Procurement-Admin", "Finance-Admin", "Finance-Payable", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_contact", TenantId = tenantId, Title = "Contact", Href = "app/Contact", Icon = "contact", GroupId = GroupCorePartiesId(tenantId), GroupName = "Company & Parties", SortOrder = 40, AllowedRoles = ["CRM-Admin", "CRM-Lead-Management", "CRM-Sales", "Procurement-Admin", "Procurement-Buyer", "Finance-Admin", "Finance-Receivable", "Finance-Payable", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_address", TenantId = tenantId, Title = "Address", Href = "app/Address", Icon = "map-pin", GroupId = GroupCorePartiesId(tenantId), GroupName = "Company & Parties", SortOrder = 50, AllowedRoles = ["CRM-Admin", "CRM-Lead-Management", "CRM-Sales", "Procurement-Admin", "Procurement-Buyer", "Finance-Admin", "Finance-Receivable", "Finance-Payable", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_bank", TenantId = tenantId, Title = "Bank", Href = "app/Bank", Icon = "landmark", GroupId = GroupCorePartiesId(tenantId), GroupName = "Company & Parties", SortOrder = 60, AllowedRoles = ["Finance-Admin", "Finance-Treasury", "HR-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Product Catalog
            new() { Id = $"menu_{tenantId}_item", TenantId = tenantId, Title = "Item", Href = "app/Item", Icon = "package", GroupId = GroupCoreItemsId(tenantId), GroupName = "Product Catalog", SortOrder = 10, AllowedRoles = ["Procurement-Admin", "Procurement-Buyer", "CRM-Admin", "CRM-Sales", "Finance-Admin", "Stock-Admin", "Stock-Keeper", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_item_group", TenantId = tenantId, Title = "Item Group", Href = "app/ItemGroup", Icon = "folder-tree", GroupId = GroupCoreItemsId(tenantId), GroupName = "Product Catalog", SortOrder = 20, AllowedRoles = ["Procurement-Admin", "Finance-Admin", "Stock-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_price_list", TenantId = tenantId, Title = "Price List", Href = "app/PriceList", Icon = "list-ordered", GroupId = GroupCoreItemsId(tenantId), GroupName = "Product Catalog", SortOrder = 30, AllowedRoles = ["Procurement-Admin", "CRM-Admin", "CRM-Sales", "Finance-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_item_price", TenantId = tenantId, Title = "Item Price", Href = "app/ItemPrice", Icon = "badge-dollar-sign", GroupId = GroupCoreItemsId(tenantId), GroupName = "Product Catalog", SortOrder = 40, AllowedRoles = ["Procurement-Admin", "CRM-Admin", "CRM-Sales", "Finance-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_uom", TenantId = tenantId, Title = "UOM", Href = "app/UOM", Icon = "ruler", GroupId = GroupCoreItemsId(tenantId), GroupName = "Product Catalog", SortOrder = 50, AllowedRoles = ["Procurement-Admin", "Finance-Admin", "Stock-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Settings & Regional
            new() { Id = $"menu_{tenantId}_currency", TenantId = tenantId, Title = "Currency", Href = "app/Currency", Icon = "coins", GroupId = GroupCoreSettingsId(tenantId), GroupName = "Settings & Regional", SortOrder = 10, AllowedRoles = ["Finance-Admin", "Finance-Treasury", "Accounting-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_exchange_rate", TenantId = tenantId, Title = "Exchange Rate", Href = "app/CurrencyExchangeRate", Icon = "arrow-left-right", GroupId = GroupCoreSettingsId(tenantId), GroupName = "Settings & Regional", SortOrder = 20, AllowedRoles = ["Finance-Admin", "Finance-Treasury", "Accounting-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_payment_term", TenantId = tenantId, Title = "Payment Terms", Href = "app/PaymentTerm", Icon = "calendar", GroupId = GroupCoreSettingsId(tenantId), GroupName = "Settings & Regional", SortOrder = 30, AllowedRoles = ["Finance-Admin", "Procurement-Admin", "CRM-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_kpi_definition", TenantId = tenantId, Title = "KPI Catalog", Href = "app/KpiDefinition", Icon = "gauge", GroupId = GroupCoreSettingsId(tenantId), GroupName = "Settings & Regional", SortOrder = 40, AllowedRoles = ["Manager", "HR-Admin", "Finance-Admin", "Accounting-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_global_defaults", TenantId = tenantId, Title = "General Settings", Href = "app/GlobalDefaults", Icon = "settings", GroupId = GroupCoreSettingsId(tenantId), GroupName = "Settings & Regional", SortOrder = 50, AllowedRoles = ["Finance-Admin", "Accounting-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Business Processes
            new() { Id = $"menu_{tenantId}_process_hub", TenantId = tenantId, Title = "Process Hub", Href = "processes", Icon = "book-open", GroupId = GroupCoreProcessesId(tenantId), GroupName = "Business Processes", SortOrder = 5, AllowedRoles = ["Employee", "BPM-Process-Modeler", "BPM-Process-Owner", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_process_model", TenantId = tenantId, Title = "Process Models", Href = "app/ProcessModel", Icon = "workflow", GroupId = GroupCoreProcessesId(tenantId), GroupName = "Business Processes", SortOrder = 10, AllowedRoles = ["BPM-Process-Modeler", "BPM-Process-Owner", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_process_dictionary", TenantId = tenantId, Title = "Process Dictionary", Href = "app/ProcessDictionaryEntry", Icon = "library", GroupId = GroupCoreProcessesId(tenantId), GroupName = "Business Processes", SortOrder = 20, AllowedRoles = ["BPM-Process-Modeler", "BPM-Process-Owner", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_process_mining", TenantId = tenantId, Title = "Process Mining", Href = "process-mining", Icon = "chart-column", GroupId = GroupCoreProcessesId(tenantId), GroupName = "Business Processes", SortOrder = 30, AllowedRoles = ["BPM-Process-Modeler", "BPM-Process-Owner", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_process_modeling_settings", TenantId = tenantId, Title = "Modeling Conventions", Href = "app/ProcessModelingSettings", Icon = "settings", GroupId = GroupCoreProcessesId(tenantId), GroupName = "Business Processes", SortOrder = 90, AllowedRoles = ["BPM-Process-Owner", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // ==================== HUMAN RESOURCES ====================
            // Organization and Job Design
            new() { Id = $"menu_{tenantId}_org_unit_type", TenantId = tenantId, Title = "Organization Unit Type", Href = "app/OrganizationUnitType", Icon = "folder-tree", GroupId = GroupHrOrgJobDesignId(tenantId), GroupName = "Organization and Job Design", SortOrder = 10, AllowedRoles = ["HR-Admin", "HR-Employee-Management", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_org_unit", TenantId = tenantId, Title = "Organization Unit", Href = "app/OrganizationUnit", Icon = "layers", GroupId = GroupHrOrgJobDesignId(tenantId), GroupName = "Organization and Job Design", SortOrder = 20, AllowedRoles = ["HR-Admin", "HR-Employee-Management", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_org_chart", TenantId = tenantId, Title = "Organizational Chart", Href = "hr/organizational-chart", Icon = "git-branch", GroupId = GroupHrOrgJobDesignId(tenantId), GroupName = "Organization and Job Design", SortOrder = 30, AllowedRoles = [], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_job_family_group", TenantId = tenantId, Title = "Job Family Group", Href = "app/JobFamilyGroup", Icon = "folders", GroupId = GroupHrOrgJobDesignId(tenantId), GroupName = "Organization and Job Design", SortOrder = 40, AllowedRoles = ["HR-Admin", "HR-Employee-Management", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_job_family", TenantId = tenantId, Title = "Job Family", Href = "app/JobFamily", Icon = "folder", GroupId = GroupHrOrgJobDesignId(tenantId), GroupName = "Organization and Job Design", SortOrder = 50, AllowedRoles = ["HR-Admin", "HR-Employee-Management", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_job_profile", TenantId = tenantId, Title = "Job Profile", Href = "app/JobProfile", Icon = "file-badge", GroupId = GroupHrOrgJobDesignId(tenantId), GroupName = "Organization and Job Design", SortOrder = 60, AllowedRoles = ["HR-Admin", "HR-Employee-Management", "HR-Recruitment", "HR-Talent", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_position", TenantId = tenantId, Title = "Position", Href = "app/Position", Icon = "briefcase", GroupId = GroupHrOrgJobDesignId(tenantId), GroupName = "Organization and Job Design", SortOrder = 70, AllowedRoles = ["HR-Admin", "HR-Employee-Management", "HR-Recruitment", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_grade", TenantId = tenantId, Title = "Grade", Href = "app/Grade", Icon = "award", GroupId = GroupHrOrgJobDesignId(tenantId), GroupName = "Organization and Job Design", SortOrder = 80, AllowedRoles = ["HR-Admin", "HR-Employee-Management", "HR-Comben", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_location", TenantId = tenantId, Title = "Location", Href = "app/Location", Icon = "map-pinned", GroupId = GroupHrOrgJobDesignId(tenantId), GroupName = "Organization and Job Design", SortOrder = 90, AllowedRoles = ["HR-Admin", "HR-Employee-Management", "Finance-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Recruitment
            new() { Id = $"menu_{tenantId}_job_requisition", TenantId = tenantId, Title = "Job Requisition", Href = "app/JobRequisition", Icon = "file-search", GroupId = GroupHrRecruitmentId(tenantId), GroupName = "Recruitment", SortOrder = 10, AllowedRoles = ["HR-Recruitment", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_job_posting", TenantId = tenantId, Title = "Job Posting", Href = "app/JobPosting", Icon = "megaphone", GroupId = GroupHrRecruitmentId(tenantId), GroupName = "Recruitment", SortOrder = 20, AllowedRoles = ["HR-Recruitment", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_job_applicant", TenantId = tenantId, Title = "Job Applicant", Href = "app/JobApplicant", Icon = "user-plus", GroupId = GroupHrRecruitmentId(tenantId), GroupName = "Recruitment", SortOrder = 30, AllowedRoles = ["HR-Recruitment", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_interview", TenantId = tenantId, Title = "Interview", Href = "app/Interview", Icon = "message-square", GroupId = GroupHrRecruitmentId(tenantId), GroupName = "Recruitment", SortOrder = 40, AllowedRoles = ["HR-Recruitment", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_job_offer", TenantId = tenantId, Title = "Job Offer", Href = "app/JobOffer", Icon = "mail-check", GroupId = GroupHrRecruitmentId(tenantId), GroupName = "Recruitment", SortOrder = 50, AllowedRoles = ["HR-Recruitment", "HR-Admin", "HR-Employee-Management", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Personnel Management
            new() { Id = $"menu_{tenantId}_announcement", TenantId = tenantId, Title = "Announcement", Href = "app/Announcement", Icon = "megaphone", GroupId = GroupHrEmployeesId(tenantId), GroupName = "Personnel Management", SortOrder = 5, AllowedRoles = ["HR-Admin", "HR-Employee-Management", "Employee", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_employee", TenantId = tenantId, Title = "Employee", Href = "app/Employee", Icon = "user", GroupId = GroupHrEmployeesId(tenantId), GroupName = "Personnel Management", SortOrder = 10, AllowedRoles = ["HR-Employee-Management", "HR-Admin", "HR-Recruitment", "HR-Time-Attendance", "HR-Talent", "Manager", "Employee", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_onboarding_template", TenantId = tenantId, Title = "Onboarding Template", Href = "app/OnboardingTemplate", Icon = "list-checks", GroupId = GroupHrEmployeesId(tenantId), GroupName = "Personnel Management", SortOrder = 15, AllowedRoles = ["HR-Employee-Management", "HR-Admin", "HR-Recruitment", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_onboarding_list", TenantId = tenantId, Title = "Onboarding List", Href = "app/OnboardingList", Icon = "clipboard-check", GroupId = GroupHrEmployeesId(tenantId), GroupName = "Personnel Management", SortOrder = 18, AllowedRoles = ["HR-Employee-Management", "HR-Admin", "HR-Recruitment", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_contract", TenantId = tenantId, Title = "Employment Contract", Href = "app/EmploymentContract", Icon = "file-text", GroupId = GroupHrEmployeesId(tenantId), GroupName = "Personnel Management", SortOrder = 20, AllowedRoles = ["HR-Employee-Management", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_emp_assignment", TenantId = tenantId, Title = "Employee Assignment", Href = "app/EmployeeAssignment", Icon = "user-cog", GroupId = GroupHrEmployeesId(tenantId), GroupName = "Personnel Management", SortOrder = 30, AllowedRoles = ["HR-Employee-Management", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_job_change", TenantId = tenantId, Title = "Job Change", Href = "app/JobChange", Icon = "arrow-left-right", GroupId = GroupHrEmployeesId(tenantId), GroupName = "Personnel Management", SortOrder = 40, AllowedRoles = ["HR-Employee-Management", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_probation_evaluation", TenantId = tenantId, Title = "Probation Evaluation", Href = "app/ProbationEvaluation", Icon = "clipboard-check", GroupId = GroupHrEmployeesId(tenantId), GroupName = "Personnel Management", SortOrder = 42, AllowedRoles = ["HR-Employee-Management", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_biodata_change", TenantId = tenantId, Title = "Biodata Change Request", Href = "app/BiodataChangeRequest", Icon = "user-pen", GroupId = GroupHrEmployeesId(tenantId), GroupName = "Personnel Management", SortOrder = 45, AllowedRoles = ["Employee", "HR-Employee-Management", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_disciplinary_action", TenantId = tenantId, Title = "Disciplinary Action", Href = "app/DisciplinaryAction", Icon = "shield-alert", GroupId = GroupHrEmployeesId(tenantId), GroupName = "Personnel Management", SortOrder = 47, AllowedRoles = ["HR-Employee-Management", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_offboarding_template", TenantId = tenantId, Title = "Offboarding Template", Href = "app/OffboardingTemplate", Icon = "list-x", GroupId = GroupHrEmployeesId(tenantId), GroupName = "Personnel Management", SortOrder = 48, AllowedRoles = ["HR-Employee-Management", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_offboarding_list", TenantId = tenantId, Title = "Offboarding List", Href = "app/OffboardingList", Icon = "clipboard-x", GroupId = GroupHrEmployeesId(tenantId), GroupName = "Personnel Management", SortOrder = 49, AllowedRoles = ["HR-Employee-Management", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_separation", TenantId = tenantId, Title = "Employee Separation", Href = "app/EmployeeSeparation", Icon = "user-x", GroupId = GroupHrEmployeesId(tenantId), GroupName = "Personnel Management", SortOrder = 50, AllowedRoles = ["HR-Employee-Management", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Attendance & Daily Tracking
            new() { Id = $"menu_{tenantId}_attendance", TenantId = tenantId, Title = "Attendance", Href = "app/Attendance", Icon = "clock", GroupId = GroupHrAttendanceId(tenantId), GroupName = "Attendance & Daily Tracking", SortOrder = 10, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", "HR-Employee-Management", "Manager", "Employee", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_attendance_correction", TenantId = tenantId, Title = "Attendance Correction", Href = "app/AttendanceCorrection", Icon = "clock-alert", GroupId = GroupHrAttendanceId(tenantId), GroupName = "Attendance & Daily Tracking", SortOrder = 20, AllowedRoles = ["Employee", "HR-Time-Attendance", "HR-Admin", "HR-Employee-Management", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_attendance_recap", TenantId = tenantId, Title = "Attendance Recap", Href = "hr/attendance-recap", Icon = "table", GroupId = GroupHrAttendanceId(tenantId), GroupName = "Attendance & Daily Tracking", SortOrder = 30, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", "HR-Employee-Management", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_face_registration", TenantId = tenantId, Title = "Face Registration", Href = "app/FaceRegistration", Icon = "scan-face", GroupId = GroupHrAttendanceId(tenantId), GroupName = "Attendance & Daily Tracking", SortOrder = 40, AllowedRoles = ["Employee", "HR-Time-Attendance", "HR-Admin", "HR-Employee-Management", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Leave & Time Off
            new() { Id = $"menu_{tenantId}_leave_application", TenantId = tenantId, Title = "Leave Application", Href = "app/LeaveApplication", Icon = "calendar-days", GroupId = GroupHrLeaveId(tenantId), GroupName = "Leave & Time Off", SortOrder = 10, AllowedRoles = ["Employee", "HR-Time-Attendance", "HR-Admin", "HR-Employee-Management", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_leave_cancellation", TenantId = tenantId, Title = "Leave Cancellation", Href = "app/LeaveCancellation", Icon = "calendar-x", GroupId = GroupHrLeaveId(tenantId), GroupName = "Leave & Time Off", SortOrder = 15, AllowedRoles = ["Employee", "HR-Time-Attendance", "HR-Admin", "HR-Employee-Management", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_approval_delegation", TenantId = tenantId, Title = "Approval Delegation", Href = "app/ApprovalDelegation", Icon = "user-check", GroupId = GroupHrLeaveId(tenantId), GroupName = "Leave & Time Off", SortOrder = 17, AllowedRoles = ["Employee", "HR-Time-Attendance", "HR-Admin", "HR-Employee-Management", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_leave_allocation", TenantId = tenantId, Title = "Leave Allocation", Href = "app/LeaveAllocation", Icon = "calendar-plus", GroupId = GroupHrLeaveId(tenantId), GroupName = "Leave & Time Off", SortOrder = 20, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", "HR-Employee-Management", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_holiday_list", TenantId = tenantId, Title = "Holiday List", Href = "app/HolidayList", Icon = "calendar-heart", GroupId = GroupHrLeaveId(tenantId), GroupName = "Leave & Time Off", SortOrder = 30, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", "Finance-Admin", "Employee", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_leave_type", TenantId = tenantId, Title = "Leave Type", Href = "app/LeaveType", Icon = "calendar-range", GroupId = GroupHrLeaveId(tenantId), GroupName = "Leave & Time Off", SortOrder = 40, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_leave_policy", TenantId = tenantId, Title = "Leave Policy", Href = "app/LeavePolicy", Icon = "book", GroupId = GroupHrLeaveId(tenantId), GroupName = "Leave & Time Off", SortOrder = 50, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Roster Operations
            new() { Id = $"menu_{tenantId}_roster_calendar", TenantId = tenantId, Title = "Roster Calendar", Href = "hr/roster-calendar", Icon = "calendar", GroupId = GroupHrShiftRosterId(tenantId), GroupName = "Roster Operations", SortOrder = 10, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", "Manager", "Employee", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_daily_schedule", TenantId = tenantId, Title = "Daily Schedule", Href = "app/EmployeeDailySchedule", Icon = "calendar-clock", GroupId = GroupHrShiftRosterId(tenantId), GroupName = "Roster Operations", SortOrder = 20, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", "HR-Payroll", "Manager", "Employee", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_shift_assignment", TenantId = tenantId, Title = "Shift Assignment", Href = "app/ShiftAssignment", Icon = "user-check", GroupId = GroupHrShiftRosterId(tenantId), GroupName = "Roster Operations", SortOrder = 30, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_shift_pref", TenantId = tenantId, Title = "Shift Preference", Href = "app/ShiftPreference", Icon = "heart", GroupId = GroupHrShiftRosterId(tenantId), GroupName = "Roster Operations", SortOrder = 40, AllowedRoles = ["Employee", "HR-Time-Attendance", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_schedule_gen", TenantId = tenantId, Title = "Schedule Generation", Href = "app/ScheduleGeneration", Icon = "circle-play", GroupId = GroupHrShiftRosterId(tenantId), GroupName = "Roster Operations", SortOrder = 50, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_schedule_opt", TenantId = tenantId, Title = "Schedule Optimization", Href = "app/ScheduleOptimization", Icon = "sparkles", GroupId = GroupHrShiftRosterId(tenantId), GroupName = "Roster Operations", SortOrder = 60, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_shift_override", TenantId = tenantId, Title = "Shift Override", Href = "app/ShiftOverride", Icon = "calendar-check", GroupId = GroupHrShiftRosterId(tenantId), GroupName = "Roster Operations", SortOrder = 70, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_shift_swap", TenantId = tenantId, Title = "Shift Swap Request", Href = "app/ShiftSwapRequest", Icon = "repeat", GroupId = GroupHrShiftRosterId(tenantId), GroupName = "Roster Operations", SortOrder = 80, AllowedRoles = ["Employee", "HR-Time-Attendance", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_overtime", TenantId = tenantId, Title = "Overtime Request", Href = "app/OvertimeRequest", Icon = "timer", GroupId = GroupHrShiftRosterId(tenantId), GroupName = "Roster Operations", SortOrder = 90, AllowedRoles = ["Employee", "HR-Time-Attendance", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Shift Setup
            new() { Id = $"menu_{tenantId}_shift_type", TenantId = tenantId, Title = "Shift Type", Href = "app/ShiftType", Icon = "sun-moon", GroupId = GroupHrShiftSetupId(tenantId), GroupName = "Shift Setup", SortOrder = 10, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_work_schedule_rule", TenantId = tenantId, Title = "Work Schedule Rule", Href = "app/WorkScheduleRule", Icon = "shield-check", GroupId = GroupHrShiftSetupId(tenantId), GroupName = "Shift Setup", SortOrder = 20, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_shift_pattern", TenantId = tenantId, Title = "Shift Pattern", Href = "app/ShiftPattern", Icon = "layers", GroupId = GroupHrShiftSetupId(tenantId), GroupName = "Shift Setup", SortOrder = 30, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_shift_group", TenantId = tenantId, Title = "Shift Group", Href = "app/ShiftGroup", Icon = "users", GroupId = GroupHrShiftSetupId(tenantId), GroupName = "Shift Setup", SortOrder = 40, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_shift_req", TenantId = tenantId, Title = "Shift Requirement", Href = "app/ShiftRequirement", Icon = "target", GroupId = GroupHrShiftSetupId(tenantId), GroupName = "Shift Setup", SortOrder = 50, AllowedRoles = ["HR-Time-Attendance", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Payroll & Compensation
            new() { Id = $"menu_{tenantId}_payroll_run", TenantId = tenantId, Title = "Payroll Run", Href = "app/PayrollRun", Icon = "circle-play", GroupId = GroupHrPayrollId(tenantId), GroupName = "Payroll & Compensation", SortOrder = 10, AllowedRoles = ["HR-Payroll", "HR-Comben", "Finance-Treasury", "Accounting-General-Ledger", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_payslip", TenantId = tenantId, Title = "Payslip", Href = "app/Payslip", Icon = "receipt", GroupId = GroupHrPayrollId(tenantId), GroupName = "Payroll & Compensation", SortOrder = 20, AllowedRoles = ["Employee", "HR-Payroll", "HR-Comben", "Finance-Treasury", "Accounting-General-Ledger", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_tax_certificate", TenantId = tenantId, Title = "Tax Certificate", Href = "app/TaxCertificate", Icon = "file-check", GroupId = GroupHrPayrollId(tenantId), GroupName = "Payroll & Compensation", SortOrder = 22, AllowedRoles = ["Employee", "HR-Payroll", "HR-Comben", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_salary_assignment", TenantId = tenantId, Title = "Salary Assignment", Href = "app/SalaryAssignment", Icon = "badge-check", GroupId = GroupHrPayrollId(tenantId), GroupName = "Payroll & Compensation", SortOrder = 30, AllowedRoles = ["HR-Comben", "HR-Payroll", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_additional_salary", TenantId = tenantId, Title = "Additional Salary", Href = "app/AdditionalSalary", Icon = "file-plus", GroupId = GroupHrPayrollId(tenantId), GroupName = "Payroll & Compensation", SortOrder = 35, AllowedRoles = ["HR-Comben", "HR-Payroll", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_salary_component", TenantId = tenantId, Title = "Salary Component", Href = "app/SalaryComponent", Icon = "coins", GroupId = GroupHrPayrollId(tenantId), GroupName = "Payroll & Compensation", SortOrder = 40, AllowedRoles = ["HR-Comben", "HR-Payroll", "Accounting-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_salary_rate_table", TenantId = tenantId, Title = "Salary Rate Table", Href = "app/SalaryRateTable", Icon = "table", GroupId = GroupHrPayrollId(tenantId), GroupName = "Payroll & Compensation", SortOrder = 42, AllowedRoles = ["HR-Comben", "HR-Payroll", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_compensation_cycle", TenantId = tenantId, Title = "Compensation Cycle", Href = "app/CompensationCycle", Icon = "trending-up", GroupId = GroupHrPayrollId(tenantId), GroupName = "Payroll & Compensation", SortOrder = 44, AllowedRoles = ["HR-Comben", "HR-Payroll", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_compensation_worksheet", TenantId = tenantId, Title = "Compensation Worksheet", Href = "app/CompensationWorksheet", Icon = "table", GroupId = GroupHrPayrollId(tenantId), GroupName = "Payroll & Compensation", SortOrder = 46, AllowedRoles = ["HR-Comben", "HR-Payroll", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_payroll_settings", TenantId = tenantId, Title = "Payroll Settings", Href = "app/PayrollSettings", Icon = "settings", GroupId = GroupHrPayrollId(tenantId), GroupName = "Payroll & Compensation", SortOrder = 50, AllowedRoles = ["HR-Payroll", "HR-Comben", "Accounting-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Performance & Goals
            new() { Id = $"menu_{tenantId}_appraisal_cycle", TenantId = tenantId, Title = "Appraisal Cycle", Href = "app/AppraisalCycle", Icon = "repeat", GroupId = GroupHrPerformanceId(tenantId), GroupName = "Performance & Goals", SortOrder = 10, AllowedRoles = ["HR-Talent", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_appraisal", TenantId = tenantId, Title = "Appraisal", Href = "app/Appraisal", Icon = "award", GroupId = GroupHrPerformanceId(tenantId), GroupName = "Performance & Goals", SortOrder = 20, AllowedRoles = ["Employee", "HR-Talent", "HR-Admin", "HR-Employee-Management", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_feedback_360", TenantId = tenantId, Title = "360 Feedback", Href = "app/MultiRaterReview", Icon = "users", GroupId = GroupHrPerformanceId(tenantId), GroupName = "Performance & Goals", SortOrder = 30, AllowedRoles = ["Employee", "HR-Talent", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_feedback_requests", TenantId = tenantId, Title = "My Feedback Requests", Href = "app/FeedbackResponse", Icon = "message-square", GroupId = GroupHrPerformanceId(tenantId), GroupName = "Performance & Goals", SortOrder = 40, AllowedRoles = ["Employee", "HR-Talent", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_feedback_template", TenantId = tenantId, Title = "Feedback Template", Href = "app/FeedbackTemplate", Icon = "list-checks", GroupId = GroupHrPerformanceId(tenantId), GroupName = "Performance & Goals", SortOrder = 50, AllowedRoles = ["HR-Talent", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_okr_objective", TenantId = tenantId, Title = "Goals (OKR)", Href = "app/OkrObjective", Icon = "target", GroupId = GroupHrPerformanceId(tenantId), GroupName = "Performance & Goals", SortOrder = 60, AllowedRoles = ["Employee", "HR-Talent", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_one_on_one", TenantId = tenantId, Title = "1:1 Check-in", Href = "app/OneOnOne", Icon = "message-circle", GroupId = GroupHrPerformanceId(tenantId), GroupName = "Performance & Goals", SortOrder = 70, AllowedRoles = ["Employee", "HR-Talent", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Talent & Learning
            new() { Id = $"menu_{tenantId}_competency", TenantId = tenantId, Title = "Competency", Href = "app/Competency", Icon = "sparkles", GroupId = GroupHrTalentId(tenantId), GroupName = "Talent & Learning", SortOrder = 10, AllowedRoles = ["HR-Talent", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_talent_review", TenantId = tenantId, Title = "Talent Review", Href = "app/TalentReview", Icon = "grid-3x3", GroupId = GroupHrTalentId(tenantId), GroupName = "Talent & Learning", SortOrder = 20, AllowedRoles = ["HR-Talent", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_calibration_session", TenantId = tenantId, Title = "Calibration Session", Href = "app/CalibrationSession", Icon = "scale", GroupId = GroupHrTalentId(tenantId), GroupName = "Talent & Learning", SortOrder = 30, AllowedRoles = ["HR-Talent", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_succession_plan", TenantId = tenantId, Title = "Succession Plan", Href = "app/SuccessionPlan", Icon = "git-fork", GroupId = GroupHrTalentId(tenantId), GroupName = "Talent & Learning", SortOrder = 40, AllowedRoles = ["HR-Talent", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_development_plan", TenantId = tenantId, Title = "Development Plan", Href = "app/DevelopmentPlan", Icon = "trending-up", GroupId = GroupHrTalentId(tenantId), GroupName = "Talent & Learning", SortOrder = 50, AllowedRoles = ["Employee", "HR-Talent", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_training_program", TenantId = tenantId, Title = "Training Program", Href = "app/TrainingProgram", Icon = "book-open", GroupId = GroupHrTalentId(tenantId), GroupName = "Talent & Learning", SortOrder = 60, AllowedRoles = ["Employee", "HR-Talent", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_training_request", TenantId = tenantId, Title = "Training Request", Href = "app/TrainingRequest", Icon = "file-plus", GroupId = GroupHrTalentId(tenantId), GroupName = "Talent & Learning", SortOrder = 70, AllowedRoles = ["Employee", "HR-Talent", "HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_training_event", TenantId = tenantId, Title = "Training Event", Href = "app/TrainingEvent", Icon = "graduation-cap", GroupId = GroupHrTalentId(tenantId), GroupName = "Talent & Learning", SortOrder = 80, AllowedRoles = ["HR-Talent", "HR-Admin", "Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // HR Setup
            new() { Id = $"menu_{tenantId}_hr_settings", TenantId = tenantId, Title = "HR Settings", Href = "app/HRSettings", Icon = "settings", GroupId = GroupHrSetupId(tenantId), GroupName = "HR Setup", SortOrder = 10, AllowedRoles = ["HR-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // ==================== PROCUREMENT ====================
            // Purchasing
            new() { Id = $"menu_{tenantId}_purchase_request", TenantId = tenantId, Title = "Purchase Request", Href = "app/PurchaseRequest", Icon = "file-question-mark", GroupId = GroupProcOrdersId(tenantId), GroupName = "Purchasing", SortOrder = 10, AllowedRoles = ["Employee", "Manager", "Procurement-Admin", "Procurement-Buyer", "Procurement-Receiving", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_request_for_quotation", TenantId = tenantId, Title = "Request for Quotation", Href = "app/RequestForQuotation", Icon = "file-search", GroupId = GroupProcOrdersId(tenantId), GroupName = "Purchasing", SortOrder = 14, AllowedRoles = ["Procurement-Admin", "Procurement-Buyer", "Manager", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_supplier_quotation", TenantId = tenantId, Title = "Supplier Quotation", Href = "app/SupplierQuotation", Icon = "file-spreadsheet", GroupId = GroupProcOrdersId(tenantId), GroupName = "Purchasing", SortOrder = 16, AllowedRoles = ["Procurement-Admin", "Procurement-Buyer", "Manager", "Finance-Payable", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_purchase_order", TenantId = tenantId, Title = "Purchase Order", Href = "app/PurchaseOrder", Icon = "file-check", GroupId = GroupProcOrdersId(tenantId), GroupName = "Purchasing", SortOrder = 20, AllowedRoles = ["Procurement-Admin", "Procurement-Buyer", "Procurement-Receiving", "Finance-Payable", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_proc_vendor", TenantId = tenantId, Title = "Supplier", Href = "app/Vendor", Icon = "truck", GroupId = GroupProcOrdersId(tenantId), GroupName = "Purchasing", SortOrder = 30, AllowedRoles = ["Procurement-Admin", "Procurement-Buyer", "Finance-Admin", "Finance-Payable", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Receiving & Invoicing
            new() { Id = $"menu_{tenantId}_proc_goods_receipt", TenantId = tenantId, Title = "Goods Receipt", Href = "app/GoodsReceipt", Icon = "package-check", GroupId = GroupProcReceiptsId(tenantId), GroupName = "Receiving & Invoicing", SortOrder = 10, AllowedRoles = ["Procurement-Receiving", "Procurement-Buyer", "Procurement-Admin", "Stock-Keeper", "Finance-Payable", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_proc_purchase_invoice", TenantId = tenantId, Title = "Purchase Invoice", Href = "app/PurchaseInvoice", Icon = "receipt", GroupId = GroupProcReceiptsId(tenantId), GroupName = "Receiving & Invoicing", SortOrder = 20, AllowedRoles = ["Procurement-Admin", "Procurement-Buyer", "Procurement-Receiving", "Finance-Payable", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_proc_debit_note", TenantId = tenantId, Title = "Purchase Debit Note", Href = "app/PurchaseDebitNote", Icon = "file-minus", GroupId = GroupProcReceiptsId(tenantId), GroupName = "Receiving & Invoicing", SortOrder = 30, AllowedRoles = ["Procurement-Admin", "Procurement-Buyer", "Finance-Payable", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // ==================== ACCOUNTING ====================
            // General Ledger
            new() { Id = $"menu_{tenantId}_account", TenantId = tenantId, Title = "Chart of Accounts", Href = "app/Account", Icon = "list-tree", GroupId = GroupAccGlId(tenantId), GroupName = "General Ledger", SortOrder = 10, AllowedRoles = ["Accounting-Admin", "Accounting-General-Ledger", "Accounting-Closing", "Accounting-Audit", "Finance-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_journal_entry", TenantId = tenantId, Title = "Journal Entry", Href = "app/JournalEntry", Icon = "book-open", GroupId = GroupAccGlId(tenantId), GroupName = "General Ledger", SortOrder = 20, AllowedRoles = ["Accounting-General-Ledger", "Accounting-Admin", "Accounting-Closing", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_dimension", TenantId = tenantId, Title = "Accounting Dimension", Href = "app/AccountingDimension", Icon = "tag", GroupId = GroupAccGlId(tenantId), GroupName = "General Ledger", SortOrder = 30, AllowedRoles = ["Accounting-Admin", "Accounting-General-Ledger", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Budget & Costing
            new() { Id = $"menu_{tenantId}_budget", TenantId = tenantId, Title = "Budget", Href = "app/Budget", Icon = "wallet", GroupId = GroupAccBudgetId(tenantId), GroupName = "Budget & Costing", SortOrder = 10, AllowedRoles = ["Accounting-Budget-Costing", "Accounting-Admin", "Accounting-General-Ledger", "Accounting-Audit", "Finance-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_cost_center", TenantId = tenantId, Title = "Cost Center", Href = "app/CostCenter", Icon = "target", GroupId = GroupAccBudgetId(tenantId), GroupName = "Budget & Costing", SortOrder = 20, AllowedRoles = ["Accounting-Budget-Costing", "Accounting-Admin", "Accounting-General-Ledger", "Accounting-Audit", "Finance-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_project", TenantId = tenantId, Title = "Project", Href = "app/Project", Icon = "folder-kanban", GroupId = GroupAccBudgetId(tenantId), GroupName = "Budget & Costing", SortOrder = 30, AllowedRoles = ["Accounting-Budget-Costing", "Accounting-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Fixed Assets
            new() { Id = $"menu_{tenantId}_asset", TenantId = tenantId, Title = "Fixed Asset", Href = "app/Asset", Icon = "layers", GroupId = GroupAccAssetsId(tenantId), GroupName = "Fixed Assets", SortOrder = 10, AllowedRoles = ["Accounting-Fixed-Assets", "Accounting-Admin", "Accounting-General-Ledger", "Accounting-Audit", "IT-Asset-Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_depreciation_run", TenantId = tenantId, Title = "Depreciation Run", Href = "app/DepreciationRun", Icon = "trending-down", GroupId = GroupAccAssetsId(tenantId), GroupName = "Fixed Assets", SortOrder = 20, AllowedRoles = ["Accounting-Fixed-Assets", "Accounting-Admin", "Accounting-General-Ledger", "Accounting-Closing", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_asset_disposal", TenantId = tenantId, Title = "Asset Disposal", Href = "app/AssetDisposal", Icon = "trash-2", GroupId = GroupAccAssetsId(tenantId), GroupName = "Fixed Assets", SortOrder = 30, AllowedRoles = ["Accounting-Fixed-Assets", "Accounting-Admin", "Accounting-General-Ledger", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_asset_category", TenantId = tenantId, Title = "Asset Category", Href = "app/AssetCategory", Icon = "folder-tree", GroupId = GroupAccAssetsId(tenantId), GroupName = "Fixed Assets", SortOrder = 40, AllowedRoles = ["Accounting-Fixed-Assets", "Accounting-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Periods & Closing
            new() { Id = $"menu_{tenantId}_fiscal_year", TenantId = tenantId, Title = "Fiscal Year", Href = "app/FiscalYear", Icon = "calendar", GroupId = GroupAccClosingId(tenantId), GroupName = "Periods & Closing", SortOrder = 10, AllowedRoles = ["Accounting-Admin", "Accounting-Closing", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_accounting_period", TenantId = tenantId, Title = "Accounting Period", Href = "app/AccountingPeriod", Icon = "calendar-range", GroupId = GroupAccClosingId(tenantId), GroupName = "Periods & Closing", SortOrder = 20, AllowedRoles = ["Accounting-Closing", "Accounting-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_period_closing", TenantId = tenantId, Title = "Period Closing Voucher", Href = "app/PeriodClosingVoucher", Icon = "lock", GroupId = GroupAccClosingId(tenantId), GroupName = "Periods & Closing", SortOrder = 30, AllowedRoles = ["Accounting-Closing", "Accounting-Admin", "Accounting-General-Ledger", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_deferred_schedule", TenantId = tenantId, Title = "Deferred Schedule", Href = "app/DeferredSchedule", Icon = "calendar-clock", GroupId = GroupAccClosingId(tenantId), GroupName = "Periods & Closing", SortOrder = 35, AllowedRoles = ["Accounting-General-Ledger", "Accounting-Closing", "Accounting-Admin", "Accounting-Audit", "Finance-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_deferred_recognition_run", TenantId = tenantId, Title = "Deferred Recognition Run", Href = "app/DeferredRecognitionRun", Icon = "play-circle", GroupId = GroupAccClosingId(tenantId), GroupName = "Periods & Closing", SortOrder = 36, AllowedRoles = ["Accounting-General-Ledger", "Accounting-Closing", "Accounting-Admin", "Accounting-Audit", "Finance-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_accounting_settings", TenantId = tenantId, Title = "Accounting Settings", Href = "app/AccountingSettings", Icon = "settings", GroupId = GroupAccClosingId(tenantId), GroupName = "Periods & Closing", SortOrder = 40, AllowedRoles = ["Accounting-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // ==================== FINANCE ====================
            // Receivables (AR)
            new() { Id = $"menu_{tenantId}_sales_invoice", TenantId = tenantId, Title = "Sales Invoice", Href = "app/SalesInvoice", Icon = "file-text", GroupId = GroupFinInvoicesId(tenantId), GroupName = "Receivables (AR)", SortOrder = 10, AllowedRoles = ["Finance-Receivable", "Finance-Admin", "Finance-Treasury", "Finance-Tax", "Accounting-General-Ledger", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_sales_credit_note", TenantId = tenantId, Title = "Sales Credit Note", Href = "app/SalesCreditNote", Icon = "file-minus", GroupId = GroupFinInvoicesId(tenantId), GroupName = "Receivables (AR)", SortOrder = 20, AllowedRoles = ["Finance-Receivable", "Finance-Admin", "Finance-Tax", "Accounting-General-Ledger", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Payables (AP)
            new() { Id = $"menu_{tenantId}_purchase_invoice", TenantId = tenantId, Title = "Purchase Invoice", Href = "app/PurchaseInvoice", Icon = "receipt", GroupId = GroupFinPayablesId(tenantId), GroupName = "Payables (AP)", SortOrder = 10, AllowedRoles = ["Finance-Payable", "Finance-Admin", "Finance-Treasury", "Finance-Tax", "Accounting-General-Ledger", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_purchase_debit_note", TenantId = tenantId, Title = "Purchase Debit Note", Href = "app/PurchaseDebitNote", Icon = "file-minus", GroupId = GroupFinPayablesId(tenantId), GroupName = "Payables (AP)", SortOrder = 20, AllowedRoles = ["Finance-Payable", "Finance-Admin", "Finance-Tax", "Accounting-General-Ledger", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Payments & Treasury
            new() { Id = $"menu_{tenantId}_payment_entry", TenantId = tenantId, Title = "Payment Entry", Href = "app/PaymentEntry", Icon = "credit-card", GroupId = GroupFinBankingId(tenantId), GroupName = "Payments & Treasury", SortOrder = 10, AllowedRoles = ["Finance-Cashier", "Finance-Receivable", "Finance-Treasury", "Finance-Payable", "Finance-Admin", "Accounting-General-Ledger", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_payment_reconciliation", TenantId = tenantId, Title = "Payment Reconciliation", Href = "app/PaymentReconciliation", Icon = "split", GroupId = GroupFinBankingId(tenantId), GroupName = "Payments & Treasury", SortOrder = 20, AllowedRoles = ["Finance-Receivable", "Finance-Payable", "Finance-Treasury", "Finance-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_payment_run", TenantId = tenantId, Title = "Payment Run", Href = "app/PaymentRun", Icon = "send", GroupId = GroupFinBankingId(tenantId), GroupName = "Payments & Treasury", SortOrder = 30, AllowedRoles = ["Finance-Treasury", "Finance-Payable", "Finance-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_bank_account", TenantId = tenantId, Title = "Bank Account", Href = "app/BankAccount", Icon = "landmark", GroupId = GroupFinBankingId(tenantId), GroupName = "Payments & Treasury", SortOrder = 40, AllowedRoles = ["Finance-Treasury", "Finance-Cashier", "Finance-Admin", "Accounting-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_bank_statement", TenantId = tenantId, Title = "Bank Statement", Href = "app/BankStatement", Icon = "file-spreadsheet", GroupId = GroupFinBankingId(tenantId), GroupName = "Payments & Treasury", SortOrder = 50, AllowedRoles = ["Finance-Treasury", "Finance-Admin", "Accounting-General-Ledger", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_bank_reconciliation", TenantId = tenantId, Title = "Bank Reconciliation", Href = "app/BankReconciliation", Icon = "check-check", GroupId = GroupFinBankingId(tenantId), GroupName = "Payments & Treasury", SortOrder = 60, AllowedRoles = ["Finance-Treasury", "Finance-Admin", "Accounting-General-Ledger", "Accounting-Closing", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Taxation
            new() { Id = $"menu_{tenantId}_tax_invoice", TenantId = tenantId, Title = "Tax Invoice (Faktur Pajak)", Href = "app/TaxInvoice", Icon = "receipt", GroupId = GroupFinTaxId(tenantId), GroupName = "Taxation", SortOrder = 10, AllowedRoles = ["Finance-Tax", "Finance-Receivable", "Finance-Payable", "Finance-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_withholding_cert", TenantId = tenantId, Title = "Withholding Certificate (Bukti Potong)", Href = "app/WithholdingCertificate", Icon = "stamp", GroupId = GroupFinTaxId(tenantId), GroupName = "Taxation", SortOrder = 20, AllowedRoles = ["Finance-Tax", "Finance-Payable", "Finance-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_tax_code", TenantId = tenantId, Title = "Tax Code", Href = "app/TaxCode", Icon = "percent", GroupId = GroupFinTaxId(tenantId), GroupName = "Taxation", SortOrder = 30, AllowedRoles = ["Finance-Tax", "Finance-Admin", "Accounting-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Employee Claims
            new() { Id = $"menu_{tenantId}_expense_claim", TenantId = tenantId, Title = "Expense Claim", Href = "app/ExpenseClaim", Icon = "receipt-text", GroupId = GroupFinEmployeeId(tenantId), GroupName = "Employee Claims", SortOrder = 10, AllowedRoles = ["Employee", "Finance-Payable", "Finance-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_employee_advance", TenantId = tenantId, Title = "Employee Advance", Href = "app/EmployeeAdvance", Icon = "hand-coins", GroupId = GroupFinEmployeeId(tenantId), GroupName = "Employee Claims", SortOrder = 20, AllowedRoles = ["Employee", "Finance-Payable", "Finance-Treasury", "Finance-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_expense_claim_type", TenantId = tenantId, Title = "Expense Claim Type", Href = "app/ExpenseClaimType", Icon = "tags", GroupId = GroupFinEmployeeId(tenantId), GroupName = "Employee Claims", SortOrder = 30, AllowedRoles = ["Finance-Admin", "Finance-Payable", "Accounting-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Finance Setup
            new() { Id = $"menu_{tenantId}_finance_settings", TenantId = tenantId, Title = "Finance Settings", Href = "app/FinanceSettings", Icon = "settings", GroupId = GroupFinSetupId(tenantId), GroupName = "Finance Setup", SortOrder = 10, AllowedRoles = ["Finance-Admin", "Accounting-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // ==================== CRM & SALES ====================
            // Sales Pipeline
            new() { Id = $"menu_{tenantId}_lead", TenantId = tenantId, Title = "Lead", Href = "app/Lead", Icon = "user-plus", GroupId = GroupCrmPipelineId(tenantId), GroupName = "Sales Pipeline", SortOrder = 10, AllowedRoles = ["CRM-Lead-Management", "CRM-Marketing", "CRM-Sales", "CRM-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_opportunity", TenantId = tenantId, Title = "Opportunity", Href = "app/Opportunity", Icon = "target", GroupId = GroupCrmPipelineId(tenantId), GroupName = "Sales Pipeline", SortOrder = 20, AllowedRoles = ["CRM-Lead-Management", "CRM-Sales", "CRM-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_quotation", TenantId = tenantId, Title = "Quotation", Href = "app/Quotation", Icon = "file-text", GroupId = GroupCrmPipelineId(tenantId), GroupName = "Sales Pipeline", SortOrder = 30, AllowedRoles = ["CRM-Sales", "CRM-Admin", "Finance-Receivable", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_sales_order", TenantId = tenantId, Title = "Sales Order", Href = "app/SalesOrder", Icon = "shopping-bag", GroupId = GroupCrmPipelineId(tenantId), GroupName = "Sales Pipeline", SortOrder = 40, AllowedRoles = ["CRM-Sales", "CRM-Admin", "Finance-Receivable", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Customers & Contracts
            new() { Id = $"menu_{tenantId}_crm_customer", TenantId = tenantId, Title = "Customer", Href = "app/Customer", Icon = "users", GroupId = GroupCrmCustomersId(tenantId), GroupName = "Customers & Contracts", SortOrder = 10, AllowedRoles = ["CRM-Sales", "CRM-Lead-Management", "CRM-Admin", "Finance-Receivable", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_customer_contract", TenantId = tenantId, Title = "Customer Contract", Href = "app/CustomerContract", Icon = "handshake", GroupId = GroupCrmCustomersId(tenantId), GroupName = "Customers & Contracts", SortOrder = 20, AllowedRoles = ["CRM-Sales", "CRM-Admin", "Finance-Receivable", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_activity", TenantId = tenantId, Title = "Activity", Href = "app/Activity", Icon = "square-check-big", GroupId = GroupCrmCustomersId(tenantId), GroupName = "Customers & Contracts", SortOrder = 30, AllowedRoles = ["CRM-Lead-Management", "CRM-Sales", "CRM-Marketing", "CRM-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_campaign", TenantId = tenantId, Title = "Campaign", Href = "app/Campaign", Icon = "megaphone", GroupId = GroupCrmCustomersId(tenantId), GroupName = "Customers & Contracts", SortOrder = 40, AllowedRoles = ["CRM-Marketing", "CRM-Lead-Management", "CRM-Sales", "CRM-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Commissions
            new() { Id = $"menu_{tenantId}_commission_plan", TenantId = tenantId, Title = "Commission Plan", Href = "app/CommissionPlan", Icon = "badge-percent", GroupId = GroupCrmSettingsId(tenantId), GroupName = "Commissions", SortOrder = 10, AllowedRoles = ["CRM-Sales", "CRM-Admin", "Finance-Admin", "Finance-Payable", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_commission_statement", TenantId = tenantId, Title = "Commission Statement", Href = "app/CommissionStatement", Icon = "file-spreadsheet", GroupId = GroupCrmSettingsId(tenantId), GroupName = "Commissions", SortOrder = 20, AllowedRoles = ["CRM-Sales", "CRM-Admin", "Finance-Payable", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // CRM Setup
            new() { Id = $"menu_{tenantId}_sales_stage", TenantId = tenantId, Title = "Sales Stage", Href = "app/SalesStage", Icon = "kanban", GroupId = GroupCrmSetupId(tenantId), GroupName = "CRM Setup", SortOrder = 10, AllowedRoles = ["CRM-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_territory", TenantId = tenantId, Title = "Territory", Href = "app/Territory", Icon = "map", GroupId = GroupCrmSetupId(tenantId), GroupName = "CRM Setup", SortOrder = 20, AllowedRoles = ["CRM-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_industry", TenantId = tenantId, Title = "Industry", Href = "app/Industry", Icon = "factory", GroupId = GroupCrmSetupId(tenantId), GroupName = "CRM Setup", SortOrder = 30, AllowedRoles = ["CRM-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_lead_source", TenantId = tenantId, Title = "Lead Source", Href = "app/LeadSource", Icon = "radio", GroupId = GroupCrmSetupId(tenantId), GroupName = "CRM Setup", SortOrder = 40, AllowedRoles = ["CRM-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_lost_reason", TenantId = tenantId, Title = "Lost Reason", Href = "app/LostReason", Icon = "circle-x", GroupId = GroupCrmSetupId(tenantId), GroupName = "CRM Setup", SortOrder = 50, AllowedRoles = ["CRM-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_crm_settings", TenantId = tenantId, Title = "CRM Settings", Href = "app/CRMSettings", Icon = "settings", GroupId = GroupCrmSetupId(tenantId), GroupName = "CRM Setup", SortOrder = 60, AllowedRoles = ["CRM-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // ==================== STOCK ====================
            // Inventory Operations
            new() { Id = $"menu_{tenantId}_stock_entry", TenantId = tenantId, Title = "Stock Entry", Href = "app/StockEntry", Icon = "arrow-up-down", GroupId = GroupStockOpsId(tenantId), GroupName = "Inventory Operations", SortOrder = 10, AllowedRoles = ["Stock-Keeper", "Stock-Admin", "Stock-Opname", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_stock_reconciliation", TenantId = tenantId, Title = "Stock Opname", Href = "app/StockReconciliation", Icon = "clipboard-check", GroupId = GroupStockOpsId(tenantId), GroupName = "Inventory Operations", SortOrder = 20, AllowedRoles = ["Stock-Opname", "Stock-Admin", "Stock-Keeper", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_stock_goods_receipt", TenantId = tenantId, Title = "Goods Receipt", Href = "app/GoodsReceipt", Icon = "package-check", GroupId = GroupStockOpsId(tenantId), GroupName = "Inventory Operations", SortOrder = 30, AllowedRoles = ["Stock-Keeper", "Stock-Admin", "Procurement-Receiving", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Warehouses & Catalog
            new() { Id = $"menu_{tenantId}_warehouse", TenantId = tenantId, Title = "Warehouse", Href = "app/Warehouse", Icon = "warehouse", GroupId = GroupStockMasterId(tenantId), GroupName = "Warehouses & Catalog", SortOrder = 10, AllowedRoles = ["Stock-Admin", "Stock-Keeper", "Stock-Opname", "Procurement-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_stock_item", TenantId = tenantId, Title = "Item Catalog", Href = "app/Item", Icon = "package", GroupId = GroupStockMasterId(tenantId), GroupName = "Warehouses & Catalog", SortOrder = 20, AllowedRoles = ["Stock-Admin", "Stock-Keeper", "Stock-Opname", "Procurement-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_stock_settings", TenantId = tenantId, Title = "Stock Settings", Href = "app/StockSettings", Icon = "settings", GroupId = GroupStockMasterId(tenantId), GroupName = "Warehouses & Catalog", SortOrder = 30, AllowedRoles = ["Stock-Admin", "Accounting-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Supply chain features: inactive until switched on in Supply Chain Settings (Scm.Menus).
            new() { Id = $"menu_{tenantId}_delivery_note", TenantId = tenantId, Title = "Delivery Note", Href = "app/DeliveryNote", Icon = "truck", GroupId = GroupStockOutboundId(tenantId), GroupName = "Delivery & Returns", SortOrder = 10, AllowedRoles = ["Stock-Keeper", "Stock-Admin", "Finance-Receivable", "CRM-Sales", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_pick_list", TenantId = tenantId, Title = "Pick List", Href = "app/PickList", Icon = "list-checks", GroupId = GroupStockOutboundId(tenantId), GroupName = "Delivery & Returns", SortOrder = 20, AllowedRoles = ["Stock-Keeper", "Stock-Admin", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_packing_slip", TenantId = tenantId, Title = "Packing Slip", Href = "app/PackingSlip", Icon = "package", GroupId = GroupStockOutboundId(tenantId), GroupName = "Delivery & Returns", SortOrder = 30, AllowedRoles = ["Stock-Keeper", "Stock-Admin", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_shipment", TenantId = tenantId, Title = "Shipment", Href = "app/Shipment", Icon = "ship", GroupId = GroupStockOutboundId(tenantId), GroupName = "Delivery & Returns", SortOrder = 40, AllowedRoles = ["Stock-Keeper", "Stock-Admin", "CRM-Sales", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_sales_return", TenantId = tenantId, Title = "Customer Return", Href = "app/SalesReturn", Icon = "undo-2", GroupId = GroupStockOutboundId(tenantId), GroupName = "Delivery & Returns", SortOrder = 50, AllowedRoles = ["Stock-Keeper", "Stock-Admin", "Finance-Receivable", "CRM-Sales", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_purchase_return", TenantId = tenantId, Title = "Supplier Return", Href = "app/PurchaseReturn", Icon = "redo-2", GroupId = GroupStockOutboundId(tenantId), GroupName = "Delivery & Returns", SortOrder = 60, AllowedRoles = ["Stock-Keeper", "Stock-Admin", "Finance-Payable", "Procurement-Buyer", "Procurement-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_stock_reservation", TenantId = tenantId, Title = "Stock Reservation", Href = "app/StockReservation", Icon = "lock", GroupId = GroupStockOutboundId(tenantId), GroupName = "Delivery & Returns", SortOrder = 70, AllowedRoles = ["Stock-Keeper", "Stock-Admin", "CRM-Sales", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_replenishment_plan", TenantId = tenantId, Title = "Replenishment Plan", Href = "app/ReplenishmentPlan", Icon = "refresh-cw", GroupId = GroupStockPlanningId(tenantId), GroupName = "Stock Planning", SortOrder = 10, AllowedRoles = ["Stock-Admin", "Procurement-Buyer", "Procurement-Admin", "Manufacturing-Admin", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_demand_forecast", TenantId = tenantId, Title = "Demand Forecast", Href = "app/DemandForecast", Icon = "trending-up", GroupId = GroupStockPlanningId(tenantId), GroupName = "Stock Planning", SortOrder = 20, AllowedRoles = ["Stock-Admin", "Procurement-Admin", "Manufacturing-Admin", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_quality_inspection", TenantId = tenantId, Title = "Quality Inspection", Href = "app/QualityInspection", Icon = "clipboard-check", GroupId = GroupStockQualityId(tenantId), GroupName = "Quality & Traceability", SortOrder = 10, AllowedRoles = ["Stock-Quality", "Stock-Keeper", "Stock-Admin", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_quality_template", TenantId = tenantId, Title = "Quality Template", Href = "app/QualityTemplate", Icon = "list", GroupId = GroupStockQualityId(tenantId), GroupName = "Quality & Traceability", SortOrder = 20, AllowedRoles = ["Stock-Quality", "Stock-Admin", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_batch", TenantId = tenantId, Title = "Batch", Href = "app/Batch", Icon = "layers", GroupId = GroupStockQualityId(tenantId), GroupName = "Quality & Traceability", SortOrder = 30, AllowedRoles = ["Stock-Keeper", "Stock-Admin", "Stock-Quality", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_serial_number", TenantId = tenantId, Title = "Serial Number", Href = "app/SerialNumber", Icon = "hash", GroupId = GroupStockQualityId(tenantId), GroupName = "Quality & Traceability", SortOrder = 40, AllowedRoles = ["Stock-Keeper", "Stock-Admin", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_landed_cost_voucher", TenantId = tenantId, Title = "Landed Cost Voucher", Href = "app/LandedCostVoucher", Icon = "coins", GroupId = GroupStockOpsId(tenantId), GroupName = "Inventory Operations", SortOrder = 40, AllowedRoles = ["Stock-Admin", "Finance-Payable", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_stock_closing", TenantId = tenantId, Title = "Stock Closing", Href = "app/StockClosing", Icon = "calendar-check", GroupId = GroupStockOpsId(tenantId), GroupName = "Inventory Operations", SortOrder = 50, AllowedRoles = ["Stock-Admin", "Accounting-Closing", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_storage_location", TenantId = tenantId, Title = "Storage Location", Href = "app/StorageLocation", Icon = "map-pin", GroupId = GroupStockMasterId(tenantId), GroupName = "Warehouses & Catalog", SortOrder = 15, AllowedRoles = ["Stock-Keeper", "Stock-Admin", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_supply_chain_settings", TenantId = tenantId, Title = "Supply Chain Settings", Href = "app/SupplyChainSettings", Icon = "sliders-horizontal", GroupId = GroupStockMasterId(tenantId), GroupName = "Warehouses & Catalog", SortOrder = 40, AllowedRoles = ["Stock-Admin", "Accounting-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_blanket_order", TenantId = tenantId, Title = "Blanket Order", Href = "app/BlanketOrder", Icon = "file-pen-line", GroupId = GroupProcOrdersId(tenantId), GroupName = "Purchasing", SortOrder = 24, AllowedRoles = ["Procurement-Buyer", "Procurement-Admin", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_purchase_order_closure", TenantId = tenantId, Title = "Purchase Order Closure", Href = "app/PurchaseOrderClosure", Icon = "circle-x", GroupId = GroupProcOrdersId(tenantId), GroupName = "Purchasing", SortOrder = 26, AllowedRoles = ["Procurement-Buyer", "Procurement-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_supplier_scorecard", TenantId = tenantId, Title = "Supplier Scorecard", Href = "app/SupplierScorecard", Icon = "star", GroupId = GroupProcOrdersId(tenantId), GroupName = "Purchasing", SortOrder = 40, AllowedRoles = ["Procurement-Buyer", "Procurement-Admin", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_import_declaration", TenantId = tenantId, Title = "Import Declaration", Href = "app/ImportDeclaration", Icon = "ship", GroupId = GroupProcReceiptsId(tenantId), GroupName = "Receiving & Invoicing", SortOrder = 15, AllowedRoles = ["Procurement-Buyer", "Procurement-Admin", "Finance-Payable", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_work_order", TenantId = tenantId, Title = "Work Order", Href = "app/WorkOrder", Icon = "hammer", GroupId = GroupMfgProductionId(tenantId), GroupName = "Production", SortOrder = 10, AllowedRoles = ["Manufacturing-Admin", "Manufacturing-Operator", "Stock-Admin", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_production_entry", TenantId = tenantId, Title = "Production Entry", Href = "app/ProductionEntry", Icon = "factory", GroupId = GroupMfgProductionId(tenantId), GroupName = "Production", SortOrder = 20, AllowedRoles = ["Manufacturing-Admin", "Manufacturing-Operator", "Accounting-Audit", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_job_card", TenantId = tenantId, Title = "Job Card", Href = "app/JobCard", Icon = "timer", GroupId = GroupMfgProductionId(tenantId), GroupName = "Production", SortOrder = 30, AllowedRoles = ["Manufacturing-Admin", "Manufacturing-Operator", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_bill_of_materials", TenantId = tenantId, Title = "Bill of Materials", Href = "app/BillOfMaterials", Icon = "network", GroupId = GroupMfgSetupId(tenantId), GroupName = "Production Setup", SortOrder = 10, AllowedRoles = ["Manufacturing-Admin", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_routing", TenantId = tenantId, Title = "Routing", Href = "app/Routing", Icon = "route", GroupId = GroupMfgSetupId(tenantId), GroupName = "Production Setup", SortOrder = 20, AllowedRoles = ["Manufacturing-Admin", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_workstation", TenantId = tenantId, Title = "Workstation", Href = "app/Workstation", Icon = "wrench", GroupId = GroupMfgSetupId(tenantId), GroupName = "Production Setup", SortOrder = 30, AllowedRoles = ["Manufacturing-Admin", UserContext.SystemManager], IsSystem = true, IsActive = false, CreatedAt = now, UpdatedAt = now },

            // ==================== IT SERVICE MANAGEMENT ====================
            // IT Service Desk
            new() { Id = $"menu_{tenantId}_it_incident", TenantId = tenantId, Title = "Incident", Href = "app/ITIncident", Icon = "circle-alert", GroupId = GroupItsmServiceDeskId(tenantId), GroupName = "IT Service Desk", SortOrder = 10, AllowedRoles = ["Employee", "IT-Service-Desk", "IT-Admin", "IT-Problem-Manager", "IT-Change-Manager", "IT-Configuration-Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_service_request", TenantId = tenantId, Title = "Service Request", Href = "app/ITServiceRequest", Icon = "shopping-bag", GroupId = GroupItsmServiceDeskId(tenantId), GroupName = "IT Service Desk", SortOrder = 20, AllowedRoles = ["Employee", "IT-Service-Desk", "IT-Admin", "IT-Asset-Manager", "IT-Change-Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_access_request", TenantId = tenantId, Title = "Access Request", Href = "app/ITAccessRequest", Icon = "key-round", GroupId = GroupItsmServiceDeskId(tenantId), GroupName = "IT Service Desk", SortOrder = 30, AllowedRoles = ["Employee", "IT-Service-Desk", "IT-Admin", "IT-Configuration-Manager", "HR-Employee-Management", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_task", TenantId = tenantId, Title = "IT Task", Href = "app/ITTask", Icon = "list-checks", GroupId = GroupItsmServiceDeskId(tenantId), GroupName = "IT Service Desk", SortOrder = 40, AllowedRoles = ["Employee", .. allIt], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_catalog_item", TenantId = tenantId, Title = "Service Catalog", Href = "app/ITServiceCatalogItem", Icon = "layout-grid", GroupId = GroupItsmServiceDeskId(tenantId), GroupName = "IT Service Desk", SortOrder = 50, AllowedRoles = ["Employee", "IT-Admin", "IT-Service-Desk", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // IT Change & Problem
            new() { Id = $"menu_{tenantId}_it_change_request", TenantId = tenantId, Title = "Change Request", Href = "app/ITChangeRequest", Icon = "git-pull-request", GroupId = GroupItsmChangeId(tenantId), GroupName = "IT Change & Problem", SortOrder = 10, AllowedRoles = ["IT-Change-Manager", "IT-Service-Desk", "IT-Configuration-Manager", "IT-Problem-Manager", "IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_problem", TenantId = tenantId, Title = "Problem", Href = "app/ITProblem", Icon = "bug", GroupId = GroupItsmChangeId(tenantId), GroupName = "IT Change & Problem", SortOrder = 20, AllowedRoles = ["IT-Problem-Manager", "IT-Service-Desk", "IT-Change-Manager", "IT-Configuration-Manager", "IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // IT Knowledge
            new() { Id = $"menu_{tenantId}_it_knowledge_article", TenantId = tenantId, Title = "Knowledge Article", Href = "app/ITKnowledgeArticle", Icon = "book-open", GroupId = GroupItsmKnowledgeId(tenantId), GroupName = "IT Knowledge", SortOrder = 10, AllowedRoles = ["Employee", "IT-Knowledge-Manager", "IT-Service-Desk", "IT-Problem-Manager", "IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_knowledge_base", TenantId = tenantId, Title = "Knowledge Base", Href = "app/ITKnowledgeBase", Icon = "library", GroupId = GroupItsmKnowledgeId(tenantId), GroupName = "IT Knowledge", SortOrder = 20, AllowedRoles = ["IT-Knowledge-Manager", "IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // CMDB & IT Assets
            new() { Id = $"menu_{tenantId}_it_configuration_item", TenantId = tenantId, Title = "Configuration Item", Href = "app/ITConfigurationItem", Icon = "server", GroupId = GroupItsmCmdbId(tenantId), GroupName = "CMDB & IT Assets", SortOrder = 10, AllowedRoles = ["IT-Configuration-Manager", "IT-Asset-Manager", "IT-Change-Manager", "IT-Problem-Manager", "IT-Service-Desk", "IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_ci_relationship", TenantId = tenantId, Title = "CI Relationship", Href = "app/ITCIRelationship", Icon = "network", GroupId = GroupItsmCmdbId(tenantId), GroupName = "CMDB & IT Assets", SortOrder = 20, AllowedRoles = ["IT-Configuration-Manager", "IT-Change-Manager", "IT-Problem-Manager", "IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_business_service", TenantId = tenantId, Title = "Business Service", Href = "app/ITBusinessService", Icon = "blocks", GroupId = GroupItsmCmdbId(tenantId), GroupName = "CMDB & IT Assets", SortOrder = 30, AllowedRoles = ["IT-Configuration-Manager", "IT-Change-Manager", "IT-Service-Desk", "IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_asset", TenantId = tenantId, Title = "IT Asset", Href = "app/ITAsset", Icon = "laptop", GroupId = GroupItsmCmdbId(tenantId), GroupName = "CMDB & IT Assets", SortOrder = 40, AllowedRoles = ["IT-Asset-Manager", "IT-Service-Desk", "IT-Configuration-Manager", "IT-Admin", "Accounting-Fixed-Assets", "Employee", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_product_model", TenantId = tenantId, Title = "Product Model", Href = "app/ITProductModel", Icon = "cpu", GroupId = GroupItsmCmdbId(tenantId), GroupName = "CMDB & IT Assets", SortOrder = 50, AllowedRoles = ["IT-Asset-Manager", "IT-Configuration-Manager", "IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_software_license", TenantId = tenantId, Title = "Software License", Href = "app/ITSoftwareLicense", Icon = "badge-check", GroupId = GroupItsmCmdbId(tenantId), GroupName = "CMDB & IT Assets", SortOrder = 60, AllowedRoles = ["IT-Asset-Manager", "IT-Configuration-Manager", "IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_software_installation", TenantId = tenantId, Title = "Software Installation", Href = "app/ITSoftwareInstallation", Icon = "package", GroupId = GroupItsmCmdbId(tenantId), GroupName = "CMDB & IT Assets", SortOrder = 70, AllowedRoles = ["IT-Asset-Manager", "IT-Configuration-Manager", "IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_contract", TenantId = tenantId, Title = "IT Contract", Href = "app/ITContract", Icon = "file-pen-line", GroupId = GroupItsmCmdbId(tenantId), GroupName = "CMDB & IT Assets", SortOrder = 80, AllowedRoles = ["IT-Asset-Manager", "IT-Admin", "Accounting-Fixed-Assets", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // IT Service Levels & Setup
            new() { Id = $"menu_{tenantId}_it_sla_definition", TenantId = tenantId, Title = "SLA Definition", Href = "app/ITSLADefinition", Icon = "timer", GroupId = GroupItsmSetupId(tenantId), GroupName = "IT Service Levels & Setup", SortOrder = 10, AllowedRoles = ["IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_task_sla", TenantId = tenantId, Title = "Task SLA", Href = "app/ITTaskSLA", Icon = "hourglass", GroupId = GroupItsmSetupId(tenantId), GroupName = "IT Service Levels & Setup", SortOrder = 20, AllowedRoles = ["IT-Admin", "IT-Problem-Manager", "IT-Change-Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_business_schedule", TenantId = tenantId, Title = "Business Schedule", Href = "app/ITBusinessSchedule", Icon = "calendar-clock", GroupId = GroupItsmSetupId(tenantId), GroupName = "IT Service Levels & Setup", SortOrder = 30, AllowedRoles = ["IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_escalation_policy", TenantId = tenantId, Title = "Escalation Policy", Href = "app/ITEscalationPolicy", Icon = "siren", GroupId = GroupItsmSetupId(tenantId), GroupName = "IT Service Levels & Setup", SortOrder = 40, AllowedRoles = ["IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_on_call_schedule", TenantId = tenantId, Title = "On-Call Schedule", Href = "app/ITOnCallSchedule", Icon = "phone-call", GroupId = GroupItsmSetupId(tenantId), GroupName = "IT Service Levels & Setup", SortOrder = 50, AllowedRoles = ["IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_assignment_group", TenantId = tenantId, Title = "Assignment Group", Href = "app/ITAssignmentGroup", Icon = "users-round", GroupId = GroupItsmSetupId(tenantId), GroupName = "IT Service Levels & Setup", SortOrder = 60, AllowedRoles = ["IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_assignment_rule", TenantId = tenantId, Title = "Assignment Rule", Href = "app/ITAssignmentRule", Icon = "route", GroupId = GroupItsmSetupId(tenantId), GroupName = "IT Service Levels & Setup", SortOrder = 70, AllowedRoles = ["IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_service_category", TenantId = tenantId, Title = "Service Category", Href = "app/ITServiceCategory", Icon = "folder-tree", GroupId = GroupItsmSetupId(tenantId), GroupName = "IT Service Levels & Setup", SortOrder = 80, AllowedRoles = ["IT-Admin", "IT-Knowledge-Manager", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_it_settings", TenantId = tenantId, Title = "IT Settings", Href = "app/ITSettings", Icon = "settings", GroupId = GroupItsmSetupId(tenantId), GroupName = "IT Service Levels & Setup", SortOrder = 90, AllowedRoles = ["IT-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },

            // Case Management
            new() { Id = $"menu_{tenantId}_case", TenantId = tenantId, Title = "Case", Href = "app/Case", Icon = "message-square", GroupId = GroupCaseWorkId(tenantId), GroupName = "Cases", SortOrder = 10, AllowedRoles = ["Employee", "Case-Agent", "Case-Supervisor", "Case-Admin", "CRM-Sales", "Finance-Receivable", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_case_type", TenantId = tenantId, Title = "Case Type", Href = "app/CaseType", Icon = "tags", GroupId = GroupCaseSetupId(tenantId), GroupName = "Case Setup", SortOrder = 10, AllowedRoles = ["Case-Admin", "Case-Supervisor", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_case_category", TenantId = tenantId, Title = "Case Category", Href = "app/CaseCategory", Icon = "folder-tree", GroupId = GroupCaseSetupId(tenantId), GroupName = "Case Setup", SortOrder = 20, AllowedRoles = ["Case-Admin", "Case-Supervisor", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_case_team", TenantId = tenantId, Title = "Case Team", Href = "app/CaseTeam", Icon = "users-round", GroupId = GroupCaseSetupId(tenantId), GroupName = "Case Setup", SortOrder = 30, AllowedRoles = ["Case-Admin", "Case-Supervisor", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_case_sla_policy", TenantId = tenantId, Title = "Case SLA Policy", Href = "app/CaseSLAPolicy", Icon = "timer", GroupId = GroupCaseSetupId(tenantId), GroupName = "Case Setup", SortOrder = 40, AllowedRoles = ["Case-Admin", "Case-Supervisor", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new() { Id = $"menu_{tenantId}_case_settings", TenantId = tenantId, Title = "Case Settings", Href = "app/CaseSettings", Icon = "settings", GroupId = GroupCaseSetupId(tenantId), GroupName = "Case Setup", SortOrder = 50, AllowedRoles = ["Case-Admin", UserContext.SystemManager], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        ];
    }
}
