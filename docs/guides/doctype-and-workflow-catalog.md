# DocType & Workflow Catalog

This document provides an exhaustive reference catalog of all **DocTypes** and **Visual Workflows** defined within the ERP application suite.

DocTypes define schema structures, permissions, child tables, and behaviors. Workflows define multi-stage approval lifecycles, role permissions, and validation transitions.

## Summary Overview

| Metric | Count | Details |
|---|---|---|
| **Total Modules** | `10` | Core, HR, Procurement, Accounting, Finance, CRM, Stock, Manufacturing, ITSM, Case Management |
| **Total DocTypes** | `329` | Document schemas and child tables |
| **Active Workflows** | `27` | State machine lifecycles with role-based transitions |

---

## 1. DocType Catalog by Module

### Core & Master Data (24 DocTypes)

Foundational master data, organization settings, locations, currencies, customers, suppliers, and shared pricing tables used across all business apps.

| DocType | Label / Title | Type | Submittable | Workflow | Description |
|---|---|---|---|---|---|
| `Announcement` | Announcement | Document | No | - | Company/unit announcement on the Home page during its publish window; optional mandatory read with an 'I have read this' action. |
| `AnnouncementAcknowledgment` | Announcement Acknowledgment | Child | No | - | Employee and time of a confirmed read of a mandatory announcement. |
| `Address` | Address | Document | No | - | One address can be used by several parties (Customer, Supplier, Company, Location). |
| `Bank` | Bank | Document | No | - | Bank entity. |
| `Company` | Company | Document | No | - | Legal entity. |
| `Contact` | Contact | Document | No | - | Person representing a party. Shared by CRM, AR, AP. |
| `Currency` | Currency | Document | No | - | Currency entity. |
| `CurrencyExchangeRate` | Currency Exchange Rate | Document | No | - | Exchange rate per date and rate type. The Tax Rate is used for foreign-currency VAT. |
| `Customer` | Customer | Document | No | - | Customer, shared by CRM and Receivables. |
| `CustomerGroup` | Customer Group | Document | No | - | Customer Group entity. |
| `GlobalDefaults` | General Settings | Document | No | - | Settings that apply to the whole tenant. |
| `Holiday` | Holiday | Document | No | - | Holiday entity. |
| `HolidayList` | Holiday List | Document | No | - | Used by leave, attendance, and working-day calculations. |
| `Item` | Item | Document | No | - | Goods or services sold/bought. |
| `ItemGroup` | Item Group | Document | No | - | Item Group entity. |
| `ItemPrice` | Item Price | Document | No | - | Item price per price list. |
| `KpiDefinition` | KPI Definition | Document | No | - | Standard enterprise business KPI metric definition, target threshold, category, and calculation formula. |
| `Location` | Location | Document | No | - | Physical location: office, branch, warehouse. Also an accounting dimension. |
| `PartyBankAccount` | Party Bank Account | Document | No | - | Party Bank Account entity. |
| `PartyLink` | Party Link | Document | No | - | Party Link entity. |
| `PaymentTerm` | Payment Terms | Document | No | - | Installment payment terms. |
| `PaymentTermDetail` | Payment Term Detail | Document | No | - | Payment Term Detail entity. |
| `PriceList` | Price List | Document | No | - | . |
| `UOM` | UOM | Document | No | - | UOM entity. |
| `Vendor` | Supplier | Document | No | - | Supplier. |
| `VendorGroup` | Supplier Group | Document | No | - | Supplier Group entity. |


### Human Resources (HR) (49 DocTypes)

Comprehensive human capital management covering employee profiles, organizational units, job requisitions, leave, attendance, overtime, appraisals, compensation, and Indonesian statutory payroll (BPJS & PPh 21 TER).

