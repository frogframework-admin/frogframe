<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama FcmPushSender

Dipakai oleh: beberapa proses (job/event).

FCM HTTP v1. Data-only messages: the app builds the notification itself (foreground and background alike).

## Validasi (dokumen ditolak)

- "Google returned no access_token" — terjadi bila `!(_accessToken is not null && clock.GetUtcNow() < _expires - TimeSpan.FromMinutes(1))` (FcmPushSender, EssPushSenders.cs:191)
