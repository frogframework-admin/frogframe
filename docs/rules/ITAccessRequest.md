<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis IT Access Request (ITAccessRequest)

Aturan yang dijalankan kode saat dokumen IT Access Request (ITAccessRequest) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ErpWorkflowApprovalNotifier**: Unified Inbox workflow notifications for all ERP workflow DocTypes outside the 7 self-service/shift-swap requests already handled by EssApprovalNotifier and ShiftSwapRequestHook and outside the help tickets (TicketNotifier). Resolves the next decision-makers directly from the compiled workflow transitions and notifies the requester/owner on final outcome.
- **ItRequestApproverHook**: IT requests that need a line manager: the approver is the manager of the employee the request is for, or the substitute the manager appointed (ResolveApproversAsync). Set while the request is a draft and again when it is submitted; afterwards only the delegation job moves it.

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- ItTicket: lihat `_shared-ItTicket.md`
- Masters: lihat `_shared-Masters.md`
