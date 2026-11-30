# ERP Test Scenarios (Tenant `acme`, January–February 2026)

This document guides comprehensive testing using the Phase 1–8 seed dataset. All seeded transactional documents are initially in **Draft** status: general ledger, stock ledger, and open items are created as documents are submitted and approved in the application. The "Expected Results" figures are computed by `python3 tools/scenario_expected.py` from the seed files. Rerun that script whenever seed data is modified; the script will fail (exit code 1) if fixed numbers in Phase 8 no longer match.

## 1. Preparation

1. Load seed files sequentially into an empty database (post-migration):
   ```bash
   for n in 1 2 3 4 5 6 7 8; do psql "$ERP_DB" -v ON_ERROR_STOP=1 -f deploy/sql/seed-phase-$n.sql; done
   ```
   Phases 6–8 also increment sequence numbers (`frogframe_series`) so that newly generated documents do not collide with seed names.
2. Verify settings once (pre-populated by seed, no need to resave):
   - **Payroll Settings**: PTKP / TER / Article 17 tables, *Basic Salary* / *Overtime* components, accounts 6100/6110/2130/2150/2140/2141.
   - **Stock Settings**: default warehouse *Gudang Utama Cikarang*, accounts 1131/5100/5200, GRNI account 2170.
   - **Finance Settings**: default VAT `PPN-12` / `PPN-MASUKAN-12`, credit limit action = *Warn*, 3-way match = *Warn*.
3. All scenario dates fall in January–February 2026 and the 2026 accounting period is open. When creating new documents (Payment Entry for advance/commission, Job Offer), **enter posting dates according to the scenario**; default date is today.
4. Execute inventory transactions in **strict chronological order** (STE-1 → SINV-1 → GRN-1 → SINV-2 → STE-2 → SCN-1 → SOP-1). Moving average valuation rejects back-dated transactions dated prior to existing stock entries.

### Demo User Accounts (Password: `FrogFrame#2026`)

| User | Employee | Roles | Manager (Approver) |
|---|---|---|---|
| `admin` | – | System Manager | – |
| `it01` | EMP-0001 Ahmad Fadilah | Employee | it02 |
| `it02` | EMP-0003 Budi Santoso | Employee, Manager | hr02 |
| `marketing01` | EMP-0002 Citra Dewi | Employee, Sales | marketing02 |
| `marketing02` | EMP-0004 Dian Pratama | Employee, Manager, Sales | hr02 |
| `finance01` | EMP-0005 Eko Prasetyo | Employee, Finance | hr02 |
| `purchasing01` | EMP-0006 Fajar Hidayat | Employee, Purchasing | hr02 |
| `warehouse01` | EMP-0010 Indra Kusuma | Employee, Stock | hr02 |
| `hr01` | EMP-0009 Hendra Gunawan | Employee, HR | hr02 |
| `hr02` | EMP-0008 Gita Pertiwi | Employee, HR, Manager, Payroll | – |

### Seed Phases

| Phase | Description |
|---|---|
| 1 | Currencies, UOMs, banks, shifts, 2026 holiday calendar, Payroll Settings (tax tables + GL accounts & components) |
| 2 | Chart of accounts (including 1123 employee advances, 1124 employee receivables, 2152 WHT 23, 2170 GRNI, 2180 commission payable, 6410–6600, 8110, group 8500), cost centers, fiscal years |
| 3 | Companies ACME & GLOBEX |
| 4 | Organization units, positions, 9 employees (PTKP, tax/national IDs, cost centers, approvers, bank details), customers & vendors, warehouses, items, tax codes |
| 5 | Price lists, salary components & assignments for 9 employees, Global/Accounting/Stock/CRM/HR Settings |
| 6 | Core transaction workflows (draft): opening balances, opening stock, quotes → sales orders → invoices → payments, purchase requests → purchase orders → goods receipts → vendor bills → payments, attendance, leave requests |
| 7 | Payment terms, lead sources, lost reasons, territories, campaigns, commission plans, locations, grades, appraisal cycles, claim types, asset categories, exchange rates, projects, Finance Settings, 2026 leave allocations (submitted), employment contracts (submitted), vacant position POS-000011 |
| 8 | Advanced scenario transactions (draft): budgets, journals, invoices & returns, WHT 23, transfers & physical inventory counts, cash advances & claims, overtime, payroll runs, payment runs, commissions, fixed assets & depreciation, bank statements, CRM pipelines, recruitment, appraisals, training |

