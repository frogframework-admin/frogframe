<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Stock Closing (StockClosing)

Aturan yang dijalankan kode saat dokumen Stock Closing (StockClosing) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **StockClosingHook**: Stock closing: stores all balances at a date and locks stock postings up to it.

## Validasi (dokumen ditolak): Saat cancel

- `name`: "{last.Name} closes a later date; cancel it first" — terjadi bila `await Stock.LastClosingAsync(new Masters(store, c.Doc.TenantId), null, ct) is { } last && last.Name != c.Doc.Name` (StockClosingHook, ReturnHooks.cs:461)

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `closing_date`: "The closing date must be in the past" — terjadi bila `!(c.Doc.Data.Date("closing_date") is not { } date) && date >= DateOnly.FromDateTime(clock.GetLocalNow().Date)` (StockClosingHook, ReturnHooks.cs:416)
- `closing_date`: "Stock is already closed up to {last.Data.Str("closing_date")} ({last.Name})" — terjadi bila `!(c.Doc.Data.Date("closing_date") is not { } date) && !(date >= DateOnly.FromDateTime(clock.GetLocalNow().Date)) && await Stock.LastClosingAsync(m, null, ct) is { } last && last.Name != c.Doc.Name && date <= last.Data.Date("closing_date")` (StockClosingHook, ReturnHooks.cs:417)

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
