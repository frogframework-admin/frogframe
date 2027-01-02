# FrogFrame ERP — Metadata + Hooks (CORE, ACCOUNTING, FINANCE, PROCUREMENT, STOCK, HR, CRM)

147 DocTypes, 8 workflows, and the C# project `src/Apps.Erp` containing hooks, form actions, event handlers, and scheduled daily jobs for all modules. General ledger posting (previously framework patches 0001/0002) is now part of `src/Apps.Erp/Accounting`.
Architectural patterns cover multi-entity company codes, shared charts of accounts, universal journals, asset classes,
segments, payment terms, subledger period close, vendor bills/credits, CRM pipelines (Account, Contact, Pricebook, Lead, Opportunity, Quote, Task/Event), and HCM workflows (Supervisory Organization, Job Profile, Position, Worker, Change Job/Terminate, Time Off, Expense Report).

Metadata resides in `src/Apps.Erp/Metadata` (single flat directory). Its source is an external Python generator; manual edits to JSON should be coordinated with generator updates.

## Modules & DocTypes

| Module | Primary DocTypes | Child DocTypes | Single DocTypes |
|---|---|---|---|
| CORE | Company, Currency, CurrencyExchangeRate, Location, Address, Contact, Customer, CustomerGroup, Vendor, VendorGroup, Item, ItemGroup, UOM, PriceList, ItemPrice, PaymentTerm, Bank, HolidayList, KpiDefinition | PartyLink, PaymentTermDetail, PartyBankAccount, Holiday | GlobalDefaults |
| ACCOUNTING | Account, CostCenter, Project, AccountingDimension, FiscalYear, AccountingPeriod, JournalEntry, PeriodClosingVoucher, Budget | JournalEntryLine, BudgetAccount | AccountingSettings |
| FINANCE | TaxCode, BankAccount, SalesInvoice, SalesCreditNote, PurchaseInvoice, PurchaseDebitNote, PaymentEntry, BankStatement, BankReconciliation, PaymentReconciliation, PaymentRun, PurchaseRequest, PurchaseOrder, GoodsReceipt, TaxInvoice, WithholdingCertificate, AssetCategory, Asset, DepreciationRun, AssetDisposal, ExpenseClaimType, ExpenseClaim, EmployeeAdvance | SalesInvoiceItem, PurchaseInvoiceItem, InvoicePaymentSchedule, PaymentEntryReference, PaymentEntryDeduction, BankStatementLine, BankReconciliationItem, PaymentReconciliationAllocation, PaymentRunItem, PurchaseRequestItem, PurchaseOrderItem, GoodsReceiptItem, AssetDepreciationSchedule, DepreciationRunItem, ExpenseClaimItem | FinanceSettings |
| HR | OrganizationUnit, JobFamilyGroup, JobFamily, JobProfile, Grade, Position, Employee, EmploymentContract, JobChange, EmployeeSeparation, ShiftType, LeaveType, LeavePolicy, LeaveAllocation, LeaveApplication | GradePayRange, PositionDottedLine, EmployeeIdentityDocument, EmployeeDependent, EmployeeEmergencyContact, EmployeeEducation, EmployeeWorkHistory, SeparationChecklistItem, LeavePolicyDetail | HRSettings |
| TIME, RECRUITING, TALENT (HR module) | Attendance, OvertimeRequest, JobRequisition, JobApplicant, Interview, JobOffer, AppraisalCycle, Appraisal, TrainingEvent | AppraisalGoal, TrainingAttendee | – |
| PAYROLL (HR module) | SalaryComponent, SalaryAssignment, Payslip, PayrollRun | SalaryDetail, PayslipDetail, PtkpRate, TerRate, TaxBracket | PayrollSettings |
| CRM | LeadSource, Industry, LostReason, SalesStage, Territory, Campaign, Lead, Opportunity, Quotation, SalesOrder, CustomerContract, CommissionPlan, CommissionStatement, Activity | OpportunityLine, OpportunityContactRole, QuotationItem (also used by SalesOrder), CommissionPlanRep, CommissionLine | CRMSettings |
| ITSM | ITAccessRequest, ITAsset, ITAssignmentGroup, ITAssignmentRule, ITBusinessSchedule, ITBusinessService, ITCIRelationship, ITChangeRequest, ITConfigurationItem, ITContract, ITEscalationPolicy, ITIncident, ITKnowledgeArticle, ITKnowledgeBase, ITOnCallSchedule, ITProblem, ITProductModel, ITSLADefinition, ITServiceCatalogItem, ITServiceCategory, ITServiceRequest, ITSoftwareInstallation, ITSoftwareLicense, ITTask, ITTaskSLA | ITAssignmentGroupMember, ITBusinessServiceCI, ITChangeAffectedCI, ITContractAsset, ITEscalationStep, ITLicenseAssignment, ITOnCallRotation, ITProblemIncident, ITWorkNote | ITSettings |

