using Framework.Documents;
using Framework.Hooks;
using Framework.Persistence;

namespace Apps.Erp.Hooks;

public sealed class PurchaseOrderClosure { }
public sealed class BlanketOrder { }
public sealed class SupplierScorecard { }

/// <summary>Prices, blanket agreement and units of a purchase order.</summary>
internal static class PurchaseTerms
{
    public static async Task ApplyAsync(HookContext c, Masters m, CancellationToken ct)
    {
        var d = c.Doc.Data;
        var date = d.Date("order_date") ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var blanket = await m.GetAsync("BlanketOrder", d.Str("blanket_order"), ct);
        if (blanket is not null)
        {
            d.SetIfEmpty("vendor", blanket.Data.Str("vendor"));
            d.SetIfEmpty("payment_term", blanket.Data.Str("payment_term"));
            if (blanket.DocStatus != DocStatus.Submitted) throw Errors.One("blanket_order", $"{blanket.Name} is not submitted or has been cancelled");
            if (blanket.Data.Str("vendor") != d.Str("vendor")) throw Errors.One("blanket_order", $"{blanket.Name} belongs to another supplier");
            if (blanket.Data.Str("currency") != d.Str("currency")) throw Errors.One("blanket_order", $"{blanket.Name} is in {blanket.Data.Str("currency")}");
            if (date < blanket.Data.Date("valid_from") || date > blanket.Data.Date("valid_to")) throw Errors.One("blanket_order", $"{blanket.Name} is valid from {blanket.Data.Str("valid_from")} to {blanket.Data.Str("valid_to")}");
        }
        await Uoms.ApplyAllAsync(m, d, ct);
        var rows = d.Rows("items");
        if (blanket is not null)
        {
            var errors = new Errors();
            var ordered = await BlanketOrderHook.OrderedAsync(m, blanket.Name, c.Doc.Name, ct);
            foreach (var g in rows.Where(r => r.Str("item") is not null).GroupBy(r => r.Str("item")!))
            {
                if (blanket.Data.Rows("items").FirstOrDefault(b => b.Str("item") == g.Key) is not { } agreed) { errors.Add("items", $"{g.Key} is not on {blanket.Name}"); continue; }
                var item = await m.GetAsync("Item", g.Key, ct);
                var factor = item is null ? 1m : Uoms.Factor(item, agreed.Str("uom")) ?? 1m;
                foreach (var r in g.Where(r => r.Dec("rate") == 0)) r["rate"] = D.R2(agreed.Dec("rate") * (r.Dec("conversion_factor") is > 0m and var f ? f : 1m) / factor);
                var left = agreed.Dec("qty") * factor - ordered.GetValueOrDefault(g.Key);
                if (g.Sum(r => Stock.Qty(r)) > left) errors.Add("items", $"{g.Key}: only {Math.Max(0, left) / factor:0.###} {agreed.Str("uom")} left on {blanket.Name}");
            }
            errors.ThrowIfAny();
        }
        // Purchase price: the supplier's own price first, then the general one of the chosen list (or of any purchase list).
        foreach (var r in rows.Where(r => r.Dec("rate") == 0 && r.Str("item") is not null))
        {
            var item = await m.GetAsync("Item", r.Str("item"), ct);
            if (item is null) continue;
            var candidates = new List<Document>();
            foreach (var p in await m.QueryAsync("ItemPrice", [new FilterClause("item", "=", item.Name)], ct, take: 200))
            {
                var list = await m.GetAsync("PriceList", p.Data.Str("price_list"), ct);
                if (list?.Data.Str("price_list_type") != "Purchase" || (d.Str("price_list") is { } chosen && chosen != list.Name)) continue;
                if ((p.Data.Str("currency") ?? list.Data.Str("currency") ?? "IDR") != d.Str("currency")) continue;
                if (p.Data.Str("vendor") is { } v && v != d.Str("vendor")) continue;
                if ((p.Data.Date("valid_from") ?? DateOnly.MinValue) > date || date > (p.Data.Date("valid_to") ?? DateOnly.MaxValue)) continue;
                candidates.Add(p);
            }
            if (candidates.OrderByDescending(p => p.Data.Str("vendor") is not null).ThenByDescending(p => p.Data.Str("uom") == r.Str("uom")).ThenByDescending(p => p.Data.Str("valid_from")).FirstOrDefault() is not { } price) continue;
            r["rate"] = D.R2(price.Data.Dec("rate") * (r.Dec("conversion_factor") is > 0m and var f ? f : 1m) / (Uoms.Factor(item, price.Data.Str("uom")) ?? 1m));
        }
    }
}

public sealed class BlanketOrderHook(IDocumentStore store) : IBeforeValidate<BlanketOrder>, IOnLoad<BlanketOrder>
{
    /// <summary>Quantity on submitted purchase orders per item, in stock UOM.</summary>
    internal static async Task<Dictionary<string, decimal>> OrderedAsync(Masters m, string blanket, string? except, CancellationToken ct) =>
        (await m.QueryAsync("PurchaseOrder", [new FilterClause("blanket_order", "=", blanket)], ct, take: 5000)).Where(p => p.DocStatus == DocStatus.Submitted && p.Name != except)
            .SelectMany(p => p.Data.Rows("items")).Where(r => r.Str("item") is not null).GroupBy(r => r.Str("item")!).ToDictionary(g => g.Key, g => g.Sum(r => Stock.Qty(r)));

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var errors = new Errors();
        var rows = c.Doc.Data.Rows("items");
        for (var i = 0; i < rows.Count; i++)
        {
            if (await m.GetAsync("Item", rows[i].Str("item"), ct) is not { } item) continue;
            rows[i].SetIfEmpty("item_name", item.Data.Str("item_name"));
            rows[i].SetIfEmpty("uom", item.Data.Str("uom"));
            if (Uoms.Factor(item, rows[i].Str("uom")) is null) errors.Add($"items[{i}].uom", $"{item.Name} has no conversion for {rows[i].Str("uom")}");
            if (rows.Take(i).Any(r => r.Str("item") == item.Name)) errors.Add($"items[{i}].item", $"{item.Name} is listed more than once");
        }
        errors.ThrowIfAny();
    }

    public async Task OnLoadAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var ordered = await OrderedAsync(m, c.Doc.Name, null, ct);
        foreach (var r in c.Doc.Data.Rows("items"))
            r["ordered_qty"] = ordered.GetValueOrDefault(r.Str("item") ?? "") / (await m.GetAsync("Item", r.Str("item"), ct) is { } item ? Uoms.Factor(item, r.Str("uom")) ?? 1m : 1m);
    }
}

