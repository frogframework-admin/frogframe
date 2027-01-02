<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Purchase Request (PurchaseRequest)

Aturan yang dijalankan kode saat dokumen Purchase Request (PurchaseRequest) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ErpWorkflowApprovalNotifier**: Unified Inbox workflow notifications for all ERP workflow DocTypes outside the 7 self-service/shift-swap requests already handled by EssApprovalNotifier and ShiftSwapRequestHook and outside the help tickets (TicketNotifier). Resolves the next decision-makers directly from the compiled workflow transitions and notifies the requester/owner on final outcome.
- **PurchaseRequestHook**: Purchase Request: company &amp; cost center from requester; ordering status is computed on load.
- **PurchaseRequestMakeOrderAction**: "Create purchase order" action from an approved purchase request (Purchasing role).
- **PurchaseRequestCreateRfqAction**: Action "Create RFQ" on an approved Purchase Request.

## Tombol aksi gagal: Saat tombol aksi diklik

- "Choose the suggested supplier on the request first, or create the order manually" — terjadi bila `ctx.Doc.Data.Str("suggested_vendor") is not { } vendor` (PurchaseRequestMakeOrderAction, ProcurementHooks.cs:279)
- "Purchase order creation failed: {ex.Message}" (PurchaseRequestMakeOrderAction, ProcurementHooks.cs:291)
- "Set a suggested supplier on the request first, or create the RFQ manually and add suppliers" — terjadi bila `vendors.Count == 0` (PurchaseRequestCreateRfqAction, ProcurementHooks.cs:425)
- "RFQ creation failed: {ex.Message}" (PurchaseRequestCreateRfqAction, ProcurementHooks.cs:439)

## Tombol aksi: Create purchase order

Tombol **Create purchase order** di form Purchase Request hanya tampil bila `doc.WorkflowState == Approval.Approved && user.HasRole(ErpRoles.ProcurementBuyer)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). "Create purchase order" action from an approved purchase request (Purchasing role).

## Tombol aksi: Create RFQ

Tombol **Create RFQ** di form Purchase Request hanya tampil bila `doc.WorkflowState == Approval.Approved && user.HasRole(ErpRoles.ProcurementBuyer)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). Action "Create RFQ" on an approved Purchase Request.

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- EssAdvanceService: lihat `_shared-EssAdvanceService.md`
- EssAttendanceService: lihat `_shared-EssAttendanceService.md`
- EssClaimService: lihat `_shared-EssClaimService.md`
- EssEndpoints: lihat `_shared-EssEndpoints.md`
- EssFeedbackService: lihat `_shared-EssFeedbackService.md`
- EssGoalService: lihat `_shared-EssGoalService.md`
- EssMobileEndpoints: lihat `_shared-EssMobileEndpoints.md`
- EssRequestService: lihat `_shared-EssRequestService.md`
- FaceTemplates: lihat `_shared-FaceTemplates.md`
- Fulfilment: lihat `_shared-Fulfilment.md`
- HrApply: lihat `_shared-HrApply.md`
- LeaveMath: lihat `_shared-LeaveMath.md`
- Masters: lihat `_shared-Masters.md`
- Overtime: lihat `_shared-Overtime.md`
- PaymentRunExecutor: lihat `_shared-PaymentRunExecutor.md`
- Payroll: lihat `_shared-Payroll.md`
- Procure: lihat `_shared-Procure.md`
- Replenishment: lihat `_shared-Replenishment.md`
- Scm: lihat `_shared-Scm.md`
- Stock: lihat `_shared-Stock.md`
- Uoms: lihat `_shared-Uoms.md`
