<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Goods Receipt (GoodsReceipt)

Aturan yang dijalankan kode saat dokumen Goods Receipt (GoodsReceipt) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **GoodsReceiptHook**: Goods Receipt: lines from remaining PO quantities when empty; received qty cannot exceed remaining qty per line.
- **GoodsReceiptStockHook**: Goods Receipt for stock items: enters warehouse at PO net price (converted to functional currency); Dr inventory / Cr goods received not billed.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `purchase_order`: "{po.Name} is not submitted or has been cancelled" — terjadi bila `po.DocStatus != DocStatus.Submitted` (GoodsReceiptHook, ProcurementHooks.cs:204)
- `purchase_order`: "{po.Name} is {po.WorkflowState}, not Approved" — terjadi bila `po.WorkflowState is not null && po.WorkflowState != Approval.Approved` (GoodsReceiptHook, ProcurementHooks.cs:206)
- `purchase_order`: "{po.Name} is closed; cancel its Purchase Order Closure to receive more" — terjadi bila `await Procure.IsClosedAsync(m, po.Name, ct)` (GoodsReceiptHook, ProcurementHooks.cs:207)
- `items`: "Everything on {po.Name} has been received" — terjadi bila `rows.Count == 0` (GoodsReceiptHook, ProcurementHooks.cs:217)
- `items[{k}].po_line`: "{po.Name} has no line {line}" — terjadi bila `line < 1 || line > lines.Count` (GoodsReceiptHook, ProcurementHooks.cs:221)
- `items[{k}].received_qty`: "Line {line}: only {Pending(line)} not yet received" — terjadi bila `listed > Pending(line) + lines[line - 1].Dec("qty") * tolerance` (GoodsReceiptHook, ProcurementHooks.cs:226)
- `warehouse`: "Choose the warehouse that receives the stock items" — terjadi bila `!(await m.GetAsync("PurchaseOrder", d.Str("purchase_order"), ct) is not { } po) && !(line < 1 || line > lines.Count) && anyStock && d.Str("warehouse") is null` (GoodsReceiptStockHook, StockHooks.cs:620)

## Tombol aksi: Return to supplier

Tombol **Return to supplier** di form Goods Receipt hanya tampil bila `doc.DocStatus == DocStatus.Submitted && doc.Data.Rows("items").Any(r => r.Bool("is_stock_item")) && user.HasRole(ErpRoles.StockKeeper)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user).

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
- Rates: lihat `_shared-Rates.md`
- Replenishment: lihat `_shared-Replenishment.md`
- Scm: lihat `_shared-Scm.md`
- Stock: lihat `_shared-Stock.md`
- StockPlan: lihat `_shared-StockPlan.md`
- Uoms: lihat `_shared-Uoms.md`