| DocType | Label / Title | Type | Submittable | Workflow | Description |
|---|---|---|---|---|---|
| `Appraisal` | Appraisal | Document | Yes | `AppraisalReview` | Goal and competency performance review: employee self-scores, manager scores and completes. Weighted score 1–5 sets the rating. |
| `AppraisalCompetency` | Appraisal Competency | Child | No | - | Behavioral/technical competency evaluation row on an Appraisal. |
| `AppraisalCycle` | Appraisal Cycle | Document | No | - | Performance review period. |
| `AppraisalGoal` | Appraisal Goal | Child | No | - | Appraisal Goal entity. |
| `Competency` | Competency | Document | No | - | Master competency or skill definition used across job profiles, employee profiles, appraisals, and development plans. |
| `DevelopmentGoal` | Development Goal | Child | No | - | 70-20-10 development action item inside a Development Plan. |
| `DevelopmentPlan` | Development Plan | Document | No | - | Individual Development Plan (IDP) tracking 70-20-10 learning goals, mentoring, and target role readiness. |
| `EmployeeCompetency` | Employee Competency | Child | No | - | Employee competency proficiency row synced on Appraisal completion. |
| `JobProfileCompetency` | Job Profile Competency | Child | No | - | Required competency level on a Job Profile. |
| `SuccessionCandidate` | Succession Candidate | Child | No | - | Ranked replacement candidate on a Succession Plan. |
| `SuccessionPlan` | Succession Plan | Document | No | - | Succession plan for a key Position with ranked replacement candidates and readiness. |
| `TalentReview` | Talent Review | Document | Yes | - | 9-Box Talent Review (Performance vs Potential), flight risk, impact of loss, and talent pool placement per cycle. |
| `TrainingProgram` | Training Program | Document | No | - | Reusable training course catalog linked to competencies, providers, and estimated cost. |
| `TrainingRequest` | Training Request | Document | Yes | `TrainingRequestApproval` | Employee or manager request for a training program or external course, routed through manager and HR Talent approval. |
| `FeedbackTemplate` | Feedback Template | Master | No | - | 360 feedback questionnaire: questions (rating 1–5 or comment, optionally per competency), minimum peers/direct reports, maximum raters, anonymity threshold. |
| `MultiRaterReview` | 360 Feedback | Document | No | - | 360 feedback for one employee and cycle: raters (self, manager, peers, direct reports, internal customers), status Nominating → Awaiting approval → In progress → Closed, results per rater group with the anonymity rule, copied to the appraisal competencies. |
| `FeedbackResponse` | 360 Feedback Response | Document | Yes | - | One rater's answers; visible to the rater (and HR-Talent read-only) only. |
| `FeedbackQuestion`, `MultiRaterReviewer`, `MultiRaterResult`, `FeedbackAnswer` | (child tables) | Child | No | - | Template questions, raters, results per question, answers. |
| `CalibrationSession` | Calibration Session | Document | Yes | - | Committee session that calibrates Talent Reviews of one appraisal cycle (and unit). Reviews must match its cycle and unit; once submitted, linked 9-box levels are locked and no reviews can be added. |
| `CompetencyLevel` | Competency Level | Child | No | - | Definition of proficiency level 1–5 of a Competency, with behavioral indicators and assessment criteria. |
| `DisciplinaryAction` | Disciplinary Action | Document | Yes | - | Warning letter (verbal, SP1–SP3, suspension). 'Valid until' defaults from HR Settings (6 months); status Active/Expired; advisory escalation check. |
| `EmployeeCertification` | Employee Certification | Child | No | - | Certificate of an employee (issuer, number, expiry); reminders 30 and 7 days before expiry. |
| `EmployeeDocument` | Employee Document | Child | No | - | Central archive of an employee's documents (contract, SK, agreements, tax/BPJS, medical). |
| `InterviewScorecard` | Interview Scorecard | Child | No | - | Competency score (1–5) on an Interview, prefilled from the Job Profile. |
| `JobApplicantStageHistory` | Applicant Stage History | Child | No | - | Date and user of each applicant status change (basis for time-to-hire). |
| `ProbationEvaluation` | Probation Evaluation | Document | Yes | - | Probation result (Passed / Extended / Failed) by the direct manager or HR. Extended moves the probation end date; Failed creates a draft separation (PHK). |
| `Attendance` | Attendance | Document | No | - | Daily attendance per employee. Locked once the payslip for its month is submitted. |
| `Employee` | Employee | Document | No | - | Worker record. Job changes go through Job Change, exits through Employee Separation. |
| `EmployeeDependent` | Dependents | Document | No | - | Dependents entity. |
| `EmployeeEducation` | Education History | Document | No | - | Education History entity. |
| `EmployeeEmergencyContact` | Emergency Contact | Document | No | - | Emergency Contact entity. |
| `EmployeeIdentityDocument` | Identity Document | Document | No | - | Identity Document entity. |
| `EmployeeSeparation` | Employee Separation | Document | No | - | Exit event. Submit: Employee → Left, Position → Vacant, user account disabled (hook). |
| `EmployeeWorkHistory` | Previous Employment | Document | No | - | Previous Employment entity. |
| `EmploymentContract` | Employment Contract | Document | No | - | Fixed-term (PKWT) / permanent (PKWTT) employment contract. The hook checks the PKWT duration limit and reminds before it ends. |
| `Grade` | Grade | Document | No | - | Compensation grade + pay range per company. |
| `GradePayRange` | Grade Pay Range | Document | No | - | Grade Pay Range entity. |
| `HRSettings` | HR Settings | Document | No | - | HR Settings entity. |
| `Interview` | Interview | Document | No | - | One interview round by one interviewer, with feedback. The interviewer can read and fill their own. |
| `JobApplicant` | Job Applicant | Document | No | - | Candidate for a requisition. Personal data is permission level 1 (HR only), in line with the PDP Law. |
| `JobChange` | Job Change | Document | No | - | One event for promotion/transfer/rotation/reorganization. Submit: the hook updates Employee & Position as of the effective date. |
| `JobFamily` | Job Family | Document | No | - | Job Family entity. |
| `JobFamilyGroup` | Job Family Group | Document | No | - | Job Family Group entity. |
| `JobOffer` | Job Offer | Document | No | `JobOfferLifecycle` | Offer to a candidate. Workflow: Draft → Sent → Accepted/Declined/Expired. 'Create employee' turns an accepted offer into an Employee. |
| `JobPosting` | Job Posting | Document | No | - | Public advertisement of an approved requisition on the careers portal: title, location, publication window and description. One published posting per requisition. See `careers-portal-api.md`. |
| `JobProfile` | Job Profile | Document | No | - | Generic job definition. A position is its instance. |
| `JobRequisition` | Job Requisition | Document | No | - | Approved request to hire. Submit = approved and open for applicants. |
| `FaceRegistration` | Face Registration | Document | No | `FaceRegistrationApproval` | Face enrolment for mobile attendance: photos for HR verification and the encrypted face template used by the ESS app. One active registration per employee. |
| `BiodataChangeRequest` | Biodata Change Request | Document | No | `BiodataChangeApproval` | Employee request to correct personal data (contact & address, marital status & dependents, bank account, identity numbers). HR approves; the employee record is updated. |
| `AttendanceCorrection` | Attendance Correction | Document | No | `AttendanceCorrectionApproval` | Request to correct a day's clock-in/clock-out. Approved by the line approver, then HR; the attendance is updated and its code recalculated. |
| `ApprovalDelegation` | Approval Delegation | Document | No | - | A supervisor hands their approvals to a substitute for a period; what is still waiting returns afterwards. |
| `LeaveAllocation` | Leave Allocation | Document | No | - | Leave balance per employee per period. Created in bulk by the scheduler from LeavePolicy. |
| `LeaveApplication` | Leave Application | Document | No | `LeaveApproval` | Leave request approved by the employee's leave approver. |
| `LeaveCancellation` | Leave Cancellation | Document | No | `LeaveCancellationApproval` | Request of an employee to cancel their own approved leave before it starts. On approval the leave application is cancelled and the days return to the balance. |
| `LeavePolicy` | Leave Policy | Document | No | - | Leave entitlement package per employee group. |
| `LeavePolicyDetail` | Leave Entitlement | Document | No | - | Leave Entitlement entity. |
| `LeaveType` | Leave Type | Document | No | - | Leave type. |
| `OrganizationUnit` | Organization Unit | Document | No | - | Organization unit/management hierarchy. Org chart via OrgTree. |
| `OrganizationUnitType` | Organization Unit Type | Document | No | - | Unit type (Division, Department, Branch, ...). Holds the position template: positions created for every new unit of the type. |
| `OrganizationUnitTypePosition` | Position Template Line | Child | No | - | Job profile and number of positions per unit; one line can be the head position. |
| `OvertimeRequest` | Overtime Request | Document | No | `OvertimeApproval` | Overtime request with approval; approved overtime is paid on the payslip of its month (PP 35/2021: hourly wage = 1/173 of the monthly wage). |
| `PayrollRun` | Payroll Run | Document | No | - | Monthly payroll for a company. 'Create payslips' drafts one payslip per employee; submit posts the payroll journal from the submitted payslips. |
| `PayrollSettings` | Payroll Settings | Document | No | - | Statutory rates and accounts for payroll. Values reflect the rules in force in November 2026; verify each year. |
| `Payslip` | Payslip | Document | No | - | Monthly pay for one employee: earnings, BPJS, PPh 21 (TER, annual in the last period), net pay. Posted to the ledger by its Payroll Run. |
| `PayslipDetail` | Payslip Detail | Document | No | - | Payslip Detail entity. |
| `Position` | Position | Document | No | - | Budgeted headcount slot filled by one employee. Hierarchy via 'reports to position'. |
| `PositionDottedLine` | Dotted Line | Document | No | - | Dotted Line entity. |
| `PtkpRate` | PTKP Rate | Document | No | - | PTKP Rate entity. |
| `SalaryAssignment` | Salary Assignment | Document | No | - | Pay package per employee from a date. |
| `SalaryComponent` | Salary Component | Document | No | - | Earning or deduction on a payslip. |
| `SalaryDetail` | Salary Detail | Document | No | - | Salary Detail entity. |
| `SalaryRateRow` | Salary Rate Row | Document | No | - | Salary Rate Row entity. |
| `SalaryRateTable` | Salary Rate Table | Document | No | - | Lookup table for payroll formulas: basic salary per grade, allowance per level, length-of-service steps. |
| `SeparationChecklistItem` | Offboarding Checklist | Document | No | - | Offboarding Checklist entity. |
| `ShiftType` | Shift Type | Document | No | - | Standard work schedule. |
| `TaxBracket` | Tax Bracket | Document | No | - | Tax Bracket entity. |
| `TerRate` | TER Rate | Document | No | - | TER Rate entity. |
| `TaxCertificate` | Tax Certificate | Document | No | - | Official PPh 21 withholding certificate of an employee for a year (PDF from Coretax). |
| `TrainingAttendee` | Training Attendee | Document | No | - | Training Attendee entity. |
| `TrainingEvent` | Training Event | Document | No | - | Training session with attendees, attendance, scores, and certificates. Submit after the event to lock the record. |


### Procurement & Purchasing (6 DocTypes)

Source-to-pay workflow covering internal purchase requests, supplier purchase orders, and goods receipt verification for 3-way matching.

| DocType | Label / Title | Type | Submittable | Workflow | Description |
|---|---|---|---|---|---|
| `GoodsReceipt` | Goods Receipt | Document | No | - | Receipt of goods or acceptance of services against a purchase order. No inventory valuation: used for 3-way match. |
| `GoodsReceiptItem` | Goods Receipt Item | Document | No | - | Goods Receipt Item entity. |
| `PurchaseOrder` | Purchase Order | Document | No | - | Order to a supplier. Received through Goods Receipt, billed through Purchase Invoice (3-way match). |
| `PurchaseOrderItem` | Purchase Order Item | Document | No | - | Purchase Order Item entity. |
| `PurchaseRequest` | Purchase Request | Document | No | `PurchaseRequestApproval` | Internal request to buy, approved by the requester's expense approver. |
| `PurchaseRequestItem` | Purchase Request Item | Document | No | - | Purchase Request Item entity. |


### General Ledger & Accounting (12 DocTypes)

Multi-company chart of accounts, accounting periods, journal vouchers, cost centers, accounting dimensions, and annual expense budgeting.

| DocType | Label / Title | Type | Submittable | Workflow | Description |
|---|---|---|---|---|---|
| `Account` | Account | Document | No | - | Chart of accounts shared by all companies in the tenant. |
| `AccountingDimension` | Accounting Dimension | Document | No | - | Registry of dimensions carried to the ledger. Needs a LedgerLine with generic dimensions. |
| `AccountingPeriod` | Accounting Period | Document | No | - | Monthly period with locks per subledger like . |
| `AccountingSettings` | Accounting Settings | Document | No | - | Accounting Settings entity. |
| `Budget` | Budget | Document | No | - | Annual expense budget per account, optionally per cost center. Submit to activate; amend to revise. |
| `BudgetAccount` | Budget Account | Document | No | - | Budget Account entity. |
| `CostCenter` | Cost Center | Document | No | - | Cost center. Mandatory dimension for expense accounts when set on the account. |
| `FiscalYear` | Fiscal Year | Document | No | - | Fiscal Year entity. |
| `JournalEntry` | Journal Entry | Document | No | - | Manual journal. Submit posts to the ledger; cancel creates reversing lines. |
| `JournalEntryLine` | Journal Entry Line | Document | No | - | Journal Entry Line entity. |
| `PeriodClosingVoucher` | Period Closing Voucher | Document | No | - | Closes profit and loss account balances into retained earnings and closes the fiscal year. |
| `Project` | Project | Document | No | - | Project as an accounting dimension. The full project module comes later. |


