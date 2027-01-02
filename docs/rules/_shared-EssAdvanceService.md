<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama EssAdvanceService

Dipakai oleh: Announcement, Batch, BillOfMaterials, BlanketOrder, DeliveryNote, DemandForecast, Employee, GoodsReceipt, HRSettings, LandedCostVoucher, Location, PackingSlip, PickList, ProductionEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseOrder, PurchaseOrderClosure, PurchaseRequest, PurchaseReturn, QualityInspection, ReplenishmentPlan, SalesCreditNote, SalesInvoice, SalesOrder, SalesReturn, SerialNumber, ShiftType, StockClosing, StockEntry, StockReconciliation, StockReservation, SupplierScorecard, SupplyChainSettings, TDoc, WorkOrder.

Employee advances (cash advances) of the ESS app. Created and submitted as the employee, so the EmployeeAdvance hook (line approver, advance account), the EmployeeAdvanceApproval workflow (line manager → Finance) and row permissions apply exactly as on the desk. Settlement can be attached directly from ESS expense claims; payment posting stays on the web desk.

## Validasi (dokumen ditolak)

- `purpose`: "Purpose is required" — terjadi bila `string.IsNullOrEmpty(purpose)` (EssAdvanceService, EssAdvances.cs:32)
- `purpose`: "Purpose is required" — terjadi bila `string.IsNullOrEmpty(purpose)` (EssAdvanceService, EssAdvances.cs:32)
- `purpose`: "At most {MaxPurposeLength} characters" — terjadi bila `purpose.Length > MaxPurposeLength` (EssAdvanceService, EssAdvances.cs:33)
- `purpose`: "At most {MaxPurposeLength} characters" — terjadi bila `purpose.Length > MaxPurposeLength` (EssAdvanceService, EssAdvances.cs:33)
- `amount`: "Amount must be greater than zero" — terjadi bila `req.Amount is not > 0` (EssAdvanceService, EssAdvances.cs:34)
- `amount`: "Amount must be greater than zero" — terjadi bila `req.Amount is not > 0` (EssAdvanceService, EssAdvances.cs:34)
- `settleByDate`: "Date format must be yyyy-MM-dd" — terjadi bila `!DateOnly.TryParseExact(req.SettleByDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var s)` (EssAdvanceService, EssAdvances.cs:41)
- `settleByDate`: "Date format must be yyyy-MM-dd" — terjadi bila `!DateOnly.TryParseExact(req.SettleByDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var s)` (EssAdvanceService, EssAdvances.cs:41)
- `settleByDate`: "Settle-by date cannot be in the past" — terjadi bila `s < today` (EssAdvanceService, EssAdvances.cs:42)
- `settleByDate`: "Settle-by date cannot be in the past" — terjadi bila `s < today` (EssAdvanceService, EssAdvances.cs:42)
