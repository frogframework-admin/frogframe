<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Landed Cost Voucher (LandedCostVoucher)

Aturan yang dijalankan kode saat dokumen Landed Cost Voucher (LandedCostVoucher) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **LandedCostVoucherHook**: Landed cost: charges spread over received items by value, quantity or weight. Goods still in stock carry their share (Dr inventory); the share of goods already gone is expensed (Dr cost of goods sold); the charge accounts are credited.

## Validasi (dokumen ditolak): Pemeriksaan AllocateAsync

- `receipts[{i}].goods_receipt`: "{gr.Name} is not submitted or has been cancelled" — terjadi bila `gr.DocStatus != DocStatus.Submitted` (LandedCostVoucherHook, ReturnHooks.cs:296)
- `receipts[{i}].goods_receipt`: "{gr.Name} is listed more than once" — terjadi bila `receipts.Take(i).Any(r => r.Str("goods_receipt") == gr.Name)` (LandedCostVoucherHook, ReturnHooks.cs:297)
- `distribute_by`: "Set the weight of {g.Key}, or distribute by value or quantity" — terjadi bila `by == "Weight" && weight <= 0` (LandedCostVoucherHook, ReturnHooks.cs:302)
- `receipts`: "The receipts have no stock items" — terjadi bila `rows.Count == 0` (LandedCostVoucherHook, ReturnHooks.cs:312)
- `distribute_by`: "The receipts have no {by.ToLowerInvariant()} to distribute by" — terjadi bila `basis <= 0` (LandedCostVoucherHook, ReturnHooks.cs:313)
- `charges`: "Enter at least one charge" — terjadi bila `total <= 0` (LandedCostVoucherHook, ReturnHooks.cs:314)

## Validasi (dokumen ditolak): Setelah simpan/submit (posting, efek ke dokumen lain)

- `charges`: "Choose the credit account of each charge, or set the landed cost clearing account in Supply Chain Settings" — terjadi bila `!(c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft)` (LandedCostVoucherHook, ReturnHooks.cs:354)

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
