<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Expense Claim (ExpenseClaim)

Aturan yang dijalankan kode saat dokumen Expense Claim (ExpenseClaim) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ExpenseClaimHook**: Expense Claim. Save: line account &amp; cost center from expense type/employee, limits &amp; receipts, advance amount deducted. Approved: Dr expense / Cr payable to employee (net, open item of this claim) / Cr advance (open item of the advance).
- **EssApprovalNotifier**: Inbox notifications for self-service requests: the next approver (supervisor, project approver or the HR role) when a request reaches their stage, and the requester when it is decided. The ESS app shows them and links to the approval; the push to the phone follows from the inbox (EssPushQueue).

## Validasi (dokumen ditolak): Pemeriksaan AdvanceAsync

- `advance_settled`: "Choose the advance being settled" — terjadi bila `settle != 0` (ExpenseClaimHook, EmployeeFinanceHooks.cs:106)
- `employee_advance`: "{adv.Name} belongs to another employee" — terjadi bila `adv.Data.Str("employee") != d.Str("employee")` (ExpenseClaimHook, EmployeeFinanceHooks.cs:107)
- `employee_advance`: "{adv.Name} is not approved" — terjadi bila `adv.WorkflowState != Approval.Approved` (ExpenseClaimHook, EmployeeFinanceHooks.cs:108)
- `advance_settled`: "The advance deduction cannot exceed the total claimed; return the unused advance through a Payment Entry" — terjadi bila `settle > total` (ExpenseClaimHook, EmployeeFinanceHooks.cs:109)
- `advance_settled`: "Exceeds the open balance of advance {adv.Name} ({(open is null ? 0m : open.NetBase):N2})" — terjadi bila `settle > 0 && (open is null || settle > open.NetBase)` (ExpenseClaimHook, EmployeeFinanceHooks.cs:111)

## Validasi (dokumen ditolak): Saat cancel

- `name`: "{c.Doc.Name} has been paid; cancel the payment first" — terjadi bila `await OpenItems.HasSettlementAsync(ledger, c.Doc.TenantId, c.Doc.DocType, c.Doc.Name, ct)` (ExpenseClaimHook, EmployeeFinanceHooks.cs:194)

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `{p}.receipt`: "{type.Name} requires a receipt" — terjadi bila `!(type is null) && type.Data.Bool("requires_receipt") && r.Str("receipt") is null` (ExpenseClaimHook, EmployeeFinanceHooks.cs:149)
- `{p}.amount`: "Exceeds the {type.Name} limit ({max})" — terjadi bila `!(type is null) && max > 0 && r.Dec("amount") > max` (ExpenseClaimHook, EmployeeFinanceHooks.cs:151)
- `{p}.amount`: "Amount must be greater than 0" — terjadi bila `!(type is null) && r.Dec("amount") <= 0` (ExpenseClaimHook, EmployeeFinanceHooks.cs:152)

## Validasi (dokumen ditolak): Setelah simpan/submit (posting, efek ke dokumen lain)

- `payable_account`: "The employee payable account is not set" — terjadi bila `!(!Approval.JustApproved(c))` (ExpenseClaimHook, EmployeeFinanceHooks.cs:173)
- `items`: "The line expense account is not set" — terjadi bila `g.Key.Acc tidak ditemukan/kosong` (ExpenseClaimHook, EmployeeFinanceHooks.cs:178)
- `employee_advance`: "The advance account is not set" — terjadi bila `!(!Approval.JustApproved(c)) && settle > 0 && adv is not null` (ExpenseClaimHook, EmployeeFinanceHooks.cs:184)

## Aturan bersama yang juga berlaku

- Accounts: lihat `_shared-Accounts.md`
- Approval: lihat `_shared-Approval.md`
- BudgetControl: lihat `_shared-BudgetControl.md`
- Masters: lihat `_shared-Masters.md`
- Periods: lihat `_shared-Periods.md`
- Posting: lihat `_shared-Posting.md`
