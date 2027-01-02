<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Purchase Invoice (PurchaseInvoice)

Aturan yang dijalankan kode saat dokumen Purchase Invoice (PurchaseInvoice) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **PurchaseInvoicePoHook**: Purchase Invoice with PO: supplier must match, lines copied from PO when empty; 3-way match checked on submit (billed total ≤ received value).
- **PurchaseStockHook**: Purchase invoices &amp; stock items. Update stock: stock lines are posted to the warehouse inventory account (inbound at line amount × exchange rate). With PO and without Update stock: stock lines go to the goods-received-not-billed account (receipt is via Goods Receipt). Debit notes (return to supplier) do not change stock: the goods leave with a Supplier Return. Registered before PurchaseInvoiceHook so line accounts are populated when the invoice hook fills in the remaining accounts.

## Validasi (dokumen ditolak): Saat cancel

- `name`: "{c.Doc.Name} has payments or debit notes. Cancel those documents first." — terjadi bila `await OpenItems.HasSettlementAsync(ledger, c.Doc.TenantId, c.Doc.DocType, c.Doc.Name, ct)` (PurchaseInvoiceHook, InvoiceHooks.cs:343)

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `purchase_order`: "{po.Name} belongs to another supplier" — terjadi bila `!(await m.GetAsync("PurchaseOrder", d.Str("purchase_order"), ct) is not { } po) && po.Data.Str("vendor") != d.Str("vendor")` (PurchaseInvoicePoHook, ProcurementHooks.cs:240)
- `warehouse`: "Choose the warehouse for 'Update stock'" — terjadi bila `d.Str("warehouse") is null` (PurchaseStockHook, StockHooks.cs:754)
- `update_stock`: "{po} is already received with goods receipts; untick 'Update stock' so the invoice clears 'stock received not billed'" — terjadi bila `!(d.Str("warehouse") is null) && d.Str("purchase_order") is { } po && (await m.QueryAsync("GoodsReceipt", [new FilterClause("purchase_order", "=", po)], ct, take: 50)) .Any(g => g.DocStatus == DocStatus.Submitted && g.Data.Rows("items").Any(r => r.Bool("is_stock_item")))` (PurchaseStockHook, StockHooks.cs:757)
- `update_stock`: "Debit notes do not move stock; return the goods with a Supplier Return, or issue them with a Material Issue stock entry" — terjadi bila `d.Bool("update_stock")` (PurchaseStockHook, StockHooks.cs:801)

## Validasi (dokumen ditolak): Setelah simpan/submit (posting, efek ke dokumen lain)

- `purchase_order`: "3-way match: {po.Name} billed {billed} exceeds the received value {received}; record the goods receipt first" — terjadi bila `!(c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) && !(await m.GetAsync("PurchaseOrder", c.Doc.Data.Str("purchase_order"), ct) is not { } po) && !(mode == "Off") && !(billed <= received + 1m) && mode == "Stop"` (PurchaseInvoicePoHook, ProcurementHooks.cs:263)

## Peringatan (dokumen tetap tersimpan): Saat simpan/submit (validasi)

- "{item.Name} is a stock item but this invoice does not update stock; it is booked to {r.Str("expense_account") ?? "the expense account"}" (PurchaseStockHook, StockHooks.cs:768)

## Peringatan (dokumen tetap tersimpan): Setelah simpan/submit (posting, efek ke dokumen lain)

- "3-way match: {po.Name} billed {billed} exceeds the received value {received}" — terjadi bila `!(c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) && !(await m.GetAsync("PurchaseOrder", c.Doc.Data.Str("purchase_order"), ct) is not { } po) && !(mode == "Off") && !(billed <= received + 1m) && !(mode == "Stop")` (PurchaseInvoicePoHook, ProcurementHooks.cs:264)

## Aturan bersama yang juga berlaku

- Accounts: lihat `_shared-Accounts.md`
- Approval: lihat `_shared-Approval.md`
- BudgetControl: lihat `_shared-BudgetControl.md`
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
- InvoiceCore: lihat `_shared-InvoiceCore.md`
- LeaveMath: lihat `_shared-LeaveMath.md`
- Masters: lihat `_shared-Masters.md`
- Overtime: lihat `_shared-Overtime.md`
- PaymentRunExecutor: lihat `_shared-PaymentRunExecutor.md`
- Payroll: lihat `_shared-Payroll.md`
- Periods: lihat `_shared-Periods.md`
- Posting: lihat `_shared-Posting.md`
- Procure: lihat `_shared-Procure.md`
- Rates: lihat `_shared-Rates.md`
- Replenishment: lihat `_shared-Replenishment.md`
- Scm: lihat `_shared-Scm.md`
- Stock: lihat `_shared-Stock.md`
- StockPlan: lihat `_shared-StockPlan.md`
- Uoms: lihat `_shared-Uoms.md`
