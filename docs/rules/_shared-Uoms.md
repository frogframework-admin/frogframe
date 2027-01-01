<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama Uoms

Dipakai oleh: Batch, BillOfMaterials, BlanketOrder, DeliveryNote, DemandForecast, GoodsReceipt, LandedCostVoucher, Lead, Opportunity, PackingSlip, PickList, ProductionEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseOrder, PurchaseOrderClosure, PurchaseRequest, PurchaseReturn, QualityInspection, Quotation, ReplenishmentPlan, RequestForQuotation, SalesCreditNote, SalesInvoice, SalesOrder, SalesReturn, SerialNumber, StockClosing, StockEntry, StockReconciliation, StockReservation, SupplierQuotation, SupplierScorecard, SupplyChainSettings, TDoc, WorkOrder.

Quantities in other units of measure: sets conversion_factor and stock_qty on a line from the item's UOM table.

## Validasi (dokumen ditolak)

- `{path}.uom`: "{item.Name} has no conversion from {uom} to {item.Data.Str("uom")}; add it under 'Other units of measure' on the item" — terjadi bila `item.Data.Bool("is_stock_item")` (Uoms, StockHooks.cs:240)
- `{path}.{qtyField}`: "{unit} must be a whole number" — terjadi bila `qty != Math.Truncate(qty) && (await m.GetAsync("UOM", unit, ct))?.Data.Bool("must_be_whole_number") == true` (Uoms, StockHooks.cs:248)