## 2. Test Scenarios

Format for each step: **User** → Action → Expected Result. "Dr/Cr" = general ledger posting lines (verify via *Trial Balance* report or document ledger tab).

### A. Opening Balances

| # | User | Action | Expected Result |
|---|---|---|---|
| A1 | finance01 | Open **JV-2026-000001** (Opening Balance), Submit | Dr 1111 50,000,000; Dr 1112 500,000,000; Dr 1121 75,000,000 (CUST-000001); Dr 1124 3,000,000 (EMP-0010); Dr 1210 30,000,000 / Cr 1211 7,500,000; Cr 2110 150,000,000 (SUPP-000001); Cr 3100 400,000,000; Cr 3200 100,500,000. Balanced total: 658,000,000 |
| A2 | warehouse01 | **STE-2026-000001** (Material Receipt), Submit | Main Warehouse stock: laptops 5 @18,000,000, monitors 5 @4,800,000, cables 8 @1,375,000. Dr 1131 / Cr 3200 125,000,000 |

Negative test: Create a standard *Journal Entry* directly against account 1121 → rejected ("control account; use invoices/payments, or an Opening Entry journal").

### B. Sales (Order to Cash)

| # | User | Action | Expected Result |
|---|---|---|---|
| B1 | marketing01 | **QTN-2026-000001**: *Send to customer* → *Customer accepted* | Status: Accepted; Subtotal 58,000,000 + VAT 12% 6,960,000 = Total 64,960,000 |
| B2 | marketing01 | **SO-2026-000001**: Submit | Billing status: *Not billed* |
| B3 | finance01 | **SINV-2026-000001** (Update stock enabled): Submit | Dr 1121 64,960,000 / Cr 4100 58,000,000 / Cr 2151 6,960,000; COGS Dr 5100 / Cr 1131 45,600,000 (2×18M + 2×4.8M). SO transitions to *Fully billed* |
| B4 | finance01 | **PAY-2026-000001** (Receive, 2026-01-22): Submit | Dr 1112 / Cr 1121 64,960,000; SINV-1 becomes *Paid* |
| B5 | finance01 | **SINV-2026-000002** (BCA, 2026-01-26): Submit | Dr 1121 79,744,000 / Cr 4100 71,200,000 / Cr 2151 8,544,000; COGS 56,750,000 (3 laptops 54,000,000 + 2 cables 2,750,000) |
| B6 | finance01 | **SCN-2026-00001** (Return 1 laptop, 2026-01-29): Submit | Dr 4100 22,500,000, Dr 2151 2,700,000 / Cr 1121 25,200,000; 1 laptop unit returned @18,000,000 (originating invoice COGS): Dr 1131 / Cr 5100 18,000,000. Remaining balance on SINV-2 = 54,544,000 |
| B7 | finance01 | **SINV-2026-000003** (Astra, service 125,000,000): Submit | Warning notification: receivable 140,000,000 exceeds credit limit 100,000,000 (Action *Warn* → saves successfully). Dr 1121 140,000,000 / Cr 4200 125,000,000 / Cr 2151 15,000,000 |
| B8 | finance01 | **PAY-2026-000003** (2026-02-10, 54,544,000): Submit | SINV-2 becomes *Paid* |

Negative test: A second credit note returning 3 laptops on SINV-2 after B8 → rejected (invoice open item balance reversal).

### C. Procurement (Procure to Pay)

