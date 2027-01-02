<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama Periods

Dipakai oleh: AssetDisposal, CommissionStatement, DeferredRecognitionRun, DeliveryNote, DepreciationRun, EmployeeAdvance, ExpenseClaim, GoodsReceipt, JournalEntry, LandedCostVoucher, PaymentEntry, PaymentReconciliation, PayrollRun, PeriodClosingVoucher, ProductionEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseReturn, SalesCreditNote, SalesInvoice, SalesReturn, StockEntry, StockReconciliation.

## Validasi (dokumen ditolak)

- `{path}`: "No accounting period exists for {D.Iso(date)}" — terjadi bila `period is null` (Periods, Common.cs:276)
- `{path}`: "Period {period.Name} is closed" — terjadi bila `period.Data.Str("status") != "Open"` (Periods, Common.cs:277)
- `{path}`: "Period {period.Name} is locked for this transaction (subledger close)" — terjadi bila `lockField is not null && period.Data.Bool(lockField) && !user.IsAdmin` (Periods, Common.cs:279)
- `{path}`: "Books are frozen until {D.Iso(frozen)}" — terjadi bila `settings.Date("books_frozen_until") is { } frozen && date <= frozen && !user.IsAdmin` (Periods, Common.cs:283)
- `{path}`: "The posting date cannot be in the future (see Accounting Settings)" — terjadi bila `date > today && !(await m.SingleAsync("AccountingSettings", ct)).Bool("allow_future_posting")` (Periods, Common.cs:289)
