<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Stock Reservation (StockReservation)

Aturan yang dijalankan kode saat dokumen Stock Reservation (StockReservation) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **StockReservationHook**: Stock reservation: only free stock can be reserved, up to the open order quantity.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `sales_order`: "{so.Name} is not submitted or has been cancelled" — terjadi bila `so.DocStatus != DocStatus.Submitted` (StockReservationHook, OutboundHooks.cs:359)
- `items`: "No free stock to reserve for {so.Name}" — terjadi bila `!(wh is null) && rows.Count == 0` (StockReservationHook, OutboundHooks.cs:376)
- `items`: "{g.Key}: only {Math.Max(0, open.GetValueOrDefault(g.Key))} left to deliver and not yet reserved on {so.Name}" — terjadi bila `g.Sum(r => r.Dec("qty")) > open.GetValueOrDefault(g.Key)` (StockReservationHook, OutboundHooks.cs:383)
- `items`: "{g.Key}: only {Math.Max(0, Free(g.Key, w.Key))} free in {w.Key}" — terjadi bila `w.Sum(r => r.Dec("qty")) > Free(g.Key, w.Key)` (StockReservationHook, OutboundHooks.cs:385)

## Peringatan (dokumen tetap tersimpan): Saat simpan/submit (validasi)

- "{item}: {Math.Max(0, take)} of {qty} can be reserved in {wh}" — terjadi bila `!(wh is null) && take < qty` (StockReservationHook, OutboundHooks.cs:374)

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