| # | User | Action | Expected Result |
|---|---|---|---|
| C1 | it01 | **PRQ-2026-00001**: *Submit for approval* | State: *Pending Approval* |
| C2 | it02 | PRQ-2026-00001: *Approve* | State: *Approved* (it01 cannot approve their own request) |
| C3 | purchasing01 | **PO-2026-000001**: Submit | PRQ becomes *Ordered*; PO *Not received / Not billed*; Total 35,000,000 + VAT 4,200,000 = 39,200,000 |
| C4 | warehouse01 | **GRN-2026-000001** (2026-01-24): Submit | 1 server unit received into Main Warehouse @35,000,000. Dr 1131 / Cr 2170 GRNI 35,000,000. PO *Fully received* |
| C5 | finance01 | **PINV-2026-000001**: Submit | Lines debited to 2170 (GRNI). Dr 2170 35,000,000, Dr 1151 4,200,000 / Cr 2110 39,200,000 (SUPP-000001). 3-way match passes. PO *Fully billed* |
| C6 | finance01 | **PAY-2026-000002** (2026-01-28): Submit | Dr 2110 / Cr 1112 39,200,000; PINV-1 becomes *Paid* |
| C7 | finance01 | **PINV-2026-000002** (JNE, freight services + WHT 23): Submit | Dr 6420 2,500,000, Dr 1151 300,000 / Cr 2110 2,750,000 (SUPP-000003), Cr 2152 50,000 (WHT 23 2%) |

Negative test: Second vendor bill with **Bill no** `INV-MDE-2026-00451` for Metrodata → rejected (bill number unique per supplier). Invoice for PO-1 with *Update stock* enabled → rejected (already received via Goods Receipt).

### D. Inventory Management

| # | User | Action | Expected Result |
|---|---|---|---|
| D1 | warehouse01 | **STE-2026-000002** (Transfer server to Transit Warehouse, 2026-01-27): Submit | Server moves to Jakarta Transit Warehouse @35,000,000. Same GL account → zero net journal entry |
| D2 | warehouse01 | **SOP-2026-00001** (Physical count 2026-01-31): Save | Cables: system 6 boxes (8,250,000) → counted 5 → discrepancy −1 unit / −1,375,000; Monitors: system 3 = counted 3 (discrepancy 0) |
| D3 | warehouse01 | SOP-2026-00001: Submit | Dr 5200 / Cr 1131 1,375,000 |

*Stock Balance* report as of 2026-01-31: Main Warehouse — laptop 1 (18,000,000), monitor 3 (14,400,000), cables 5 (6,875,000); Transit Warehouse — server 1 (35,000,000). Total 74,275,000 matching GL account 1131 balance.

Negative test: Stock Entry *Material Issue* 10 laptops from Main Warehouse → rejected (only 1 in stock). Stock entry back-dated prior to 2026-01-31 after D3 → rejected (back-dated inventory entry).

### E. Cash Advances, Expense Claims & Budgets

| # | User | Action | Expected Result |
|---|---|---|---|
| E1 | finance01 | **BUD-2026-00001** (IT, YTD, Warn) and **BUD-2026-00002** (Sales, annual, Stop): Submit | Budgets become active |
| E2 | marketing01 | **ADV-2026-00001** (3,000,000): *Submit for approval* | State: *Pending Manager* |
| E3 | marketing02 | ADV-2026-00001: *Approve* | State: *Pending Finance* |
| E4 | finance01 | ADV-2026-00001: *Approve* | State: *Approved*. Dr 1123 / Cr 2110 3,000,000 (EMP-0002) |
| E5 | finance01 | **New Payment Entry**: Pay, Employee EMP-0002, bank BCA-OPS-01, date **2026-01-09**, reference EmployeeAdvance ADV-2026-00001 3,000,000 → Submit | Dr 2110 / Cr 1112 3,000,000. ADV status becomes *Paid* |
| E6 | marketing01 | **EXP-2026-000001**: attach receipts to each line, *Submit for approval*; marketing02 *Approve*; finance01 *Verify* | Dr 6400 3,900,000 (CC-200) / Cr 2110 900,000 (EMP-0002) / Cr 1123 3,000,000. ADV becomes *Completed* |
| E7 | it01 → it02 → finance01 | **EXP-2026-000002** (attach receipts for business travel) through *Verify* | Budget advisory warning: BUD-2026-00001 for 6400/CC-400 exceeded (actual 0 + 3,000,000 > YTD January budget 1,000,000) → approved despite warning. Dr 6400 3,000,000, Dr 6420 250,000 / Cr 2110 3,250,000 (EMP-0001) |
| E8 | marketing01 → marketing02 → finance01 | **EXP-2026-000003** (entertainment 2,500,000) through *Verify* | **Rejected** on Verify: BUD-2026-00002 for 6410/CC-200 exceeded (2,500,000 > 2,000,000, Stop action). Finance then performs *Reject* |

