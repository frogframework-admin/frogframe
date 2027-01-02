<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama EssManagerEndpoints

Dipakai oleh: beberapa proses (job/event).

ESS endpoints for supervisors (team of the day, handing approvals to a substitute) and for help tickets to HR and IT (/api/ess/v1). Documentation: docs/guides/ess-mobile-api.md sections 23–25.

## Validasi (dokumen ditolak)

- `date`: "Choose today or one of the last 31 days" — terjadi bila `day > today || today.DayNumber - day.DayNumber > 31` (EssManagerEndpoints, EssManagerEndpoints.cs:32)
- `leaveTo`: "At most {MaxLeaveDays} days after the date" — terjadi bila `!(day > today || today.DayNumber - day.DayNumber > 31) && until < day || until.DayNumber - day.DayNumber > MaxLeaveDays` (EssManagerEndpoints, EssManagerEndpoints.cs:35)
- `{field}`: "Date format must be yyyy-MM-dd" (EssManagerEndpoints, EssManagerEndpoints.cs:132)