Workflows: `LeaveApproval` (leave requests), `ExpenseClaimApproval` (expense claims: manager → Finance), `EmployeeAdvanceApproval` (cash advance: manager → Finance), `QuotationLifecycle` (quotes: Draft → Sent → Accepted/Rejected/Expired → Billed), `OvertimeApproval` (overtime: leave approver or HR), `JobOfferLifecycle` (Draft → Sent → Accepted/Declined/Expired), `PurchaseRequestApproval` (requester cost approver), `AppraisalReview` (Draft → Self review done → Completed).

Since the HR batch, `Employee` is also a party type in JournalEntryLine and PaymentEntry (paying claims and advances), PaymentEntry can be allocated to ExpenseClaim/EmployeeAdvance, and `Asset.custodian` links to Employee.

Since the CRM batch, Customer has `industry` and `account_owner` (account sales rep), Contact/Address can be managed by the Sales role, and SalesInvoice links to `quotation` for full order-to-cash tracing: Lead → Opportunity → Quotation → SalesInvoice → PaymentEntry.

## Design Decisions

1. **Shared Chart of Accounts and Cost Centers across all companies within a tenant** (one chart of accounts shared across company codes). FrogFrame naming patterns only support `{YYYY}`, `{MM}`, `{doctype}`, and `{#}`, so company-prefixed account codes are avoided. Consequently, TaxCode and AssetCategory maintain one account link per code rather than child rows per company.
2. **Every transaction carries a `company` field.** While the framework ledger (`LedgerLine`) initially lacked a company column: **one company per tenant**. Once the ledger supports company and generic dimensions, multi-company functions seamlessly without DocType modifications.
3. **Customer, Vendor, Contact, Address, and Item** live in CORE because they are shared across CRM, AR, AP, and HR. Contact and Address use the child `PartyLink` (DynamicLink), enabling a single contact or address to represent multiple parties.
4. **Derived data is computed on the fly, not stored (except explicit caches).** Balances and net book values are derived from ledger entries (World 2). Invoice `outstanding_amount` and `payment_status` serve as read-only caches for list views and aging, maintained by payment hooks.
5. **Invoice-level VAT, line-level WHT bases.** Single tax code at the invoice header (standard business practice: one tax invoice per commercial invoice). Lines specify `is_vat_applicable` and `is_wht_applicable`; tax base (DPP) and withholding bases are derived declaratively from these flags. The DPP factor on TaxCode handles statutory rate adjustments (e.g., VAT 12% on other tax bases).
6. **Credit and Debit Notes are separate DocTypes**, referencing the originating invoice and utilizing the same line item schema.
7. **Unified PaymentEntry** handles Receive, Pay, and Internal Transfer. Deductions (withholding tax withheld by customer, bank charges) live in child `deductions`; unallocated balances become customer/vendor advances.
8. **HR uses a supervisory organization model:** OrganizationUnit = supervisory organization (management hierarchy visualized via `OrgTree`); JobProfile = generic job specification; Position = single-worker slot with reporting hierarchy and dotted-line child rows. Staffing model per unit: **Position** (Position mandatory) or **Job** (JobProfile sufficient).
9. **Employee modifications via lifecycle events rather than in-place edits.** JobChange (promotions, transfers, lateral moves, reorganizations in a single DocType) and EmployeeSeparation record pre-change (`current_*`, fetched) and post-change (`new_*`) values, applied idempotently by hooks on the effective date. Audit trail = event history + Employee track changes.
10. **Sensitive personal data at `permLevel` 1** (date of birth, religion, national ID / NIK, tax ID / NPWP, tax status / PTKP, social security / BPJS, dependents, bank account, contractual salary, severance terms, grade pay range). Accessible only to HR, System Manager, and the employee themselves, compliant with personal data protection laws.
11. **CRM pipeline management:** Leads are separate from Customers and convert via actions; Opportunities utilize SalesStage with probability and forecast categories (Pipeline / Best Case / Commit / Closed / Omitted); weighted amount = amount × probability. Record ownership is governed by `sales_rep` (Employee) with scope `match:sales_rep=employee`; managers view team pipelines via `match:organization_unit=department`. Picklists (lead sources, industries, lost reasons) are lightweight DocTypes for admin configurability.
12. **All DocTypes use English** (titles, field labels, sections/tabs, descriptions, Select options, validation messages, workflow states & actions), as do error messages and notifications in C# hooks. Option literals in C# match metadata exactly, verified by `tools/check_option_literals.py`. Indonesian legal/tax terminology is preserved as proper nouns: PPN, PPh 21/23/4(2), NPWP, NIK, NITKU, PTKP, BPJS, PKWT/PKWTT, e-Faktur, Coretax.

