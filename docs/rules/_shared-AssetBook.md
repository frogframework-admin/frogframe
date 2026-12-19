<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama AssetBook

Dipakai oleh: Asset, AssetDisposal, DepreciationRun, EmploymentContract.

Asset book. Submitted assets are immutable, so "already depreciated" is not stored on Asset: its source of truth is submitted DepreciationRun lines (and AssetDisposal for disposed status).

## Validasi (dokumen ditolak)

- `{path}`: "{label} is not set on category {cat.Name}" — terjadi bila `> cat.Data.Str(f) tidak ditemukan/kosong` (AssetBook, AssetHooks.cs:70)
