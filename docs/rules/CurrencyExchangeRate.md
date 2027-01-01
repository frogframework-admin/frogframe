<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Currency Exchange Rate (CurrencyExchangeRate)

Aturan yang dijalankan kode saat dokumen Currency Exchange Rate (CurrencyExchangeRate) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **CurrencyExchangeRateRulesHook**: Exchange rate is unique per (date, type, from, to). Only tax rates have an end date; empty = the first Tuesday.

## Validasi (dokumen ditolak): Pemeriksaan CheckAsync

- `rate_date`: "The same exchange rate already exists in {dup.Name}" — terjadi bila `dup is not null` (CurrencyExchangeRateRulesHook, AccountingExtraHooks.cs:35)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
- Rates: lihat `_shared-Rates.md`
