<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Purchase Order (PurchaseOrder)

Aturan yang dijalankan kode saat dokumen Purchase Order (PurchaseOrder) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ErpWorkflowApprovalNotifier**: Unified Inbox workflow notifications for all ERP workflow DocTypes outside the 7 self-service/shift-swap requests already handled by EssApprovalNotifier and ShiftSwapRequestHook. Resolves the next decision-makers directly from the compiled workflow transitions and notifies the requester/owner on final outcome.
- **PurchaseOrderHook**: Purchase Order: from an approved purchase request; default payment terms &amp; input VAT; receipt &amp; billing status computed on load.
- **PurchaseOrderReceiveAction**: "Receive" action on a PO: draft goods receipt containing all remaining quantities.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `supplier_quotation`: "{sqt.Name} is not submitted or has been cancelled" — terjadi bila `c.Doc.DocStatus == DocStatus.Draft && sqt.DocStatus != DocStatus.Submitted` (PurchaseOrderHook, ProcurementHooks.cs:88)
- `purchase_request`: "{pr.Name} is {pr.WorkflowState}, not Approved" — terjadi bila `c.Doc.DocStatus == DocStatus.Draft && pr.WorkflowState != Approval.Approved` (PurchaseOrderHook, ProcurementHooks.cs:104)

## Tombol aksi gagal: Saat tombol aksi diklik

- "Goods receipt creation failed: {ex.Message}" (PurchaseOrderReceiveAction, ProcurementHooks.cs:260)

## Peringatan (dokumen tetap tersimpan): Saat simpan/submit (validasi)

- "Supplier {vendor.Name} is on hold: invoices can be recorded but payments are blocked" — terjadi bila `vendor.Data.Bool("on_hold")` (PurchaseOrderHook, ProcurementHooks.cs:119)

## Tombol aksi: Receive

Tombol **Receive** di form Purchase Order hanya tampil bila `doc.DocStatus == DocStatus.Submitted && (doc.WorkflowState is null || doc.WorkflowState == Approval.Approved) && doc.Data.Str("receipt_status") != "Fully received" && (user.HasRole(ErpRoles.ProcurementReceiving) || user.HasRole(ErpRoles.StockKeeper))` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). "Receive" action on a PO: draft goods receipt containing all remaining quantities.

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
