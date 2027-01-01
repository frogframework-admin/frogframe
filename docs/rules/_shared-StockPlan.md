<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama StockPlan

Dipakai oleh: DeliveryNote, GoodsReceipt, LandedCostVoucher, ProductionEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseReturn, SalesCreditNote, SalesInvoice, SalesReturn, StockEntry, StockReconciliation.

Valuation planner for a document being submitted: checks sufficient stock, batches, serial numbers, storage locations, reservations and backdating, and computes the moving-average outgoing value. Finish with Finish, which also adds the stock guard.

## Validasi (dokumen ditolak)

- `{path}`: "Stock is closed up to {D.Iso(closed)}; use a later date" — terjadi bila `_closed is { } closed && _date <= closed` (StockPlan, StockHooks.cs:310)
- `{path}`: "{item} in {wh} already has stock movements on {D.Iso(b.LastDate)}; stock postings before that date are not allowed" — terjadi bila `!(b.LastDate <= _date)` (StockPlan, StockHooks.cs:315)
- `{path}`: "Only {b.Qty} of {item} available in {wh}" — terjadi bila `qty > b.Qty && !_allowNegative` (StockPlan, StockHooks.cs:373)
- `{path}`: "Only {Math.Max(0, b.Qty - reserved)} of {item} free in {wh}; {reserved} reserved for other sales orders" — terjadi bila `reserved > 0 && qty > b.Qty - reserved && !_allowNegative` (StockPlan, StockHooks.cs:377)
