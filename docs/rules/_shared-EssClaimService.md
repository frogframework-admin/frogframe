<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama EssClaimService

Dipakai oleh: Announcement, Batch, BillOfMaterials, BlanketOrder, DeliveryNote, DemandForecast, Employee, GoodsReceipt, HRSettings, LandedCostVoucher, Location, PackingSlip, PickList, ProductionEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseOrder, PurchaseOrderClosure, PurchaseRequest, PurchaseReturn, QualityInspection, ReplenishmentPlan, SalesCreditNote, SalesInvoice, SalesOrder, SalesReturn, SerialNumber, ShiftType, StockClosing, StockEntry, StockReconciliation, StockReservation, SupplierScorecard, SupplyChainSettings, TDoc, WorkOrder.

Expense claims of the ESS app. Claims are created and submitted as the employee, so the workflow (project approver → line manager → Finance), the ExpenseClaim hook validation and row permissions apply exactly as on the desk.

## Validasi (dokumen ditolak)

- `items`: "Add at least one expense" — terjadi bila `items.Count == 0` (EssClaimService, EssClaims.cs:121)
- `items`: "At most {MaxItems} expenses per claim" — terjadi bila `!(items.Count == 0) && items.Count > MaxItems` (EssClaimService, EssClaims.cs:123)
- `items[{i}].amount`: "Amount must be greater than zero" — terjadi bila `it.Amount is not > 0` (EssClaimService, EssClaims.cs:131)
- `items[{i}].expenseDate`: "Date format must be yyyy-MM-dd" — terjadi bila `!DateOnly.TryParseExact(it.ExpenseDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)` (EssClaimService, EssClaims.cs:133)
- `employeeAdvance`: "Select the employee advance to settle" — terjadi bila `!(items.Count == 0) && advName is null && req.AdvanceSettled is > 0m` (EssClaimService, EssClaims.cs:153)
- `advanceSettled`: "Advance settled amount cannot be negative" — terjadi bila `!(items.Count == 0) && !(advName is null && req.AdvanceSettled is > 0m) && req.AdvanceSettled is < 0m` (EssClaimService, EssClaims.cs:155)
- `advanceSettled`: "Advance settled amount must be greater than zero" — terjadi bila `explicitSettle <= 0m` (EssClaimService, EssClaims.cs:163)
- `employeeAdvance`: "Advance {advName} has no remaining open balance to settle" — terjadi bila `openBalance <= 0m` (EssClaimService, EssClaims.cs:171)