### Finance & Cash Management (33 DocTypes)

Accounts receivable and payable processing, customer sales invoices, supplier purchase invoices, multi-currency payment entries, bank accounts, tax invoices, and fixed asset management.

| DocType | Label / Title | Type | Submittable | Workflow | Description |
|---|---|---|---|---|---|
| `Asset` | Fixed Asset | Document | No | - | Fixed asset register. Submit = asset in use; depreciation via Depreciation Run. |
| `AssetCategory` | Asset Category | Document | No | - | Asset class: method, life, and accounts. |
| `AssetDepreciationSchedule` | Depreciation Schedule | Document | No | - | Depreciation Schedule entity. |
| `AssetDisposal` | Asset Disposal | Document | No | - | Asset sale/write-off. Submit: closes cost & accumulated depreciation, recognizes gain/loss. |
| `BankAccount` | Bank Account | Document | No | - | Company bank/cash account. Other parties' accounts are on Supplier/Employee. |
| `BankReconciliation` | Bank Reconciliation | Document | No | - | Reconciles book balance vs bank statement per account per period. |
| `BankReconciliationItem` | Bank Reconciliation Item | Document | No | - | Bank Reconciliation Item entity. |
| `BankStatement` | Bank Statement | Document | No | - | Imported bank statement. Matched to vouchers during reconciliation. |
| `BankStatementLine` | Bank Statement Line | Document | No | - | Bank Statement Line entity. |
| `DepreciationRun` | Depreciation Run | Document | No | - | One document per period that posts depreciation for all assets. |
| `DepreciationRunItem` | Depreciation Run Item | Document | No | - | Depreciation Run Item entity. |
| `EmployeeAdvance` | Employee Advance | Document | No | `EmployeeAdvanceApproval` | Employee cash advance. Paid via Payment Entry, settled through Expense Claim. |
| `ExpenseClaim` | Expense Claim | Document | No | `ExpenseClaimApproval` | Employee expense reimbursement. Approved: Dr expense / Cr employee payable; paid via Payment Entry. |
| `ExpenseClaimItem` | Expense Claim Item | Document | No | - | Expense Claim Item entity. |
| `ExpenseClaimType` | Expense Claim Type | Document | No | - | Employee expense category. |
| `FinanceSettings` | Finance Settings | Document | No | - | Finance Settings entity. |
| `InvoicePaymentSchedule` | Payment Schedule | Document | No | - | Payment Schedule entity. |
| `PaymentEntry` | Payment | Document | No | - | Receipts, payments, and internal transfers. |
| `PaymentEntryDeduction` | Payment Deduction | Document | No | - | Payment Deduction entity. |
| `PaymentEntryReference` | Payment Allocation | Document | No | - | Payment Allocation entity. |
| `PaymentReconciliation` | Payment Reconciliation | Document | No | - | Allocates party advances (unallocated payments) to open invoices without moving cash. Submit: Dr/Cr the same control account against the payment and the invoice. |
| `PaymentReconciliationAllocation` | Payment Reconciliation Allocation | Document | No | - | Payment Reconciliation Allocation entity. |
| `PaymentRun` | Payment Run | Document | No | - | Batch payment of due supplier invoices, expense claims, advances, and salaries. Submit creates and submits one Payment Entry per party; the bank transfer list is in the Bank Transfer List report. |
| `PaymentRunItem` | Payment Run Item | Document | No | - | Payment Run Item entity. |
| `PurchaseDebitNote` | Purchase Debit Note | Document | No | - | Return/discount from a supplier. Reduces the original invoice's payable. |
| `PurchaseInvoice` | Purchase Invoice | Document | No | - | Supplier bill. Submit: Dr expense/asset & input VAT, Cr payable & withholding tax payable. |
| `PurchaseInvoiceItem` | Purchase Invoice Item | Document | No | - | Purchase Invoice Item entity. |
| `SalesCreditNote` | Sales Credit Note | Document | No | - | Return/discount against a sales invoice. Reduces the original invoice's receivable. |
| `SalesInvoice` | Sales Invoice | Document | No | - | Sales invoice. Submit: Dr receivable, Cr income & output VAT. |
| `SalesInvoiceItem` | Sales Invoice Item | Document | No | - | Sales Invoice Item entity. |
| `TaxCode` | Tax Code | Document | No | - | Tax rate and account. Shared chart of accounts, so one account per code. |
| `TaxInvoice` | Tax Invoice | Document | No | - | Output/input tax invoice register. Created by hook from invoices; number & status synced with Coretax. |
| `WithholdingCertificate` | Withholding Tax Certificate | Document | No | - | Withholding certificates for PPh 23/4(2)/26/15: those we issue, and those we receive from customers (tax credit). |


### Customer Relationship Management (CRM) (20 DocTypes)

Lead qualification, pipeline management, opportunity tracking, customer contracts, sales campaigns, and commission management.

| DocType | Label / Title | Type | Submittable | Workflow | Description |
|---|---|---|---|---|---|
| `Activity` | Activity | Document | No | - | Sales calls, meetings, visits, and tasks. Email stays with the framework's communications feature. |
| `CRMSettings` | CRM Settings | Document | No | - | CRM Settings entity. |
| `Campaign` | Campaign | Document | No | - | Marketing campaign with cost and results. Leads and opportunities link to it for ROI. |
| `CommissionLine` | Commission Line | Document | No | - | Commission Line entity. |
| `CommissionPlan` | Commission Plan | Document | No | - | Sales commission plan: flat rate on invoiced amount, with per-rep overrides. |
| `CommissionPlanRep` | Commission Plan Rep | Document | No | - | Commission Plan Rep entity. |
| `CommissionStatement` | Commission Statement | Document | No | - | Monthly commission per sales rep from submitted sales invoices and credit notes. Submit accrues Dr commission expense / Cr commission payable (paid with Payment Entry). |
| `CustomerContract` | Customer Contract | Document | No | - | Signed customer contract with term and renewal reminder. The daily CRM job reminds the owner before the end date. |
| `Industry` | Industry | Document | No | - | Industry entity. |
| `Lead` | Lead | Document | No | - | Unqualified prospect. The 'Convert' action creates Customer + Contact + Opportunity. |
| `LeadSource` | Lead Source | Document | No | - | Lead Source entity. |
| `LostReason` | Lost Reason | Document | No | - | Lost Reason entity. |
| `Opportunity` | Opportunity | Document | No | - | Sales opportunity with stage, probability, and forecast. Stage history via track changes. |
| `OpportunityContactRole` | Contact Role | Document | No | - | Contact Role entity. |
| `OpportunityLine` | Opportunity Item | Document | No | - | Opportunity Item entity. |
| `Quotation` | Quotation | Document | No | `QuotationLifecycle` | Price quotation. Workflow: Draft → Sent → Accepted/Rejected/Expired → Billed. Revisions via amend (versions -1, -2). |
| `QuotationItem` | Quotation Item | Document | No | - | Quotation Item entity. |
| `SalesOrder` | Sales Order | Document | No | - | Confirmed customer order. Billed in one or more sales invoices; billing status is computed. |
| `SalesStage` | Sales Stage | Document | No | - | Opportunity stage with probability and forecast category. |
| `Territory` | Territory | Document | No | - | Sales territory tree, e.g. Indonesia → Java → Jabodetabek. |


### Inventory & Stock Management (6 DocTypes)

Multi-warehouse stock movements, inventory entries (receipts, issues, transfers), perpetual inventory settings, and physical stock count reconciliations.

| DocType | Label / Title | Type | Submittable | Workflow | Description |
|---|---|---|---|---|---|
| `StockEntry` | Stock Entry | Document | No | - | Stock receipt, issue, or transfer. Submit posts the movement and the inventory journal. |
| `StockEntryDetail` | Stock Entry Detail | Document | No | - | Stock Entry Detail entity. |
| `StockReconciliation` | Stock Opname | Document | No | - | Physical stock count per warehouse. Submit sets stock to the counted quantity and posts the value difference. |
| `StockReconciliationItem` | Stock Opname Item | Document | No | - | Stock Opname Item entity. |
| `StockSettings` | Stock Settings | Document | No | - | Defaults and accounts for perpetual inventory. |
| `Warehouse` | Warehouse | Document | No | - | Warehouse or stock location tree. |


### Supply Chain Features (51 DocTypes)

Switched on per tenant in **Supply Chain Settings**; see the [Supply Chain guide](supply-chain.md).

