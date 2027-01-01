<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama Rates

Dipakai oleh: CurrencyExchangeRate, GoodsReceipt, JournalEntry, PaymentEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseOrder, SalesCreditNote, SalesInvoice, TaxInvoice, WithholdingCertificate.

## Validasi (dokumen ditolak)

- `exchange_rate`: "No {rateType} exchange rate {from}→{to} for {D.Iso(date)}. Add a Currency Exchange Rate or type the rate manually." — terjadi bila `!(from == to)` (Rates, Common.cs:194)
