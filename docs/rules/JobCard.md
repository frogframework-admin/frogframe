<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Job Card (JobCard)

Aturan yang dijalankan kode saat dokumen Job Card (JobCard) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `work_order`: "{wo.Name} is not submitted or has been cancelled" — terjadi bila `wo.DocStatus != DocStatus.Submitted` (JobCardHook, ManufacturingHooks.cs:328)
- `operation`: "{wo.Name} has these operations: {string.Join(", ", operations.Select(o => o.Str("operation")))}" — terjadi bila `operations.FirstOrDefault(o => string.Equals(o.Str("operation"), d.Str("operation"), StringComparison.OrdinalIgnoreCase)) is not { } op` (JobCardHook, ManufacturingHooks.cs:331)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
