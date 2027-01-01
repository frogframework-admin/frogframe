<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama QualityGate

Dipakai oleh: DeliveryNote, GoodsReceipt, ProductionEntry.

Items that need inspection cannot be received or delivered without a submitted inspection that accepts the quantity.

## Validasi (dokumen ditolak)

- `items`: "{g.Key} needs a quality inspection: {accepted} accepted, {needed} on this document" — terjadi bila `!((await m.GetAsync("Item", g.Key, ct))?.Data.Bool(itemFlag) != true) && accepted < needed` (QualityGate, ScmStockSupport.cs:182)
