<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Supply Chain Settings (SupplyChainSettings)

Aturan yang dijalankan kode saat dokumen Supply Chain Settings (SupplyChainSettings) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **SupplyChainSettingsHook**: Industry preset: applied live when the user picks an industry, and on save when the industry changed but no feature was changed with it (API, import). Features that other features need are switched on; menus follow after saving.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `replenishment_requester`: "Choose the company and the employee who requests before running replenishment every day" — terjadi bila `!(!Scm.On(d, feature) || Scm.On(d, needed)) && d.Bool("auto_replenish") && Scm.On(d, Scm.Replenishment) && (d.Str("replenishment_requester") is null || d.Str("planning_company") is null)` (SupplyChainSettingsHook, ScmSettings.cs:144)

## Peringatan (dokumen tetap tersimpan): Saat simpan/submit (validasi)

- "'{Scm.Label(needed)}' was switched on because '{Scm.Label(feature)}' {why}" — terjadi bila `!(!Scm.On(d, feature) || Scm.On(d, needed))` (SupplyChainSettingsHook, ScmSettings.cs:134)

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
