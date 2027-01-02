using System.Runtime.CompilerServices;
using Apps.Erp.Hooks;
using Apps.Erp.Reports;
using Apps.Erp.Accounting;
using Framework.Accounting;
using Framework.Persistence;
using Framework.Persistence.PostgreSql;
using Framework.Web;
using Framework.Web.Home;
using Framework.Web.Imports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

[assembly: InternalsVisibleTo("Framework.Tests")]

namespace Apps.Erp;

public static class ErpRegistration
{
    /// <summary>
    /// ESS: mobile attendance punches are persisted to the lean <c>ess_attendance_punches</c> table (PostgreSQL) or memory,
    /// and a 5-minute background job materializes daily Attendance documents. Endpoints are mapped via <see cref="Ess.EssEndpoints.MapEssApi"/>.
    /// </summary>
    public static IServiceCollection AddErpEss(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.TryAddSingleton<Ess.IEssPunchStore>(sp => sp.GetService<NpgsqlDataSource>() is { } db
            ? new Ess.PostgresEssPunchStore(db)
            : new Ess.InMemoryEssPunchStore());
        services.TryAddSingleton<Ess.Face.EssFaceVerifier>(); // loads models/face lazily; disabled when the files are missing
        services.TryAddSingleton<Ess.EssAttendanceService>();
        services.TryAddSingleton<Ess.EssRequestService>();
        services.TryAddSingleton<Ess.EssClaimService>();
        services.TryAddSingleton<Ess.EssAdvanceService>();
        services.TryAddSingleton<Ess.EssPaymentTrackerService>();
        services.TryAddSingleton<Ess.EssReceiptScannerService>();
        services.TryAddSingleton<Ess.IEssDeviceStore>(sp => sp.GetService<NpgsqlDataSource>() is { } db
            ? new Ess.PostgresEssDeviceStore(db)
            : new Ess.InMemoryEssDeviceStore());
        services.TryAddSingleton<Ess.IEssPushSender, Ess.EssPushSender>(); // FCM / APNs from Ess:Push:*; LoggingEssPushSender stays available for tests
        services.TryAddSingleton<Ess.EssPushDispatcher>();
        services.TryAddSingleton<Ess.EssPushQueue>(); // every new inbox notification also goes to the phone
        services.TryAddEnumerable(ServiceDescriptor.Singleton<INotificationListener, Ess.EssPushQueue>(sp => sp.GetRequiredService<Ess.EssPushQueue>()));
        services.TryAddSingleton<Ess.EssFeedbackService>();
        services.TryAddSingleton<Ess.EssGoalService>();
        services.TryAddSingleton<Ess.EssDelegationService>();
        services.TryAddSingleton<Ess.EssTicketService>();
        services.TryAddSingleton<Ess.EssRecordService>();
        services.Replace(ServiceDescriptor.Singleton<Framework.Web.Inbox.IInboxSenderResolver, Ess.ErpInboxSenderResolver>());
        services.AddDocHook<Employee, Ess.EssCacheInvalidationHook>();
        services.AddDocHook<Ess.Location, Ess.EssCacheInvalidationHook>();
        services.AddDocHook<Ess.ShiftType, Ess.EssCacheInvalidationHook>();
        services.AddDocHook<Ess.HRSettings, Ess.EssCacheInvalidationHook>();
        services.AddScheduledJob<Ess.EssAttendanceAggregationJob>();
        services.AddScheduledJob<Ess.EssClockOutReminderJob>();
        services.AddScheduledJob<Ess.EssPublishedNoticeJob>();
        return services;
    }

    /// <summary>
    /// Careers portal: Job Posting (what applicants see of a requisition), the public API mapped by
    /// <see cref="Careers.CareersEndpoints.MapCareersApi"/>, its per-IP rate limit policy and the optional captcha check
    /// (<c>Careers:Captcha:VerifyUrl</c>, <c>Careers:Captcha:Secret</c>). See docs/guides/careers-portal-api.md.
    /// </summary>
    public static IServiceCollection AddErpCareers(this IServiceCollection services)
    {
        services.AddDocHook<Careers.JobPosting, Careers.JobPostingHook>();
        services.AddHttpClient(Careers.SiteVerifyHumanCheck.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(10));
        services.TryAddSingleton<Careers.ICareersHumanCheck, Careers.SiteVerifyHumanCheck>();
        services.TryAddSingleton<Careers.CareersService>();
        services.Configure<Microsoft.AspNetCore.RateLimiting.RateLimiterOptions>(o =>
            o.AddPolicy(Careers.CareersEndpoints.RateLimitPolicy, Careers.CareersEndpoints.Partition));
        return services;
    }

