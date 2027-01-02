<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Payslip (Payslip)

Aturan yang dijalankan kode saat dokumen Payslip (Payslip) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **PayslipHook**: Payslip: all figures are computed by the hook on every save. - On creation: fixed lines are copied from the salary assignment, formula components are evaluated (docs/guides/payroll-formulas.md), overtime is added, then regular earnings are prorated. Afterwards amounts may be edited manually; the hook does not re-evaluate formulas. - Deductions marked "pay cut" (e.g., absence deduction) reduce PPh 21 gross / regular earnings / BPJS base according to their flags. - Tax allowance (gross-up, PPh 21 method in salary assignment): recomputed on every save until it equals its PPh 21. - BPJS: wage base = components marked "BPJS base"; JP is capped at the JP wage cap, Kesehatan at the ceiling (and minimum UMK if set). - PPh 21 January–November periods: gross (taxable earnings + JKK + JKM + employer BPJS Kesehatan) × PTKP category TER. - Final period (December, or employee's separation month): annual gross − occupational expense − employee JHT/JP − PTKP → PKP rounded down to thousands → Article 17 rates → minus PPh 21 already withheld (including DTP portion). Negative result is refunded to the employee. Employees who joined mid-year are not annualized (actual annual income from existing payslips). - DTP (PMK 105/2025): when enabled and the employee is eligible, that period's PPh 21 is paid in cash to the employee (not withheld).

## Validasi (dokumen ditolak): Pemeriksaan ApplyFormulasAsync

- `earnings`: "Salary component {bad.Name} is calculated by formula but has no valid variable name" — terjadi bila `!(formulas.Count == 0) && formulas.FirstOrDefault(x => !PayrollFormulas.IsValidVariable(x.Data.Str("abbreviation")?.Trim())) is { } bad` (PayslipHook, PayrollHooks.cs:679)
- `earnings`: "Payroll formula for {emp.Name}: {ex.Message}" (PayslipHook, PayrollHooks.cs:719)

## Validasi (dokumen ditolak): Saat cancel

- `name`: "{run.Name} is submitted; cancel the payroll run first" — terjadi bila `run is not null && run.DocStatus == DocStatus.Submitted` (PayslipHook, PayrollHooks.cs:881)

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `payroll_run`: "{run.Name} is already submitted; create a new payroll run" — terjadi bila `run.DocStatus != DocStatus.Draft && c.Doc.DocStatus == DocStatus.Draft && c.Previous is null` (PayslipHook, PayrollHooks.cs:415)
- `employee`: "{emp.Name} belongs to another company" — terjadi bila `emp.Data.Str("company") != run.Data.Str("company")` (PayslipHook, PayrollHooks.cs:422)
- `employee`: "{emp.Name} already has payslip {others[0].Name} for {period}" — terjadi bila `others.Count > 0` (PayslipHook, PayrollHooks.cs:428)
- `employee`: "{emp.Name} has no active salary assignment valid on {D.Iso(periodEnd)}" — terjadi bila `assignment is null` (PayslipHook, PayrollHooks.cs:431)
- `salary_assignment`: "The salary assignment uses Gross-up: set the tax allowance component in Payroll Settings" — terjadi bila `grossUp` (PayslipHook, PayrollHooks.cs:491)
- `salary_assignment`: "Tax allowance component {taxComponent.Name} must be a taxable earning that is not part of the BPJS base" — terjadi bila `taxComponent.Data.Str("component_type") != "Earning" || !taxComponent.Data.Bool("is_taxable") || taxComponent.Data.Bool("in_bpjs_base")` (PayslipHook, PayrollHooks.cs:493)
- `{table}[{i}].salary_component`: "{comp.Name} is not a {type.ToLowerInvariant()}" — terjadi bila `comp.Data.Str("component_type") != type` (PayslipHook, PayrollHooks.cs:509)
- `{table}[{i}].salary_component`: "Set the GL account of benefit component {comp.Name}" — terjadi bila `account is null` (PayslipHook, PayrollHooks.cs:528)
- `employee`: "Set the PTKP status of {emp.Name} (Employee, Identity & Tax)" — terjadi bila `!(string.IsNullOrWhiteSpace(compName) || amt <= 0m) && !(comp is null)` (PayslipHook, PayrollHooks.cs:581)

## Peringatan (dokumen tetap tersimpan): Pemeriksaan ApplyFormulasAsync

- "'Prorate for absence' (Payroll Settings) and a pay-cut formula are both on: check that absence is not deducted twice" — terjadi bila `!(formulas.Count == 0) && s.Data.Bool("deduct_absence") && results.Any(r => r.Type == "Deduction" && byName[r.Component].Data.Bool("is_pay_cut"))` (PayslipHook, PayrollHooks.cs:728)

## Peringatan (dokumen tetap tersimpan): Saat simpan/submit (validasi)

- "Overtime: {ot.WeightedHours} paid hours × {ot.HourlyWage} = {ot.Amount}" (PayslipHook, PayrollHooks.cs:451)

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- LeaveMath: lihat `_shared-LeaveMath.md`
- Masters: lihat `_shared-Masters.md`
- Overtime: lihat `_shared-Overtime.md`
- Payroll: lihat `_shared-Payroll.md`
