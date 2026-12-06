<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Additional Salary (AdditionalSalary)

Aturan yang dijalankan kode saat dokumen Additional Salary (AdditionalSalary) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **AdditionalSalaryHook**: One-time monthly adjustment (earning or deduction) pulled automatically into new Payslips for the derived period. Rejects Formula components, tax allowance components, non-positive amounts, and company mismatches.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `payroll_date`: "Payroll date is required" (AdditionalSalaryHook, PayrollHooks.cs:194)
- `amount`: "Amount must be greater than zero" — terjadi bila `amount <= 0m` (AdditionalSalaryHook, PayrollHooks.cs:199)
- `salary_component`: "{comp.Name} is calculated by formula on every payslip and cannot be added as Additional Salary" — terjadi bila `comp.Data.Str("calculation_type") == "Formula"` (AdditionalSalaryHook, PayrollHooks.cs:208)
- `salary_component`: "{comp.Name} is the tax allowance; it is calculated on the payslip when the PPh 21 method is Gross-up" — terjadi bila `comp.Name == taxAllowance` (AdditionalSalaryHook, PayrollHooks.cs:210)
- `salary_component`: "{comp.Name} belongs to company {compCo}, not {empCo}" — terjadi bila `comp.Data.Str("company") is { } compCo && emp.Data.Str("company") is { } empCo && compCo != empCo` (AdditionalSalaryHook, PayrollHooks.cs:212)
- `salary_component`: "Set the GL account of deduction component {comp.Name}" — terjadi bila `compType == "Deduction" && !comp.Data.Bool("is_pay_cut") && comp.Data.Str("account") is null` (AdditionalSalaryHook, PayrollHooks.cs:214)
- `salary_component`: "Set the GL account of benefit component {comp.Name}" — terjadi bila `compType == "Benefit" && comp.Data.Str("account") is null` (AdditionalSalaryHook, PayrollHooks.cs:216)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
- Payroll: lihat `_shared-Payroll.md`
