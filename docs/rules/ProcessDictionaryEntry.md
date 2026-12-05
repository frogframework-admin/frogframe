<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Process Dictionary Entry (ProcessDictionaryEntry)

Aturan yang dijalankan kode saat dokumen Process Dictionary Entry (ProcessDictionaryEntry) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ProcessDictionaryEntryHook**: Process dictionary entries: one name per type, the linked DocType must exist, and an entry still used by a process model cannot be deleted (deactivate it instead).

## Validasi (dokumen ditolak): Saat hapus

- `entry_name`: "Used by process model(s) {string.Join(", ", users.Take(5).Select(u => u.Name))}{(users.Count > 5 ? ", …" : "")}. Deactivate the entry instead, or remove it from those models first" — terjadi bila `users.Count > 0` (ProcessDictionaryEntryHook, ProcessDictionaryHooks.cs:86)

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `entry_type`: "Unknown type '{type}'" — terjadi bila `type is not null && !ProcessDictionaryTypes.All.Contains(type)` (ProcessDictionaryEntryHook, ProcessDictionaryHooks.cs:61)
- `entry_name`: "{type} "{name}" already exists ({clash.Name})" — terjadi bila `clash is not null` (ProcessDictionaryEntryHook, ProcessDictionaryHooks.cs:69)
- `linked_doctype`: "DocType '{dt}' does not exist" — terjadi bila `!metadata.Current.TryGet(dt.Trim(), out _)` (ProcessDictionaryEntryHook, ProcessDictionaryHooks.cs:76)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
