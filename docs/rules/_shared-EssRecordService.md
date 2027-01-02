<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama EssRecordService

Dipakai oleh: beberapa proses (job/event).

Records of the signed-in employee in the ESS app: yearly tax, own HR documents, training, joining and leaving checklists and the self review of an appraisal. Reads only rows of the employee; changes go through DocumentService as the employee. Documentation: docs/guides/ess-mobile-api.md sections 26–30.

## Validasi (dokumen ditolak)

- `title`: "Choose a program or say which training" — terjadi bila `string.IsNullOrWhiteSpace(req.TrainingProgram) && string.IsNullOrWhiteSpace(req.Title)` (EssRecordService, EssRecords.cs:148)
- `justification`: "Say why you need it" — terjadi bila `string.IsNullOrWhiteSpace(req.Justification)` (EssRecordService, EssRecords.cs:149)
- `name`: "The self review was already sent" — terjadi bila `doc.WorkflowState is not (null or "Draft")` (EssRecordService, EssRecords.cs:225)
- `{path}[{s.Index}]`: "There is no such row" — terjadi bila `s.Index < 0 || s.Index >= rows.Count` (EssRecordService, EssRecords.cs:234)
- `{path}[{s.Index}]`: "Give a score from 1 to 5" — terjadi bila `s.SelfScore is < 1 or > 5` (EssRecordService, EssRecords.cs:235)
- `goals`: "{open} score(s) are still empty" — terjadi bila `open > 0` (EssRecordService, EssRecords.cs:251)
