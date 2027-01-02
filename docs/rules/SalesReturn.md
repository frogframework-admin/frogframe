<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Customer Return (SalesReturn)

Aturan yang dijalankan kode saat dokumen Customer Return (SalesReturn) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **SalesReturnHook**: Customer return: goods come back at the cost they left with (Dr inventory / Cr cost of goods sold); damaged goods go to their own warehouse.
- **SalesReturnMakeCreditNoteAction**: Draft credit note for returned goods, at the invoice's prices.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `delivery_note`: "{note.Name} is not submitted or has been cancelled" — terjadi bila `note.DocStatus != DocStatus.Submitted` (SalesReturnHook, ReturnHooks.cs:30)
- `sales_invoice`: "{inv.Name} belongs to another customer" — terjadi bila `await m.GetAsync("SalesInvoice", d.Str("sales_invoice"), ct) is { } inv && inv.Data.Str("customer") != d.Str("customer")` (SalesReturnHook, ReturnHooks.cs:36)
- `items`: "Everything on {note.Name} has been returned" — terjadi bila `rows.Count == 0` (SalesReturnHook, ReturnHooks.cs:47)
- `items[{i}].item`: "{r.Str("item")} is not on line {no} of {note.Name}" — terjadi bila `no < 1 || no > lines.Count || lines[no - 1].Str("item") != r.Str("item")` (SalesReturnHook, ReturnHooks.cs:55)
- `items[{i}].qty`: "Quantity must be greater than 0" — terjadi bila `r.Dec("qty") <= 0` (SalesReturnHook, ReturnHooks.cs:57)
- `items[{i}].serial_nos`: "Serial number {sn} was not delivered with {note.Name}" — terjadi bila `Stock.Serials(r).Except(Stock.Serials(lines[no - 1])).FirstOrDefault() is { } sn` (SalesReturnHook, ReturnHooks.cs:58)
- `items`: "{lines[g.Key - 1].Str("item")}: only {Left(g.Key)} of {note.Name} not yet returned" — terjadi bila `g.Sum(r => Stock.Qty(r)) > Left(g.Key)` (SalesReturnHook, ReturnHooks.cs:63)

## Tombol aksi gagal: Saat tombol aksi diklik

- "The delivery is not billed yet: there is nothing to credit" — terjadi bila `await m.GetAsync("SalesInvoice", ctx.Doc.Data.Str("sales_invoice"), ct) is not { } inv` (SalesReturnMakeCreditNoteAction, ReturnHooks.cs:122)
- "{used.Name} already credits this return" — terjadi bila `!(await m.GetAsync("SalesInvoice", ctx.Doc.Data.Str("sales_invoice"), ct) is not { } inv) && (await m.QueryAsync("SalesCreditNote", [new FilterClause("sales_return", "=", ctx.Doc.Name)], ct, take: 10)).FirstOrDefault(x => x.DocStatus != DocStatus.Cancelled) is { } used` (SalesReturnMakeCreditNoteAction, ReturnHooks.cs:124)

## Tombol aksi: Create credit note

Tombol **Create credit note** di form Customer Return hanya tampil bila `doc.DocStatus == DocStatus.Submitted && !doc.Data.Bool("replacement") && user.HasRole(ErpRoles.FinanceReceivable)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). Draft credit note for returned goods, at the invoice's prices.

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
