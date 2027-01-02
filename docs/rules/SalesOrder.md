<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Sales Order (SalesOrder)

Aturan yang dijalankan kode saat dokumen Sales Order (SalesOrder) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **SalesOrderHook**: Sales Order: populated from an Accepted quotation, price from price list, default VAT; billing status is computed on load.
- **SalesOrderMakeInvoiceAction**: "Create Sales Invoice" action from a sales order (remaining unbilled quantity is billed in full; adjust qty in draft for partial billing).
- **SalesOrderFulfilmentHook**: Sales order: UOM conversion on lines and delivery status.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `quotation`: "{q.Name} is {q.WorkflowState}; only an accepted quotation becomes an order" — terjadi bila `c.Doc.DocStatus == DocStatus.Draft && q.WorkflowState is not ("Accepted" or "Billed")` (SalesOrderHook, CrmExtraHooks.cs:55)
- `quotation`: "This quotation is still for a lead; convert the lead to a customer first" — terjadi bila `q.Data.Str("customer") is null` (SalesOrderHook, CrmExtraHooks.cs:56)

## Tombol aksi gagal: Saat tombol aksi diklik

- "Every quantity on {ctx.Doc.Name} is already billed" — terjadi bila `items.Count == 0` (SalesOrderMakeInvoiceAction, CrmExtraHooks.cs:147)
- "Invoice creation failed: {ex.Message}" (SalesOrderMakeInvoiceAction, CrmExtraHooks.cs:165)
- "Set the default warehouse in Stock Settings, or create the pick list by hand" — terjadi bila `wh is null` (SalesOrderMakePickListAction, OutboundHooks.cs:194)

## Tombol aksi: Create Sales Invoice

Tombol **Create Sales Invoice** di form Sales Order hanya tampil bila `doc.DocStatus == DocStatus.Submitted && doc.Data.Str("billing_status") != "Fully billed" && user.HasRole(ErpRoles.FinanceReceivable)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). "Create Sales Invoice" action from a sales order (remaining unbilled quantity is billed in full; adjust qty in draft for partial billing).

## Tombol aksi: Create delivery note

Tombol **Create delivery note** di form Sales Order hanya tampil bila `doc.DocStatus == DocStatus.Submitted && doc.Data.Str("delivery_status") is "Not delivered" or "Partly delivered" && user.HasRole(ErpRoles.StockKeeper)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user).

## Tombol aksi: Create pick list

Tombol **Create pick list** di form Sales Order hanya tampil bila `doc.DocStatus == DocStatus.Submitted && doc.Data.Str("delivery_status") is "Not delivered" or "Partly delivered" && user.HasRole(ErpRoles.StockKeeper)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user).

## Tombol aksi: Reserve stock

Tombol **Reserve stock** di form Sales Order hanya tampil bila `doc.DocStatus == DocStatus.Submitted && doc.Data.Str("delivery_status") is "Not delivered" or "Partly delivered" && (user.HasRole(ErpRoles.StockKeeper) || user.HasRole(ErpRoles.CrmSales))` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user).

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
- Procure: lihat `_shared-Procure.md`
- Replenishment: lihat `_shared-Replenishment.md`
- Scm: lihat `_shared-Scm.md`
- Stock: lihat `_shared-Stock.md`
- Uoms: lihat `_shared-Uoms.md`
