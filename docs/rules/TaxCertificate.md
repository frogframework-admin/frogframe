<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Tax Certificate (TaxCertificate)

Aturan yang dijalankan kode saat dokumen Tax Certificate (TaxCertificate) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **TaxCertificateHook**: Yearly withholding certificate: a PDF, one per employee, year and number; the employee is told once. The file itself is issued by the tax system, not made here.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `document`: "Upload the certificate as a PDF" — terjadi bila `d.Str("document") is { } id && id != c.Previous?.Data.Str("document") && await files.GetInfoAsync(c.Doc.TenantId, id, ct) is { } file && file.ContentType != "application/pdf"` (TaxCertificateHook, TaxCertificateHooks.cs:21)
- `certificate_no`: "{same.Name} already holds this certificate. Change that one, or enter another number for a second certificate of the year." — terjadi bila `!(d.Str("document") is { } id && id != c.Previous?.Data.Str("document") && await files.GetInfoAsync(c.Doc.TenantId, id, ct) is { } file && file.ContentType != "application/pdf") && same is not null` (TaxCertificateHook, TaxCertificateHooks.cs:25)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
