<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Shipment (Shipment)

Aturan yang dijalankan kode saat dokumen Shipment (Shipment) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ShipmentHook**: Shipment: submitted delivery notes, each on one active shipment only.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `deliveries[{i}].delivery_note`: "{name} is not submitted or has been cancelled" — terjadi bila `note.DocStatus != DocStatus.Submitted` (ShipmentHook, OutboundHooks.cs:342)
- `deliveries[{i}].delivery_note`: "{name} is listed more than once" — terjadi bila `rows.Take(i).Any(r => r.Str("delivery_note") == name)` (ShipmentHook, OutboundHooks.cs:343)
- `deliveries[{i}].delivery_note`: "{name} is already on {o.Name}" — terjadi bila `others.FirstOrDefault(x => x.Data.Rows("deliveries").Any(r => r.Str("delivery_note") == name)) is { } o` (ShipmentHook, OutboundHooks.cs:344)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
