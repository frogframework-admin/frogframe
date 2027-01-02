<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Bill of Materials (BillOfMaterials)

Aturan yang dijalankan kode saat dokumen Bill of Materials (BillOfMaterials) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **BillOfMaterialsHook**: Bill of materials: no cycles, one default per item, cost from sub-bills or moving average.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `qty`: "The quantity must be greater than 0" — terjadi bila `d.Dec("qty") <= 0` (BillOfMaterialsHook, ManufacturingHooks.cs:67)
- `is_default`: "{other.Name} is already the default bill of {item.Name}; untick it there first" — terjadi bila `!(d.Dec("qty") <= 0) && d.Bool("is_active") && d.Bool("is_default") && all.FirstOrDefault(b => b.Data.Bool("is_default") && b.Data.Str("item") == item.Name) is { } other` (BillOfMaterialsHook, ManufacturingHooks.cs:71)
- `items`: "Circular bill of materials: {string.Join(" → ", path.Prepend(item.Name).Append(material))}" — terjadi bila `material == item.Name` (BillOfMaterialsHook, ManufacturingHooks.cs:76)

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
