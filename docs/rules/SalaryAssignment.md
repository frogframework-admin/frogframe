<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Salary Assignment (SalaryAssignment)

Aturan yang dijalankan kode saat dokumen Salary Assignment (SalaryAssignment) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **SalaryAssignmentHook**: Salary Assignment: components in the earnings table must be Earning, in deductions table must be Deduction; one per (employee, effective date). Formula components and tax allowance components are computed on the payslip, so they cannot be entered here.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `{table}[{i}].salary_component`: "{name} is a {t.ToLowerInvariant()}, not a {type.ToLowerInvariant()}" — terjadi bila `!(comp is null) && comp.Data.Str("component_type") is { } t && t != type` (SalaryAssignmentHook, PayrollHooks.cs:161)
- `{table}[{i}].salary_component`: "{name} is calculated by formula on every payslip; remove it here" — terjadi bila `!(comp is null) && comp.Data.Str("calculation_type") == "Formula"` (SalaryAssignmentHook, PayrollHooks.cs:163)
- `{table}[{i}].salary_component`: "{name} is the tax allowance; it is calculated on the payslip when the PPh 21 method is Gross-up" — terjadi bila `!(comp is null) && name == taxAllowance` (SalaryAssignmentHook, PayrollHooks.cs:165)
- `tax_method`: "Set the tax allowance component in Payroll Settings first" — terjadi bila `!(comp is null) && d.Str("tax_method") == "Gross-up" && taxAllowance is null` (SalaryAssignmentHook, PayrollHooks.cs:169)
- `from_date`: "{dup.Name} already starts on this date for this employee" — terjadi bila `!(comp is null) && dup is not null` (SalaryAssignmentHook, PayrollHooks.cs:172)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
- Payroll: lihat `_shared-Payroll.md`
