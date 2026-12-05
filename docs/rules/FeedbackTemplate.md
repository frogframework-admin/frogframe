<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Feedback Template (FeedbackTemplate)

Aturan yang dijalankan kode saat dokumen Feedback Template (FeedbackTemplate) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **FeedbackTemplateHook**: Feedback Template: at least one rating question; sensible rater limits.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `questions`: "Add at least one rating question" — terjadi bila `!d.Rows("questions").Any(q => q.Str("answer_type") != "Comment")` (FeedbackTemplateHook, FeedbackHooks.cs:230)
- `anonymity_threshold`: "The anonymity threshold must be at least 2" — terjadi bila `d.Dec("anonymity_threshold") < 2` (FeedbackTemplateHook, FeedbackHooks.cs:231)
- `max_raters`: "Maximum raters must leave room for self, manager and the minimum peers and direct reports" — terjadi bila `d.Dec("max_raters") > 0 && d.Dec("max_raters") < 2 + d.Dec("min_peers") + d.Dec("min_direct_reports")` (FeedbackTemplateHook, FeedbackHooks.cs:233)
