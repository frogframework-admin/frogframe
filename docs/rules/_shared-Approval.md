<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama Approval

Dipakai oleh: Announcement, Appraisal, ApprovalDelegation, Attendance, AttendanceCorrection, Batch, BillOfMaterials, BiodataChangeRequest, BlanketOrder, Case, CaseTeam, DeliveryNote, DemandForecast, DisciplinaryAction, Employee, EmployeeAdvance, EmployeeAssignment, EmployeeDailySchedule, EmployeeSeparation, EmploymentContract, ExpenseClaim, FaceRegistration, GoodsReceipt, HRSettings, ITAccessRequest, ITIncident, ITServiceRequest, JobChange, JobRequisition, LandedCostVoucher, LeaveAllocation, LeaveApplication, LeaveCancellation, Location, MultiRaterReview, OrganizationUnit, OrganizationUnitType, OvertimeRequest, PackingSlip, PaymentEntry, PaymentRun, PayrollRun, Payslip, PickList, Position, ProductionEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseOrder, PurchaseOrderClosure, PurchaseRequest, PurchaseReturn, QualityInspection, ReplenishmentPlan, RequestForQuotation, SalesCreditNote, SalesInvoice, SalesOrder, SalesReturn, ScheduleGeneration, ScheduleOptimization, SerialNumber, ShiftAssignment, ShiftGroup, ShiftOverride, ShiftPattern, ShiftPreference, ShiftSwapRequest, ShiftType, StockClosing, StockEntry, StockReconciliation, StockReservation, SuccessionPlan, SupplierQuotation, SupplierScorecard, SupplyChainSettings, TDoc, TrainingEvent, TrainingRequest, WorkOrder.

## Validasi (dokumen ditolak)

- `employee`: "{emp.Name} has left" — terjadi bila `emp.Data.Str("status") == "Left"` (Approval, EmployeeFinanceHooks.cs:19)
