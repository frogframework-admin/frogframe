<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Training Event (TrainingEvent)

Aturan yang dijalankan kode saat dokumen Training Event (TrainingEvent) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **TrainingEventHook**: Training Event: unique participants, participant names, attendance count, auto-fill from Training Program, and sync competencies upon completion.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `attendees`: "{g.Key} is listed more than once" (TrainingEventHook, TalentHooks.cs:582)

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