Negative test: *Submit for approval* on EXP-2026-000001 without attachments → rejected ("Perjalanan Dinas requires a receipt"). Claim line item *Transportasi Lokal* 1,500,000 → exceeds 1,000,000 per-line limit. Manager approving own claim → transition not available.

### F. Leaves & Overtime

| # | User | Action | Expected Result |
|---|---|---|---|
| F1 | it01 | **LV-2026-000001** (Annual Leave Jan 19–20): *Submit for approval* | Total 2 working days, balance before: 12 (allocation LAL-2026-000001) |
| F2 | it02 | LV-2026-000001: *Approve* | *Leave Balance* report for EMP-0001: Annual Leave allocated 12, taken 2, remaining 10 |
| F3 | warehouse01 | **OT-2026-000001** (2026-01-22, working day, 3 hours): *Submit for approval* | Paid hours: 5.5 (1 × 1.5 + 2 × 2), period: 2026-01 |
| F4 | hr02 | OT-2026-000001: *Approve* | State: *Approved* |

Negative test: Annual leave for 15 consecutive days → rejected (max 12 consecutive days / insufficient balance). Leave overlapping with LV-1 → rejected. Working day overtime exceeding 4 hours → rejected (statutory daily limit).

### G. Payroll January 2026

Prerequisite: F4 (overtime approved) completed prior to payslip generation.

| # | User | Action | Expected Result |
|---|---|---|---|
| G1 | hr02 | **PR-2026-00001**: *Create payslips* | 9 draft payslips created |
| G2 | hr02 | Verify payslips (table below), then *Submit payslips* | 9 submitted payslips |
| G3 | hr02 | PR-2026-00001: Submit | Total gross 107,770,231; employer benefits 8,414,778; PPh 21 5,508,352; net pay 98,429,290. Journal entry detailed below |

| Employee | PTKP / TER | Gross Salary | BPJS Base | Taxable Gross | TER Rate | PPh 21 | Employee BPJS | Employer Benefits | Other Deductions | **Net Pay** |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| EMP-0001 Ahmad | TK/0 / A | 8,500,000 | 6,500,000 | 8,795,100 | 1.75% | 153,914 | 260,000 | 665,600 | 0 | **8,086,086** |
| EMP-0002 Citra | TK/0 / A | 7,500,000 | 6,000,000 | 7,772,400 | 1.5% | 116,586 | 240,000 | 614,400 | 0 | **7,143,414** |
| EMP-0003 Budi | K/2 / B | 18,000,000 | 16,000,000 | 18,566,400 | 8% | 1,485,312 | 550,863 | 1,380,126 | 0 | **15,963,825** |
| EMP-0004 Dian | K/3 / C | 20,000,000 | 18,000,000 | 20,577,200 | 8% | 1,646,176 | 590,863 | 1,464,926 | 0 | **17,762,961** |
| EMP-0005 Eko | K/1 / B | 9,000,000 | 7,000,000 | 9,317,800 | 1.5% | 139,767 | 280,000 | 716,800 | 0 | **8,580,233** |
| EMP-0006 Fajar | K/0 / A | 8,000,000 | 6,500,000 | 8,295,100 | 1.5% | 124,426 | 260,000 | 665,600 | 0 | **7,615,574** |
| EMP-0008 Gita | TK/0 / A | 19,000,000 | 17,000,000 | 19,571,800 | 8% | 1,565,744 | 570,863 | 1,422,526 | 0 | **16,863,393** |
| EMP-0009 Hendra | TK/1 / A | 7,500,000 | 6,000,000 | 7,772,400 | 1.5% | 116,586 | 240,000 | 614,400 | 0 | **7,143,414** |
| EMP-0010 Indra | K/2 / B | 10,270,231 | 8,500,000 | 10,656,131 | 1.5% | 159,841 | 340,000 | 870,400 | 500,000 | **9,270,390** |