    /// <summary>
    /// Home page contributions: the employee's day and requests ("Personal" slot, only for accounts linked to an
    /// employee), "My team today" / "Who is away" for managers and HR (main column, TeamHomeService), company
    /// information (side column), the first-run checklist for administrators (top) and quick
    /// actions, each shown only to users allowed to create that DocType. See docs/guides/home-page.md.
    /// </summary>
    public static IServiceCollection AddErpHome(this IServiceCollection services)
    {
        services.TryAddSingleton<Home.ErpHomeService>();
        static bool IsEmployee(Framework.Security.UserContext u) => Home.ErpHomeService.EmployeeOf(u) is not null;
        services.AddHomePanel<Components.Home.SetupChecklistPanel>("erp-setup", Framework.Web.Home.HomeSlot.Top, 10, u => u.IsAdmin);
        // The same checklist on the administrator's home page (administrators without business roles see only that page).
        services.AddHomePanel<Components.Home.SetupChecklistPanel>("erp-setup-admin", Framework.Web.Home.HomeSlot.Admin, 10, u => u.IsAdmin);
        services.AddHomePanel<Components.Home.AnnouncementPanel>("erp-announcements", Framework.Web.Home.HomeSlot.Top, 5);
        services.AddHomePanel<Components.Home.EmployeeTodayPanel>("erp-today", Framework.Web.Home.HomeSlot.Personal, 10, IsEmployee);
        services.AddHomePanel<Components.Home.MyRequestsPanel>("erp-my-requests", Framework.Web.Home.HomeSlot.Personal, 20, IsEmployee);
        services.AddHomePanel<Components.Home.CompanyInfoPanel>("erp-company-info", Framework.Web.Home.HomeSlot.Side, 50);
        // Managers: direct reports with today's status; managers and HR: who is away (time off / day off). See TeamHomeService.
        services.TryAddSingleton<Home.TeamHomeService>();
        services.TryAddSingleton<Home.CheckInDueService>();
        services.AddHomePanel<Components.Home.TeamPanel>("erp-team", Framework.Web.Home.HomeSlot.Side, 55,
            u => IsEmployee(u) || Home.TeamHomeService.IsHr(u));
        services.AddHomePanel<Components.Home.WhoIsAwayPanel>("erp-who-is-away", Framework.Web.Home.HomeSlot.Side, 60,
            u => IsEmployee(u) || Home.TeamHomeService.IsHr(u));

        // Order: self-service first (most users), then the transactions of each department.
        services.AddHomeQuickAction("LeaveApplication", "Apply for leave", "calendar-off", 10);
        services.AddHomeQuickAction("OvertimeRequest", "Request overtime", "clock-plus", 11);
        services.AddHomeQuickAction("ExpenseClaim", "Expense claim", "receipt", 12);
        services.AddHomeQuickAction("ShiftSwapRequest", "Swap shift", "repeat", 13);
        services.AddHomeQuickAction("ITIncident", "Report an IT issue", "life-buoy", 14);
        services.AddHomeQuickAction("ITServiceRequest", "Request IT service", "laptop", 15);
        services.AddHomeQuickAction("PurchaseRequest", "Purchase request", "shopping-cart", 30);
        services.AddHomeQuickAction("SalesInvoice", "Sales invoice", "file-text", 40);
        services.AddHomeQuickAction("PaymentEntry", "Payment entry", "banknote", 41);
        services.AddHomeQuickAction("JournalEntry", "Journal entry", "book-open", 42);
        services.AddHomeQuickAction("Lead", "Lead", "user-plus", 50);
        services.AddHomeQuickAction("Quotation", "Quotation", "file-pen-line", 51);
        return services;
    }

