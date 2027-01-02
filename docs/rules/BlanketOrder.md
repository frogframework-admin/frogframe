<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Blanket Purchase Order (BlanketOrder)

Aturan yang dijalankan kode saat dokumen Blanket Purchase Order (BlanketOrder) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `items[{i}].uom`: "{item.Name} has no conversion for {rows[i].Str("uom")}" — terjadi bila `!(await m.GetAsync("Item", rows[i].Str("item"), ct) is not { } item) && Uoms.Factor(item, rows[i].Str("uom")) is null` (BlanketOrderHook, SourcingHooks.cs:83)
- `items[{i}].item`: "{item.Name} is listed more than once" — terjadi bila `!(await m.GetAsync("Item", rows[i].Str("item"), ct) is not { } item) && rows.Take(i).Any(r => r.Str("item") == item.Name)` (BlanketOrderHook, SourcingHooks.cs:84)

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
