<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Payroll Settings (PayrollSettings)

Aturan yang dijalankan kode saat dokumen Payroll Settings (PayrollSettings) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **PayrollSettingsHook**: Payroll Settings: PTKP, Article 17, and TER tables are seeded automatically when empty; each TER category must have an unbounded row. Basic salary components (used by offer/job change) and tax allowance must use Fixed calculation; tax allowance must be a taxable earning outside the BPJS base.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `ter_rates`: "TER category {cat} needs a last row without an upper limit" — terjadi bila `!d.Rows("ter_rates").Any(r => r.Str("ter_category") == cat && r.Dec("up_to") == 0)` (PayrollSettingsHook, PayrollHooks.cs:123)
- `tax_brackets`: "Article 17 rates need a last row without an upper limit" — terjadi bila `!d.Rows("tax_brackets").Any(r => r.Dec("up_to") == 0)` (PayrollSettingsHook, PayrollHooks.cs:124)
- `ptkp_rates`: "PTKP status {s.Key} appears more than once" (PayrollSettingsHook, PayrollHooks.cs:126)
- `{field}`: "{comp.Name} is calculated by formula; choose a component with Fixed calculation" — terjadi bila `await m.GetAsync("SalaryComponent", d.Str(field), ct) is { } comp && comp.Data.Str("calculation_type") == "Formula"` (PayrollSettingsHook, PayrollHooks.cs:131)
- `tax_allowance_component`: "{tax.Name} must be taxable and not part of the BPJS wage base" — terjadi bila `await m.GetAsync("SalaryComponent", d.Str("tax_allowance_component"), ct) is { } tax && (!tax.Data.Bool("is_taxable") || tax.Data.Bool("in_bpjs_base"))` (PayrollSettingsHook, PayrollHooks.cs:134)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