## Declarative Manager Approvals (Zero-Code)

FrogFrame attaches `employee` and `department` attributes to the authenticated user context, and workflow guards evaluate `user.employee`. Manager approvals operate declaratively:

1. Employee records define `leave_approver` and `expense_approver` (defaulting to `reports_to` via hook).
2. Request documents fetch approvers from the requesting employee (`fetchFrom: employee.leave_approver`).
3. The "Approve" transition specifies: `leave_approver == user.employee && employee != user.employee`.
4. Role permissions grant `Employee` two scopes: `match:employee=employee` (own requests) and `match:leave_approver=employee` (subordinate requests pending approval).

Approvers do not require a separate `Manager` role; they are designated directly on employee records.

**User Account Requirements:** `EmployeeId` = employee's `employee_number` (document name in Employee), and `Department` = OrganizationUnit code (utilized by manager scope `match:organization_unit=department`).

## Runtime Framework Constraints

- **`fetchFrom` does not run inside child tables.** `DocumentService.ApplyFetchFromAsync` only processes root fields. Line item names, units of measure, and accounts on invoice items are populated via `addFromLookup` ("Add item" action); for manual entries, the `BeforeValidate` hook resolves them. Metadata validators reject `fetchFrom` on child fields.
- **`compute` executes in child tables and accesses `parent.<field>`**, but child tables compute prior to parent fields. Therefore, child formulas must only reference user-supplied parent fields (e.g. `exchange_rate`), not computed parent fields.
- **Booleans evaluate as 1/0** in arithmetic expressions (e.g., `amount * is_vat_applicable` is safe). Comparing with null throws an evaluation error; rules use `empty(...)` / `coalesce(...)` as safeguards.
- **Rules evaluate on every save, not just submit.** Conditions enforced strictly at submission (such as reconciliation imbalance = 0) are handled in hooks.

## Framework Contracts (Fixed Identifiers)

- `AccountingPeriod`: `status` values `Open` / `Closed`, plus `start_date`, `end_date`. Evaluated during ledger posting. `Ledger.OpenPeriodStatuses` in `src/Apps.Erp/Accounting/Ledger.cs` recognizes `Open` and `Terbuka`.
- `Account`: `is_group`, `is_active`. Evaluated during ledger posting.
- Account document naming uses `field:account_code`.

## Prerequisites & Installation

