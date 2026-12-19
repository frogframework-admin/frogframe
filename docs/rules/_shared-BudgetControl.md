<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama BudgetControl

Dipakai oleh: CommissionStatement, ExpenseClaim, JournalEntry, PayrollRun, PurchaseDebitNote, PurchaseInvoice, SalesCreditNote, SalesInvoice, StockEntry.

Budget control on expense posting: for each (account, cost center) increasing on the debit side, fiscal-year actuals (from the general ledger) + this posting are compared against the submitted budget (full year, or year-to-date = annual × elapsed months / 12). Warn = message, Stop = rejected. Called from purchase/sales invoice, journal entry, expense claim, and payroll postings.

## Validasi (dokumen ditolak)

- `name`: "Budget {b.Name} exceeded for {account}{(cc is null ? "" : $" / {cc}")}: actual {actual} + this {amount} = {actual + amount} > {(ytd ? "year-to-date budget" : "budget")} {limit}" — terjadi bila `!(row is null) && !(cc is not null && cc != dept) && !(actual + amount <= limit) && b.Data.Str("action_if_exceeded") == "Stop"` (BudgetControl, BudgetHooks.cs:50)

## Peringatan

- "Budget {b.Name} exceeded for {account}{(cc is null ? "" : $" / {cc}")}: actual {actual} + this {amount} = {actual + amount} > {(ytd ? "year-to-date budget" : "budget")} {limit}" — terjadi bila `!(row is null) && !(cc is not null && cc != dept) && !(actual + amount <= limit) && !(b.Data.Str("action_if_exceeded") == "Stop")` (BudgetControl, BudgetHooks.cs:51)
