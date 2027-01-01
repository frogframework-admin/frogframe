using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Jobs;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Reports;

/// <summary>Stock per batch and storage location with expiry status.</summary>
public sealed class StockTraceabilityReport(IDocumentStore store, TimeProvider clock) : IReportProvider
{
    public string Name => "erp-stock-batches";
    public string Title => "Stock by Batch & Location";
    public string Description => "Quantity per item, warehouse, batch and storage location, with expiry dates and blocked batches.";
    public string DocType => "StockEntry";
    public IReadOnlyList<ReportFilterDef> Filters { get; } = [new("show", "Show", "Select", ["All stock", "Expired", "Expiring soon", "Blocked"])];

    public async Task<ReportResult> RunAsync(UserContext user, IReadOnlyDictionary<string, string?> f, DocumentService documents, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var today = Rpt.Today(clock);
        var show = Rpt.Opt(f, "show") ?? "All stock";
        var warn = today.AddDays((int)((await Scm.SettingsAsync(m, ct)).Dec("expiry_warning_days") is > 0m and var days ? days : 30m));
        var batches = (await m.QueryAsync("Batch", [], ct, take: 100_000)).GroupBy(b => (b.Data.Str("item"), b.Data.Str("batch_no"))).ToDictionary(g => g.Key, g => g.First());
        var rows = new List<Dictionary<string, object?>>();
        foreach (var (key, qty) in Stock.Details(await Stock.AllAsync(m, null, null, ct)).Where(kv => kv.Value != 0)
                     .OrderBy(kv => kv.Key.Item, StringComparer.Ordinal).ThenBy(kv => kv.Key.Wh, StringComparer.Ordinal).ThenBy(kv => kv.Key.Batch, StringComparer.Ordinal))
        {
            var batch = batches.GetValueOrDefault((key.Item, key.Batch));
            var expiry = batch?.Data.Date("expiry_date");
            var status = batch?.Data.Bool("is_blocked") == true ? "Blocked" : expiry < today ? "Expired" : expiry <= warn ? "Expiring soon" : null;
            if (show != "All stock" && show != status) continue;
            rows.Add(Rpt.Row(("item", key.Item), ("item_name", await m.StrAsync("Item", key.Item, "item_name", ct)), ("warehouse", key.Wh), ("location", key.Location), ("batch", key.Batch),
                ("expiry", expiry is { } e ? D.Iso(e) : null), ("qty", qty), ("status", status)));
        }
        return new ReportResult([new("item", "Item"), new("item_name", "Item name"), new("warehouse", "Warehouse"), new("location", "Location"), new("batch", "Batch"), new("expiry", "Expires on", "Date"), new("qty", "Quantity", "Float"), new("status", "Status")], rows);
    }
}

/// <summary>Backorders: open quantities of sales orders with the stock that is free for them.</summary>
public sealed class OrderFulfilmentReport(IDocumentStore store, TimeProvider clock) : IReportProvider
{
    public string Name => "erp-order-fulfilment";
    public string Title => "Order Fulfilment";
    public string Description => "Sales order lines still to deliver, days late, and stock available after reservations for other orders.";
    public string DocType => "SalesOrder";
    public IReadOnlyList<ReportFilterDef> Filters { get; } = [new("show", "Show", "Select", ["All open", "Late", "Not enough stock"])];