- Modules: CORE, ACCOUNTING, FINANCE, PROCUREMENT, STOCK, HR, CRM (present in `NavigationMenuDefaults`).
- Roles: `Finance`, `Purchasing`, `Stock`, `HR`, `Payroll`, `Manager`, `Employee`, `Sales`, `System Manager` (defined in `RoleDefaults`). Payroll documents (Salary Component, Salary Assignment, Payslip, Payroll Run, Payroll Settings) belong to the `Payroll` role; HR role cannot access them. Goods Receipt can be created by `Purchasing` and `Stock`.
- Minimal seed data: Currency `IDR`, FiscalYear, AccountingPeriod, chart of accounts (including types `Receivable`, `Payable`, `Tax`, `Bank`, `Fixed Asset`, `Accumulated Depreciation`, `Depreciation Expense`, `Retained Earnings`), Company, TaxCodes (VAT & WHT), Advance and Payable accounts for employees, HolidayList, ShiftType, LeaveType, LeavePolicy, SalesStage (at least one in-progress, one `Won`, one `Lost`), LeadSource.
- Settings read by hooks: GlobalDefaults (`default_company`), Company (default accounts, `round_off_account`, `exchange_gain_loss_account`, `default_cost_center`), AccountingSettings, FinanceSettings (`default_output_vat`, `default_input_vat`), HRSettings (holidays, working hours, default leave policies), CRMSettings (`default_customer_group`, `default_sales_stage`). `Advance` accounts are automatically assigned for employee cash advances when left blank.

## C# Implementation (`src/Apps.Erp`)

`src/Apps.Erp` is the application host (`Program.cs`). `AddErpHooks()` registers hooks, form actions, event handlers, jobs, reports, and ledger infrastructure (`AddErpAccounting()`: in-memory & PostgreSQL unit-of-work handlers, `025_gl_entries.sql` migrations, `ILedgerReader`). Hooks post journals via `c.AddLedgers(lines)`.

Initial database seed: `deploy/sql/seed-phase-1.sql` through `seed-phase-8.sql` (generated by `scripts/GenerateSeedPhase*.cs`). Phases 1–5 contain masters & settings; Phase 7 contains auxiliary masters; Phases 6 and 8 seed transactions in **draft** status. Submit and approve documents following **[ERP_TEST_SCENARIOS.md](ERP_TEST_SCENARIOS.md)**.

Migration `1005_seed_currencies.sql` seeds the complete ISO 4217 currency list for every registered tenant and automatically seeds tenants created afterward. The migration only inserts missing currency records, preserving tenant-specific records already in place. To manually refresh a tenant's list, run `deploy/sql/seed-currencies.sql` after database migrations:

```sh
psql "$ERP_DB" -v ON_ERROR_STOP=1 -v tenant=new-tenant -v owner=admin -f deploy/sql/seed-currencies.sql
```

