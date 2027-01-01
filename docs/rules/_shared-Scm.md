<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama Scm

Dipakai oleh: Batch, BillOfMaterials, BlanketOrder, DeliveryNote, DemandForecast, GoodsReceipt, LandedCostVoucher, PackingSlip, PickList, ProductionEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseOrder, PurchaseOrderClosure, PurchaseRequest, PurchaseReturn, QualityInspection, ReplenishmentPlan, SalesCreditNote, SalesInvoice, SalesOrder, SalesReturn, SerialNumber, StockClosing, StockEntry, StockReconciliation, StockReservation, SupplierScorecard, SupplyChainSettings, TDoc, WorkOrder.

Supply chain features per tenant (Supply Chain Settings). A tenant without settings keeps the original behaviour: only basic inventory is on. Choosing an industry switches on its preset; every feature can still be changed.

## Validasi (dokumen ditolak)

- `name`: "The '{Label(feature)}' feature is switched off for this company. Switch it on in Supply Chain Settings" — terjadi bila `!await OnAsync(m, feature, ct)` (Scm, ScmSettings.cs:79)
