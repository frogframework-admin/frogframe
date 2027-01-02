<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Work Order (WorkOrder)

Aturan yang dijalankan kode saat dokumen Work Order (WorkOrder) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **WorkOrderHook**: Work order: materials and operations from the bill; progress computed when opened.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `qty`: "The quantity must be greater than 0" — terjadi bila `d.Dec("qty") <= 0` (WorkOrderHook, ManufacturingHooks.cs:117)
- `bom`: "{item.Name} has no default bill of materials" — terjadi bila `!(d.Dec("qty") <= 0) && d.Str("bom") is null` (WorkOrderHook, ManufacturingHooks.cs:120)
- `bom`: "{bom.Name} makes {bom.Data.Str("item")}, not {item.Name}" — terjadi bila `!(d.Dec("qty") <= 0) && bom.Data.Str("item") != item.Name` (WorkOrderHook, ManufacturingHooks.cs:122)
- `bom`: "{bom.Name} is not active" — terjadi bila `!(d.Dec("qty") <= 0) && !bom.Data.Bool("is_active")` (WorkOrderHook, ManufacturingHooks.cs:123)
- `source_warehouse`: "Choose the materials warehouse" — terjadi bila `!(d.Dec("qty") <= 0) && d.Str("source_warehouse") is null` (WorkOrderHook, ManufacturingHooks.cs:127)
- `target_warehouse`: "Choose the finished goods warehouse" — terjadi bila `!(d.Dec("qty") <= 0) && !(d.Str("source_warehouse") is null) && d.Str("target_warehouse") is null` (WorkOrderHook, ManufacturingHooks.cs:128)
- `wip_warehouse`: "Work in progress must be another warehouse than the materials" — terjadi bila `!(d.Dec("qty") <= 0) && !(d.Str("source_warehouse") is null) && !(d.Str("target_warehouse") is null) && d.Str("wip_warehouse") is { } wip && wip == d.Str("source_warehouse")` (WorkOrderHook, ManufacturingHooks.cs:129)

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
