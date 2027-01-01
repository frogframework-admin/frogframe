<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Supplier Quotation (SupplierQuotation)

Aturan yang dijalankan kode saat dokumen Supplier Quotation (SupplierQuotation) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **SupplierQuotationHook**: Supplier Quotation: inherits items and defaults from a submitted Request for Quotation or Purchase Request.
- **SupplierQuotationMakeOrderAction**: Action "Create purchase order" on a submitted Supplier Quotation.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `request_for_quotation`: "{rfq.Name} is not submitted or has been cancelled" — terjadi bila `c.Doc.DocStatus == DocStatus.Draft && rfq.DocStatus != DocStatus.Submitted` (SupplierQuotationHook, ProcurementHooks.cs:382)
- `purchase_request`: "{pr.Name} is {pr.WorkflowState}, not Approved" — terjadi bila `c.Doc.DocStatus == DocStatus.Draft && pr.WorkflowState != Approval.Approved` (SupplierQuotationHook, ProcurementHooks.cs:395)

## Tombol aksi gagal: Saat tombol aksi diklik

- "Purchase order creation failed: {ex.Message}" (SupplierQuotationMakeOrderAction, ProcurementHooks.cs:505)

## Tombol aksi: Create purchase order

Tombol **Create purchase order** di form Supplier Quotation hanya tampil bila `doc.DocStatus == DocStatus.Submitted && user.HasRole(ErpRoles.ProcurementBuyer)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). Action "Create purchase order" on a submitted Supplier Quotation.

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
- Uoms: lihat `_shared-Uoms.md`