| DocType | Label / Title | Module | Type | Submittable | Description |
|---|---|---|---|---|---|
| `Batch` | Batch | STOCK | Document | No | Batch / lot of an item with its expiry date. Created automatically on receipt. |
| `BillOfMaterials` | Bill of Materials | MANUFACTURING | Document | No | Materials, operations and by-products to make an item. Materials can have their own bills (multi-level). |
| `BlanketOrder` | Blanket Purchase Order | PROCUREMENT | Document | Yes | Framework agreement with a supplier: prices and total quantities for a period. |
| `BlanketOrderItem` | Blanket Order Item | PROCUREMENT | Child | No | Lines of its parent document. |
| `BomItem` | BOM Material | MANUFACTURING | Child | No | Lines of its parent document. |
| `BomOperation` | Operation | MANUFACTURING | Child | No | Lines of its parent document. |
| `BomScrap` | BOM By-product | MANUFACTURING | Child | No | Lines of its parent document. |
| `DeliveryNote` | Delivery Note | STOCK | Document | Yes | Goods delivered to a customer (surat jalan). Submit issues the stock and posts cost of goods sold. |
| `DeliveryNoteItem` | Delivery Note Item | STOCK | Child | No | Lines of its parent document. |
| `DemandForecast` | Demand Forecast | STOCK | Document | Yes | Expected demand per item and month. Submit it to use it in planning. |
| `DemandForecastItem` | Demand Forecast Item | STOCK | Child | No | Lines of its parent document. |
| `ImportDeclaration` | Import Declaration | PROCUREMENT | Document | No | Customs and shipping documents of an import: bill of lading, PIB, duty and clearance status. |
| `ItemUom` | Item UOM | STOCK | Child | No | Lines of its parent document. |
| `JobCard` | Job Card | MANUFACTURING | Document | Yes | Time and output of one operation of a work order. |
| `JobCardTime` | Job Card Time | MANUFACTURING | Child | No | Lines of its parent document. |
| `LandedCostCharge` | Landed Cost Charge | STOCK | Child | No | Lines of its parent document. |
| `LandedCostItem` | Landed Cost Item | STOCK | Child | No | Lines of its parent document. |
| `LandedCostReceipt` | Landed Cost Receipt | STOCK | Child | No | Lines of its parent document. |
| `LandedCostVoucher` | Landed Cost Voucher | STOCK | Document | Yes | Spreads freight, insurance and duty over received goods. The share of goods already sold goes to cost of goods sold. |
| `PackingSlip` | Packing Slip | STOCK | Document | Yes | Contents of one package of a delivery note. |
| `PackingSlipItem` | Packing Slip Item | STOCK | Child | No | Lines of its parent document. |
| `PickList` | Pick List | STOCK | Document | Yes | Tells warehouse staff what to pick, from which location and batch (first expired first). |
| `PickListItem` | Pick List Item | STOCK | Child | No | Lines of its parent document. |
| `ProductionEntry` | Production Entry | MANUFACTURING | Document | Yes | Material issue to work in progress, or finished goods with the materials they used. Submit posts stock and cost. |
| `ProductionEntryItem` | Production Entry Item | MANUFACTURING | Child | No | Lines of its parent document. |
| `PurchaseOrderClosure` | Purchase Order Closure | PROCUREMENT | Document | Yes | Closes an order that will not be delivered in full. Cancel it to reopen the order. |
| `PurchaseReturn` | Supplier Return | PROCUREMENT | Document | Yes | Received goods sent back to the supplier. Submit issues the stock; create the debit note from it when the goods were already billed. |
| `PurchaseReturnItem` | Supplier Return Item | PROCUREMENT | Child | No | Lines of its parent document. |
| `QualityInspection` | Quality Inspection | STOCK | Document | Yes | Inspection of incoming, outgoing or produced goods. Items that require inspection cannot be received or delivered without it. |
| `QualityParameter` | Quality Parameter | STOCK | Child | No | Lines of its parent document. |
| `QualityReading` | Quality Reading | STOCK | Child | No | Lines of its parent document. |
| `QualityTemplate` | Quality Template | STOCK | Document | No | Parameters to check for an item. |
| `ReplenishmentPlan` | Replenishment Plan | STOCK | Document | No | What to buy or make: reorder points, or requirements from open orders and forecasts (MRP). Creates draft purchase requests and work orders. |
| `ReplenishmentPlanItem` | Replenishment Plan Item | STOCK | Child | No | Lines of its parent document. |
| `Routing` | Routing | MANUFACTURING | Document | No | Reusable sequence of operations. |
| `SalesReturn` | Customer Return | STOCK | Document | Yes | Goods back from a customer (RMA). Submit puts them into stock at their original cost; damaged goods go to the damaged goods warehouse. |
| `SalesReturnItem` | Customer Return Item | STOCK | Child | No | Lines of its parent document. |
| `SerialNumber` | Serial Number | STOCK | Document | No | One serial-numbered unit. Created automatically on receipt. |
| `Shipment` | Shipment | STOCK | Document | No | One trip or consignment with a carrier: tracking and proof of delivery. |
| `ShipmentDelivery` | Shipment Delivery Note | STOCK | Child | No | Lines of its parent document. |
| `StockClosing` | Stock Closing | STOCK | Document | Yes | Freezes stock balances at a date. Later postings start from it, which keeps stock transactions fast; earlier dates are locked. |
| `StockClosingItem` | Stock Closing Item | STOCK | Child | No | Lines of its parent document. |
| `StockReservation` | Stock Reservation | STOCK | Document | Yes | Stock kept for a sales order. Delivery releases it; cancel to release it by hand. |
| `StockReservationItem` | Stock Reservation Item | STOCK | Child | No | Lines of its parent document. |
| `StorageLocation` | Storage Location | STOCK | Document | No | Rack or bin inside a warehouse. |
| `SupplierScorecard` | Supplier Scorecard | PROCUREMENT | Document | No | Delivery and quality performance of a supplier in a period, computed from orders and receipts. |
| `SupplyChainSettings` | Supply Chain Settings | STOCK | Single | No | Industry and supply chain features of this tenant. Switching a feature on shows its menus and allows its documents. |
| `WorkOrder` | Work Order | MANUFACTURING | Document | Yes | Order to make a quantity of an item. Issue materials to work in progress, then finish goods into stock. |
| `WorkOrderItem` | Work Order Material | MANUFACTURING | Child | No | Lines of its parent document. |
| `WorkOrderOperation` | Work Order Operation | MANUFACTURING | Child | No | Lines of its parent document. |
| `Workstation` | Workstation | MANUFACTURING | Document | No | Machine, line or work center with its hourly cost. |


### IT Service Management (ITSM) (35 DocTypes)

Incidents, service requests, access requests, problems and changes with SLA tracking; the IT service catalog and knowledge base; the CMDB (configuration items, relationships, business services) and IT asset management (hardware, software licenses, contracts). Modelled on ServiceNow ITSM. See [IT service management](it-service-management.md).

