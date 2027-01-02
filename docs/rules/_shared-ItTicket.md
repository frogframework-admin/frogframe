<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama ItTicket

Dipakai oleh: ITAccessRequest, ITIncident, ITServiceRequest.

## Validasi (dokumen ditolak)

- `comments`: "Earlier replies cannot be changed or removed. Add a new one." — terjadi bila `!(c.User.IsAdmin || c.User.HasRole(ErpRoles.ItServiceDesk) || c.User.HasRole(ErpRoles.ItAdmin)) && after.Count < before.Count || !before.Select(Key).SequenceEqual(after.Take(before.Count).Select(Key))` (ItTicket, TicketHooks.cs:54)
- `comments`: "You can only write in your own name" — terjadi bila `!(c.User.IsAdmin || c.User.HasRole(ErpRoles.ItServiceDesk) || c.User.HasRole(ErpRoles.ItAdmin)) && !(after.Count < before.Count || !before.Select(Key).SequenceEqual(after.Take(before.Count).Select(Key))) && after.Skip(before.Count).Any(r => r.Str("author") is { } author && author != me)` (ItTicket, TicketHooks.cs:57)
