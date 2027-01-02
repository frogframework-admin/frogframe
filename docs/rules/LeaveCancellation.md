<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Leave Cancellation (LeaveCancellation)

Aturan yang dijalankan kode saat dokumen Leave Cancellation (LeaveCancellation) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **EssApprovalNotifier**: Inbox notifications for self-service requests: the next approver (supervisor, project approver or the HR role) when a request reaches their stage, and the requester when it is decided. The ESS app shows them and links to the approval; the push to the phone follows from the inbox (EssPushQueue).
- **LeaveCancellationHook**: Request of an employee to cancel their own approved leave that has not started yet. The line approver (or HR) decides; an approved request cancels the leave application (LeaveCancellationApply), which returns the days to the balance and restores the daily schedule. Until then the leave stays approved. Leave that has started is changed by HR.

## Validasi (dokumen ditolak): Pemeriksaan CheckLeaveAsync

- `leave_application`: "{leave.Name} is not a leave of this employee" — terjadi bila `leave.Data.Str("employee") != d.Str("employee")` (LeaveCancellationHook, HrHooks.cs:1542)
- `leave_application`: "{leave.Name} is {leave.WorkflowState ?? "Draft"}: only approved leave needs a cancellation request" — terjadi bila `leave.WorkflowState != Approval.Approved` (LeaveCancellationHook, HrHooks.cs:1544)
- `leave_application`: "{leave.Name} has already started: ask HR to change it" — terjadi bila `leave.Data.Date("from_date") is not { } from || from <= Hr.Today(clock)` (LeaveCancellationHook, HrHooks.cs:1546)

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `leave_application`: "{other.Name} already asks to cancel this leave ({other.WorkflowState})" — terjadi bila `!(c.Doc.DocStatus != DocStatus.Draft || d.Str("leave_application") is null) && other is not null` (LeaveCancellationHook, HrHooks.cs:1517)

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