The script is generated by `scripts/GenerateCurrencySeed.cs` from the [SIX ISO 4217 Maintenance Agency list](https://www.six-group.com/dam/download/financial-information/data-center/iso-currrency/lists/list-one.xml), published 2026-09-17. It accepts a tenant and document owner as psql variables.

On application startup, each active tenant gets a `Libur Nasional Indonesia <year>` Holiday List if no list already covers the current year. Dates that change with lunar, religious, or other calendars are left blank for an administrator to fill in; until then they count as working days for leave and schedules. The missing dates are shown when the list is saved, on the administrator's home page and in the setup steps, and HR (`HR-Time-Attendance`, `HR-Admin`) gets one notification a month, sent when the application starts. Fixed-date holidays are seeded automatically. The source logic is in `src/Apps.Erp/Hooks/IndonesiaHolidaySeeder.cs`.

### Subsystem Structure

| Domain | Files | Responsibilities |
|---|---|---|
| Foundation | `Common.cs` | Secure data access, store-level master reads (bypassing user permissions), exchange rates, subledger periods and locking, posting builders (line grouping, rounding/FX balancing), reversal generation, open-item tracking, outbox events, system document operations, notifications |
| Accounting | `AccountingHooks.cs`, `AccountingExtraHooks.cs` | Account/Fiscal Year/Period rules; Journal Entry (validation + posting + reversal); unique exchange rates; primary address/contact per party; **Year-End Closing** (closing P&L accounts per cost center into retained earnings, fiscal year → `Closed`); **auto-reversal journal jobs** |
| AR / AP | `InvoiceHooks.cs` | Sales/Purchase invoices & credit/debit notes: master defaults, metadata computation, payment schedules, VAT/WHT, asset line capitalization, credit limits, posting, open-status calculation; submission triggers **Tax Invoices**, **Withholding Certificates**, **Asset drafts**, and quotation **Billed** status |
| Treasury & Banking | `PaymentHooks.cs`, `TaxBankHooks.cs` | Payments (invoices, opening balances, employee claims & advances, deductions, transfers, FX gain/loss, on-hold invoice rejection); **bank statement auto-matching** (amount, direction, ±3 days, reference); **bank reconciliation** (book balance from ledger, uncleared vouchers, submission requires zero difference) |
| Tax | `TaxBankHooks.cs` | Tax Invoices (DPP, other tax bases, VAT, tax period, single active record per commercial invoice); Withholding Certificates (tax codes, bases, party from purchase invoices) |
| Fixed Assets | `AssetHooks.cs` | Depreciation schedules (straight line, double declining switching to straight line, existing assets with opening accumulation); periodic Depreciation Run; Asset Disposal (book value calculation, catch-up depreciation to disposal date, disposal journal) |
| Employee Finance | `EmployeeFinanceHooks.cs` | Cash advances: approved → advance receivable + disbursement liability; Expense claims: accounts/caps/receipt attachments, advance deductions, approval → expense & claim liability; status computed on load |
| HR Lifecycle | `HrHooks.cs` | Employee (derived from position, manager from position/unit hierarchy, default approvers, termination); Position (incumbents & headcount computed from active employees); unit head updates cascade to reporting lines; Job Change & Separation applied on effective dates; Contracts (non-overlapping, fixed-term caps, status); Leave Allocation & Requests (working days computed from calendars, balances, overlap detection) |
| CRM | `CrmHooks.cs` | Leads (duplicate warnings, conversion results); **Lead Conversion** (Customer + Contact + Opportunity); Opportunity (product line rollup, closing date); Quotations (from opportunity, price lists, default VAT, acceptance → opportunity `Won`); **Create Invoice action** |
| Payment Run | `PaymentRunHooks.cs` | *Get open items* action (due supplier bills, approved claims & advances, payroll liabilities), bank account validation, submission generates one Payment Entry per party via outbox events (idempotent) |
| Time & Overtime | `TimeHooks.cs` | Attendance (working hours, lateness, leave linkage, locked post-payroll); statutory overtime calculation under PP 35/2021 (multipliers, statutory daily/weekly caps) paid in payslips |
| Recruitment | `RecruitmentHooks.cs` | Job Requisitions (linked to Vacant positions), Applicants (unique email, privacy protection), Interviews (interviewer evaluations), Job Offers, *Create employee* action (generates Employee + Salary Assignment, applicant → Hired) |
| Budgets | `BudgetHooks.cs` | Budget controls (Warn/Stop) on expense postings (invoices, journals, claims, payroll, commissions), annual or year-to-date tracking |
| Advanced CRM | `CrmExtraHooks.cs` | Territories, Campaign metrics, Sales Orders (from quotation, billing tracking), *Create sales order* / *Create sales invoice* actions, sales rep assignment, Customer Contracts (status & expiry notifications), monthly Sales Commissions + accrual journals |
| Procurement | `ProcurementHooks.cs` | Purchase Request (approval, ordering status), Purchase Order (from PR, payment terms & VAT defaults, receipt/billing status), Goods Receipt (per-PO line balances), Purchase Invoice 3-way matching; *Create purchase order* and *Receive* actions |
| Talent & Training | `TalentHooks.cs` | Appraisal (self vs manager scoring, weighted ratings, closed only during active cycle), Training Events (attendee tracking, attendance counts) |
| Payroll | `PayrollHooks.cs` | Salary components & assignments, payslip computation (BPJS, PPh 21 TER / annual Article 17, net pay), payroll run (payslip generation & bulk submit, payroll journal) |
| Inventory | `StockHooks.cs` | Perpetual moving-average engine (balance derived from submitted stock documents), Stock Entry, Stock Opname (+ *Fetch items* action), Goods Receipt into warehouse, invoices/credit notes with *Update stock* (COGS), inventory and GRNI accounts on purchase invoices |
| Reports | `Reports/*.cs` | Reports implementing `IReportProvider` (see Reports section and `docs/guides/custom-reports.md`) |
| Cross-Document Jobs | `EventsAndJobs.cs` | Idempotent outbox event handlers + daily scheduled jobs: effective-date HR transitions, annual leave roll-forward, contract expiry reminders, quotation expiration, inactive opportunity alerts |

### Implementation Patterns (Framework-Aligned)

- **Masters are read via `IDocumentStore`**, not `c.Docs`, because `c.Docs` enforces the calling user's security context. A Sales or Employee user must not fail to save a document simply because they lack read access to underlying Account or Company configurations.
- **Submitted documents are immutable**, so states that transition post-submit are not persisted in stored documents. Invoice/claim payment statuses, advance settlement, contract statuses, asset statuses, and posted schedule flags are calculated on load (OnLoad) from ledger entries or downstream documents. Quotation status uses workflows, which permit transitions on submitted records.
- **Read-only fields are rejected during updates.** Derived fields (position incumbents, lead conversion results, departure dates, period closing dates) are set by the document's own hooks from authoritative sources; event handlers merely touch the document.
- **Cross-document side effects execute via outbox events**, processed asynchronously post-commit with automatic retry. Handlers verify idempotency before applying changes.
- **Workflow transitions do not pass ToState into AfterSave**, so approval postings are detected by inspecting changes in `workflow_state`.

## Payroll Architecture

Standard enterprise payroll pipeline: **SalaryComponent** (earning/deduction; taxable, regular, BPJS base, GL account) → **SalaryAssignment** per employee with effective start date → **PayrollRun** per company and period with *Create payslips* and *Submit payslips* actions → **Payslip** per employee (computed by hook) → run submission posts a balanced payroll journal.

**Payslip Calculations**
- **BPJS Ketenagakerjaan (Social Security):** Old-Age Pension (JHT) 3.7% employer + 2% employee; Work Accident (JKK) 0.24–1.74% based on industry risk; Death Benefit (JKM) 0.3%; Pension (JP) 2% + 1% capped at the statutory ceiling (Rp11,086,300 as of March 2026). Base = components flagged *BPJS base* (basic salary + fixed allowances).
- **BPJS Kesehatan (Healthcare):** 4% employer + 1% employee, statutory cap of Rp12,000,000 (Perpres 59/2024), optional minimum regional wage (UMK) floor.
- **PPh 21 (January–November):** Gross taxable × monthly Effective Tax Rate / TER (PP 58/2023) based on PTKP category (A: TK/0, TK/1, K/0; B: TK/2, TK/3, K/1, K/2; C: K/3). Gross taxable = taxable earnings + JKK + JKM + employer-paid healthcare (employer JHT/JP excluded).
- **Year-End Period (December or termination month):** Annual gross − occupational expense allowance (5%, capped at Rp500,000 × active months) − employee JHT & JP contributions − PTKP → taxable income (PKP) rounded down to thousands → progressive Article 17 tax brackets (5/15/25/30/35%) → subtracted by tax already withheld. Negative result = overwithholding, refunded via December net pay. Mid-year hires are not annualized.
- **Government-Borne Tax / PPh 21 DTP:** Applied when `dtp_enabled` is selected (employers in eligible business sectors). The hook suggests *DTP eligible* on payslip creation when regular earnings are ≤ Rp10,000,000 and the employee possesses a valid tax ID (NPWP/NIK). DTP amounts are paid out to the employee as net pay and not remitted.
- PTKP, TER (A/B/C), and Article 17 tax tables initialize automatically when Payroll Settings is first saved, remaining editable in UI for subsequent statutory revisions.

**Payroll Run Journal:** Dr Salary expenses per component and cost center, Dr Employer BPJS expenses; Cr Salary payable per employee (against = Payroll Run, paid via Payment Entry type Pay to Employee referencing the Payroll Run), Cr PPh 21 tax payable, Cr BPJS Ketenagakerjaan payable, Cr BPJS Kesehatan payable, Cr deduction component accounts. Period locks (`lock_payroll`) are enforced.

## Inventory Architecture

**Perpetual inventory** with **moving average valuation** (PSAK 14 / IAS 2). Module `STOCK`, role `Stock` (or `Purchasing`).

- **Masters:** Warehouse (hierarchical tree, optional warehouse-specific inventory GL account), Item: *Maintain stock*, default warehouse, reorder point. Stock Settings: default warehouse, Inventory account, COGS account, Stock adjustment account, **Goods Received Not Invoiced (GRNI)** account, negative stock setting (default prohibited).
- **Inbound Goods:** Goods Receipt from PO (Dr Inventory / Cr GRNI at PO net rate × exchange rate) followed by vendor bill referencing PO (stock lines routed automatically to GRNI); or purchase invoice with *Update stock* enabled (Dr Inventory directly). Both actions on the same PO are rejected. Price differences between PO and bill remain in GRNI and are cleared via journal.
- **Outbound Goods:** Sales invoice with *Update stock* (Dr COGS / Cr Inventory at warehouse moving average rate); credit note with *Update stock* returns inventory at originating invoice COGS rate. Supplier returns use a *Supplier Return*, or Stock Entry *Material Issue* (debit notes do not move inventory).
- **Stock Entry:** *Material Receipt* (opening stock, inventory discovery; balancing account defaults to Stock adjustment or opening equity), *Material Issue* (internal consumption; checked against department budgets), *Material Transfer* between warehouses.
- **Stock Opname (Physical Count):** *Fetch items* populates all items with active balances in the warehouse; users input counted quantity (and updated rate if applicable); submission records the inventory variance.
- **Reports:** *Stock Balance* (quantity, moving average rate, valuation, reorder point warnings, reconciliation check against Inventory GL balance) and *Stock Ledger* (stock card with running balances).

## Reporting Subsystem (`src/Apps.Erp/Reports`)

All ERP reports implement `IReportProvider` (accessible via the **Reports** menu with native CSV export). Permissions mirror `report` permissions on the source DocType, and document-backed reports utilize `QueryForReportAsync` to enforce row-level scoping.

| Report | Permission DocType | Source Engine | Available Filters |
|---|---|---|---|
| Trial Balance | Account | `ILedgerReader.GetBalancesAsync` | from_date, to_date, accounts with balance / all |
| Profit and Loss | Account | `ILedgerReader.GetBalancesAsync` (closing entries excluded) | from_date, to_date, by account / by cost center |
| Balance Sheet | Account | `ILedgerReader.GetBalancesAsync` (unclosed P&L shown in equity + balance check row) | as_of |
| Accounts Receivable Aging | SalesInvoice | Ledger open items as of date (post payments, credit notes, allocations) + unallocated advances | as_of, by invoice / by customer |
| Accounts Payable Aging | PurchaseInvoice | Ledger open items as of date (post payments, debit notes, allocations) + unallocated advances | as_of, by invoice / by vendor |
| VAT Register | TaxInvoice | Tax invoices per period (negative returns), VAT payable / refundable | tax_period from–to, direction (In/Out) |
| Withholding Tax Register | WithholdingCertificate | Withholding certificates per period & tax code | tax_period from–to, direction (In/Out) |
| Leave Balance | LeaveAllocation | Active allocations + Approved/Pending requests | as_of |
| PPh 21 Annual Summary (1721-A1) | Payslip | Annualized per employee: gross salary, allowances, overtime, employer benefits, bonuses, deductions, PTKP, PKP, tax payable & withheld | tax_year |
| Payroll Register | Payslip | Submitted payslips per period: gross, PPh 21, DTP, BPJS, net pay | period from–to |
| Stock Balance | StockEntry | Qty, moving average rate, valuation per item-warehouse; reorder alerts; GL inventory account reconciliation | as_of, view options |
| Stock Ledger | StockEntry | Item stock card with running transaction balances | from_date, to_date |
| Bank Transfer List | PaymentRun | Transfers per Payment Run with target account numbers (for corporate banking bulk upload) | payment_date from–to |
| Budget vs Actual | Budget | Annual budget, YTD budget, actual expenses, remaining variance, % utilized | as_of |
| Sales Pipeline | Opportunity | Deal count, pipeline value, weighted value | close from–to, group by, open/won/lost |

## Validation & Verification Tooling

`tools/validate_metadata.py` implements the schema validation rules of `MetadataCompiler.CompileDocType`: document names, field types, Link/Table/DynamicLink relationships, linkFilters (including Select option targets), fetchFrom, addFromLookup, defaults, expression roots, child/parent paths, list views, permissions, naming conventions, modules, and roles. It also enforces the runtime rule rejecting `fetchFrom` inside child tables. Workflows are validated against `CompileWorkflow` rules (state transitions, non-decreasing docstatus, unique actions per state, role checks, and condition syntax).

Execute from repository root:

```bash
python3 tools/validate_metadata.py src/Apps.Erp/Metadata "CORE,ACCOUNTING,FINANCE,PROCUREMENT,STOCK,HR,CRM" "Finance,Purchasing,Stock,HR,Payroll,Manager,Employee,Sales,System Manager"
python3 tools/check_hook_fields.py      # Field names in C# vs metadata schema
python3 tools/check_option_literals.py  # Select options & states in C# vs metadata
python3 tools/check_seed.py             # SQL seed validation vs metadata
python3 tools/scenario_expected.py      # Computes expected test scenario outputs
python3 tools/generate_ai_rules.py     # AI Assistant rule catalog generator (--check in CI)
python3 tools/sim_posting.py            # Financial posting simulation
```

## ESS Mobile (Employee Self Service)

REST API for employee mobile applications (Flutter) at `/api/ess/v1`: profile, home dashboard, GPS attendance (clock in/out, selfie verification, offline sync), attendance history, leaves (balances, applications, withdrawals), payslips (list, detail, PDF download), and manager approvals. Complete API specification: [guides/ess-mobile-api.md](guides/ess-mobile-api.md).

- Clock-ins write to the lightweight table `ess_attendance_punches` (migration `src/Apps.Erp/Migrations/1001_ess_attendance_punches.sql`, idempotent single INSERT per punch) to handle peak shift start/end traffic; the background job `Erp.EssAttendanceAggregation` (every 5 minutes) compiles punches into official Attendance documents.
- Attendance validation (`src/Apps.Erp/Ess/EssAttendanceRules.cs`): geofence radius, single-device binding, mock location detection, GPS accuracy thresholds, offline punch handling, double-tap prevention, overnight cross-midnight shifts. Policies are configured in HR Settings › Mobile attendance (ESS), coordinates and geofences in Location, and employee tracking mode in Employee.
- Authentication uses standard bearer tokens; `POST /api/auth/refresh` refreshes tokens seamlessly; refresh token lifetime is configurable (default 30 days: `Ess:RefreshTokenDays`).

## KPI Catalog & Analytics Dashboards

Enterprise KPI catalog with integrated operational & executive dashboard visualizations:
- **363 Standard KPI Definitions**: Maintained in DocType `KpiDefinition` (CORE module), covering Financial, Sales & CRM, Procurement & Supply Chain, Inventory & Warehouse, HR & Payroll, Fixed Assets, Operations & Quality.
- **295 SQL Dashboard Widgets & 37 Dashboards**: Real-time visual metrics (KPI cards, bar charts, trend area charts, donut distributions, data tables).
- **Excel Import Template**: `KpiDefinition_import.xlsx` provided for bulk importing KPI definitions via the DocFrame Excel Import wizard (`/api/import`).
- **SQL Seeding Scripts**: `kpi_widgets_dashboards.sql` automates loading widgets and dashboards into databases.
- Comprehensive guide and analytical architecture: [guides/kpi-catalog-and-dashboards.md](guides/kpi-catalog-and-dashboards.md).
