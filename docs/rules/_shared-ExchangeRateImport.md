<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama ExchangeRateImport

Dipakai oleh: beberapa proses (job/event).

Import of downloaded rate files into Currency Exchange Rate. Importing the same file twice changes nothing.

## Validasi (dokumen ditolak)

- `rate_date`: "Choose the date of the rates; it is not in the file" — terjadi bila `file.Start ?? date tidak ditemukan/kosong` (ExchangeRateImport, ExchangeRateImport.cs:135)
- `rate_date`: "The date of the rates is in the future" — terjadi bila `file.Start is null && start > DateOnly.FromDateTime(clock.GetLocalNow().Date).AddDays(1)` (ExchangeRateImport, ExchangeRateImport.cs:136)