| DocType | Label / Title | Type | Submittable | Workflow | Description |
|---|---|---|---|---|---|
| `ITAccessRequest` | IT Access Request | Document | Yes | `ITAccessRequestApproval` | Grant, change or revoke access to a system. Grants go to the line manager and the service owner; revocations (offboarding) go straight to IT. |
| `ITAsset` | IT Asset | Document | No | - | Hardware asset and its lifecycle: stock, assigned, repair, retired (ServiceNow alm_hardware). Link to the Fixed Asset for depreciation. |
| `ITAssignmentGroup` | IT Assignment Group | Document | No | - | Team that tickets are assigned to (ServiceNow sys_user_group): Service Desk, Network, Infrastructure, CAB. |
| `ITAssignmentGroupMember` | IT Assignment Group Member | Child Table | No | - | Member of an IT assignment group. |
| `ITAssignmentRule` | IT Assignment Rule | Document | No | - | Routes new tickets to a group (and optionally a person) by category, service, CI class and priority. Lowest order wins. |
| `ITBusinessSchedule` | IT Business Schedule | Document | No | - | Working hours used to count SLA time (ServiceNow cmn_schedule). |
| `ITBusinessService` | IT Business Service | Document | No | - | Service the business uses (Email, ERP, VPN) and the CIs behind it. Employees pick it when reporting an issue or asking for access. |
| `ITBusinessServiceCI` | IT Business Service CI | Child Table | No | - | Configuration item that a business service depends on. |
| `ITCIRelationship` | IT CI Relationship | Document | No | - | Dependency between two configuration items, e.g. 'ERP App Runs on SRV-01' (ServiceNow cmdb_rel_ci). Used for impact analysis. |
| `ITChangeAffectedCI` | IT Change Affected CI | Child Table | No | - | Configuration item affected by a change request. |
| `ITChangeRequest` | IT Change Request | Document | Yes | `ITChangeApproval` | Planned change to IT systems (ServiceNow change_request). Standard = pre-approved; Normal = assessed then CAB; Emergency = straight to authorization. |
| `ITConfigurationItem` | IT Configuration Item | Document | No | - | CMDB record of a server, device, application or database and how it is run (ServiceNow cmdb_ci). One DocType for all classes; class-specific attributes go in Attributes. |
| `ITContract` | IT Contract | Document | No | - | Vendor contract for IT: maintenance, warranty, lease, subscription or support, with the assets it covers (ServiceNow ast_contract). |
| `ITContractAsset` | IT Contract Asset | Child Table | No | - | Asset covered by an IT contract (warranty, maintenance, lease). |
| `ITEscalationPolicy` | IT Escalation Policy | Document | No | - | Who is notified, and which group takes over, as an SLA runs out. |
| `ITEscalationStep` | IT Escalation Step | Child Table | No | - | One step of an escalation policy, fired when the SLA reaches a percentage. |
| `ITIncident` | IT Incident | Document | Yes | `ITIncidentLifecycle` | Unplanned interruption or degradation of an IT service (ServiceNow incident). Employees report; the service desk assigns, works and resolves; the requester confirms. |
| `ITKnowledgeArticle` | IT Knowledge Article | Document | Yes | `ITKnowledgeArticleReview` | How-to, troubleshooting or known-error article for self-service and agents. Published articles are locked; retire and amend to make a new version. |
| `ITKnowledgeBase` | IT Knowledge Base | Document | No | - | Container of knowledge articles with its owner and managers. |
| `ITLicenseAssignment` | IT License Assignment | Child Table | No | - | Seat of a software license assigned to an employee or a device. |
| `ITOnCallRotation` | IT On-Call Rotation | Child Table | No | - | On-call shift: who is primary and backup in a period. |
| `ITOnCallSchedule` | IT On-Call Schedule | Document | No | - | On-call roster of an assignment group: who answers urgent incidents outside working hours. |
| `ITProblem` | IT Problem | Document | Yes | `ITProblemLifecycle` | Underlying cause of one or more incidents (ServiceNow problem): root cause analysis, workaround, known error and permanent fix. |
| `ITProblemIncident` | IT Problem Incident | Child Table | No | - | Incident linked to a problem record. |
| `ITProductModel` | IT Product Model | Document | No | - | Manufacturer and model of hardware or software (ServiceNow cmdb_model): the template for assets and CIs. |
| `ITSLADefinition` | IT SLA Definition | Document | No | - | Service level target: which tickets it applies to, the clock (response or resolution), duration and schedule (ServiceNow contract_sla). |
| `ITServiceCatalogItem` | IT Catalog Item | Document | No | - | Item employees can order from the IT service catalog: laptop, software, VPN access, new account (ServiceNow sc_cat_item). |
| `ITServiceCategory` | IT Service Category | Document | No | - | Category tree for incidents, requests, changes and knowledge (e.g. Hardware > Laptop). |
| `ITServiceRequest` | IT Service Request | Document | Yes | `ITServiceRequestApproval` | Request for something from the IT catalog: device, software, account (ServiceNow sc_request / sc_req_item). Approved by the requester's line manager when the catalog item needs it. |
| `ITSettings` | IT Settings | Single | No | - | IT service management defaults: routing, auto-close and SLA behaviour. |
| `ITSoftwareInstallation` | IT Software Installation | Document | No | - | Software found installed on a device (ServiceNow cmdb_sam_sw_install), matched to a license for compliance. |
| `ITSoftwareLicense` | IT Software License | Document | No | - | Software entitlement: seats bought, seats assigned and expiry (ServiceNow alm_license). Available seats below zero means over-deployed. |
| `ITTask` | IT Task | Document | No | - | Piece of work under a request, change, incident, problem or access request, assigned to a group or person (ServiceNow sc_task / change_task). |
| `ITTaskSLA` | IT Task SLA | Document | No | - | SLA clock attached to one ticket: start, pause, target and breach (ServiceNow task_sla). Created and updated by the SLA job. |
| `ITWorkNote` | IT Work Note | Child Table | No | - | Work note or comment on an IT ticket (ServiceNow journal field). |


---

### Case Management (9 DocTypes)

Customer and employee cases (complaints, questions, requests) with teams, SLA targets per priority, escalation and supervisor approval of refunds and compensation. See [case management](case-management.md).

| DocType | Label / Title | Type | Submittable | Workflow | Description |
|---|---|---|---|---|---|
| `Case` | Case | Document | Yes | `CaseLifecycle` | Customer or employee case (complaint, inquiry, claim): received, assigned to a team, worked within the SLA, escalated when needed, resolved (with supervisor approval for refunds and compensation) and closed. |
| `CaseCategory` | Case Category | Document | No | - | Finer classification of cases, optionally limited to one case type, with its own default team. |
| `CaseSLAPolicy` | Case SLA Policy | Document | No | - | Response and resolution targets per priority, in calendar hours from the moment the case is opened. |
| `CaseSLATarget` | Case SLA Target | Child Table | No | - | Response and resolution targets for one priority. |
| `CaseSettings` | Case Settings | Single | No | - | Case management defaults: routing, SLA policy and the approval threshold for compensation. |
| `CaseTeam` | Case Team | Document | No | - | Team that works cases (customer care, complaints, billing support). The supervisor receives escalations. |
| `CaseTeamMember` | Case Team Member | Child Table | No | - | Member of a case team. |
| `CaseType` | Case Type | Document | No | - | Kind of case (complaint, inquiry, warranty claim, refund request, ...) with its defaults. |
| `CaseUpdate` | Case Update | Child Table | No | - | Activity on a case: internal notes, contacts with the requester, escalations and the resolution. |

---

## 2. ERP Workflows Catalog

Workflows model formal approval gates and document lifecycles. When a workflow is assigned to a DocType, the standard `Save` / `Submit` buttons are replaced with workflow state actions restricted by user roles and transition conditions.


### Workflow: AppraisalReview

- **Target DocType**: `Appraisal`
- **Initial State**: `Draft`
- **State Field**: `workflow_state` (tracked via `docStatus`)

#### States

| State Name | Document Status | Badge Tone | Description |
|---|---|---|---|
| `Draft` | Draft (0) | `neutral` | Initial editable state |
| `Self review done` | Draft (0) | `pending` | Self review done state |
| `Completed` | Submitted (1) | `positive` | Completed state |
| `Cancelled` | Cancelled (2) | `negative` | Cancelled state |


#### Transitions & Actions

| Current State | Action Button | Target State | Allowed Roles | Guard Condition |
|---|---|---|---|---|
| `Draft` | **Submit self review** | `Self review done` | Employee, HR-Talent | `employee == user.employee || has_role('HR')` |
| `Self review done` | **Return to employee** | `Draft` | Employee, HR-Talent | `reviewer == user.employee || has_role('HR')` |
| `Self review done` | **Complete review** | `Completed` | Employee, HR-Talent | `(reviewer == user.employee && employee != user.employee) || has_role('HR')` |
| `Completed` | **Cancel** | `Cancelled` | HR-Talent | None |


### Workflow: EmployeeAdvanceApproval

- **Target DocType**: `EmployeeAdvance`
- **Initial State**: `Draft`
- **State Field**: `workflow_state` (tracked via `docStatus`)

#### States

| State Name | Document Status | Badge Tone | Description |
|---|---|---|---|
| `Draft` | Draft (0) | `neutral` | Initial editable state |
| `Pending Manager` | Submitted (1) | `pending` | Pending Manager state |
| `Pending Finance` | Submitted (1) | `pending` | Pending Finance state |
| `Approved` | Submitted (1) | `positive` | Approved state |
| `Rejected` | Cancelled (2) | `negative` | Rejected state |
| `Cancelled` | Cancelled (2) | `negative` | Cancelled state |


#### Transitions & Actions

| Current State | Action Button | Target State | Allowed Roles | Guard Condition |
|---|---|---|---|---|
| `Draft` | **Submit for approval** | `Pending Manager` | Employee | `employee == user.employee` |
| `Pending Manager` | **Approve** | `Pending Finance` | Employee | `expense_approver == user.employee && employee != user.employee` |
| `Pending Manager` | **Reject** | `Rejected` | Employee | `expense_approver == user.employee && employee != user.employee` |
| `Pending Manager` | **Withdraw** | `Cancelled` | Employee | `employee == user.employee` |
| `Pending Finance` | **Approve** | `Approved` | Finance-Payable | `employee != user.employee` |
| `Pending Finance` | **Reject** | `Rejected` | Finance-Payable | None |
| `Approved` | **Cancel** | `Cancelled` | Finance-Payable | None |


