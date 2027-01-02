<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Delivery Note (DeliveryNote)

Aturan yang dijalankan kode saat dokumen Delivery Note (DeliveryNote) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **DeliveryNoteHook**: Delivery note: lines from the open order quantities; submit issues stock at moving average (Dr cost of goods sold / Cr inventory).
- **DeliveryNoteMakeInvoiceAction**: Draft invoice for exactly what a delivery note delivered, at the order's prices.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `pick_list`: "{pick.Name} is not submitted or has been cancelled" — terjadi bila `pick.DocStatus != DocStatus.Submitted` (DeliveryNoteHook, OutboundHooks.cs:46)
- `pick_list`: "{pick.Name} is already delivered with {used.Name}" — terjadi bila `(await m.QueryAsync("DeliveryNote", [new FilterClause("pick_list", "=", pick.Name)], ct, take: 50)).FirstOrDefault(x => x.Name != c.Doc.Name && x.DocStatus != DocStatus.Cancelled) is { } used` (DeliveryNoteHook, OutboundHooks.cs:50)
- `sales_order`: "{so.Name} is not submitted or has been cancelled" — terjadi bila `so.DocStatus != DocStatus.Submitted` (DeliveryNoteHook, OutboundHooks.cs:60)
- `sales_order`: "{so.Name} belongs to another customer" — terjadi bila `so.Data.Str("customer") != d.Str("customer")` (DeliveryNoteHook, OutboundHooks.cs:63)
- `sales_order`: "Nothing left to deliver on {so.Name}" — terjadi bila `d.Rows("items").Count == 0` (DeliveryNoteHook, OutboundHooks.cs:67)
- `items`: "At least one item line is required" — terjadi bila `rows.Count == 0` (DeliveryNoteHook, OutboundHooks.cs:71)
- `items[{i}].qty`: "Quantity must be greater than 0" — terjadi bila `r.Dec("qty") <= 0` (DeliveryNoteHook, OutboundHooks.cs:77)
- `items[{i}].warehouse`: "Choose the warehouse for {item.Name}" — terjadi bila `(r.Str("warehouse") ?? d.Str("warehouse")) is null` (DeliveryNoteHook, OutboundHooks.cs:78)
- `items`: "{g.First().Str("item")} is not on line {g.Key} of {d.Str("sales_order")}" — terjadi bila `line is null || g.Any(r => r.Str("item") != line.Item)` (DeliveryNoteHook, OutboundHooks.cs:92)
- `items`: "{line.Item}: only {line.Open} left to deliver on {d.Str("sales_order")}, {qty} entered" — terjadi bila `line.Delivered + qty > line.Ordered * tolerance` (DeliveryNoteHook, OutboundHooks.cs:94)

## Tombol aksi: Create Sales Invoice

Tombol **Create Sales Invoice** di form Delivery Note hanya tampil bila `doc.DocStatus == DocStatus.Submitted && doc.Data.Str("billing_status") != "Billed" && user.HasRole(ErpRoles.FinanceReceivable)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). Draft invoice for exactly what a delivery note delivered, at the order's prices.

## Tombol aksi: Return goods

Tombol **Return goods** di form Delivery Note hanya tampil bila `doc.DocStatus == DocStatus.Submitted && user.HasRole(ErpRoles.StockKeeper)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user).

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
- QualityGate: lihat `_shared-QualityGate.md`
- Replenishment: lihat `_shared-Replenishment.md`
- Scm: lihat `_shared-Scm.md`
- Stock: lihat `_shared-Stock.md`
- StockPlan: lihat `_shared-StockPlan.md`
- Uoms: lihat `_shared-Uoms.md`
