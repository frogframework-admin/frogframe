<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama Approval

Dipakai oleh: Appraisal, Attendance, AttendanceCorrection, BiodataChangeRequest, Case, CaseTeam, DisciplinaryAction, Employee, EmployeeAdvance, EmployeeAssignment, EmployeeDailySchedule, EmployeeSeparation, EmploymentContract, ExpenseClaim, FaceRegistration, GoodsReceipt, HRSettings, JobChange, JobRequisition, LeaveAllocation, LeaveApplication, Location, MultiRaterReview, OrganizationUnit, OrganizationUnitType, OvertimeRequest, PaymentEntry, PaymentRun, PayrollRun, Payslip, Position, PurchaseOrder, PurchaseRequest, RequestForQuotation, ScheduleGeneration, ScheduleOptimization, ShiftAssignment, ShiftGroup, ShiftOverride, ShiftPattern, ShiftPreference, ShiftSwapRequest, ShiftType, SuccessionPlan, SupplierQuotation, TrainingEvent, TrainingRequest.

## Validasi (dokumen ditolak)

- `employee`: "{emp.Name} has left" — terjadi bila `emp.Data.Str("status") == "Left"` (Approval, EmployeeFinanceHooks.cs:19)
