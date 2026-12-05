<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Salary Assignment (SalaryAssignment)

Aturan yang dijalankan kode saat dokumen Salary Assignment (SalaryAssignment) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **SalaryAssignmentHook**: Penugasan gaji: komponen di tabel pendapatan harus Earning, di tabel potongan harus Deduction; satu per (karyawan, tanggal berlaku). Komponen formula dan komponen tunjangan pajak dihitung di payslip, jadi tidak boleh diketik di sini.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `{table}[{i}].salary_component`: "{name} is a {t.ToLowerInvariant()}, not a {type.ToLowerInvariant()}" — terjadi bila `!(comp is null) && comp.Data.Str("component_type") is { } t && t != type` (SalaryAssignmentHook, PayrollHooks.cs:160)
- `{table}[{i}].salary_component`: "{name} is calculated by formula on every payslip; remove it here" — terjadi bila `!(comp is null) && comp.Data.Str("calculation_type") == "Formula"` (SalaryAssignmentHook, PayrollHooks.cs:162)
- `{table}[{i}].salary_component`: "{name} is the tax allowance; it is calculated on the payslip when the PPh 21 method is Gross-up" — terjadi bila `!(comp is null) && name == taxAllowance` (SalaryAssignmentHook, PayrollHooks.cs:164)
- `tax_method`: "Set the tax allowance component in Payroll Settings first" — terjadi bila `!(comp is null) && d.Str("tax_method") == "Gross-up" && taxAllowance is null` (SalaryAssignmentHook, PayrollHooks.cs:168)
- `from_date`: "{dup.Name} already starts on this date for this employee" — terjadi bila `!(comp is null) && dup is not null` (SalaryAssignmentHook, PayrollHooks.cs:171)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
- Payroll: lihat `_shared-Payroll.md`
