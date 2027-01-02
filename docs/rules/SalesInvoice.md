<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Sales Invoice (SalesInvoice)

Aturan yang dijalankan kode saat dokumen Sales Invoice (SalesInvoice) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **SalesInvoiceSalesRepHook**: Sales Invoice: sales rep (commission basis) from sales order → quotation → customer account owner; sales order must belong to the same customer.
- **SalesInvoiceDeliveryHook**: Sales invoice for a delivery note: same customer and order, one invoice per note.
- **SalesStockHook**: Sales invoices &amp; credit notes with Update stock: goods issued (invoice) / returned (credit note) at warehouse moving average; Dr COGS / Cr inventory (credit note: the reverse). Reversal on cancel follows the invoice journal (invoice Reversal hook).

## Validasi (dokumen ditolak): Pemeriksaan PrepareAsync

- `warehouse`: "Choose the warehouse for 'Update stock'" — terjadi bila `d.Str("warehouse") is null` (SalesStockHook, StockHooks.cs:688)

## Validasi (dokumen ditolak): Saat cancel

- `name`: "{c.Doc.Name} has payments or credit notes. Cancel those documents first." — terjadi bila `await OpenItems.HasSettlementAsync(ledger, c.Doc.TenantId, c.Doc.DocType, c.Doc.Name, ct)` (SalesInvoiceHook, InvoiceHooks.cs:299)

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `sales_order`: "{so.Name} belongs to another customer" — terjadi bila `so.Data.Str("customer") != d.Str("customer")` (SalesInvoiceSalesRepHook, CrmExtraHooks.cs:95)
- `delivery_note`: "{note.Name} is not submitted or has been cancelled" — terjadi bila `!(await m.GetAsync("DeliveryNote", d.Str("delivery_note"), ct) is not { } note) && note.DocStatus != DocStatus.Submitted` (SalesInvoiceDeliveryHook, OutboundHooks.cs:166)
- `delivery_note`: "{note.Name} belongs to another customer" — terjadi bila `!(await m.GetAsync("DeliveryNote", d.Str("delivery_note"), ct) is not { } note) && note.Data.Str("customer") != d.Str("customer")` (SalesInvoiceDeliveryHook, OutboundHooks.cs:167)
- `delivery_note`: "{note.Name} is already billed with {inv.Name}" — terjadi bila `!(await m.GetAsync("DeliveryNote", d.Str("delivery_note"), ct) is not { } note) && await Delivered.InvoiceOfAsync(m, note.Name, ct) is { } inv && inv.Name != c.Doc.Name` (SalesInvoiceDeliveryHook, OutboundHooks.cs:169)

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
