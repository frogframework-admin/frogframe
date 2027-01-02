<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Batch (Batch)

Aturan yang dijalankan kode saat dokumen Batch (Batch) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **BatchHook**: Batch: one record per item and batch number; available quantity is computed when opened.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `item`: "{item.Name} is not tracked by batch (tick 'Track batches' on the item)" — terjadi bila `!(await m.GetAsync("Item", d.Str("item"), ct) is not { } item || d.Str("batch_no") is not { } batch) && !item.Data.Bool("has_batch_no")` (BatchHook, ScmStockSupport.cs:130)
- `batch_no`: "Batch {batch} of {item.Name} already exists as {other.Name}" — terjadi bila `!(await m.GetAsync("Item", d.Str("item"), ct) is not { } item || d.Str("batch_no") is not { } batch) && await Batches.FindAsync(m, item.Name, batch, ct) is { } other && other.Name != c.Doc.Name` (BatchHook, ScmStockSupport.cs:132)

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
