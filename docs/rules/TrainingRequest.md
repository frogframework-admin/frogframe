<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Training Request (TrainingRequest)

Aturan yang dijalankan kode saat dokumen Training Request (TrainingRequest) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **TrainingRequestHook**: Training Request: isi approver dari atasan langsung, cek anggaran, dan daftarkan ke Training Event saat Approved.

## Validasi (dokumen ditolak): Saat aksi workflow (approve/reject/...)

- `estimated_cost`: "Annual training budget for {unit} exceeded ({spent + requested} > {budget})" — terjadi bila `!(c.ToState != "Approved") && !(budget <= 0m) && !(string.IsNullOrEmpty(unit)) && spent + requested > budget` (TrainingRequestHook, TalentHooks.cs:511)

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
