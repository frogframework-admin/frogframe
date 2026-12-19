<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Deferred Schedule (DeferredSchedule)

Aturan yang dijalankan kode saat dokumen Deferred Schedule (DeferredSchedule) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **DeferredScheduleHook**: Validates accounts &amp; source transaction, generates the amortization schedule automatically, prevents cancellation if any period has been posted, and computes status + recognized balance dynamically on load.

## Validasi (dokumen ditolak): Saat cancel

- `name`: "Schedule {c.Doc.Name} already has recognition posted by {posted[0].Run}; cancel that run first" — terjadi bila `posted.Count > 0` (DeferredScheduleHook, DeferredAccountingHooks.cs:166)

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `deferred_account`: "Deferred Revenue requires a Liability account (got {root})" — terjadi bila `type == "Deferred Revenue" && root != "Liability"` (DeferredScheduleHook, DeferredAccountingHooks.cs:113)
- `deferred_account`: "Deferred Expense requires an Asset account (got {root})" — terjadi bila `type == "Deferred Expense" && root != "Asset"` (DeferredScheduleHook, DeferredAccountingHooks.cs:115)
- `recognition_account`: "Deferred Revenue recognition requires an Income account (got {root})" — terjadi bila `type == "Deferred Revenue" && root != "Income"` (DeferredScheduleHook, DeferredAccountingHooks.cs:123)
- `recognition_account`: "Deferred Expense recognition requires an Expense account (got {root})" — terjadi bila `type == "Deferred Expense" && root != "Expense"` (DeferredScheduleHook, DeferredAccountingHooks.cs:125)
- `source_document`: "{srcType} {srcDoc} does not exist or is not submitted" — terjadi bila `source is null || source.DocStatus != DocStatus.Submitted` (DeferredScheduleHook, DeferredAccountingHooks.cs:132)
- `end_date`: "Service end date must be on or after start date" — terjadi bila `start is not null && end is not null && end < start` (DeferredScheduleHook, DeferredAccountingHooks.cs:136)

## Validasi (dokumen ditolak): Setelah simpan/submit (posting, efek ke dokumen lain)

- `schedule`: "The deferred recognition schedule is empty" — terjadi bila `c.Doc.Data.Rows("schedule").Count == 0` (DeferredScheduleHook, DeferredAccountingHooks.cs:152)

## Peringatan (dokumen tetap tersimpan): Setelah simpan/submit (posting, efek ke dokumen lain)

- "This deferred schedule is not linked to a source invoice or journal; make sure the initial deferred balance has been booked." — terjadi bila `!(c.Doc.Data.Rows("schedule").Count == 0) && c.Doc.Data.Str("source_document") is null` (DeferredScheduleHook, DeferredAccountingHooks.cs:155)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