### Workflow: ExpenseClaimApproval

- **Target DocType**: `ExpenseClaim`
- **Initial State**: `Draft`
- **State Field**: `workflow_state` (tracked via `docStatus`)

#### States

| State Name | Document Status | Badge Tone | Description |
|---|---|---|---|
| `Draft` | Draft (0) | `neutral` | Initial editable state |
| `Pending Manager` | Submitted (1) | `pending` | Pending Manager state |
| `Pending Finance Review` | Submitted (1) | `pending` | Pending Finance Review state |
| `Approved` | Submitted (1) | `positive` | Approved state |
| `Rejected` | Cancelled (2) | `negative` | Rejected state |
| `Cancelled` | Cancelled (2) | `negative` | Cancelled state |


#### Transitions & Actions

| Current State | Action Button | Target State | Allowed Roles | Guard Condition |
|---|---|---|---|---|
| `Draft` | **Submit for approval** | `Pending Manager` | Employee | `employee == user.employee` |
| `Pending Manager` | **Approve** | `Pending Finance Review` | Employee | `expense_approver == user.employee && employee != user.employee` |
| `Pending Manager` | **Reject** | `Rejected` | Employee | `expense_approver == user.employee && employee != user.employee` |
| `Pending Manager` | **Withdraw** | `Cancelled` | Employee | `employee == user.employee` |
| `Pending Finance Review` | **Verify** | `Approved` | Finance-Payable | `employee != user.employee` |
| `Pending Finance Review` | **Reject** | `Rejected` | Finance-Payable | None |
| `Approved` | **Cancel** | `Cancelled` | Finance-Payable | None |


### Workflow: JobOfferLifecycle

- **Target DocType**: `JobOffer`
- **Initial State**: `Draft`
- **State Field**: `workflow_state` (tracked via `docStatus`)

#### States

| State Name | Document Status | Badge Tone | Description |
|---|---|---|---|
| `Draft` | Draft (0) | `neutral` | Initial editable state |
| `Sent` | Submitted (1) | `pending` | Sent state |
| `Accepted` | Submitted (1) | `positive` | Accepted state |
| `Declined` | Submitted (1) | `negative` | Declined state |
| `Expired` | Submitted (1) | `negative` | Expired state |
| `Cancelled` | Cancelled (2) | `negative` | Cancelled state |


#### Transitions & Actions

| Current State | Action Button | Target State | Allowed Roles | Guard Condition |
|---|---|---|---|---|
| `Draft` | **Send to candidate** | `Sent` | HR-Recruitment | None |
| `Sent` | **Candidate accepted** | `Accepted` | HR-Recruitment | None |
| `Sent` | **Candidate declined** | `Declined` | HR-Recruitment | None |
| `Sent` | **Mark expired** | `Expired` | HR-Recruitment | None |
| `Sent` | **Withdraw offer** | `Cancelled` | HR-Recruitment | None |


### Workflow: LeaveApproval

- **Target DocType**: `LeaveApplication`
- **Initial State**: `Draft`
- **State Field**: `workflow_state` (tracked via `docStatus`)

#### States

| State Name | Document Status | Badge Tone | Description |
|---|---|---|---|
| `Draft` | Draft (0) | `neutral` | Initial editable state |
| `Pending Approval` | Submitted (1) | `pending` | Pending Approval state |
| `Approved` | Submitted (1) | `positive` | Approved state |
| `Rejected` | Cancelled (2) | `negative` | Rejected state |
| `Cancelled` | Cancelled (2) | `negative` | Cancelled state |


#### Transitions & Actions

| Current State | Action Button | Target State | Allowed Roles | Guard Condition |
|---|---|---|---|---|
| `Draft` | **Submit for approval** | `Pending Approval` | Employee, HR-Time-Attendance | `employee == user.employee || has_role('HR')` |
| `Pending Approval` | **Approve** | `Approved` | Employee | `leave_approver == user.employee && employee != user.employee` |
| `Pending Approval` | **Reject** | `Rejected` | Employee | `leave_approver == user.employee && employee != user.employee` |
| `Pending Approval` | **Approve (HR)** | `Approved` | HR-Time-Attendance | `employee != user.employee` |
| `Pending Approval` | **Withdraw** | `Cancelled` | Employee | `employee == user.employee` |
| `Approved` | **Cancel** | `Cancelled` | HR-Time-Attendance | None |


### Workflow: LeaveCancellationApproval

- **Target DocType**: `LeaveCancellation`
- **Initial State**: `Draft`
- **State Field**: `workflow_state` (tracked via `docStatus`)

#### States

| State Name | Document Status | Badge Tone | Description |
|---|---|---|---|
| `Draft` | Draft (0) | `neutral` | Initial editable state |
| `Pending Approval` | Submitted (1) | `pending` | Pending Approval state; the leave stays approved |
| `Approved` | Submitted (1) | `positive` | The leave application is cancelled |
| `Rejected` | Cancelled (2) | `negative` | The leave stays approved |
| `Cancelled` | Cancelled (2) | `negative` | Withdrawn by the employee |


#### Transitions & Actions

| Current State | Action Button | Target State | Allowed Roles | Guard Condition |
|---|---|---|---|---|
| `Draft` | **Submit for approval** | `Pending Approval` | Employee, HR-Time-Attendance | `employee == user.employee || has_role('HR-Time-Attendance')` |
| `Pending Approval` | **Approve** | `Approved` | Employee | `approver == user.employee && employee != user.employee` |
| `Pending Approval` | **Reject** | `Rejected` | Employee | `approver == user.employee && employee != user.employee` |
| `Pending Approval` | **Approve (HR)** | `Approved` | HR-Time-Attendance | `employee != user.employee` |
| `Pending Approval` | **Reject (HR)** | `Rejected` | HR-Time-Attendance | `employee != user.employee` |
| `Pending Approval` | **Withdraw** | `Cancelled` | Employee | `employee == user.employee` |


### Workflow: OvertimeApproval

- **Target DocType**: `OvertimeRequest`
- **Initial State**: `Draft`
- **State Field**: `workflow_state` (tracked via `docStatus`)

#### States

| State Name | Document Status | Badge Tone | Description |
|---|---|---|---|
| `Draft` | Draft (0) | `neutral` | Initial editable state |
| `Pending Approval` | Submitted (1) | `pending` | Pending Approval state |
| `Approved` | Submitted (1) | `positive` | Approved state |
| `Rejected` | Cancelled (2) | `negative` | Rejected state |
| `Cancelled` | Cancelled (2) | `negative` | Cancelled state |


#### Transitions & Actions

| Current State | Action Button | Target State | Allowed Roles | Guard Condition |
|---|---|---|---|---|
| `Draft` | **Submit for approval** | `Pending Approval` | Employee, HR-Time-Attendance | `employee == user.employee || has_role('HR')` |
| `Pending Approval` | **Approve** | `Approved` | Employee | `approver == user.employee && employee != user.employee` |
| `Pending Approval` | **Reject** | `Rejected` | Employee | `approver == user.employee && employee != user.employee` |
| `Pending Approval` | **Approve (HR)** | `Approved` | HR-Time-Attendance | `employee != user.employee` |
| `Pending Approval` | **Withdraw** | `Cancelled` | Employee | `employee == user.employee` |
| `Approved` | **Cancel** | `Cancelled` | HR-Time-Attendance | None |


### Workflow: PurchaseRequestApproval

- **Target DocType**: `PurchaseRequest`
- **Initial State**: `Draft`
- **State Field**: `workflow_state` (tracked via `docStatus`)

#### States

| State Name | Document Status | Badge Tone | Description |
|---|---|---|---|
| `Draft` | Draft (0) | `neutral` | Initial editable state |
| `Pending Approval` | Submitted (1) | `pending` | Pending Approval state |
| `Approved` | Submitted (1) | `positive` | Approved state |
| `Rejected` | Cancelled (2) | `negative` | Rejected state |
| `Cancelled` | Cancelled (2) | `negative` | Cancelled state |


#### Transitions & Actions

| Current State | Action Button | Target State | Allowed Roles | Guard Condition |
|---|---|---|---|---|
| `Draft` | **Submit for approval** | `Pending Approval` | Employee | `requested_by == user.employee` |
| `Pending Approval` | **Approve** | `Approved` | Employee | `approver == user.employee && requested_by != user.employee` |
| `Pending Approval` | **Reject** | `Rejected` | Employee | `approver == user.employee && requested_by != user.employee` |
| `Pending Approval` | **Withdraw** | `Cancelled` | Employee | `requested_by == user.employee` |
| `Approved` | **Cancel** | `Cancelled` | Procurement-Buyer | None |


