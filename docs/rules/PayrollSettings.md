<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Payroll Settings (PayrollSettings)

Aturan yang dijalankan kode saat dokumen Payroll Settings (PayrollSettings) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **PayrollSettingsHook**: Payroll Settings: tabel PTKP, Pasal 17, dan TER diisi otomatis bila kosong; tiap kategori TER wajib punya baris tanpa batas. Komponen gaji pokok (dipakai offer/job change) dan tunjangan pajak harus berperhitungan Fixed; tunjangan pajak harus earning kena pajak di luar dasar BPJS.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `ter_rates`: "TER category {cat} needs a last row without an upper limit" — terjadi bila `!d.Rows("ter_rates").Any(r => r.Str("ter_category") == cat && r.Dec("up_to") == 0)` (PayrollSettingsHook, PayrollHooks.cs:122)
- `tax_brackets`: "Article 17 rates need a last row without an upper limit" — terjadi bila `!d.Rows("tax_brackets").Any(r => r.Dec("up_to") == 0)` (PayrollSettingsHook, PayrollHooks.cs:123)
- `ptkp_rates`: "PTKP status {s.Key} appears more than once" (PayrollSettingsHook, PayrollHooks.cs:125)
- `{field}`: "{comp.Name} is calculated by formula; choose a component with Fixed calculation" — terjadi bila `await m.GetAsync("SalaryComponent", d.Str(field), ct) is { } comp && comp.Data.Str("calculation_type") == "Formula"` (PayrollSettingsHook, PayrollHooks.cs:130)
- `tax_allowance_component`: "{tax.Name} must be taxable and not part of the BPJS wage base" — terjadi bila `await m.GetAsync("SalaryComponent", d.Str("tax_allowance_component"), ct) is { } tax && (!tax.Data.Bool("is_taxable") || tax.Data.Bool("in_bpjs_base"))` (PayrollSettingsHook, PayrollHooks.cs:133)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
