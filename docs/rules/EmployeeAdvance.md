<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Employee Advance (EmployeeAdvance)

Aturan yang dijalankan kode saat dokumen Employee Advance (EmployeeAdvance) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **EmployeeAdvanceHook**: Employee Advance. Approved: Dr advance account / Cr payable to employee (both are open items belonging to this document). Payment Entry "Pay" settles the payable; Expense Claim accounts for the advance; any remainder is returned via Payment Entry "Receive".
- **ErpWorkflowApprovalNotifier**: Unified Inbox workflow notifications for all ERP workflow DocTypes outside the 7 self-service/shift-swap requests already handled by EssApprovalNotifier and ShiftSwapRequestHook and outside the help tickets (TicketNotifier). Resolves the next decision-makers directly from the compiled workflow transitions and notifies the requester/owner on final outcome.

## Validasi (dokumen ditolak): Saat cancel

- `name`: "{c.Doc.Name} has been paid or settled; cancel those documents first" — terjadi bila `await OpenItems.HasSettlementAsync(ledger, c.Doc.TenantId, c.Doc.DocType, c.Doc.Name, ct)` (EmployeeAdvanceHook, EmployeeFinanceHooks.cs:72)

## Validasi (dokumen ditolak): Setelah simpan/submit (posting, efek ke dokumen lain)

- `advance_account`: "The advance account is not set" — terjadi bila `!(!Approval.JustApproved(c))` (EmployeeAdvanceHook, EmployeeFinanceHooks.cs:59)
- `company`: "The company's default payable account is not set" — terjadi bila `!(!Approval.JustApproved(c))` (EmployeeAdvanceHook, EmployeeFinanceHooks.cs:60)

## Aturan bersama yang juga berlaku

- Accounts: lihat `_shared-Accounts.md`
- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
- Periods: lihat `_shared-Periods.md`
- Posting: lihat `_shared-Posting.md`
