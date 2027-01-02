<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Announcement (Announcement)

Aturan yang dijalankan kode saat dokumen Announcement (Announcement) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **AnnouncementHook**: Announcement: number of acknowledgments; acknowledgment rows come only from the "I have read this" action, the time employees were notified only from the job.
- **AnnouncementAcknowledgeAction**: "I have read this": records the employee once on a mandatory announcement.

## Tombol aksi gagal: Saat tombol aksi diklik

- "Your account is not linked to an employee." — terjadi bila `string.IsNullOrEmpty(empId)` (AnnouncementAcknowledgeAction, AnnouncementHooks.cs:128)
- "Please try again." — terjadi bila `!(string.IsNullOrEmpty(empId))` (AnnouncementAcknowledgeAction, AnnouncementHooks.cs:131)

## Tombol aksi: I have read this

Tombol **I have read this** di form Announcement hanya tampil bila `Announcements.NeedsAcknowledgment(doc, user.Attr("employee"))` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). "I have read this": records the employee once on a mandatory announcement.

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- EssAdvanceService: lihat `_shared-EssAdvanceService.md`
- EssAttendanceService: lihat `_shared-EssAttendanceService.md`
- EssClaimService: lihat `_shared-EssClaimService.md`
- EssEndpoints: lihat `_shared-EssEndpoints.md`
- EssFeedbackService: lihat `_shared-EssFeedbackService.md`
- EssGoalService: lihat `_shared-EssGoalService.md`
- EssMobileEndpoints: lihat `_shared-EssMobileEndpoints.md`
- EssRequestService: lihat `_shared-EssRequestService.md`
- FaceTemplates: lihat `_shared-FaceTemplates.md`
- LeaveMath: lihat `_shared-LeaveMath.md`
- Masters: lihat `_shared-Masters.md`
- Overtime: lihat `_shared-Overtime.md`