Calculation Notes:
- BPJS Base = components flagged *BPJS base* (Basic Salary + Position Allowance). Pension (JP) capped at 11,086,300; Healthcare (BPJS Kesehatan) capped at 12,000,000. Employees exceeding the caps (EMP-0003, 0004, 0008) pay JP 110,863 and Healthcare 120,000.
- Taxable Gross = taxable income + JKK 0.24% + JKM 0.30% + employer healthcare 4%. PPh 21 = taxable gross × TER rate (rounded down).
- EMP-0010 Overtime: monthly base 8,500,000 ÷ 173 = 49,132.95/hr × 5.5 hours = **270,231** (*Overtime Pay* line item).
- EMP-0010 loan installment deduction of 500,000 (*Employee Loan Deduction*, account 1124).

PR-2026-00001 Journal Entry (2026-01-28):

| Account | Debit | Credit |
|---|---:|---:|
| 6100 Salary Expenses (CC-110 10,270,231; CC-200 27,500,000; CC-300 43,500,000; CC-400 26,500,000) | 107,770,231 | |
| 6110 Employer Social Security Expenses (per cost center) | 8,414,778 | |
| 2130 Salary Payable (per employee, = net pay) | | 98,429,290 |
| 2150 PPh 21 Withholding Tax Payable | | 5,508,352 |
| 2140 BPJS Ketenagakerjaan Payable (JHT + JP + JKK + JKM, employee & employer) | | 7,922,367 |
| 2141 BPJS Kesehatan Payable | | 3,825,000 |
| 1124 Employee Receivables (EMP-0010 loan recovery) | | 500,000 |
| **Total** | **116,185,009** | **116,185,009** |

Negative test: Submitting Payroll Run before all payslips are submitted → rejected. Second Payroll Run for 2026-01 → rejected (duplicate period). Editing January attendance for EMP-0001 after payslip submission → rejected (locked period).

### H. Payment Run

| # | User | Action | Expected Result |
|---|---|---|---|
| H1 | finance01 | **PRUN-2026-00001** (2026-01-30, due through 2026-02-28): *Get open items* | 12 lines: 9 salaries (PayrollRun), EXP-2026-000001 900,000, EXP-2026-000002 3,250,000, PINV-2026-000002 2,750,000; recipient accounts populated from master data. Total: 105,329,290 |
| H2 | finance01 | Submit | 10 Payment Entries (one per party) generated and submitted automatically. E.g. Citra 8,043,414 (salary 7,143,414 + claim 900,000), Ahmad 11,336,086 (8,086,086 + 3,250,000), JNE 2,750,000. Balance of 2130 and open claim/vendor payables become 0 |

The *Bank Transfer List* report reflects the completed disbursements for this run.

### I. Fixed Assets

| # | User | Action | Expected Result |
|---|---|---|---|
| I1 | finance01 | **AST-2026-00001** (existing asset, 30,000,000, opening accumulated depreciation 7,500,000): Save | Schedule generated: 36 months × 625,000 starting 2026-01-31 (remaining life 48 − 12 months) |
| I2 | finance01 | Submit | Status: *Active*, no journal entry generated (asset cost established in opening balance) |
| I3 | finance01 | **DEP-2026-00001** (Period 2026-01): Save → Submit | AST-2026-00001 schedule line 625,000 posted. Dr 6300 (CC-400) / Cr 1211 625,000 |

