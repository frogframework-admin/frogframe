<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Demand Forecast (DemandForecast)

Aturan yang dijalankan kode saat dokumen Demand Forecast (DemandForecast) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **DemandForecastHook**: Demand forecast: average monthly outbound quantity of past months, with growth, for the coming months. Lines can be edited.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `items`: "No outbound stock movements in the history period; enter the lines by hand" — terjadi bila `!(d.Date("start_month") is not { } start) && rows.Count == 0` (DemandForecastHook, PlanningHooks.cs:29)
- `items[{i}].item`: "{rows[i].Str("item")} is listed twice for {rows[i].Str("period_start")}" — terjadi bila `rows.Take(i).Any(r => r.Str("item") == rows[i].Str("item") && r.Str("period_start") == rows[i].Str("period_start"))` (DemandForecastHook, PlanningHooks.cs:34)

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
