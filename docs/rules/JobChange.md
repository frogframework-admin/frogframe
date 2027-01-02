<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Job Change (JobChange)

Aturan yang dijalankan kode saat dokumen Job Change (JobChange) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ErpWorkflowApprovalNotifier**: Unified Inbox workflow notifications for all ERP workflow DocTypes outside the 7 self-service/shift-swap requests already handled by EssApprovalNotifier and ShiftSwapRequestHook and outside the help tickets (TicketNotifier). Resolves the next decision-makers directly from the compiled workflow transitions and notifies the requester/owner on final outcome.
- **JobChangeHook**: Job Change: applied to Employee on the effective date (immediately if today or past, otherwise by the daily job).

## Validasi (dokumen ditolak): Saat cancel

- `name`: "This change has already been applied to the employee; create a new Job Change to reverse it" — terjadi bila `emp?.Data.Str("last_job_change") == c.Doc.Name` (JobChangeHook, HrHooks.cs:1089)

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `effective_date`: "The effective date is before the employee's date of joining" — terjadi bila `d.Date("effective_date") is { } eff && emp.Data.Date("hire_date") is { } hire && eff < hire` (JobChangeHook, HrHooks.cs:1063)
- `new_position`: "Position {np} is {pos.Data.Str("status")}" — terjadi bila `pos.Data.Str("status") is "Closed" or "Frozen"` (JobChangeHook, HrHooks.cs:1067)
- `new_position`: "Head position {np} is still filled by {holder.Name}" — terjadi bila `pos.Data.Bool("is_manager_position") && await Hr.HolderAsync(m, np, emp.Name, ct) is { } holder && holder.Data.Str("position") == np` (JobChangeHook, HrHooks.cs:1069)

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