Negative test: Cancel AST-2026-00001 after I3 → rejected (depreciation already posted). Second Depreciation Run for 2026-01 → no due lines found.

### J. Sales Commissions

| # | User | Action | Expected Result |
|---|---|---|---|
| J1 | finance01 | **CMS-2026-00001** (Citra, 2026-01): Save | Base calculations: SINV-1 58,000,000 → 1,160,000; SINV-2 71,200,000 → 1,424,000; SCN-1 −22,500,000 → −450,000. Net base 106,700,000 × 2% = **2,134,000** |
| J2 | finance01 | Submit | Dr 6500 (CC-200) / Cr 2180 2,134,000 (EMP-0002) |
| J3 | finance01 | New Payment Entry: Pay, Employee EMP-0002, date 2026-02-13, reference CommissionStatement CMS-2026-00001 2,134,000 | Dr 2180 / Cr 1112 2,134,000 |

### K. Banking & Tax Remittance

| # | User | Action | Expected Result |
|---|---|---|---|
| K1 | finance01 | **JV-2026-000002** (bank fee 25,000): Submit | Dr 8400 (CC-300) / Cr 1112 25,000 |
| K2 | finance01 | **BST-2026-00001** (BCA January bank statement): Submit | Opening balance 500,000,000, credits 64,960,000, debits 147,554,290, closing balance **417,405,710** = account 1112 ledger balance as of 2026-01-31 |
| K3 | finance01 | New Bank Reconciliation (BCA-OPS-01, January): match 14 transactions against PE/JV | All lines *Matched*, difference: 0 |
| K4 | finance01 | **JV-2026-000003** (2026-02-10, BPJS & statutory tax settlement): Submit | Dr 2140 7,922,367, Dr 2141 3,825,000, Dr 2150 5,508,352, Dr 2152 50,000 / Cr 1112 17,305,719. Accounts 2140/2141/2150/2152 clear to zero |

### L. CRM

| # | User | Action | Expected Result |
|---|---|---|---|
| L1 | marketing01 | **LEAD-2026-000001** (Qualified): *Convert to customer* | Customer, Contact & Opportunity generated (CRM Settings: *create opportunity on convert*); Lead becomes *Converted* |
| L2 | marketing01 | **LEAD-2026-000002**: status *Unqualified* without reason → Save | Rejected (reason required). Providing *No budget* → saves successfully |
| L3 | marketing01 | **OPP-2026-000001**: change stage to *Negotiation*, then *Closed Lost* without reason | Probability updates with stage (50% → 80%); Closed Lost strictly requires *Lost reason* |
| L4 | marketing01 | **ACT-2026-000001**: status *Completed* without outcome → Save | Rejected (outcome required) |
| L5 | marketing02 | **CON-2026-00001** (Telkom maintenance contract): Submit | Contract becomes Active starting 2026-02-01 |
| L6 | marketing02 | *Sales Pipeline* report | OPP-2026-000001 at 290,000,000 at its current stage; campaign CMP-2026-0001 |

### M. Talent Management (Recruitment, Performance, Training)

| # | User | Action | Expected Result |
|---|---|---|---|
| M1 | hr01 | **REQ-2026-00001** (Sales Staff, POS-000011): Submit | Requisition transitions to *Open* |
| M2 | hr01 | **APP-2026-000001**: status *Interview*; **INT-2026-000001** outcome *Pass* + feedback | Interview outcome Pass without feedback text → rejected |
| M3 | hr01 | New Job Offer for APP-2026-000001: basic salary 7,000,000, start date 2026-03-02, position POS-000011, grade G2, employee number `EMP-0011` → *Send to candidate* → *Candidate accepted* → *Create employee* | Employee EMP-0011 created (applicant data + offer position), Salary Assignment *Basic Salary* 7,000,000 effective 2026-03-02, applicant becomes *Hired*. Prior to March payroll, configure PTKP & cost center on EMP-0011 |
| M4 | it01 → it02 | **APR-2026-00001**: fill self score (1–5) → *Submit self review*; it02 fills manager scores → *Complete review* | Rating derived from weighted manager scores (40/30/30); *Complete review* requires all manager scores and cycle status *In progress* |
| M5 | hr01 | **TRN-2026-00001**: record attendance (Ahmad & Budi *Attended*, Indra *Absent*) → Submit | Attended count: 2 |

