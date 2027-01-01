<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Opportunity (Opportunity)

Aturan yang dijalankan kode saat dokumen Opportunity (Opportunity) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **OpportunityTerritoryHook**: Opportunity &amp; Lead: territory from customer when empty.
- **OpportunityHook**: Opportunity: value from product total when lines exist; closing date set when stage is Won/Lost.

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
- Uoms: lihat `_shared-Uoms.md`
