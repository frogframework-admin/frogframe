<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Quality Inspection (QualityInspection)

Aturan yang dijalankan kode saat dokumen Quality Inspection (QualityInspection) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **QualityInspectionHook**: Quality inspection: readings from the item's template; pass or fail per reading; result from the quantities.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `item`: "{d.Str("item")} is not on {source.Name}" — terjadi bila `qty == 0` (QualityInspectionHook, ReturnHooks.cs:384)
- `accepted_qty`: "{source.Name} has {qty}; accepted and rejected add up to more" — terjadi bila `d.Dec("accepted_qty") + d.Dec("rejected_qty") > qty` (QualityInspectionHook, ReturnHooks.cs:385)
- `readings[{i}].reading`: "Enter the reading for {r.Str("parameter")}" — terjadi bila `submitting && !has` (QualityInspectionHook, ReturnHooks.cs:397)
- `accepted_qty`: "Enter the accepted or rejected quantity" — terjadi bila `submitting && d.Dec("accepted_qty") + d.Dec("rejected_qty") <= 0` (QualityInspectionHook, ReturnHooks.cs:402)
- `remarks`: "A reading failed: explain in the remarks why everything is accepted" — terjadi bila `submitting && d.Str("result") == "Accepted" && rows.Any(r => !r.Bool("passed")) && d.Str("remarks") is null` (QualityInspectionHook, ReturnHooks.cs:404)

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
