<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama Procure

Dipakai oleh: Batch, BillOfMaterials, BlanketOrder, DeliveryNote, DemandForecast, GoodsReceipt, LandedCostVoucher, PackingSlip, PickList, ProductionEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseOrder, PurchaseOrderClosure, PurchaseRequest, PurchaseReturn, QualityInspection, ReplenishmentPlan, SalesCreditNote, SalesInvoice, SalesOrder, SalesReturn, SerialNumber, StockClosing, StockEntry, StockReconciliation, StockReservation, SupplierScorecard, SupplyChainSettings, TDoc, WorkOrder.

## Validasi (dokumen ditolak)

- `items`: "More than requested on {pr.Name}. {string.Join("; ", over)}" — terjadi bila `!(over.Count == 0) && ((await Scm.SettingsAsync(m, ct)).Str("over_order_action") ?? "Stop") == "Stop"` (Procure, ProcurementHooks.cs:90)

## Peringatan

- "More than requested on {pr.Name}. {string.Join("; ", over)}" — terjadi bila `!(over.Count == 0) && !(((await Scm.SettingsAsync(m, ct)).Str("over_order_action") ?? "Stop") == "Stop")` (Procure, ProcurementHooks.cs:91)
