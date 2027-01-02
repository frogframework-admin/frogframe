<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis IT Service Request (ITServiceRequest)

Aturan yang dijalankan kode saat dokumen IT Service Request (ITServiceRequest) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ErpWorkflowApprovalNotifier**: Unified Inbox workflow notifications for all ERP workflow DocTypes outside the 7 self-service/shift-swap requests already handled by EssApprovalNotifier and ShiftSwapRequestHook and outside the help tickets (TicketNotifier). Resolves the next decision-makers directly from the compiled workflow transitions and notifies the requester/owner on final outcome.
- **ItRequestApproverHook**: IT requests that need a line manager: the approver is the manager of the employee the request is for, or the substitute the manager appointed (ResolveApproversAsync). Set while the request is a draft and again when it is submitted; afterwards only the delegation job moves it.
- **TicketNotifier**: Inbox notifications (and so push) of help tickets: HR cases, IT incidents and IT service requests. The people who handle a ticket (assignee, otherwise the team) hear of a new ticket, an answer and a reopened one; the employee hears when it is taken up, when a question waits for them, when there is a reply and when it is resolved. Never the person who acted.

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- ItTicket: lihat `_shared-ItTicket.md`
- Masters: lihat `_shared-Masters.md`
