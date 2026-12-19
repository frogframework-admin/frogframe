<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Succession Plan (SuccessionPlan)

Aturan yang dijalankan kode saat dokumen Succession Plan (SuccessionPlan) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **SuccessionPlanHook**: Succession Plan: one active plan per position; candidates must be unique and not the current incumbent.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `position`: "Position {pos} already has active succession plan {dup.Name}" — terjadi bila `dup is not null` (SuccessionPlanHook, TalentHooks.cs:396)
- `candidates`: "{g.Key} is listed more than once" (SuccessionPlanHook, TalentHooks.cs:407)
- `candidates`: "Current incumbent {emp} cannot be listed as a succession candidate" — terjadi bila `!(string.IsNullOrEmpty(emp)) && emp == incumbent` (SuccessionPlanHook, TalentHooks.cs:414)
- `candidates`: "Candidate {emp} has already left the company" — terjadi bila `!(string.IsNullOrEmpty(emp)) && empDoc?.Data.Str("status") == Hr.Left` (SuccessionPlanHook, TalentHooks.cs:417)

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
