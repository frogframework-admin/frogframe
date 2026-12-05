<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Appraisal Cycle (AppraisalCycle)

Aturan yang dijalankan kode saat dokumen Appraisal Cycle (AppraisalCycle) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **AppraisalCycleLaunch360Action**: Appraisal Cycle → "Launch 360 feedback": one review (status Nominating) per employee with an appraisal in the cycle who has none yet, with the cycle's template and due date; the employees are asked to nominate raters.

## Tombol aksi gagal: Saat tombol aksi diklik

- "Set the 360 feedback template first." — terjadi bila `!IsVisible(ctx.User, ctx.Doc)` (AppraisalCycleLaunch360Action, FeedbackHooks.cs:704)
- "Set the 360 feedback due date first." — terjadi bila `!(!IsVisible(ctx.User, ctx.Doc)) && ctx.Doc.Data.Str("feedback_due_date") is not { } due` (AppraisalCycleLaunch360Action, FeedbackHooks.cs:705)

## Tombol aksi: Launch 360 feedback

Tombol **Launch 360 feedback** di form Appraisal Cycle hanya tampil bila `MultiRater.IsHr(user) && doc.Data.Str("feedback_template") is not null && doc.Data.Str("status") != "Closed"` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). Appraisal Cycle → "Launch 360 feedback": one review (status Nominating) per employee with an appraisal in the cycle who has none yet, with the cycle's template and due date; the employees are asked to nominate raters.

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
