<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama TransitTransfers

Dipakai oleh: StockEntry.

Two-step transfers: Transit Dispatch puts goods into the transit warehouse, Transit Receipt takes them out at the destination.

## Validasi (dokumen ditolak)

- `purpose`: "Set the transit warehouse in Supply Chain Settings" — terjadi bila `!(purpose is not ("Transit Dispatch" or "Transit Receipt"))` (TransitTransfers, ScmStockSupport.cs:197)
- `transit_entry`: "{dispatch.Name} is not a submitted dispatch" — terjadi bila `!(purpose is not ("Transit Dispatch" or "Transit Receipt")) && dispatch.DocStatus != DocStatus.Submitted || dispatch.Data.Str("purpose") != "Transit Dispatch"` (TransitTransfers, ScmStockSupport.cs:203)
- `items`: "{g.Key.Item1}: only {open.GetValueOrDefault(g.Key)} of {dispatch.Name} not yet received" — terjadi bila `qty > open.GetValueOrDefault(g.Key)` (TransitTransfers, ScmStockSupport.cs:222)
