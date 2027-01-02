<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Supplier Return (PurchaseReturn)

Aturan yang dijalankan kode saat dokumen Supplier Return (PurchaseReturn) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **PurchaseReturnHook**: Supplier return: goods leave at moving average. "Received not billed" is debited with the receipt value (cleared by the debit note, or never billed); the difference is purchase price variance.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `goods_receipt`: "{gr.Name} is not submitted or has been cancelled" — terjadi bila `gr.DocStatus != DocStatus.Submitted` (PurchaseReturnHook, ReturnHooks.cs:168)
- `items`: "No stock items left to return on {gr.Name}" — terjadi bila `rows.Count == 0` (PurchaseReturnHook, ReturnHooks.cs:184)
- `items[{i}].item`: "{r.Str("item")} is not on line {no} of {gr.Name}" — terjadi bila `no < 1 || no > lines.Count || lines[no - 1].Str("item") != r.Str("item")` (PurchaseReturnHook, ReturnHooks.cs:192)
- `items[{i}].qty`: "Quantity must be greater than 0" — terjadi bila `r.Dec("qty") <= 0` (PurchaseReturnHook, ReturnHooks.cs:194)
- `items`: "{lines[g.Key - 1].Str("item")}: only {Left(g.Key)} of {gr.Name} not yet returned" — terjadi bila `g.Sum(r => Stock.Qty(r)) > Left(g.Key)` (PurchaseReturnHook, ReturnHooks.cs:197)

## Tombol aksi gagal: Saat tombol aksi diklik

- "{d.Str("purchase_order")} is not billed yet: no debit note is needed, the supplier bills only what you kept" — terjadi bila `inv is null` (PurchaseReturnMakeDebitNoteAction, ReturnHooks.cs:262)
- "{used.Name} already covers this return" — terjadi bila `(await m.QueryAsync("PurchaseDebitNote", [new FilterClause("purchase_return", "=", ctx.Doc.Name)], ct, take: 10)).FirstOrDefault(x => x.DocStatus != DocStatus.Cancelled) is { } used` (PurchaseReturnMakeDebitNoteAction, ReturnHooks.cs:264)

## Tombol aksi: Create debit note

Tombol **Create debit note** di form Supplier Return hanya tampil bila `doc.DocStatus == DocStatus.Submitted && !doc.Data.Bool("replacement") && user.HasRole(ErpRoles.FinancePayable)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user).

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
- MakeDocument: lihat `_shared-MakeDocument.md`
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
