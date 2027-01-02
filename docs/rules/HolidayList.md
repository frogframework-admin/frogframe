<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Holiday List (HolidayList)

Aturan yang dijalankan kode saat dokumen Holiday List (HolidayList) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **HolidayListHook**: Saving a holiday list: says which holidays still need a date. Not an error, because some dates are announced later.

## Peringatan (dokumen tetap tersimpan): Saat simpan/submit (validasi)

- "{missing.Count} holidays have no date yet and count as working days: {string.Join(", ", missing)}" — terjadi bila `HolidayDates.Missing(c.Doc) is { Count: > 0 } missing` (HolidayListHook, HolidayListHooks.cs:54)

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
