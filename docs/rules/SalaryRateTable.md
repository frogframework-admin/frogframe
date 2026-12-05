<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Salary Rate Table (SalaryRateTable)

Aturan yang dijalankan kode saat dokumen Salary Rate Table (SalaryRateTable) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **SalaryRateTableHook**: Salary Rate Table: ranges must run upward and rows with the same keys and date must not overlap.

## Validasi (dokumen ditolak): Pemeriksaan K

- `rows[{r.Index}].to_value`: "'Up to' must be greater than 'From'" (SalaryRateTableHook, PayrollHooks.cs:266)
- `rows[{b.Index}].from_value`: "Row {b.Index + 1} overlaps row {a.Index + 1} (same keys and valid-from date)" — terjadi bila `overlap` (SalaryRateTableHook, PayrollHooks.cs:275)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
- Payroll: lihat `_shared-Payroll.md`
