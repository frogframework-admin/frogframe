<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Purchase Order Closure (PurchaseOrderClosure)

Aturan yang dijalankan kode saat dokumen Purchase Order Closure (PurchaseOrderClosure) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **PurchaseOrderClosureHook**: Purchase order closure: only for a submitted order that is not fully received, once.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `purchase_order`: "{po.Name} is not submitted or has been cancelled" — terjadi bila `po.DocStatus != DocStatus.Submitted` (PurchaseOrderClosureHook, SourcingHooks.cs:105)
- `purchase_order`: "{po.Name} is already closed" — terjadi bila `(await m.QueryAsync("PurchaseOrderClosure", [new FilterClause("purchase_order", "=", po.Name)], ct, take: 50)).Any(x => x.Name != c.Doc.Name && x.DocStatus == DocStatus.Submitted)` (PurchaseOrderClosureHook, SourcingHooks.cs:106)
- `purchase_order`: "{po.Name} is fully received; there is nothing to close" — terjadi bila `Enumerable.Range(1, lines.Count).All(i => received.GetValueOrDefault(i) >= lines[i - 1].Dec("qty"))` (PurchaseOrderClosureHook, SourcingHooks.cs:109)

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
