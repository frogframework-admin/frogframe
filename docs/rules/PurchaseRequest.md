<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Purchase Request (PurchaseRequest)

Aturan yang dijalankan kode saat dokumen Purchase Request (PurchaseRequest) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ErpWorkflowApprovalNotifier**: Unified Inbox workflow notifications for all ERP workflow DocTypes outside the 7 self-service/shift-swap requests already handled by EssApprovalNotifier and ShiftSwapRequestHook. Resolves the next decision-makers directly from the compiled workflow transitions and notifies the requester/owner on final outcome.
- **PurchaseRequestHook**: Purchase Request: perusahaan & cost center dari pemohon; status pemesanan dihitung saat dibuka.
- **PurchaseRequestMakeOrderAction**: Aksi "Create purchase order" dari purchase request yang disetujui (role Purchasing).
- **PurchaseRequestCreateRfqAction**: Action "Create RFQ" on an approved Purchase Request.

## Tombol aksi gagal: Saat tombol aksi diklik

- "Choose the suggested supplier on the request first, or create the order manually" — terjadi bila `ctx.Doc.Data.Str("suggested_vendor") is not { } vendor` (PurchaseRequestMakeOrderAction, ProcurementHooks.cs:220)
- "Purchase order creation failed: {ex.Message}" (PurchaseRequestMakeOrderAction, ProcurementHooks.cs:232)
- "Set a suggested supplier on the request first, or create the RFQ manually and add suppliers" — terjadi bila `vendors.Count == 0` (PurchaseRequestCreateRfqAction, ProcurementHooks.cs:353)
- "RFQ creation failed: {ex.Message}" (PurchaseRequestCreateRfqAction, ProcurementHooks.cs:367)

## Tombol aksi: Create purchase order

Tombol **Create purchase order** di form Purchase Request hanya tampil bila `doc.WorkflowState == Approval.Approved && user.HasRole(ErpRoles.ProcurementBuyer)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). Aksi "Create purchase order" dari purchase request yang disetujui (role Purchasing).

## Tombol aksi: Create RFQ

Tombol **Create RFQ** di form Purchase Request hanya tampil bila `doc.WorkflowState == Approval.Approved && user.HasRole(ErpRoles.ProcurementBuyer)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). Action "Create RFQ" on an approved Purchase Request.

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
