<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama Posting

Dipakai oleh: AssetDisposal, CommissionStatement, DeferredRecognitionRun, DeliveryNote, DepreciationRun, EmployeeAdvance, ExpenseClaim, GoodsReceipt, JournalEntry, LandedCostVoucher, PaymentEntry, PaymentReconciliation, PayrollRun, PeriodClosingVoucher, ProductionEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseReturn, SalesCreditNote, SalesInvoice, SalesReturn, StockEntry, StockReconciliation.

Ledger line builder in functional currency. Merges lines with the same key, drops zeroes, and balances rounding/exchange-rate differences to the specified account. Dimensions: cost center is passed as LedgerLine.Department until LedgerLine supports generic dimensions.

## Validasi (dokumen ditolak)

- `name`: "Entry is out of balance by {diff} (exceeds the {what} tolerance of {tolerance})" — terjadi bila `!(diff == 0) && Math.Abs(diff) > tolerance` (Posting, Common.cs:325)
- `company`: "There is a {what} difference of {diff}; set the {what} account on the Company" — terjadi bila `!(diff == 0) && account is null` (Posting, Common.cs:327)
- `name`: "A posting needs at least 2 lines" — terjadi bila `_lines.Count < 2` (Posting, Common.cs:335)
