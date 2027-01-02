<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Quotation (Quotation)

Aturan yang dijalankan kode saat dokumen Quotation (Quotation) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **QuotationMakeSalesOrderAction**: "Create sales order" action from an Accepted quotation.
- **QuotationHook**: Quotation: data from opportunity, default validity period, price from price list, default VAT; accepted → opportunity Won.
- **QuotationMakeInvoiceAction**: "Create Invoice" action from an accepted quotation (Finance role, since Sales does not create invoices).
- **ErpWorkflowApprovalNotifier**: Unified Inbox workflow notifications for all ERP workflow DocTypes outside the 7 self-service/shift-swap requests already handled by EssApprovalNotifier and ShiftSwapRequestHook and outside the help tickets (TicketNotifier). Resolves the next decision-makers directly from the compiled workflow transitions and notifies the requester/owner on final outcome.

## Tombol aksi gagal: Saat tombol aksi diklik

- "Sales order creation failed: {ex.Message}" (QuotationMakeSalesOrderAction, CrmExtraHooks.cs:126)
- "This quotation is still for a lead; convert the lead to a customer first" — terjadi bila `q.Str("customer") is null` (QuotationMakeInvoiceAction, CrmHooks.cs:254)
- "Invoice creation failed: {ex.Message}" (QuotationMakeInvoiceAction, CrmHooks.cs:274)

## Tombol aksi: Create sales order

Tombol **Create sales order** di form Quotation hanya tampil bila `doc.WorkflowState == "Accepted" && (user.HasRole(ErpRoles.CrmSales) || user.HasRole(ErpRoles.Manager))` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). "Create sales order" action from an Accepted quotation.

## Tombol aksi: Create Sales Invoice

Tombol **Create Sales Invoice** di form Quotation hanya tampil bila `doc.WorkflowState == "Accepted" && user.HasRole(ErpRoles.FinanceReceivable)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). "Create Invoice" action from an accepted quotation (Finance role, since Sales does not create invoices).

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
- Uoms: lihat `_shared-Uoms.md`