/// <summary>Purchase order closure: only for a submitted order that is not fully received, once.</summary>
public sealed class PurchaseOrderClosureHook(IDocumentStore store) : IBeforeValidate<PurchaseOrderClosure>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var po = await m.RequireAsync("PurchaseOrder", c.Doc.Data.Str("purchase_order"), "purchase_order", "Purchase order", ct);
        if (po.DocStatus != DocStatus.Submitted) throw Errors.One("purchase_order", $"{po.Name} is not submitted or has been cancelled");
        if ((await m.QueryAsync("PurchaseOrderClosure", [new FilterClause("purchase_order", "=", po.Name)], ct, take: 50)).Any(x => x.Name != c.Doc.Name && x.DocStatus == DocStatus.Submitted)) throw Errors.One("purchase_order", $"{po.Name} is already closed");
        var received = await Procure.ReceivedAsync(m, po.Name, null, ct);
        var lines = po.Data.Rows("items");
        if (Enumerable.Range(1, lines.Count).All(i => received.GetValueOrDefault(i) >= lines[i - 1].Dec("qty"))) throw Errors.One("purchase_order", $"{po.Name} is fully received; there is nothing to close");
    }
}

/// <summary>
/// Supplier scorecard. Evaluates the orders whose delivery date falls in the period: on time = last needed receipt on or before the delivery date;
/// in full = received at least the ordered quantity (or closed orders: not in full); quality = accepted / (accepted + rejected + returned as defective).
/// </summary>
public sealed class SupplierScorecardHook(IDocumentStore store) : IBeforeValidate<SupplierScorecard>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        if (d.Str("vendor") is not { } vendor || d.Date("period_from") is not { } from || d.Date("period_to") is not { } to) return;
        var orders = (await m.QueryAsync("PurchaseOrder", [new FilterClause("vendor", "=", vendor), new FilterClause("delivery_date", ">=", D.Iso(from)), new FilterClause("delivery_date", "<=", D.Iso(to))], ct, take: 10_000))
            .Where(p => p.DocStatus == DocStatus.Submitted && p.WorkflowState is null or Approval.Approved && p.DocStatus == DocStatus.Submitted).ToList();
        int onTime = 0, inFull = 0; decimal accepted = 0, bad = 0;
        foreach (var po in orders)
        {
            var receipts = (await m.QueryAsync("GoodsReceipt", [new FilterClause("purchase_order", "=", po.Name)], ct, take: 1000)).Where(g => g.DocStatus == DocStatus.Submitted).ToList();
            var lines = po.Data.Rows("items");
            var due = po.Data.Date("delivery_date")!.Value;
            bool Complete(IEnumerable<Document> docs)
            {
                var got = docs.SelectMany(g => g.Data.Rows("items")).GroupBy(r => (int)r.Dec("po_line")).ToDictionary(g => g.Key, g => g.Sum(r => r.Dec("received_qty")));
                return Enumerable.Range(1, lines.Count).All(i => got.GetValueOrDefault(i) >= lines[i - 1].Dec("qty"));
            }
            if (Complete(receipts)) inFull++;
            if (receipts.Count > 0 && receipts.All(g => g.Data.Date("receipt_date") <= due) && Complete(receipts)) onTime++;
            foreach (var g in receipts)
            {
                accepted += g.Data.Rows("items").Sum(r => r.Dec("received_qty"));
                bad += g.Data.Rows("items").Sum(r => r.Dec("rejected_qty"));
                foreach (var ret in (await m.QueryAsync("PurchaseReturn", [new FilterClause("goods_receipt", "=", g.Name)], ct, take: 200)).Where(x => x.DocStatus == DocStatus.Submitted && x.Data.Str("reason") == "Defective"))
                {
                    var qty = ret.Data.Rows("items").Sum(r => Stock.Qty(r));
                    bad += qty; accepted -= qty;
                }
            }
        }
        d["orders_evaluated"] = (long)orders.Count;
        if (orders.Count == 0)
        {
            foreach (var f in new[] { "on_time_percent", "in_full_percent", "quality_percent", "score" }) d[f] = null;
            d["standing"] = "Not rated";
            return;
        }
        decimal Pct(decimal a, decimal b) => b <= 0 ? 0m : Math.Round(Math.Max(0, a) * 100m / b, 2);
        d["on_time_percent"] = Pct(onTime, orders.Count); d["in_full_percent"] = Pct(inFull, orders.Count); d["quality_percent"] = Pct(accepted, accepted + bad);
        var score = Math.Round((d.Dec("on_time_percent") * d.Dec("on_time_weight") + d.Dec("in_full_percent") * d.Dec("in_full_weight") + d.Dec("quality_percent") * d.Dec("quality_weight")) / 100m, 2);
        d["score"] = score;
        d["standing"] = score >= 90 ? "Preferred" : score >= 75 ? "Approved" : score >= 60 ? "Watch" : "At risk";
    }
}
