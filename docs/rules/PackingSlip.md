<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Packing Slip (PackingSlip)

Aturan yang dijalankan kode saat dokumen Packing Slip (PackingSlip) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **PackingSlipHook**: Packing slip: packages of one delivery note may not contain more than the note.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `delivery_note`: "{note.Name} has been cancelled" — terjadi bila `note.DocStatus == DocStatus.Cancelled` (PackingSlipHook, OutboundHooks.cs:304)
- `package_no`: "Package {d.Dec("package_no")} of {note.Name} already exists" — terjadi bila `others.Any(x => x.Data.Dec("package_no") == d.Dec("package_no"))` (PackingSlipHook, OutboundHooks.cs:306)
- `items`: "{g.Key.Item}: only {Math.Max(0, left)} of {note.Name} not yet packed" — terjadi bila `g.Sum(r => r.Dec("qty")) > left` (PackingSlipHook, OutboundHooks.cs:319)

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