Negative test: APP-2026-000002 status *Rejected* without reason → rejected. *Create employee* for applicant missing gender/birthdate → fails with clear validation error.

### N. Final Financial Reports

Following steps A–K (January only; prior to K4, B8, J3), *Trial Balance* as of 2026-01-31:

| Account | Debit | Credit |
|---|---:|---:|
| 1111 Petty Cash | 50,000,000 | |
| 1112 Bank BCA Operational | 417,405,710 | |
| 1121 Accounts Receivable | 269,544,000 | |
| 1124 Employee Receivables | 2,500,000 | |
| 1131 Inventory | 74,275,000 | |
| 1151 Input VAT | 4,500,000 | |
| 1210 Office & IT Equipment | 30,000,000 | |
| 1211 Accumulated Depreciation | | 8,125,000 |
| 2110 Accounts Payable | | 150,000,000 |
| 2140 BPJS Ketenagakerjaan Payable | | 7,922,367 |
| 2141 BPJS Kesehatan Payable | | 3,825,000 |
| 2150 PPh 21 Payable | | 5,508,352 |
| 2151 Output VAT | | 27,804,000 |
| 2152 PPh 23 Payable | | 50,000 |
| 2180 Commission Payable | | 2,134,000 |
| 3100 Paid-up Capital | | 400,000,000 |
| 3200 Retained Earnings | | 225,500,000 |
| 4100 Product Sales Revenue | | 106,700,000 |
| 4200 Service Revenue | | 125,000,000 |
| 5100 Cost of Goods Sold (COGS) | 84,350,000 | |
| 5200 Stock Discrepancy Expense | 1,375,000 | |
| 6100 Salary Expenses | 107,770,231 | |
| 6110 Employer Social Security Expenses | 8,414,778 | |
| 6300 Depreciation Expense | 625,000 | |
| 6400 Business Travel Expenses | 6,900,000 | |
| 6420 Freight & Shipping Expenses | 2,750,000 | |
| 6500 Sales Commission Expenses | 2,134,000 | |
| 8400 Bank Administrative Fees | 25,000 | |
| **Total** | **1,062,568,719** | **1,062,568,719** |

- *Profit and Loss* for January 2026: Revenue 231,700,000 − COGS & inventory variance 85,725,000 − Operating expenses 128,619,009 = **Net Profit 17,355,991**.
- *Accounts Receivable Aging* as of Jan 31: CUST-000001 75,000,000 (opening balance), CUST-000002 54,544,000, CUST-000003 140,000,000. After B8 (Feb 10): CUST-000002 settled.
- *Accounts Payable Aging*: SUPP-000001 150,000,000 (opening balance); employee and freight payables clear to 0 after Payment Run.
- *Payroll Register* 2026-01 matches Table G; *VAT Register* for January: Output VAT 27,804,000 (net of return), Input VAT 4,500,000; *Withholding Tax Register*: WHT 23 JNE 50,000.
- *Budget vs Actual* 2026: CC-400 account 6400 actual 3,000,000 vs annual budget 12,000,000; CC-200 account 6500 actual 2,134,000 vs annual budget 30,000,000.
- Following steps K4, B8, J3: Account 1112 balance = 452,509,991; accounts 2140/2141/2150/2152/2180 = 0.

## 3. Troubleshooting Discrepancies

1. Run `python3 tools/check_seed.py` (seed data vs metadata and validation rules) and `python3 tools/scenario_expected.py` (scenario expected outputs).
2. Compare document posting lines against step-by-step voucher breakdowns generated by `scenario_expected.py`.
3. Ensure inventory steps strictly follow chronological order and that prerequisites (budgets, leave allocations, overtime approvals) are executed prior to dependent documents.
