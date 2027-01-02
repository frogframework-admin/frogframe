<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Stock Opname (StockReconciliation)

Aturan yang dijalankan kode saat dokumen Stock Opname (StockReconciliation) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **StockReconciliationHook**: Stock Opname: system qty &amp; value per item (recomputed on every save), variance against physical count; submit posts the value variance.
- **StockReconciliationFetchAction**: Stock Opname "Fetch items" action: all items with a balance in the warehouse, counted qty = system qty.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `items`: "{g.Key.Item} is listed more than once" — terjadi bila `!(wh is null)` (StockReconciliationHook, StockHooks.cs:505)
- `items`: "{g.Key}: count every line by batch and storage location in the same way" — terjadi bila `!(wh is null)` (StockReconciliationHook, StockHooks.cs:507)
- `items[{i}].batch_no`: "{item.Name} is tracked by batch: count each batch on its own line" — terjadi bila `item.Data.Bool("has_batch_no") && batch is null` (StockReconciliationHook, StockHooks.cs:525)
- `items[{i}].counted_qty`: "{item.Name} is tracked by serial number: correct the difference with a stock entry that names the serial numbers" — terjadi bila `item.Data.Bool("has_serial_no") && r.Dec("qty_difference") != 0` (StockReconciliationHook, StockHooks.cs:527)
- `items[{i}].new_rate`: "{item.Name} has no valuation rate yet; enter the cost per unit" — terjadi bila `r.Dec("counted_qty") > 0 && rate <= 0` (StockReconciliationHook, StockHooks.cs:528)

## Tombol aksi gagal: Saat tombol aksi diklik

- "Choose the warehouse first" — terjadi bila `wh is null` (StockReconciliationFetchAction, StockHooks.cs:575)

## Tombol aksi: Fetch items

Tombol **Fetch items** di form Stock Opname hanya tampil bila `doc.DocStatus == DocStatus.Draft` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). Stock Opname "Fetch items" action: all items with a balance in the warehouse, counted qty = system qty.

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
- Periods: lihat `_shared-Periods.md`
- Posting: lihat `_shared-Posting.md`
- Procure: lihat `_shared-Procure.md`
- Replenishment: lihat `_shared-Replenishment.md`
- Scm: lihat `_shared-Scm.md`
- Stock: lihat `_shared-Stock.md`
- StockPlan: lihat `_shared-StockPlan.md`
- Uoms: lihat `_shared-Uoms.md`
