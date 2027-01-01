<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Period Closing Voucher (PeriodClosingVoucher)

Aturan yang dijalankan kode saat dokumen Period Closing Voucher (PeriodClosingVoucher) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **PeriodClosingVoucherHook**: Year-end closing: zeroes out all Profit and Loss account balances for that fiscal year into the retained earnings account; net profit is recorded on the document; the fiscal year is marked Closed (via event). One active PCV per fiscal year.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `fiscal_year`: "Fiscal year {fy.Name} is already closed" — terjadi bila `fy.Data.Str("status") == "Closed"` (PeriodClosingVoucherHook, AccountingExtraHooks.cs:104)
- `posting_date`: "The posting date must be the last day of the fiscal year ({fy.Data.Str("end_date")})" — terjadi bila `d.Date("posting_date") != fy.Data.Date("end_date")` (PeriodClosingVoucherHook, AccountingExtraHooks.cs:107)
- `fiscal_year`: "Fiscal year {fy.Name} was already closed by {dup.Name}" — terjadi bila `dup is not null` (PeriodClosingVoucherHook, AccountingExtraHooks.cs:110)

## Validasi (dokumen ditolak): Setelah simpan/submit (posting, efek ke dokumen lain)

- `closing_account`: "The retained earnings account is required" — terjadi bila `!(c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft)` (PeriodClosingVoucherHook, AccountingExtraHooks.cs:122)
- `name`: "The closing entry is out of balance" — terjadi bila `!(c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) && !(acc?.Data.Str("report_type") != "Profit and Loss") && posting.Difference != 0` (PeriodClosingVoucherHook, AccountingExtraHooks.cs:137)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
- Periods: lihat `_shared-Periods.md`
- Posting: lihat `_shared-Posting.md`
