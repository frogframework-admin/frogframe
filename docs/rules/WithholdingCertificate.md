<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Withholding Tax Certificate (WithholdingCertificate)

Aturan yang dijalankan kode saat dokumen Withholding Tax Certificate (WithholdingCertificate) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **WithholdingCertificateHook**: Withholding Tax Slip (Bukti Potong): WHT code, tax base, party, and tax period from the source document when provided.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `reference_name`: "{refName} is not submitted or has been cancelled" — terjadi bila `src.DocStatus != DocStatus.Submitted` (WithholdingCertificateHook, TaxBankHooks.cs:109)
- `tax_code`: "{code.Name} bukan kode PPh potong/pungut" — terjadi bila `code is not null && !code.Data.Bool("is_withholding")` (WithholdingCertificateHook, TaxBankHooks.cs:129)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
- Rates: lihat `_shared-Rates.md`
- TaxRate: lihat `_shared-TaxRate.md`
