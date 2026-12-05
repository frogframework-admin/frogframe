<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Salary Component (SalaryComponent)

Aturan yang dijalankan kode saat dokumen Salary Component (SalaryComponent) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **SalaryComponentHook**: Salary Component: variable name, formula, and condition are checked when saved (syntax, known names, no loops between formulas), so a mistake shows up here and not while payslips are created. See docs/guides/payroll-formulas.md.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `abbreviation`: "'{variable}' cannot be used in formulas: use letters, digits and _, start with a letter (max 30), and avoid reserved words such as emp, att, period, if, min, max" — terjadi bila `isFormula` (SalaryComponentHook, PayrollHooks.cs:199)
- `abbreviation`: "{sameVariable.Name} already uses the variable name {variable}" — terjadi bila `isFormula || sameVariable.Data.Str("calculation_type") == "Formula"` (SalaryComponentHook, PayrollHooks.cs:204)
- `calculation_type`: "This is the tax allowance component of Payroll Settings; its amount comes from the gross-up, so keep it Fixed" — terjadi bila `settings.Str("tax_allowance_component") == name` (SalaryComponentHook, PayrollHooks.cs:211)
- `{field}`: "Unknown name(s): {string.Join(", ", unknown)}. Use another component's variable name, emp.*, att.* or period.* (see the Payroll formulas guide)" (SalaryComponentHook, PayrollHooks.cs:229)
- `{field}`: "{ex.Message}{(ex.Position >= 0 ? $" (at character {ex.Position + 1})" : "")}" (SalaryComponentHook, PayrollHooks.cs:235)

## Peringatan (dokumen tetap tersimpan): Saat simpan/submit (validasi)

- "'{variable}' cannot be used in formulas: use letters, digits and _, start with a letter (max 30), and avoid reserved words such as emp, att, period, if, min, max" (SalaryComponentHook, PayrollHooks.cs:199)
- "{sameVariable.Name} already uses the variable name {variable}; formulas cannot tell them apart" (SalaryComponentHook, PayrollHooks.cs:204)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
- Payroll: lihat `_shared-Payroll.md`
