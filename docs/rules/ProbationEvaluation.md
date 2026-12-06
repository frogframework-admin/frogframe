<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Probation Evaluation (ProbationEvaluation)

Aturan yang dijalankan kode saat dokumen Probation Evaluation (ProbationEvaluation) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ProbationEvaluationHook**: Probation Evaluation: auto-fill reviewer, validate extension date, and update Employee or create draft EmployeeSeparation on submit.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `employee`: "You cannot evaluate your own probation" — terjadi bila `string.IsNullOrEmpty(me) || me == empId` (ProbationEvaluationHook, HrHooks.cs:1685)
- `reviewer`: "Only the employee's direct manager (or HR) can evaluate this probation" — terjadi bila `!(string.IsNullOrEmpty(me) || me == empId) && d.Str("reviewer") != manager || me != manager` (ProbationEvaluationHook, HrHooks.cs:1687)
- `extended_until`: "Extended until date must be after the probation end date" — terjadi bila `ext is not null && end is not null && ext <= end` (ProbationEvaluationHook, HrHooks.cs:1695)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
