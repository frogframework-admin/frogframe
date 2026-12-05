<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis 1:1 Check-in (OneOnOne)

Aturan yang dijalankan kode saat dokumen 1:1 Check-in (OneOnOne) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **OneOnOneHook**: 1:1 check-in. Manager is copied from the employee record when the check-in is created and kept afterwards. Only the employee and the manager may change the record (HR-Talent may correct it). Each side writes only its own notes. Completed and cancelled check-ins are locked. Goal progress is copied to the check-in when it is saved, and action items get an owner and status by default.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `employee`: "Only the employee, their manager or HR-Talent can change this check-in" — terjadi bila `!isEmployee && !isManager && !isHr` (OneOnOneHook, GoalHooks.cs:145)
- `status`: "Completed or cancelled check-ins are locked; only HR-Talent can correct them" — terjadi bila `!(!isEmployee && !isManager && !isHr) && prevStatus is "Completed" or "Cancelled" && !isHr` (OneOnOneHook, GoalHooks.cs:149)
- `manager_notes`: "Only the manager writes the manager notes" — terjadi bila `!(!isEmployee && !isManager && !isHr) && !(prevStatus is "Completed" or "Cancelled" && !isHr) && !isManager && !isHr && prev?.Str("manager_notes") != d.Str("manager_notes")` (OneOnOneHook, GoalHooks.cs:152)
- `employee_notes`: "Only the employee writes the employee notes" — terjadi bila `!(!isEmployee && !isManager && !isHr) && !(prevStatus is "Completed" or "Cancelled" && !isHr) && !(!isManager && !isHr && prev?.Str("manager_notes") != d.Str("manager_notes")) && !isEmployee && !isHr && prev?.Str("employee_notes") != d.Str("employee_notes")` (OneOnOneHook, GoalHooks.cs:154)
- `action_items`: "Every action item needs a description" — terjadi bila `a.Str("action") is null` (OneOnOneHook, GoalHooks.cs:169)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
