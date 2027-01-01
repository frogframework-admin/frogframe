# Complete Totals

Calculations must not silently use only part of the available data. Previously, some totals used fixed query limits and silently omitted the remaining records.

## What changed

| Area | Before | Now |
|---|---|---|
| Customer credit limits | 500 invoices per customer, one ledger request per invoice | One ledger query for all open invoices |
| Receivable and payable aging | 10,000 documents, one ledger request per document | Only open balances, calculated by the database |
| VAT and withholding reports | 10,000 documents across all years | The selected tax period only |
| Payroll register, annual PPh 21, bank transfer list, and budget vs. actual | 10,000 documents across all years | The selected period only |
| Bank reconciliation | 10,000 journals from all accounts | Uncleared movements for the selected bank account only |
| Sales commission | 10,000 invoices and 10,000 credit notes | The selected month; returns of earlier invoices still reduce commission |
| Payroll unpaid leave and absences | 500 leave requests and 5,000 attendance records per employee | The payroll period only |
| Weekly overtime and training budgets | 1,000 and 5,000 documents | The selected week and approved requests only |
| Orders, receipts, returns, production, stock, and planning | Limits ranging from 200 to 200,000 | All matching records, or an explicit error |

Other reports that calculate totals read up to 50,000 documents (previously 10,000).

## When a safety limit is reached

No partial total is shown. The user receives an error explaining that the data set is too large and, where applicable, should choose a shorter period. For stock histories exceeding 200,000 records per type, create a **Stock Closing**.

## What did not change

- Campaign lead and opportunity counts remain limited to 10,000.
- Scheduled HR and CRM jobs remain limited to 50,000 employees or documents.
- The Report Builder remains limited to 10,000 rows; its UI indicates when results are truncated.

## For developers

- Use `Masters.AllAsync` for totals and checks; it refuses to calculate from incomplete results. Use `QueryAsync` with `take` only when intentionally fetching a subset.
- Use `DocumentService.QueryAllForReportAsync` for reports with totals. Put the period in the query filters instead of filtering after retrieval.
- Use `ILedgerReader.GetOpenBalancesAsync` and `GetVoucherBalancesAsync` to retrieve per-voucher balances in one query. Do not query the ledger inside a loop.
