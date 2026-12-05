<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Case Team (CaseTeam)

Aturan yang dijalankan kode saat dokumen Case Team (CaseTeam) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **CaseTeamHook**: Case team: member names from the employee records, no duplicate members, the supervisor is an active employee.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `members[{i}].employee`: "{employee} is listed twice" — terjadi bila `!seen.Add(employee)` (CaseTeamHook, CaseHooks.cs:277)
- `supervisor`: "{supervisor} has left the company" — terjadi bila `!(employee is null) && d.Str("supervisor") is { } supervisor && await m.GetAsync("Employee", supervisor, ct) is { } boss && boss.Data.Str("status") == Hr.Left` (CaseTeamHook, CaseHooks.cs:281)

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