    public async Task<ReportResult> RunAsync(UserContext user, IReadOnlyDictionary<string, string?> f, DocumentService documents, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var today = Rpt.Today(clock);
        var show = Rpt.Opt(f, "show") ?? "All open";
        var onHand = Stock.Bins(await Stock.AllAsync(m, null, null, ct)).GroupBy(kv => kv.Key.Item).ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value.Qty));
        var reservations = await Reservations.ListAsync(m, ct);
        var rows = new List<Dictionary<string, object?>>();
        // The user's own permission scope decides which orders are listed (sales reps see their own).
        foreach (var so in (await documents.QueryForReportAsync(user, "SalesOrder", [], ct: ct)).Where(d => d.DocStatus == DocStatus.Submitted))
        {
            var due = so.Data.Date("delivery_date");
            var late = due < today ? today.DayNumber - due.Value.DayNumber : 0;
            foreach (var l in (await Fulfilment.LinesAsync(m, so, null, ct)).Where(l => l.Open > 0))
            {
                var free = onHand.GetValueOrDefault(l.Item) - reservations.Where(r => r.Item == l.Item && r.Order != so.Name).Sum(r => r.Qty);
                if ((show == "Late" && late == 0) || (show == "Not enough stock" && free >= l.Open)) continue;
                rows.Add(Rpt.Row(("order", so.Name), ("customer", so.Data.Str("customer_name")), ("due", so.Data.Str("delivery_date")), ("late", late == 0 ? (object?)null : (long)late), ("item", l.Item),
                    ("ordered", l.Ordered), ("delivered", l.Delivered), ("open", l.Open), ("free", Math.Max(0, free))));
            }
        }
        return new ReportResult([new("order", "Sales order"), new("customer", "Customer"), new("due", "Delivery date", "Date"), new("late", "Days late", "Int"), new("item", "Item"), new("ordered", "Ordered", "Float"),
            new("delivered", "Delivered", "Float"), new("open", "To deliver", "Float"), new("free", "Free stock", "Float")], rows.OrderBy(r => r["due"] as string ?? "9999", StringComparer.Ordinal).ToList());
    }
}

/// <summary>Supplier quotations of one request side by side: price per stock unit in company currency, lead time, lowest price marked.</summary>
public sealed class QuotationComparisonReport(IDocumentStore store) : IReportProvider
{
    public string Name => "erp-quotation-comparison";
    public string Title => "Supplier Quotation Comparison";
    public string Description => "Submitted supplier quotations per request for quotation and item, cheapest first, with lead time. Rates are net of discount, per stock unit.";
    public string DocType => "SupplierQuotation";
    public IReadOnlyList<ReportFilterDef> Filters { get; } = [new("rfq", "Request for quotation (number)", "Data")];

    public async Task<ReportResult> RunAsync(UserContext user, IReadOnlyDictionary<string, string?> f, DocumentService documents, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var rfq = Rpt.Opt(f, "rfq");
        var quotes = (await m.QueryAsync("SupplierQuotation", rfq is null ? [] : [new FilterClause("request_for_quotation", "=", rfq)], ct, take: 10_000)).Where(q => q.DocStatus == DocStatus.Submitted && q.Data.Str("request_for_quotation") is not null);
        var rows = new List<Dictionary<string, object?>>();
        foreach (var g in quotes.SelectMany(q => q.Data.Rows("items").Select(r => (Quote: q, Row: r))).GroupBy(x => (Rfq: x.Quote.Data.Str("request_for_quotation"), Item: x.Row.Str("item") ?? x.Row.Str("item_name"), Currency: x.Quote.Data.Str("currency"))).OrderByDescending(g => g.Key.Rfq, StringComparer.Ordinal).ThenBy(g => g.Key.Item, StringComparer.Ordinal))
        {
            var offers = g.Select(x => (x.Quote, x.Row, Net: Math.Round(Procure.UnitNet(x.Row) / (x.Row.Dec("conversion_factor") is > 0m and var c ? c : 1m), 4))).OrderBy(x => x.Net).ToList();
            foreach (var o in offers)
                rows.Add(Rpt.Row(("rfq", g.Key.Rfq), ("item", g.Key.Item), ("supplier", o.Quote.Data.Str("vendor_name")), ("quotation", o.Quote.Name), ("qty", o.Row.Dec("qty")), ("currency", g.Key.Currency), ("rate", o.Net),
                    ("above", offers[0].Net > 0 ? Math.Round((o.Net / offers[0].Net - 1) * 100, 1) : 0m), ("lead_time", o.Row.Dec("lead_time_days") is > 0m and var days ? (long)days : (object?)null), ("valid_until", o.Quote.Data.Str("valid_until")), ("best", o.Net == offers[0].Net ? "Lowest" : null)));
        }
        return new ReportResult([new("rfq", "Request"), new("item", "Item"), new("supplier", "Supplier"), new("quotation", "Quotation"), new("qty", "Quantity", "Float"), new("currency", "Currency"), new("rate", "Net rate per stock unit", "Currency"), new("above", "% above lowest", "Float"),
            new("lead_time", "Lead time (days)", "Int"), new("valid_until", "Valid until", "Date"), new("best", "Best")], rows);
    }
}
