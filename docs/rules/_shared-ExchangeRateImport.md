<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama ExchangeRateImport

Dipakai oleh: beberapa proses (job/event).

Import of downloaded rate files into Currency Exchange Rate. Importing the same file twice changes nothing.

## Validasi (dokumen ditolak)

- `rate_date`: "Enter the 'Update Terakhir' date of the Bank Indonesia website; it is not in the file" — terjadi bila `file.Start ?? date tidak ditemukan/kosong` (ExchangeRateImport, ExchangeRateImport.cs:135)
- `rate_date`: "The date of the rates is in the future" — terjadi bila `file.Start is null && start > DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime.AddHours(7))` (ExchangeRateImport, ExchangeRateImport.cs:137)
