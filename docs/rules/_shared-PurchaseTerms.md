<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama PurchaseTerms

Dipakai oleh: PurchaseOrder.

Prices, blanket agreement and units of a purchase order.

## Validasi (dokumen ditolak)

- `blanket_order`: "{blanket.Name} is not submitted or has been cancelled" — terjadi bila `blanket.DocStatus != DocStatus.Submitted` (PurchaseTerms, SourcingHooks.cs:23)
- `blanket_order`: "{blanket.Name} belongs to another supplier" — terjadi bila `blanket.Data.Str("vendor") != d.Str("vendor")` (PurchaseTerms, SourcingHooks.cs:24)
- `blanket_order`: "{blanket.Name} is valid from {blanket.Data.Str("valid_from")} to {blanket.Data.Str("valid_to")}" — terjadi bila `date < blanket.Data.Date("valid_from") || date > blanket.Data.Date("valid_to")` (PurchaseTerms, SourcingHooks.cs:26)
- `items`: "{g.Key} is not on {blanket.Name}" — terjadi bila `blanket.Data.Rows("items").FirstOrDefault(b => b.Str("item") == g.Key) is not { } agreed` (PurchaseTerms, SourcingHooks.cs:36)
- `items`: "{g.Key}: only {Math.Max(0, left) / factor} {agreed.Str("uom")} left on {blanket.Name}" — terjadi bila `g.Sum(r => Stock.Qty(r)) > left` (PurchaseTerms, SourcingHooks.cs:41)
