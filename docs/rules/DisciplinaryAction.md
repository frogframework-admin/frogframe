<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Disciplinary Action (DisciplinaryAction)

Aturan yang dijalankan kode saat dokumen Disciplinary Action (DisciplinaryAction) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **DisciplinaryActionHook**: Disciplinary Action (SP): "valid until" defaults to the issue date plus HR Settings › warning_validity_months (default 6) for SP1–SP3; the status (Active / Expired) follows that date. Escalation is advisory only, because a company regulation or PKB may allow a direct SP2/SP3 for serious violations: SP2 without an active SP1/SP2, or SP3 without an active SP2, shows a message.

## Peringatan (dokumen tetap tersimpan): Saat simpan/submit (validasi)

- "{emp} has no active {string.Join(" or ", required)} on {D.Iso(on)}; issue {level} directly only if the company regulation allows it for this violation" — terjadi bila `!active` (DisciplinaryActionHook, HrHooks.cs:1664)

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