### Workflow: QuotationLifecycle

- **Target DocType**: `Quotation`
- **Initial State**: `Draft`
- **State Field**: `workflow_state` (tracked via `docStatus`)

#### States

| State Name | Document Status | Badge Tone | Description |
|---|---|---|---|
| `Draft` | Draft (0) | `neutral` | Initial editable state |
| `Sent` | Submitted (1) | `pending` | Sent state |
| `Accepted` | Submitted (1) | `positive` | Accepted state |
| `Billed` | Submitted (1) | `positive` | Billed state |
| `Rejected` | Cancelled (2) | `negative` | Rejected state |
| `Expired` | Cancelled (2) | `negative` | Expired state |
| `Cancelled` | Cancelled (2) | `negative` | Cancelled state |


#### Transitions & Actions

| Current State | Action Button | Target State | Allowed Roles | Guard Condition |
|---|---|---|---|---|
| `Draft` | **Send to customer** | `Sent` | CRM-Sales, Manager | `sales_rep == user.employee || has_role('Manager')` |
| `Sent` | **Customer accepted** | `Accepted` | CRM-Sales, Manager | `sales_rep == user.employee || has_role('Manager')` |
| `Sent` | **Customer rejected** | `Rejected` | CRM-Sales, Manager | `sales_rep == user.employee || has_role('Manager')` |
| `Sent` | **Mark expired** | `Expired` | System Manager, Manager | None |
| `Accepted` | **Mark billed** | `Billed` | System Manager, Finance-Receivable | None |
| `Accepted` | **Cancel** | `Cancelled` | Manager | None |

### Workflow: ITAccessRequestApproval

- **Target DocType**: `ITAccessRequest`
- **Initial State**: `Draft`
- **State Field**: `workflow_state` (tracked via `docStatus`)

#### States

| State Name | Document Status | Badge Tone | Description |
|---|---|---|---|
| `Draft` | Draft (0) | `neutral` | Initial editable state |
| `Pending Manager` | Draft (0) | `pending` | Pending Manager state |
| `Pending Service Owner` | Draft (0) | `pending` | Pending Service Owner state |
| `In Fulfillment` | Draft (0) | `pending` | In Fulfillment state |
| `Completed` | Submitted (1) | `positive` | Completed state |
| `Rejected` | Cancelled (2) | `negative` | Rejected state |
| `Cancelled` | Cancelled (2) | `negative` | Cancelled state |


#### Transitions & Actions

| Current State | Action Button | Target State | Allowed Roles | Guard Condition |
|---|---|---|---|---|
| `Draft` | **Submit for approval** | `Pending Manager` | Employee, IT-Service-Desk | `request_type != 'Revoke' && (requested_by == user.employee \|\| requested_for == user.employee \|\| has_role('IT-Service-Desk'))` |
| `Draft` | **Submit revocation** | `In Fulfillment` | IT-Service-Desk, HR-Employee-Management, Employee | `request_type == 'Revoke' && (has_role('IT-Service-Desk') \|\| has_role('HR-Employee-Management') \|\| requested_by == user.employee)` |
| `Pending Manager` | **Approve** | `Pending Service Owner` | Employee | `manager_approver == user.employee && requested_for != user.employee` |
| `Pending Manager` | **Reject** | `Rejected` | Employee | `manager_approver == user.employee && requested_for != user.employee` |
| `Pending Manager` | **Approve (no line manager)** | `Pending Service Owner` | IT-Admin | `empty(manager_approver) && requested_for != user.employee` |
| `Pending Manager` | **Withdraw** | `Cancelled` | Employee | `requested_by == user.employee` |
| `Pending Service Owner` | **Approve** | `In Fulfillment` | Employee, IT-Admin | `(system_owner == user.employee && requested_for != user.employee) \|\| (empty(system_owner) && has_role('IT-Admin'))` |
| `Pending Service Owner` | **Reject** | `Rejected` | Employee, IT-Admin | `system_owner == user.employee \|\| has_role('IT-Admin')` |
| `In Fulfillment` | **Mark completed** | `Completed` | IT-Service-Desk | `!empty(fulfillment_notes)` |
| `In Fulfillment` | **Cancel** | `Cancelled` | IT-Service-Desk | None |


### Workflow: ITChangeApproval

- **Target DocType**: `ITChangeRequest`
- **Initial State**: `Draft`
- **State Field**: `workflow_state` (tracked via `docStatus`)

#### States

| State Name | Document Status | Badge Tone | Description |
|---|---|---|---|
| `Draft` | Draft (0) | `neutral` | Initial editable state |
| `Assess` | Draft (0) | `pending` | Assess state |
| `Authorize` | Draft (0) | `pending` | Authorize state |
| `Scheduled` | Draft (0) | `pending` | Scheduled state |
| `Implement` | Draft (0) | `pending` | Implement state |
| `Review` | Draft (0) | `pending` | Review state |
| `Closed` | Submitted (1) | `positive` | Closed state |
| `Rejected` | Cancelled (2) | `negative` | Rejected state |
| `Cancelled` | Cancelled (2) | `negative` | Cancelled state |


#### Transitions & Actions

| Current State | Action Button | Target State | Allowed Roles | Guard Condition |
|---|---|---|---|---|
| `Draft` | **Request assessment** | `Assess` | IT-Service-Desk, IT-Configuration-Manager, IT-Change-Manager | `change_type == 'Normal'` |
| `Draft` | **Request emergency authorization** | `Authorize` | IT-Service-Desk, IT-Configuration-Manager, IT-Change-Manager | `change_type == 'Emergency' && !empty(implementation_plan) && !empty(backout_plan)` |
| `Draft` | **Schedule standard change** | `Scheduled` | IT-Service-Desk, IT-Configuration-Manager, IT-Change-Manager | `change_type == 'Standard' && !empty(planned_start) && !empty(planned_end)` |
| `Assess` | **Return to requester** | `Draft` | IT-Change-Manager | None |
| `Assess` | **Submit to CAB** | `Authorize` | IT-Change-Manager | `!empty(risk) && !empty(implementation_plan) && !empty(backout_plan) && !empty(planned_start) && !empty(planned_end)` |
| `Authorize` | **Approve** | `Scheduled` | IT-Change-Manager | `requested_by != user.employee` |
| `Authorize` | **Reject** | `Rejected` | IT-Change-Manager | None |
| `Scheduled` | **Start implementation** | `Implement` | IT-Service-Desk, IT-Configuration-Manager, IT-Change-Manager | None |
| `Scheduled` | **Cancel** | `Cancelled` | IT-Change-Manager | None |
| `Implement` | **Complete implementation** | `Review` | IT-Service-Desk, IT-Configuration-Manager, IT-Change-Manager | `!empty(close_code) && !empty(actual_start) && !empty(actual_end)` |
| `Review` | **Close** | `Closed` | IT-Change-Manager | `!empty(close_notes)` |


### Workflow: ITIncidentLifecycle

- **Target DocType**: `ITIncident`
- **Initial State**: `New`
- **State Field**: `workflow_state` (tracked via `docStatus`)

#### States

| State Name | Document Status | Badge Tone | Description |
|---|---|---|---|
| `New` | Draft (0) | `neutral` | Initial editable state |
| `In Progress` | Draft (0) | `pending` | In Progress state |
| `On Hold` | Draft (0) | `pending` | On Hold state |
| `Resolved` | Draft (0) | `positive` | Resolved state |
| `Closed` | Submitted (1) | `positive` | Closed state |
| `Cancelled` | Cancelled (2) | `negative` | Cancelled state |


#### Transitions & Actions

| Current State | Action Button | Target State | Allowed Roles | Guard Condition |
|---|---|---|---|---|
| `New` | **Start work** | `In Progress` | IT-Service-Desk | `!empty(assignment_group)` |
| `New` | **Cancel** | `Cancelled` | Employee, IT-Service-Desk | `requested_by == user.employee \|\| has_role('IT-Service-Desk')` |
| `In Progress` | **Put on hold** | `On Hold` | IT-Service-Desk | None |
| `On Hold` | **Resume** | `In Progress` | IT-Service-Desk | None |
| `In Progress` | **Resolve** | `Resolved` | IT-Service-Desk | `!empty(resolution_code) && !empty(resolution_notes)` |
| `In Progress` | **Cancel** | `Cancelled` | IT-Service-Desk | None |
| `Resolved` | **Reopen** | `In Progress` | Employee, IT-Service-Desk | `requested_by == user.employee \|\| has_role('IT-Service-Desk')` |
| `Resolved` | **Close** | `Closed` | Employee, IT-Service-Desk | `requested_by == user.employee \|\| has_role('IT-Service-Desk')` |


