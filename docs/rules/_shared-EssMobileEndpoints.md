<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama EssMobileEndpoints

Dipakai oleh: Announcement, Batch, BillOfMaterials, BlanketOrder, DeliveryNote, DemandForecast, Employee, GoodsReceipt, HRSettings, LandedCostVoucher, Location, PackingSlip, PickList, ProductionEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseOrder, PurchaseOrderClosure, PurchaseRequest, PurchaseReturn, QualityInspection, ReplenishmentPlan, SalesCreditNote, SalesInvoice, SalesOrder, SalesReturn, SerialNumber, ShiftType, StockClosing, StockEntry, StockReconciliation, StockReservation, SupplierScorecard, SupplyChainSettings, TDoc, WorkOrder.

ESS endpoints for the in-app notification inbox, push devices and expense claims (/api/ess/v1, same group, authentication and rate limits as EssEndpoints). Documentation: docs/guides/ess-mobile-api.md sections 14–16.

## Validasi (dokumen ditolak)

- `name`: "This announcement does not need acknowledgment" — terjadi bila `!visible.Data.Bool("require_acknowledgment")` (EssMobileEndpoints, EssMobileEndpoints.cs:58)
- `token`: "token is required (max 4096 characters)" — terjadi bila `string.IsNullOrEmpty(token) || token.Length > 4096` (EssMobileEndpoints, EssMobileEndpoints.cs:178)
- `platform`: "platform must be one of: {string.Join(", ", Platforms)}" — terjadi bila `!(string.IsNullOrEmpty(token) || token.Length > 4096) && platform is null || !Platforms.Contains(platform)` (EssMobileEndpoints, EssMobileEndpoints.cs:180)
- `file`: "Send multipart/form-data with a 'file' field" — terjadi bila `!http.Request.HasFormContentType` (EssMobileEndpoints, EssMobileEndpoints.cs:249)
- `file`: "Upload a file in the 'file' form field" — terjadi bila `!(!http.Request.HasFormContentType)` (EssMobileEndpoints, EssMobileEndpoints.cs:252)