    public static IServiceCollection AddErpAccounting(this IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IInMemoryUnitOfWorkExtensionHandler, InMemoryLedgerExtensionHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostgresUnitOfWorkExtensionHandler, PostgresLedgerExtensionHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostgresMigrationSource>(new EmbeddedPostgresMigrationSource(typeof(ErpRegistration).Assembly)));
        services.TryAddSingleton<ILedgerReader>(sp => sp.GetService<NpgsqlDataSource>() is { } db
            ? new PostgresLedgerReader(db)
            : new InMemoryLedgerReader(sp.GetRequiredService<IDocumentStore>()));
        // Stock guard: concurrent stock postings on the same item and warehouse are refused at commit.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IInMemoryUnitOfWorkExtensionHandler, InMemoryStockGuardHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostgresUnitOfWorkExtensionHandler, PostgresStockGuardHandler>());
        services.TryAddSingleton<IStockGuard>(sp => sp.GetService<NpgsqlDataSource>() is { } db
            ? new PostgresStockGuard(db)
            : new InMemoryStockGuard(sp.GetRequiredService<IDocumentStore>()));
        // A posted voucher's name is inside the ledger's hash chain, so it must not be renamed.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentRenameGuard, LedgerRenameGuard>());
        return services;
    }

    /// <summary>
    /// What the ERP adds to the framework's platform defaults, without any document hooks: its roles and role groups
    /// (docs/guides/roles.md), its navigation (applications, modules, menus), its demo personas, the Employee as the person
    /// behind user accounts, and the breadcrumb/access rules of its <c>/hr/...</c> pages. Idempotent.
    /// The framework runs without it; see docs/guides/framework-standalone.md.
    /// </summary>
    public static IServiceCollection AddErpFoundation(this IServiceCollection services)
    {
        ErpRoles.Register();
        ErpNavigation.Register();
        ErpDemoUsers.Register();
        // Sidebar/search icons and global search rank of the ERP's main DocTypes (formerly hard-coded in the framework).
        DocTypePresentation.RegisterIcons([
            ("Employee", "users"), ("Department", "building"), ("Vendor", "building-2"), ("Product", "package"), ("PurchaseRequest", "shopping-cart"),
        ]);
        DocTypePresentation.RegisterSearchPriorities([
            ("Customer", 100), ("Vendor", 100), ("Item", 100), ("Product", 100), ("Employee", 100),
            ("SalesInvoice", 90), ("PurchaseInvoice", 90), ("SalesOrder", 90), ("PurchaseOrder", 90), ("PurchaseRequest", 90),
            ("Quotation", 80), ("Lead", 80), ("Opportunity", 80), ("PaymentEntry", 80), ("JournalEntry", 80),
            ("Contact", 70), ("Address", 70), ("Project", 70), ("Warehouse", 70), ("Account", 70),
        ]);

        services.TryAddSingleton<Framework.Documents.IPersonDirectory, EmployeePersonDirectory>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Framework.Documents.ILinkSubtitleProvider, EmployeeLinkSubtitles>());

        if (!services.Any(d => d.ServiceType == typeof(DeskSection) && d.ImplementationInstance is DeskSection { Prefix: "hr" }))
        {
            services.AddDeskSection(new DeskSection("hr", "HR", "Human Resources", "/app/Employee")
            {
                PageTitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["organizational-chart"] = "Organizational Chart",
                    ["struktur-organisasi"] = "Organizational Chart",
                    ["org-chart"] = "Organizational Chart",
                    ["organizational-structure"] = "Organizational Chart",
                    ["roster-calendar"] = "Roster Calendar",
                    ["attendance-recap"] = "Attendance Recap",
                    ["rekap-absensi"] = "Attendance Recap",
                    ["schedule-optimization"] = "Schedule Optimization",
                },
            });
            services.AddDeskPageAccess(new DeskPageAccess("hr/roster-calendar", (u, meta, perms) =>
                meta.TryGet("EmployeeDailySchedule", out var eds) && perms.Can(u, eds, Framework.Metadata.DocActions.Read)
                && meta.TryGet("OrganizationUnit", out var ou) && perms.Can(u, ou, Framework.Metadata.DocActions.Read)));
            services.AddDeskPageAccess(new DeskPageAccess("hr/organizational-chart", (u, meta, perms) =>
                (meta.TryGet("OrganizationUnit", out var ou) && perms.Can(u, ou, Framework.Metadata.DocActions.Read))
                || (meta.TryGet("Employee", out var emp) && perms.Can(u, emp, Framework.Metadata.DocActions.Read))));
            services.AddDeskPageAccess(new DeskPageAccess("hr/attendance-recap", (u, meta, perms) =>
                meta.TryGet("Attendance", out var att)
                && perms.Can(u, att, Framework.Metadata.DocActions.Read)
                && perms.ScopeFor(u, att, Framework.Metadata.DocActions.Read) is Framework.Security.RowScope.AllRows)
            {
                Aliases = ["hr/rekap-absensi"],
            });
        }
        return services;
    }

    /// <summary>
    /// Supply chain features (docs/guides/supply-chain.md): settings per tenant with industry presets, delivery, returns, landed cost,
    /// traceability, quality, planning, sourcing and manufacturing. The core stock and procurement hooks are in <see cref="AddErpHooks"/>.
    /// </summary>
    public static IServiceCollection AddErpSupplyChain(this IServiceCollection services)
    {
        services.AddDocHook<SupplyChainSettings, SupplyChainSettingsHook>();
        services.AddDocHook<DeliveryNote, ScmFeatureGateHook<DeliveryNote>>();
        services.AddDocHook<SalesReturn, ScmFeatureGateHook<SalesReturn>>();
        services.AddDocHook<PurchaseReturn, ScmFeatureGateHook<PurchaseReturn>>();
        services.AddDocHook<LandedCostVoucher, ScmFeatureGateHook<LandedCostVoucher>>();
        services.AddDocHook<StockReservation, ScmFeatureGateHook<StockReservation>>();
        services.AddDocHook<ReplenishmentPlan, ScmFeatureGateHook<ReplenishmentPlan>>();
        services.AddDocHook<DemandForecast, ScmFeatureGateHook<DemandForecast>>();
        services.AddDocHook<StorageLocation, ScmFeatureGateHook<StorageLocation>>();
        services.AddDocHook<PickList, ScmFeatureGateHook<PickList>>();
        services.AddDocHook<PackingSlip, ScmFeatureGateHook<PackingSlip>>();
        services.AddDocHook<Shipment, ScmFeatureGateHook<Shipment>>();
        services.AddDocHook<QualityInspection, ScmFeatureGateHook<QualityInspection>>();
        services.AddDocHook<QualityTemplate, ScmFeatureGateHook<QualityTemplate>>();
        services.AddDocHook<BlanketOrder, ScmFeatureGateHook<BlanketOrder>>();
        services.AddDocHook<SupplierScorecard, ScmFeatureGateHook<SupplierScorecard>>();
        services.AddDocHook<ImportDeclaration, ScmFeatureGateHook<ImportDeclaration>>();
        services.AddDocHook<BillOfMaterials, ScmFeatureGateHook<BillOfMaterials>>();
        services.AddDocHook<Routing, ScmFeatureGateHook<Routing>>();
        services.AddDocHook<Workstation, ScmFeatureGateHook<Workstation>>();
        services.AddDocHook<WorkOrder, ScmFeatureGateHook<WorkOrder>>();
        services.AddDocHook<ProductionEntry, ScmFeatureGateHook<ProductionEntry>>();
        services.AddDocHook<JobCard, ScmFeatureGateHook<JobCard>>();

        // Traceability
        services.AddDocHook<Batch, BatchHook>();
        services.AddDocHook<SerialNumber, SerialNumberHook>();
        services.AddDocHook<QualityInspection, QualityInspectionHook>();
        services.AddDocHook<StockClosing, StockClosingHook>();
        // Delivery
        services.AddDocHook<DeliveryNote, BarcodeScanHook<DeliveryNote>>();
        services.AddDocHook<StockEntry, BarcodeScanHook<StockEntry>>();
        services.AddDocHook<StockReconciliation, BarcodeScanHook<StockReconciliation>>();
        services.AddDocHook<DeliveryNote, DeliveryNoteHook>();
        services.AddDocHook<SalesOrder, SalesOrderFulfilmentHook>();
        services.AddDocHook<SalesInvoice, SalesInvoiceDeliveryHook>();
        services.AddDocHook<PickList, PickListHook>();
        services.AddDocHook<PackingSlip, PackingSlipHook>();
        services.AddDocHook<Shipment, ShipmentHook>();
        services.AddDocHook<StockReservation, StockReservationHook>();
        services.AddFormAction<SalesOrder, SalesOrderMakeDeliveryAction>();
        services.AddFormAction<SalesOrder, SalesOrderMakePickListAction>();
        services.AddFormAction<SalesOrder, SalesOrderReserveAction>();
        services.AddFormAction<PickList, PickListMakeDeliveryAction>();
        services.AddFormAction<DeliveryNote, DeliveryNoteMakeInvoiceAction>();
        // Returns and landed cost
        services.AddDocHook<SalesReturn, SalesReturnHook>();
        services.AddDocHook<PurchaseReturn, PurchaseReturnHook>();
        services.AddDocHook<LandedCostVoucher, LandedCostVoucherHook>();
        services.AddFormAction<DeliveryNote, DeliveryNoteReturnAction>();
        services.AddFormAction<SalesReturn, SalesReturnMakeCreditNoteAction>();
        services.AddFormAction<GoodsReceipt, GoodsReceiptReturnAction>();
        services.AddFormAction<PurchaseReturn, PurchaseReturnMakeDebitNoteAction>();
        // Sourcing
        services.AddDocHook<PurchaseOrderClosure, PurchaseOrderClosureHook>();
        services.AddDocHook<BlanketOrder, BlanketOrderHook>();
        services.AddDocHook<SupplierScorecard, SupplierScorecardHook>();
        // Planning
        services.AddDocHook<DemandForecast, DemandForecastHook>();
        services.AddDocHook<ReplenishmentPlan, ReplenishmentPlanHook>();
        services.AddFormAction<ReplenishmentPlan, ReplenishmentCalculateAction>();
        services.AddFormAction<ReplenishmentPlan, ReplenishmentCreateAction>();
        services.AddScheduledJob<ReplenishmentJob>();
        // Manufacturing
        services.AddDocHook<BillOfMaterials, BillOfMaterialsHook>();
        services.AddDocHook<Routing, RoutingHook>();
        services.AddDocHook<WorkOrder, WorkOrderHook>();
        services.AddDocHook<ProductionEntry, ProductionEntryHook>();
        services.AddDocHook<JobCard, JobCardHook>();
        services.AddFormAction<WorkOrder, WorkOrderIssueAction>();
        services.AddFormAction<WorkOrder, WorkOrderFinishAction>();
        // Reports
        services.AddReport<StockTraceabilityReport>();
        services.AddReport<OrderFulfilmentReport>();
        services.AddReport<QuotationComparisonReport>();
        return services;
    }

    /// <summary>
    /// Daftarkan semua hook, form action, handler event, job, dan laporan ERP.
    /// Panggil di Program.cs host: builder.Services.AddErpHooks();
    /// </summary>
    public static IServiceCollection AddErpHooks(this IServiceCollection services)
    {
        // Roles and role groups (docs/guides/roles.md), navigation, demo personas, person directory, /hr pages.
        services.AddErpFoundation();
        services.AddErpAccounting();
        // CORE
        services.AddDocHook<CurrencyExchangeRate, CurrencyExchangeRateRulesHook>();
        services.AddScheduledJob<TaxRateReminderJob>();
        services.AddSingleton<ExchangeRateImport>();
        services.AddImportPanel<Components.Import.ExchangeRateImportPanel>("CurrencyExchangeRate");
        services.AddDocHook<Address, PartyPrimaryHook>();
        services.AddDocHook<Contact, PartyPrimaryHook>();

        // ACCOUNTING
        services.AddDocHook<Account, AccountRulesHook>();
        services.AddDocHook<FiscalYear, FiscalYearRulesHook>();
        services.AddDocHook<AccountingPeriod, AccountingPeriodRulesHook>();
        services.AddDocHook<JournalEntry, JournalEntryHook>();
        services.AddDocHook<PeriodClosingVoucher, PeriodClosingVoucherHook>();
        services.AddDocHook<Budget, BudgetHook>();

        // FINANCE: AR/AP/kas
        services.AddDocHook<SalesInvoice, SalesInvoiceHook>();
        services.AddDocHook<SalesCreditNote, SalesCreditNoteHook>();
        services.AddDocHook<PurchaseInvoice, PurchaseInvoicePoHook>(); // sebelum PurchaseInvoiceHook: menyalin baris PO dulu
        services.AddDocHook<PurchaseInvoice, PurchaseStockHook>();     // lalu akun baris stok (persediaan / GRNI)
        services.AddDocHook<PurchaseInvoice, PurchaseInvoiceHook>();
        services.AddDocHook<PurchaseRequest, PurchaseRequestHook>();
        services.AddFormAction<PurchaseRequest, PurchaseRequestMakeOrderAction>();
        services.AddFormAction<PurchaseRequest, PurchaseRequestCreateRfqAction>();
        services.AddDocHook<RequestForQuotation, RequestForQuotationHook>();
        services.AddFormAction<RequestForQuotation, RequestForQuotationCreateQuoteAction>();
        services.AddDocHook<SupplierQuotation, SupplierQuotationHook>();
        services.AddFormAction<SupplierQuotation, SupplierQuotationMakeOrderAction>();
        services.AddDocHook<PurchaseOrder, PurchaseOrderHook>();
        services.AddFormAction<PurchaseOrder, PurchaseOrderReceiveAction>();
        services.AddDocHook<GoodsReceipt, GoodsReceiptHook>();
        services.AddDocHook<GoodsReceipt, GoodsReceiptStockHook>();

        services.AddErpSupplyChain();

        // PERSEDIAAN
        services.AddDocHook<SalesInvoice, SalesStockHook>();
        services.AddDocHook<SalesCreditNote, SalesStockHook>();
        services.AddDocHook<PurchaseDebitNote, PurchaseStockHook>();
        services.AddDocHook<StockEntry, StockEntryHook>();
        services.AddDocHook<StockReconciliation, StockReconciliationHook>();
        services.AddFormAction<StockReconciliation, StockReconciliationFetchAction>();
        services.AddDocHook<PurchaseDebitNote, PurchaseDebitNoteHook>();
        services.AddDocHook<PaymentEntry, PaymentEntryHook>();
        services.AddDocHook<BankStatement, BankStatementHook>();
        services.AddDocHook<BankReconciliation, BankReconciliationHook>();
        services.AddDocHook<PaymentReconciliation, PaymentReconciliationHook>();
        services.AddDocHook<PaymentRun, PaymentRunHook>();
        services.AddFormAction<PaymentRun, PaymentRunGetItemsAction>();
        // FINANCE: pajak
        services.AddDocHook<TaxInvoice, TaxInvoiceHook>();
        services.AddDocHook<WithholdingCertificate, WithholdingCertificateHook>();
        // FINANCE: aset
        services.AddDocHook<Asset, AssetHook>();
        services.AddDocHook<DepreciationRun, DepreciationRunHook>();
        services.AddDocHook<AssetDisposal, AssetDisposalHook>();
        // ACCOUNTING: pendapatan & beban ditangguhkan (deferred revenue/expense)
        services.AddDocHook<DeferredSchedule, DeferredScheduleHook>();
        services.AddDocHook<DeferredRecognitionRun, DeferredRecognitionRunHook>();
        // FINANCE: karyawan
        services.AddDocHook<ExpenseClaim, ExpenseClaimHook>();
        services.AddDocHook<EmployeeAdvance, EmployeeAdvanceHook>();

        // HR & ORGANIZATION MANAGEMENT
        services.AddDocHook<Employee, EmployeeHook>();
        services.AddDocHook<Position, PositionHook>();
        services.AddDocHook<OrganizationUnitType, OrganizationUnitTypeHook>();
        services.AddFormAction<OrganizationUnitType, OrganizationUnitTypeSyncPositionsAction>();
        services.AddDocHook<OrganizationUnit, OrganizationUnitHook>();
        services.AddFormAction<OrganizationUnit, OrganizationUnitActivateAction>();
        services.AddDocHook<EmployeeAssignment, EmployeeAssignmentHook>();
        services.AddDocHook<JobChange, JobChangeHook>();
        services.AddDocHook<EmployeeSeparation, EmployeeSeparationHook>();
        services.AddDocHook<OnboardingList, OnboardingListHook>();
        services.AddDocHook<OffboardingList, OffboardingListHook>();
        services.AddDocHook<ProbationEvaluation, ProbationEvaluationHook>();
        services.AddDocHook<DisciplinaryAction, DisciplinaryActionHook>();
        services.AddDocHook<EmploymentContract, EmploymentContractHook>();
        services.AddDocHook<LeaveAllocation, LeaveAllocationHook>();
        services.AddDocHook<LeaveApplication, LeaveApplicationHook>();
        services.AddDocHook<LeaveCancellation, LeaveCancellationHook>();
        services.AddDocHook<ApprovalDelegation, ApprovalDelegationHook>();
        services.AddDocHook<TaxCertificate, TaxCertificateHook>();

        // WORKFORCE SCHEDULING & ATTENDANCE (WSM)
        services.AddDocHook<ShiftGroup, ShiftGroupHook>();
        services.AddDocHook<ShiftPattern, ShiftPatternHook>();
        services.AddDocHook<ShiftAssignment, ShiftAssignmentHook>();
        services.AddDocHook<EmployeeDailySchedule, EmployeeDailyScheduleHook>();
        services.AddDocHook<ScheduleGeneration, ScheduleGenerationHook>();
        services.AddFormAction<ScheduleGeneration, ScheduleGenerationRunAction>();
        services.AddDocHook<ShiftPreference, ShiftPreferenceHook>();
        services.AddDocHook<ScheduleOptimization, ScheduleOptimizationHook>();
        services.AddFormAction<ScheduleOptimization, ScheduleOptimizationRunAction>();
        services.AddFormAction<ScheduleOptimization, ScheduleOptimizationApplyAction>();
        services.AddFormAction<ScheduleOptimization, ScheduleOptimizationDiscardAction>();
        services.AddDocHook<ShiftOverride, ShiftOverrideHook>();
        services.AddDocHook<ShiftSwapRequest, ShiftSwapRequestHook>();
        services.AddDocHook<ShiftRequirement, ShiftRequirementHook>();
        services.AddDocHook<Attendance, AttendanceHook>();
        services.AddDocHook<OvertimeRequest, OvertimeRequestHook>();
        // ESS requests (docs/guides/ess-mobile-api.md): face registration, attendance correction, biodata change.
        services.AddDocHook<FaceRegistration, FaceRegistrationHook>();
        services.AddDocHook<AttendanceCorrection, AttendanceCorrectionHook>();
        services.AddDocHook<BiodataChangeRequest, BiodataChangeRequestHook>();
        // Approval review panels on the desk forms of the self-service requests.
        services.TryAddSingleton<Ess.EssReviewService>();
        services.AddFormPanel<Components.Review.FaceRegistrationReview>("FaceRegistration");
        services.AddFormPanel<Components.Review.AttendanceCorrectionReview>("AttendanceCorrection");
        services.AddFormPanel<Components.Review.BiodataChangeReview>("BiodataChangeRequest");
        services.AddFormPanel<Components.Process.ProcessModelPanel>("ProcessModel", order: 50);
        services.TryAddScoped<Components.Process.ProcessModelExport>();
        services.AddFormPanel<Components.Process.ProcessDictionaryUsagePanel>("ProcessDictionaryEntry", order: 50);
        services.TryAddScoped<Processes.ProcessHubService>();
        services.TryAddScoped<Processes.ProcessMiningService>();
        services.AddDocHook<LeaveApplication, EssApprovalNotifier>();
        services.AddDocHook<LeaveCancellation, EssApprovalNotifier>();
        services.AddDocHook<OvertimeRequest, EssApprovalNotifier>();
        services.AddDocHook<AttendanceCorrection, EssApprovalNotifier>();
        services.AddDocHook<FaceRegistration, EssApprovalNotifier>();
        services.AddDocHook<BiodataChangeRequest, EssApprovalNotifier>();
        services.AddDocHook<ExpenseClaim, EssApprovalNotifier>();
        // Unified workflow stage & decision notifications for all other ERP workflow DocTypes.
        services.AddDocHook<PurchaseRequest, ErpWorkflowApprovalNotifier>();
        services.AddDocHook<PurchaseOrder, ErpWorkflowApprovalNotifier>();
        services.AddDocHook<PaymentRun, ErpWorkflowApprovalNotifier>();
        services.AddDocHook<EmployeeAdvance, ErpWorkflowApprovalNotifier>();
        services.AddDocHook<TrainingRequest, ErpWorkflowApprovalNotifier>();
        services.AddDocHook<JobRequisition, ErpWorkflowApprovalNotifier>();
        services.AddDocHook<JobOffer, ErpWorkflowApprovalNotifier>();
        services.AddDocHook<JobChange, ErpWorkflowApprovalNotifier>();
        services.AddDocHook<Appraisal, ErpWorkflowApprovalNotifier>();
        services.AddDocHook<CompensationWorksheet, ErpWorkflowApprovalNotifier>();
        services.AddDocHook<ITServiceRequest, ErpWorkflowApprovalNotifier>();
        services.AddDocHook<ITAccessRequest, ErpWorkflowApprovalNotifier>();
        services.AddDocHook<ITChangeRequest, ErpWorkflowApprovalNotifier>();
        services.AddDocHook<ITIncident, ITIncidentHook>();
        services.AddDocHook<ITIncident, TicketNotifier>();
        services.AddDocHook<ITServiceRequest, ItRequestApproverHook>();
        services.AddDocHook<ITServiceRequest, TicketNotifier>();
        services.AddDocHook<ITAccessRequest, ItRequestApproverHook>();
        services.AddDocHook<ITProblem, ErpWorkflowApprovalNotifier>();
        services.AddDocHook<ITKnowledgeArticle, ErpWorkflowApprovalNotifier>();
        services.AddDocHook<Quotation, ErpWorkflowApprovalNotifier>();
        services.AddDocHook<Case, TicketNotifier>();
        services.AddDocHook<ProcessModel, ErpWorkflowApprovalNotifier>();

        // RECRUITMENT
        services.AddDocHook<JobRequisition, JobRequisitionHook>();
        services.AddDocHook<JobApplicant, JobApplicantHook>();
        services.AddDocHook<Interview, InterviewHook>();
        services.AddDocHook<JobOffer, JobOfferHook>();
        services.AddFormAction<JobOffer, JobOfferCreateEmployeeAction>();

        // Careers portal: Job Posting + public API /api/careers/v1/{tenant} (docs/guides/careers-portal-api.md)
        services.AddErpCareers();

        // KINERJA & TALENT MANAGEMENT
        services.AddDocHook<JobProfile, JobProfileHook>();
        services.AddDocHook<Announcement, AnnouncementHook>();
        services.AddFormAction<Announcement, AnnouncementAcknowledgeAction>();
        services.AddDocHook<Appraisal, AppraisalHook>();
        services.AddFormAction<Appraisal, AppraisalCreateJobChangeAction>();
        // 360 feedback (docs/guides/360-feedback.md)
        services.AddDocHook<FeedbackTemplate, FeedbackTemplateHook>();
        services.AddDocHook<MultiRaterReview, MultiRaterReviewHook>();
        services.AddDocHook<FeedbackResponse, FeedbackResponseHook>();
        services.AddFormAction<MultiRaterReview, MultiRaterSubmitNominationsAction>();
        services.AddFormAction<MultiRaterReview, MultiRaterSendRequestsAction>();
        services.AddFormAction<MultiRaterReview, MultiRaterCloseAction>();
        services.AddFormAction<MultiRaterReview, MultiRaterCancelAction>();
        services.AddFormAction<AppraisalCycle, AppraisalCycleLaunch360Action>();
        services.AddScheduledJob<FeedbackReminderJob>();
        services.AddScheduledJob<OneOnOneReminderJob>();

        // Case management: defaults, SLA due dates, approvals and timestamps; hourly SLA breach check.
        services.AddDocHook<Case, CaseHook>();
        services.AddDocHook<CaseTeam, CaseTeamHook>();
        services.AddScheduledJob<CaseSlaJob>();
        services.AddDocHook<TalentReview, TalentReviewHook>();
        services.AddDocHook<Ess.HRSettings, HRSettingsTalentAccessHook>();
        services.AddDocHook<SuccessionPlan, SuccessionPlanHook>();
        services.AddDocHook<DevelopmentPlan, DevelopmentPlanHook>();
        services.AddDocHook<OkrObjective, OkrObjectiveHook>();
        services.TryAddSingleton<ProcessConventionsService>();
        services.AddDocHook<ProcessModel, ProcessModelHook>();
        services.AddDocHook<ProcessDictionaryEntry, ProcessDictionaryEntryHook>();
        services.AddDocHook<OneOnOne, OneOnOneHook>();
        services.AddDocHook<CompensationCycle, CompensationCycleHook>();
        services.AddDocHook<CompensationWorksheet, CompensationWorksheetHook>();
        services.AddFormAction<CompensationCycle, CompensationGenerateAction>();
        services.AddFormAction<CompensationCycle, CompensationApplyAction>();
        services.AddFormAction<CompensationCycle, CompensationCancelAction>();
        services.AddDocHook<TrainingRequest, TrainingRequestHook>();
        services.AddDocHook<TrainingEvent, TrainingEventHook>();

        // PAYROLL
        services.AddDocHook<PayrollSettings, PayrollSettingsHook>();
        services.AddDocHook<SalaryAssignment, SalaryAssignmentHook>();
        services.AddDocHook<AdditionalSalary, AdditionalSalaryHook>();
        services.AddDocHook<SalaryComponent, SalaryComponentHook>();
        services.AddDocHook<SalaryRateTable, SalaryRateTableHook>();
        services.AddDocHook<Payslip, PayslipHook>();
        services.AddDocHook<PayrollRun, PayrollRunHook>();
        services.AddFormAction<PayrollRun, PayrollRunCreatePayslipsAction>();
        services.AddFormAction<PayrollRun, PayrollRunSubmitPayslipsAction>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Framework.Printing.IPrintContextEnricher, Printing.PayslipPrintEnricher>());

        // CRM
        services.AddDocHook<Lead, LeadHook>();
        services.AddDocHook<Opportunity, OpportunityHook>();
        services.AddDocHook<Quotation, QuotationHook>();
        services.AddFormAction<Lead, LeadConvertAction>();
        services.AddFormAction<Quotation, QuotationMakeInvoiceAction>();
        services.AddFormAction<Quotation, QuotationMakeSalesOrderAction>();
        services.AddDocHook<Opportunity, OpportunityTerritoryHook>();
        services.AddDocHook<Campaign, CampaignHook>();
        services.AddDocHook<SalesOrder, SalesOrderHook>();
        services.AddFormAction<SalesOrder, SalesOrderMakeInvoiceAction>();
        services.AddDocHook<SalesInvoice, SalesInvoiceSalesRepHook>();
        services.AddDocHook<CustomerContract, CustomerContractHook>();
        services.AddDocHook<CommissionStatement, CommissionStatementHook>();

        // Efek lintas dokumen & job harian
        services.AddEventHandler<ErpEventHandler>();
        services.AddScheduledJob<JournalAutoReverseJob>();
        services.AddScheduledJob<AttendanceDailyJob>(); // daily attendance codes (ABS, DO, NCIN/NCOUT…), docs/guides/attendance-codes.md
        services.AddScheduledJob<HrEffectiveDateJob>();
        services.AddScheduledJob<RosterRollingHorizonJob>();
        services.AddScheduledJob<ApprovalDelegationRefreshJob>();
        services.AddScheduledJob<LeaveAllocationJob>();
        services.AddScheduledJob<ContractExpiryReminderJob>();
        services.AddScheduledJob<IdentityDocumentExpiryReminderJob>();
        services.AddScheduledJob<ProbationReminderJob>();
        services.AddScheduledJob<ApplicantRetentionJob>();
        services.AddScheduledJob<TalentAccessRefreshJob>();
        services.AddScheduledJob<CrmDailyJob>();

        // ESS mobile (absen GPS, cuti, slip gaji, persetujuan): docs/guides/ess-mobile-api.md
        services.AddErpEss();

        // Home page (/): employee panels, company info, the admin setup checklist and "Create new" shortcuts.
        services.AddErpHome();

        // Row sharing: enrich user picker & share list with Employee full name and job title.
        services.TryAddSingleton<Framework.Sharing.IShareUserEnricher, Sharing.ErpShareUserEnricher>();

        // Laporan (menu Reports; izin 'report' mengikuti DocType sumber tiap laporan)
        services.AddReport<TrialBalanceReport>();
        services.AddReport<GeneralLedgerReport>();
        services.AddReport<ProfitAndLossReport>();
        services.AddReport<BalanceSheetReport>();
        services.AddReport<CashFlowReport>();
        services.AddReport<ChangesInEquityReport>();
        services.AddReport<ReceivableAgingReport>();
        services.AddReport<PayableAgingReport>();
        services.AddReport<VatRegisterReport>();
        services.AddReport<WithholdingRegisterReport>();
        services.AddReport<LeaveBalanceReport>();
        services.AddReport<CompetencyGapReport>();
        services.AddReport<NineBoxReport>();
        services.AddReport<FeedbackSummaryReport>();
        services.AddReport<GoalCheckInReport>();
        services.AddReport<CompensationBudgetReport>();
        services.AddReport<CompensationAwardsReport>();
        services.AddReport<RecruitmentMetricsReport>();
        services.AddReport<SalesPipelineReport>();
        services.AddReport<PayrollRegisterReport>();
        services.AddReport<Pph21AnnualReport>();
        services.AddReport<BankTransferListReport>();
        services.AddReport<BudgetVsActualReport>();
        services.AddReport<StockBalanceReport>();
        services.AddReport<StockLedgerReport>();
        return services;
    }
}
