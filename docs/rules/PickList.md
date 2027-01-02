<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Pick List (PickList)

Aturan yang dijalankan kode saat dokumen Pick List (PickList) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **PickListHook**: Pick list: open order lines split by batch (first expired first) and storage location.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `sales_order`: "{so.Name} is not submitted or has been cancelled" — terjadi bila `so.DocStatus != DocStatus.Submitted` (PickListHook, OutboundHooks.cs:277)
- `sales_order`: "Nothing left to deliver on {so.Name}" — terjadi bila `d.Rows("items").Count == 0` (PickListHook, OutboundHooks.cs:286)
- `items[{i}].picked_qty`: "{rows[i].Str("item")}: picked more than listed" — terjadi bila `!(c.Doc.DocStatus != DocStatus.Submitted) && rows[i].Dec("picked_qty") > rows[i].Dec("qty")` (PickListHook, OutboundHooks.cs:292)

## Tombol aksi: Create delivery note

Tombol **Create delivery note** di form Pick List hanya tampil bila `doc.DocStatus == DocStatus.Submitted && user.HasRole(ErpRoles.StockKeeper)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user).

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
- MakeDocument: lihat `_shared-MakeDocument.md`
- Masters: lihat `_shared-Masters.md`
- Overtime: lihat `_shared-Overtime.md`
- PaymentRunExecutor: lihat `_shared-PaymentRunExecutor.md`
- Payroll: lihat `_shared-Payroll.md`
- Procure: lihat `_shared-Procure.md`
- Replenishment: lihat `_shared-Replenishment.md`
- Scm: lihat `_shared-Scm.md`
- Stock: lihat `_shared-Stock.md`
- Uoms: lihat `_shared-Uoms.md`
