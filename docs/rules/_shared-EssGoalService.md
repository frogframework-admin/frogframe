<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama EssGoalService

Dipakai oleh: Announcement, Batch, BillOfMaterials, BlanketOrder, DeliveryNote, DemandForecast, Employee, GoodsReceipt, HRSettings, LandedCostVoucher, Location, PackingSlip, PickList, ProductionEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseOrder, PurchaseOrderClosure, PurchaseRequest, PurchaseReturn, QualityInspection, ReplenishmentPlan, SalesCreditNote, SalesInvoice, SalesOrder, SalesReturn, SerialNumber, ShiftType, StockClosing, StockEntry, StockReconciliation, StockReservation, SupplierScorecard, SupplyChainSettings, TDoc, WorkOrder.

ESS: goals (OKR) of the signed-in employee, of their direct reports and of the company, and the check-in on a key result (docs/guides/ess-mobile-api.md section 22). Reads and writes run with the employee's own permissions; progress is recomputed by OkrObjectiveHook, so the app never calculates it.

## Validasi (dokumen ditolak)

- `scope`: "Use mine, team or company" (EssGoalService, EssGoals.cs:30)
- `index`: "Key result {index} does not exist" — terjadi bila `!(doc.Data.Str("employee") != employee) && !(Closed.Contains(doc.Data.Str("status"))) && index < 0 || index >= rows.Count` (EssGoalService, EssGoals.cs:54)
- `currentValue`: "A milestone has no value; send isDone" — terjadi bila `direction == GoalMath.Milestone` (EssGoalService, EssGoals.cs:61)
- `isDone`: "Only a milestone is marked done; send currentValue" — terjadi bila `direction != GoalMath.Milestone` (EssGoalService, EssGoals.cs:67)
- `confidence`: "Choose one of {string.Join(", ", Confidence)}" — terjadi bila `!Confidence.Contains(confidence)` (EssGoalService, EssGoals.cs:73)
