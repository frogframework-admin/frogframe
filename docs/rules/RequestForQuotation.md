<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Request for Quotation (RequestForQuotation)

Aturan yang dijalankan kode saat dokumen Request for Quotation (RequestForQuotation) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **RequestForQuotationHook**: Request for Quotation: copies items from an approved Purchase Request when empty and validates suppliers.
- **RequestForQuotationCreateQuoteAction**: Action "Record supplier quote" on a submitted Request for Quotation.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `purchase_request`: "{pr.Name} is {pr.WorkflowState}, not Approved" — terjadi bila `c.Doc.DocStatus == DocStatus.Draft && pr.WorkflowState != Approval.Approved` (RequestForQuotationHook, ProcurementHooks.cs:345)
- `vendors`: "Add at least one supplier" — terjadi bila `vendors.Count == 0` (RequestForQuotationHook, ProcurementHooks.cs:356)
- `vendors[{i}].vendor`: "Supplier {vendor.Name} is inactive" — terjadi bila `!(await m.GetAsync("Vendor", r.Str("vendor"), ct) is not { } vendor) && vendor.Data.TryGetValue("is_active", out var active) && active is false` (RequestForQuotationHook, ProcurementHooks.cs:362)
- `items`: "Add at least one item line" — terjadi bila `!(await m.GetAsync("Vendor", r.Str("vendor"), ct) is not { } vendor) && d.Rows("items").Count == 0` (RequestForQuotationHook, ProcurementHooks.cs:366)

## Tombol aksi gagal: Saat tombol aksi diklik

- "No supplier listed on this RFQ" — terjadi bila `vendors.Count == 0` (RequestForQuotationCreateQuoteAction, ProcurementHooks.cs:457)
- "Every supplier on this RFQ has quoted or declined" — terjadi bila `!(vendors.Count == 0) && target?.Str("vendor") is not { } vendor` (RequestForQuotationCreateQuoteAction, ProcurementHooks.cs:460)
- "Supplier quotation creation failed: {ex.Message}" (RequestForQuotationCreateQuoteAction, ProcurementHooks.cs:474)

## Tombol aksi: Record supplier quote

Tombol **Record supplier quote** di form Request for Quotation hanya tampil bila `doc.DocStatus == DocStatus.Submitted && user.HasRole(ErpRoles.ProcurementBuyer)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). Action "Record supplier quote" on a submitted Request for Quotation.

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
- Uoms: lihat `_shared-Uoms.md`
