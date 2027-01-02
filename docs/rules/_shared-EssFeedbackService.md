<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama EssFeedbackService

Dipakai oleh: Announcement, Batch, BillOfMaterials, BlanketOrder, DeliveryNote, DemandForecast, Employee, GoodsReceipt, HRSettings, LandedCostVoucher, Location, PackingSlip, PickList, ProductionEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseOrder, PurchaseOrderClosure, PurchaseRequest, PurchaseReturn, QualityInspection, ReplenishmentPlan, SalesCreditNote, SalesInvoice, SalesOrder, SalesReturn, SerialNumber, ShiftType, StockClosing, StockEntry, StockReconciliation, StockReservation, SupplierScorecard, SupplyChainSettings, TDoc, WorkOrder.

ESS: 360 feedback requests the employee has to answer, and the results of their own closed 360 feedback (docs/guides/ess-mobile-api.md section 13). Everything runs with the employee's own permissions: a rater only reaches their own responses (scope rater = employee), the employee only the aggregated result of their review.

## Validasi (dokumen ditolak)

- `answers`: "Question {a.QuestionNo} does not exist" — terjadi bila `rows.FirstOrDefault(r => (int)r.Dec("question_no") == a.QuestionNo) tidak ditemukan/kosong` (EssFeedbackService, EssFeedback.cs:38)
- `answers`: "Question {a.QuestionNo}: score must be 1 to 5" — terjadi bila `a.Score is { } s && (s < 1 || s > 5)` (EssFeedbackService, EssFeedback.cs:40)
