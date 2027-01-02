<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis IT Incident (ITIncident)

Aturan yang dijalankan kode saat dokumen IT Incident (ITIncident) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ITIncidentHook**: IT incident: the assignment group follows the category when none was chosen, and each step records its time (first response, resolved, closed) and how often the incident was reopened.
- **TicketNotifier**: Inbox notifications (and so push) of help tickets: HR cases, IT incidents and IT service requests. The people who handle a ticket (assignee, otherwise the team) hear of a new ticket, an answer and a reopened one; the employee hears when it is taken up, when a question waits for them, when there is a reply and when it is resolved. Never the person who acted.

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- ItTicket: lihat `_shared-ItTicket.md`
- Masters: lihat `_shared-Masters.md`
