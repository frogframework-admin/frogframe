<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama EssMobileEndpoints

Dipakai oleh: beberapa proses (job/event).

ESS endpoints for the in-app notification inbox, push devices and expense claims (/api/ess/v1, same group, authentication and rate limits as EssEndpoints). Documentation: docs/guides/ess-mobile-api.md sections 14–16.

## Validasi (dokumen ditolak)

- `token`: "token is required (max 4096 characters)" — terjadi bila `string.IsNullOrEmpty(token) || token.Length > 4096` (EssMobileEndpoints, EssMobileEndpoints.cs:61)
- `platform`: "platform must be one of: {string.Join(", ", Platforms)}" — terjadi bila `!(string.IsNullOrEmpty(token) || token.Length > 4096) && platform is null || !Platforms.Contains(platform)` (EssMobileEndpoints, EssMobileEndpoints.cs:63)
- `file`: "Send multipart/form-data with a 'file' field" — terjadi bila `!http.Request.HasFormContentType` (EssMobileEndpoints, EssMobileEndpoints.cs:108)
- `file`: "Upload a file in the 'file' form field" — terjadi bila `!(!http.Request.HasFormContentType)` (EssMobileEndpoints, EssMobileEndpoints.cs:111)
