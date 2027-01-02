<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Leave Application (LeaveApplication)

Aturan yang dijalankan kode saat dokumen Leave Application (LeaveApplication) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **EssApprovalNotifier**: Inbox notifications for self-service requests: the next approver (supervisor, project approver or the HR role) when a request reaches their stage, and the requester when it is decided. The ESS app shows them and links to the approval; the push to the phone follows from the inbox (EssPushQueue).
- **LeaveApplicationHook**: Leave application: calculated &amp; validated on save and before approval transition. When approved, updates materialized EmployeeDailySchedule rows to LEAVE and checks shift manpower coverage.

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- LeaveMath: lihat `_shared-LeaveMath.md`
- Masters: lihat `_shared-Masters.md`
- WsmLeaveSync: lihat `_shared-WsmLeaveSync.md`