### Workflow: ITKnowledgeArticleReview

- **Target DocType**: `ITKnowledgeArticle`
- **Initial State**: `Draft`
- **State Field**: `workflow_state` (tracked via `docStatus`)

#### States

| State Name | Document Status | Badge Tone | Description |
|---|---|---|---|
| `Draft` | Draft (0) | `neutral` | Initial editable state |
| `Review` | Draft (0) | `pending` | Review state |
| `Published` | Submitted (1) | `positive` | Published state |
| `Retired` | Cancelled (2) | `negative` | Retired state |


#### Transitions & Actions

| Current State | Action Button | Target State | Allowed Roles | Guard Condition |
|---|---|---|---|---|
| `Draft` | **Submit for review** | `Review` | IT-Service-Desk, IT-Problem-Manager, IT-Knowledge-Manager | None |
| `Draft` | **Publish** | `Published` | IT-Knowledge-Manager | None |
| `Review` | **Return to author** | `Draft` | IT-Knowledge-Manager | None |
| `Review` | **Publish** | `Published` | IT-Knowledge-Manager | None |
| `Published` | **Retire** | `Retired` | IT-Knowledge-Manager | None |


### Workflow: ITProblemLifecycle

- **Target DocType**: `ITProblem`
- **Initial State**: `New`
- **State Field**: `workflow_state` (tracked via `docStatus`)

#### States

| State Name | Document Status | Badge Tone | Description |
|---|---|---|---|
| `New` | Draft (0) | `neutral` | Initial editable state |
| `Assess` | Draft (0) | `pending` | Assess state |
| `Root Cause Analysis` | Draft (0) | `pending` | Root Cause Analysis state |
| `Fix in Progress` | Draft (0) | `pending` | Fix in Progress state |
| `Resolved` | Draft (0) | `positive` | Resolved state |
| `Closed` | Submitted (1) | `positive` | Closed state |
| `Cancelled` | Cancelled (2) | `negative` | Cancelled state |


#### Transitions & Actions

| Current State | Action Button | Target State | Allowed Roles | Guard Condition |
|---|---|---|---|---|
| `New` | **Assess** | `Assess` | IT-Problem-Manager, IT-Service-Desk | None |
| `New` | **Cancel** | `Cancelled` | IT-Problem-Manager | None |
| `Assess` | **Confirm problem** | `Root Cause Analysis` | IT-Problem-Manager | None |
| `Assess` | **Cancel** | `Cancelled` | IT-Problem-Manager | None |
| `Root Cause Analysis` | **Root cause found** | `Fix in Progress` | IT-Problem-Manager | `!empty(root_cause)` |
| `Fix in Progress` | **Mark resolved** | `Resolved` | IT-Problem-Manager | `!empty(fix_notes)` |
| `Resolved` | **Reopen** | `Fix in Progress` | IT-Problem-Manager | None |
| `Resolved` | **Close** | `Closed` | IT-Problem-Manager | None |


### Workflow: ITServiceRequestApproval

- **Target DocType**: `ITServiceRequest`
- **Initial State**: `Draft`
- **State Field**: `workflow_state` (tracked via `docStatus`)

#### States

| State Name | Document Status | Badge Tone | Description |
|---|---|---|---|
| `Draft` | Draft (0) | `neutral` | Initial editable state |
| `Pending Approval` | Draft (0) | `pending` | Pending Approval state |
| `In Fulfillment` | Draft (0) | `pending` | In Fulfillment state |
| `Fulfilled` | Submitted (1) | `positive` | Fulfilled state |
| `Rejected` | Cancelled (2) | `negative` | Rejected state |
| `Cancelled` | Cancelled (2) | `negative` | Cancelled state |


#### Transitions & Actions

| Current State | Action Button | Target State | Allowed Roles | Guard Condition |
|---|---|---|---|---|
| `Draft` | **Submit for approval** | `Pending Approval` | Employee, IT-Service-Desk | `requires_approval && (requested_by == user.employee \|\| requested_for == user.employee \|\| has_role('IT-Service-Desk'))` |
| `Draft` | **Submit** | `In Fulfillment` | Employee, IT-Service-Desk | `!requires_approval && (requested_by == user.employee \|\| requested_for == user.employee \|\| has_role('IT-Service-Desk'))` |
| `Pending Approval` | **Approve** | `In Fulfillment` | Employee | `approver == user.employee && requested_for != user.employee` |
| `Pending Approval` | **Reject** | `Rejected` | Employee | `approver == user.employee && requested_for != user.employee` |
| `Pending Approval` | **Approve (no line manager)** | `In Fulfillment` | IT-Admin | `empty(approver) && requested_for != user.employee` |
| `Pending Approval` | **Withdraw** | `Cancelled` | Employee | `requested_by == user.employee` |
| `In Fulfillment` | **Mark fulfilled** | `Fulfilled` | IT-Service-Desk, IT-Asset-Manager | `!empty(fulfillment_notes)` |
| `In Fulfillment` | **Cancel** | `Cancelled` | IT-Service-Desk | None |

### Workflow: CaseLifecycle

- **Target DocType**: `Case`
- **Initial State**: `New`
- **State Field**: `workflow_state` (tracked via `docStatus`)

#### States

| State Name | Document Status | Badge Tone | Description |
|---|---|---|---|
| `New` | Draft (0) | `neutral` | New state |
| `In Progress` | Draft (0) | `pending` | In Progress state |
| `Awaiting Requester` | Draft (0) | `pending` | Awaiting Requester state |
| `Escalated` | Draft (0) | `negative` | Escalated state |
| `Pending Approval` | Draft (0) | `pending` | Pending Approval state |
| `Resolved` | Draft (0) | `positive` | Resolved state |
| `Closed` | Submitted (1) | `positive` | Closed state |
| `Cancelled` | Cancelled (2) | `negative` | Cancelled state |


#### Transitions & Actions

| Current State | Action Button | Target State | Allowed Roles | Guard Condition |
|---|---|---|---|---|
| `New` | **Accept** | `In Progress` | Case-Agent, Case-Supervisor | `!empty(team)` |
| `New` | **Cancel** | `Cancelled` | Case-Agent, Case-Supervisor, Employee | `employee == user.employee || has_role('Case-Agent') || has_role('Case-Supervisor')` |
| `In Progress` | **Wait for requester** | `Awaiting Requester` | Case-Agent, Case-Supervisor | None |
| `Awaiting Requester` | **Requester replied** | `In Progress` | Case-Agent, Case-Supervisor, Employee | `employee == user.employee || has_role('Case-Agent') || has_role('Case-Supervisor')` |
| `In Progress` | **Escalate** | `Escalated` | Case-Agent, Case-Supervisor | None |
| `Awaiting Requester` | **Escalate** | `Escalated` | Case-Agent, Case-Supervisor | None |
| `Escalated` | **Return to agent** | `In Progress` | Case-Supervisor | `!empty(assigned_to)` |
| `In Progress` | **Resolve** | `Resolved` | Case-Agent, Case-Supervisor | `!requires_approval && !empty(resolution_type) && !empty(resolution_summary)` |
| `Escalated` | **Resolve** | `Resolved` | Case-Supervisor | `!requires_approval && !empty(resolution_type) && !empty(resolution_summary)` |
| `In Progress` | **Propose resolution** | `Pending Approval` | Case-Agent, Case-Supervisor | `requires_approval && !empty(resolution_type) && !empty(resolution_summary)` |
| `Escalated` | **Propose resolution** | `Pending Approval` | Case-Supervisor | `requires_approval && !empty(resolution_type) && !empty(resolution_summary)` |
| `Pending Approval` | **Approve resolution** | `Resolved` | Case-Supervisor | `assigned_to != user.employee` |
| `Pending Approval` | **Reject resolution** | `In Progress` | Case-Supervisor | None |
| `Resolved` | **Close** | `Closed` | Case-Agent, Case-Supervisor, Employee | `employee == user.employee || has_role('Case-Agent') || has_role('Case-Supervisor')` |
| `Resolved` | **Reopen** | `In Progress` | Case-Agent, Case-Supervisor, Employee | `employee == user.employee || has_role('Case-Agent') || has_role('Case-Supervisor')` |
| `In Progress` | **Cancel** | `Cancelled` | Case-Supervisor | None |
| `Awaiting Requester` | **Cancel** | `Cancelled` | Case-Supervisor | None |
| `Escalated` | **Cancel** | `Cancelled` | Case-Supervisor | None |
| `Pending Approval` | **Cancel** | `Cancelled` | Case-Supervisor | None |
