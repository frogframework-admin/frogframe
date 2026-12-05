<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Announcement (Announcement)

Aturan yang dijalankan kode saat dokumen Announcement (Announcement) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **AnnouncementHook**: Announcement: number of acknowledgments; acknowledgment rows come only from the "I have read this" action.
- **AnnouncementAcknowledgeAction**: "I have read this": records the employee once on a mandatory announcement.

## Tombol aksi gagal: Saat tombol aksi diklik

- "Your account is not linked to an employee." — terjadi bila `string.IsNullOrEmpty(empId)` (AnnouncementAcknowledgeAction, AnnouncementHooks.cs:95)
- "Please try again." — terjadi bila `!(string.IsNullOrEmpty(empId)) && !(Announcements.Acknowledged(current, empId))` (AnnouncementAcknowledgeAction, AnnouncementHooks.cs:117)

## Tombol aksi: I have read this

Tombol **I have read this** di form Announcement hanya tampil bila `Announcements.NeedsAcknowledgment(doc, user.Attr("employee"))` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). "I have read this": records the employee once on a mandatory announcement.

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
