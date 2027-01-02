<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama LeaveMath

Dipakai oleh: Announcement, Attendance, Batch, BillOfMaterials, BlanketOrder, DeliveryNote, DemandForecast, Employee, GoodsReceipt, HRSettings, LandedCostVoucher, LeaveApplication, Location, PackingSlip, Payslip, PickList, ProductionEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseOrder, PurchaseOrderClosure, PurchaseRequest, PurchaseReturn, QualityInspection, ReplenishmentPlan, SalesCreditNote, SalesInvoice, SalesOrder, SalesReturn, ScheduleGeneration, SerialNumber, ShiftOverride, ShiftSwapRequest, ShiftType, StockClosing, StockEntry, StockReconciliation, StockReservation, SupplierScorecard, SupplyChainSettings, TDoc, WorkOrder.

Leave math: working days (respecting materialized EmployeeDailySchedule when available, or weekly off &amp; holiday list), quota balance, overlap.

## Validasi (dokumen ditolak)

- `leave_type`: "{type.Name} is only for {type.Data.Str("applicable_gender")!.ToLowerInvariant()} employees" — terjadi bila `!AppliesTo(type, emp)` (LeaveMath, HrHooks.cs:1420)
- `leave_type`: "{type.Name} is only for {type.Data.Str("applicable_gender")!.ToLowerInvariant()} employees" — terjadi bila `!AppliesTo(type, emp)` (LeaveMath, HrHooks.cs:1420)
- `from_date`: "There are no working days in this date range" — terjadi bila `days <= 0` (LeaveMath, HrHooks.cs:1423)
- `from_date`: "There are no working days in this date range" — terjadi bila `days <= 0` (LeaveMath, HrHooks.cs:1423)
- `to_date`: "At most {max} consecutive days for {type.Name}" — terjadi bila `max > 0 && days > max` (LeaveMath, HrHooks.cs:1425)
- `to_date`: "At most {max} consecutive days for {type.Name}" — terjadi bila `max > 0 && days > max` (LeaveMath, HrHooks.cs:1425)
- `from_date`: "Overlaps with application {clash.Name}" — terjadi bila `mine.FirstOrDefault(a => Hr.Overlaps(from, to, a.Data.Date("from_date"), a.Data.Date("to_date"))) is { } clash` (LeaveMath, HrHooks.cs:1430)
- `from_date`: "Overlaps with application {clash.Name}" — terjadi bila `mine.FirstOrDefault(a => Hr.Overlaps(from, to, a.Data.Date("from_date"), a.Data.Date("to_date"))) is { } clash` (LeaveMath, HrHooks.cs:1430)
- `leave_type`: "There is no {type.Name} allocation for this period" — terjadi bila `alloc is null` (LeaveMath, HrHooks.cs:1437)
- `leave_type`: "There is no {type.Name} allocation for this period" — terjadi bila `alloc is null` (LeaveMath, HrHooks.cs:1437)
- `to_date`: "Only {balance} days of {type.Name} remain" — terjadi bila `!(!type.Data.Bool("is_annual_quota")) && days > balance` (LeaveMath, HrHooks.cs:1445)
- `to_date`: "Only {balance} days of {type.Name} remain" — terjadi bila `!(!type.Data.Bool("is_annual_quota")) && days > balance` (LeaveMath, HrHooks.cs:1445)
