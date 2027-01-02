<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Purchase Order (PurchaseOrder)

Aturan yang dijalankan kode saat dokumen Purchase Order (PurchaseOrder) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ErpWorkflowApprovalNotifier**: Unified Inbox workflow notifications for all ERP workflow DocTypes outside the 7 self-service/shift-swap requests already handled by EssApprovalNotifier and ShiftSwapRequestHook and outside the help tickets (TicketNotifier). Resolves the next decision-makers directly from the compiled workflow transitions and notifies the requester/owner on final outcome.
- **PurchaseOrderHook**: Purchase Order: from an approved purchase request; default payment terms &amp; input VAT; receipt &amp; billing status computed on load.
- **PurchaseOrderReceiveAction**: "Receive" action on a PO: draft goods receipt containing all remaining quantities.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `supplier_quotation`: "{sqt.Name} is not submitted or has been cancelled" — terjadi bila `c.Doc.DocStatus == DocStatus.Draft && sqt.DocStatus != DocStatus.Submitted` (PurchaseOrderHook, ProcurementHooks.cs:138)
- `purchase_request`: "{pr.Name} is {pr.WorkflowState}, not Approved" — terjadi bila `c.Doc.DocStatus == DocStatus.Draft && pr.WorkflowState != Approval.Approved` (PurchaseOrderHook, ProcurementHooks.cs:154)
- `purchase_request`: "Everything on {pr.Name} is already ordered" — terjadi bila `d.Rows("items").Count == 0` (PurchaseOrderHook, ProcurementHooks.cs:163)

## Tombol aksi gagal: Saat tombol aksi diklik

- "Goods receipt creation failed: {ex.Message}" (PurchaseOrderReceiveAction, ProcurementHooks.cs:319)

## Peringatan (dokumen tetap tersimpan): Saat simpan/submit (validasi)

- "Supplier {vendor.Name} is on hold: invoices can be recorded but payments are blocked" — terjadi bila `vendor.Data.Bool("on_hold")` (PurchaseOrderHook, ProcurementHooks.cs:171)

## Tombol aksi: Receive

Tombol **Receive** di form Purchase Order hanya tampil bila `doc.DocStatus == DocStatus.Submitted && (doc.WorkflowState is null || doc.WorkflowState == Approval.Approved) && doc.Data.Str("receipt_status") is not ("Fully received" or "Closed") && (user.HasRole(ErpRoles.ProcurementReceiving) || user.HasRole(ErpRoles.StockKeeper))` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). "Receive" action on a PO: draft goods receipt containing all remaining quantities.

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
- PurchaseTerms: lihat `_shared-PurchaseTerms.md`
- Rates: lihat `_shared-Rates.md`
- Replenishment: lihat `_shared-Replenishment.md`
- Scm: lihat `_shared-Scm.md`
- Stock: lihat `_shared-Stock.md`
- Uoms: lihat `_shared-Uoms.md`
