<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama TaxRate

Dipakai oleh: TaxInvoice, WithholdingCertificate.

Rupiah rate of tax documents of foreign-currency invoices: the Minister of Finance rate (KMK) of the day the tax invoice is due, not the rate of the books (Pasal 21 PP 44/2022). Returns use the rate of the original tax invoice.

## Validasi (dokumen ditolak)

- `tax_exchange_rate`: "No {KmkType} exchange rate {currency}→{Rupiah} for {d.Str("tax_rate_date")}: add it to Currency Exchange Rate and save again, or type the tax rate" — terjadi bila `c.Doc.DocStatus == DocStatus.Submitted && c.Previous?.DocStatus == DocStatus.Draft` (TaxRate, TaxBankHooks.cs:46)

## Peringatan

- "No {KmkType} exchange rate {currency}→{Rupiah} for {d.Str("tax_rate_date")}: add it to Currency Exchange Rate and save again, or type the tax rate. The rate of the invoice is used for now" — terjadi bila `!(c.Doc.DocStatus == DocStatus.Submitted && c.Previous?.DocStatus == DocStatus.Draft)` (TaxRate, TaxBankHooks.cs:47)
