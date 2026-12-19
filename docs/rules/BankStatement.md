<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Bank Statement (BankStatement)

Aturan yang dijalankan kode saat dokumen Bank Statement (BankStatement) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **BankStatementHook**: Bank Statement: automatically matches lines to Payment Entries (same amount, same direction, date ±3 days, prioritizing reference number).

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
