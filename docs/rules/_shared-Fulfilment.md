<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama Fulfilment

Dipakai oleh: Batch, BillOfMaterials, BlanketOrder, DeliveryNote, DemandForecast, GoodsReceipt, LandedCostVoucher, PackingSlip, PickList, ProductionEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseOrder, PurchaseOrderClosure, PurchaseRequest, PurchaseReturn, QualityInspection, ReplenishmentPlan, SalesCreditNote, SalesInvoice, SalesOrder, SalesReturn, SerialNumber, StockClosing, StockEntry, StockReconciliation, StockReservation, SupplierScorecard, SupplyChainSettings, TDoc, WorkOrder.

Quantities ordered, delivered and reserved per sales order. All in stock UOM.

## Validasi (dokumen ditolak)

- `update_stock`: "The goods already left with {dn}; untick 'Update stock'" — terjadi bila `d.Str("delivery_note") is { } dn` (Fulfilment, ScmStockSupport.cs:291)
- `update_stock`: "The goods already came back with {ret}; untick 'Update stock'" — terjadi bila `d.Str("sales_return") is { } ret` (Fulfilment, ScmStockSupport.cs:292)
- `update_stock`: "{so} is delivered with delivery notes ({note.Name}); untick 'Update stock' so the goods are not issued twice" — terjadi bila `doc.DocType == "SalesInvoice" && d.Str("sales_order") is { } so && (await m.QueryAsync("DeliveryNote", [new FilterClause("sales_order", "=", so)], ct, take: 200)).FirstOrDefault(n => n.DocStatus == DocStatus.Submitted) is { } note` (Fulfilment, ScmStockSupport.cs:295)
- `update_stock`: "The goods of {inv} already came back with {back.Name}; untick 'Update stock'" — terjadi bila `doc.DocType == "SalesCreditNote" && d.Str("return_against") is { } inv && (await m.QueryAsync("SalesReturn", [new FilterClause("sales_invoice", "=", inv)], ct, take: 200)).FirstOrDefault(n => n.DocStatus == DocStatus.Submitted) is { } back` (Fulfilment, ScmStockSupport.cs:298)
