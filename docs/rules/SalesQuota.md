<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Sales Quota (SalesQuota)

Aturan yang dijalankan kode saat dokumen Sales Quota (SalesQuota) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **SalesQuotaHook**: SalesQuota validation: date range integrity, positive quota amount, default company currency, and no overlapping submitted quotas for the same (company, sales_rep, territory) scope.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `end_date`: "End date cannot be earlier than start date" — terjadi bila `end < start` (SalesQuotaHook, SalesQuotaHooks.cs:42)
- `start_date`: "Quota period must fall within fiscal year {fy!.Name} ({D.Iso(fyStart.Value)} to {D.Iso(fyEnd.Value)})" — terjadi bila `fyStart is not null && fyEnd is not null && (start < fyStart || end > fyEnd)` (SalesQuotaHook, SalesQuotaHooks.cs:44)
- `quota_amount`: "Quota amount must be greater than 0" — terjadi bila `quota <= 0m` (SalesQuotaHook, SalesQuotaHooks.cs:49)
- `stretch_amount`: "Stretch target cannot be less than quota amount" — terjadi bila `stretch > 0m && stretch < quota` (SalesQuotaHook, SalesQuotaHooks.cs:53)
- `start_date`: "Overlaps with active quota {overlap.Name} for the same scope; amend it instead" — terjadi bila `overlap is not null` (SalesQuotaHook, SalesQuotaHooks.cs:73)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
