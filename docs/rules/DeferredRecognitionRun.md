<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Deferred Recognition Run (DeferredRecognitionRun)

Aturan yang dijalankan kode saat dokumen Deferred Recognition Run (DeferredRecognitionRun) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **DeferredRecognitionRunHook**: Batch posting per periode: menarik seluruh baris jadwal Deferred Revenue / Deferred Expense yang jatuh tempo s.d. tanggal posting dan belum diposting, lalu membuat jurnal pengakuan ke buku besar.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `items`: "No deferred recognition entries are due up to {D.Iso(date)}" — terjadi bila `d.Rows("items").Count == 0` (DeferredRecognitionRunHook, DeferredAccountingHooks.cs:256)

## Validasi (dokumen ditolak): Setelah simpan/submit (posting, efek ke dokumen lain)

- `items[{i}].deferred_schedule`: "Deferred schedule {schedName} is not active" — terjadi bila `sched is null || sched.DocStatus != DocStatus.Submitted` (DeferredRecognitionRunHook, DeferredAccountingHooks.cs:284)
- `items[{i}].deferred_schedule`: "Recognition for {sched.Name} on {schedDate} is already posted" — terjadi bila `posted.Contains((sched.Name, schedDate))` (DeferredRecognitionRunHook, DeferredAccountingHooks.cs:291)
- `items[{i}].deferred_schedule`: "Accounts are incomplete on {sched.Name}" — terjadi bila `defAcc is null || recAcc is null` (DeferredRecognitionRunHook, DeferredAccountingHooks.cs:299)

## Aturan bersama yang juga berlaku

- Accounts: lihat `_shared-Accounts.md`
- Masters: lihat `_shared-Masters.md`
- Periods: lihat `_shared-Periods.md`
- Posting: lihat `_shared-Posting.md`
