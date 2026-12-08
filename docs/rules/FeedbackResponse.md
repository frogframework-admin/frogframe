<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis 360 Feedback Response (FeedbackResponse)

Aturan yang dijalankan kode saat dokumen 360 Feedback Response (FeedbackResponse) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **FeedbackResponseHook**: Feedback Response: created by the system with the template's questions; the rater changes only scores and comments, and only while the review is in progress; submitting checks the required answers and updates the review's progress.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `answers`: "This 360 feedback is {status?.ToLowerInvariant() ?? "no longer open"}; answers can no longer be changed" — terjadi bila `status != MultiRater.InProgress` (FeedbackResponseHook, FeedbackHooks.cs:646)
- `answers[{i}].`: "Question {a.Dec("question_no")} needs an answer" — terjadi bila `!(!a.Bool("is_required")) && a.Str("answer_type") == "Comment" ? string.IsNullOrWhiteSpace(a.Str("comment")) : a.Dec("score") is < 1 or > 5` (FeedbackResponseHook, FeedbackHooks.cs:658)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
