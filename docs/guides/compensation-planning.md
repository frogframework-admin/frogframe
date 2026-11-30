# Compensation Planning (Merit and Bonus Cycles)

Annual compensation cycles for merit salary increases and bonuses. HR-Comben sets up the cycle and budget parameters. Managers complete compensation worksheets for their direct reports. HR approves the worksheets, and salary increases are applied in bulk to Salary Assignments.

## Workflow

| Step | Owner | Result |
|---|---|---|
| 1. Create **Compensation Cycle** | HR-Comben | Company, appraisal cycle (source of performance ratings), effective date, hire cutoff date, budgets, merit guideline matrix, and bonus rules. Status: Draft. |
| 2. **Generate worksheets** | HR-Comben | One worksheet per manager (`reports_to`). Cycle status transitions to Planning and managers receive notifications. |
| 3. Complete worksheet | Manager | Manager inputs merit %, bonus, and justification per employee. Budget totals and remaining amounts update immediately. |
| 4. **Submit to HR** | Manager | Blocked if worksheet exceeds budget or contains outside-guideline recommendations without justification. |
| 5. **Approve** or **Return to manager** | HR-Comben | Approvals exceeding budget require HR comments. Return requires explanatory feedback. |
| 6. **Apply salary changes** | HR-Comben | All worksheets must be Approved. New Salary Assignments are created for each employee effective on the cycle date, and cycle status becomes Applied. |

**Cancel cycle** is available while in Draft or Planning status.

## Eligibility

Active employees within the cycle's company who:

- were hired on or before "Eligible if hired on or before" (if specified),
- have a base salary component defined by **Base salary component** in Payroll Settings on an active Salary Assignment valid one day prior to the effective date,
- have an assigned manager (`reports_to`).

The Generate result message reports the count and reasons for any skipped employees. Generation can be rerun to add newly eligible employees to their manager's worksheet while that worksheet remains in Draft status.

## Calculations

- **Compa-ratio** = current base salary ÷ grade midpoint (Grade › Pay ranges row for the company, valid on the effective date). Bands: Below 0.90; 0.90–1.10; Above 1.10.
- **Merit guidelines**: matrix entry matching `(rating, compa band)`. If not found, falls back to `(rating, Any)`. If still not found, guideline defaults to 0–0–0. Ratings are sourced from completed Appraisals in the linked appraisal cycle; employees without an appraisal are marked "Not rated".
- **Merit %** defaults initially to the guideline target percentage. Increase amount = base salary × merit %, rounded to the currency's rounding unit.
- **Bonus** is calculated as a percentage of annualized base salary (12 × monthly base) per rating, initialized to target percentages.
- **Outside guideline**: merit % below guideline minimum or above maximum, or bonus percentage above maximum. These entries require a justification text prior to worksheet submission.
- **Worksheet budget**: merit budget = team monthly base × merit budget %, and bonus budget = team annualized base × bonus budget %. Percentages are taken from **Budget per unit** rules for the manager's unit or nearest parent unit. If no specific unit rule exists, cycle-level defaults apply. Rounding tolerance is 1.0.

Guidelines and budgets recalculate whenever the worksheet is saved. Changes to cycle matrices dynamically propagate to all open worksheets.

## Data Governance and Permissions

- Worksheets are accessible only to the assigned manager, HR-Comben, HR-Payroll, and System Managers. Employees cannot view worksheets.
- Managers may only edit merit %, bonus amount, justification, and manager comments. Base salary, pay ranges, ratings, and roster remain locked as generated. Only HR can remove an employee from a worksheet.
- Worksheets can only be edited while the cycle is in Planning status. Once submitted, the worksheet cannot be edited by the manager unless returned by HR.
- Cycle status changes strictly through workflow actions. Applied or Cancelled cycles are locked.

## Applying Salary Changes

For every employee receiving a merit increase, the system generates a new Salary Assignment starting on the effective date. It clones the active assignment, updating the base salary component amount to the new base salary. Deductions, benefits, and statutory BPJS flags are preserved. The new Salary Assignment document name is referenced on the worksheet row.

- Already-applied worksheet lines are skipped, making the action idempotent and safe to retry if issues occur.
- If base salary changed after worksheet creation (e.g., via Job Change), the row is skipped and reported.
- The cycle transitions to Applied only when all worksheet rows succeed.

## Reports

- **Compensation Budget by Unit** (`erp-compensation-budget`): budget, planned, remaining, and utilization percentage for merit and bonus per worksheet and unit, including count of outside-guideline recommendations. Unit filters include sub-units.
- **Compensation Awards** (`erp-compensation-awards`): previous and new base salaries, merit %, bonus amounts, and created Salary Assignments per employee across approved worksheets. Used by Payroll for bonus disbursements.

## Navigation Menus

Under Payroll: **Compensation Cycle** (HR-Comben) and **Compensation Worksheet** (Managers & HR).

## Current Version Limitations

- Bonuses are not yet automatically fed into a payroll run; use the Compensation Awards report.
- In-worksheet promotions and grade adjustments are not yet supported; use Job Change.
- Multi-tier rollup worksheets (e.g. higher-level managers approving sub-trees) are not yet implemented; approvals go directly to HR-Comben.
- Automated compensation statement letters (PDFs) for employees are not yet bundled.
- Single-currency model per company code. Multi-currency conversions within a worksheet are not supported.
