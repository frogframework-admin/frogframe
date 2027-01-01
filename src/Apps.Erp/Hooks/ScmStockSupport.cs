using Framework.Accounting;
using Framework.Documents;
using Framework.Hooks;
using Framework.Persistence;

namespace Apps.Erp.Hooks;

public sealed class Batch { }
public sealed class SerialNumber { }

/// <summary>Batch masters, expiry dates and first-expired-first-out allocation.</summary>
internal static class Batches
{
    public static async Task<Document?> FindAsync(Masters m, string item, string batch, CancellationToken ct) =>
        (await m.QueryAsync("Batch", [new FilterClause("item", "=", item), new FilterClause("batch_no", "=", batch)], ct, take: 1)).FirstOrDefault();

    /// <summary>Expiry date from the item's shelf life when the line has a batch but no expiry date.</summary>
    public static void SetExpiry(Document item, IDictionary<string, object?> r, DateOnly date)
    {
        if (!item.Data.Bool("has_batch_no") || r.Str("batch_no") is null || item.Data.Dec("shelf_life_days") is not (> 0m and var days)) return;
        r.SetIfEmpty("expiry_date", D.Iso((r.Date("manufacturing_date") ?? date).AddDays((int)days)));
    }

    /// <summary>After commit, creates the Batch and Serial Number masters of a receipt (idempotent, see ErpEventHandler).</summary>
    public static void EmitMasters(HookContext c)
    {
        if (c.Doc.Data.Rows("items").Any(r => r.Str("batch_no") is not null || Stock.Serials(r).Count > 0)) ErpEvents.Emit(c, ErpEvents.StockMasters, new());
    }

    public static async Task CreateMastersAsync(SystemDocs sys, Masters m, string docType, string name, CancellationToken ct)
    {
        if (await m.GetAsync(docType, name, ct) is not { DocStatus: DocStatus.Submitted } doc) return;
        foreach (var r in doc.Data.Rows("items").Where(r => r.Str("item") is not null && r.Str("line_type") != "Material"))
        {
            var item = r.Str("item")!;
            var master = await m.GetAsync("Item", item, ct);
            if (master?.Data.Bool("has_batch_no") == true && r.Str("batch_no") is { } batch && await FindAsync(m, item, batch, ct) is null)
                await sys.InsertAsync("Batch", new Dictionary<string, object?>
                {
                    ["item"] = item, ["batch_no"] = batch, ["vendor"] = doc.Data.Str("vendor"),
                    ["manufacturing_date"] = r.Str("manufacturing_date"), ["expiry_date"] = r.Str("expiry_date"),
                }, $"Received with {name}", ct);
            if (master?.Data.Bool("has_serial_no") != true) continue;
            foreach (var sn in Stock.Serials(r))
                if ((await m.QueryAsync("SerialNumber", [new FilterClause("item", "=", item), new FilterClause("serial_no", "=", sn)], ct, take: 1)).Count == 0)
                    await sys.InsertAsync("SerialNumber", new Dictionary<string, object?> { ["item"] = item, ["serial_no"] = sn }, $"Received with {name}", ct);
        }
    }

    /// <summary>
    /// Splits outbound lines over the batches (first expired first) and, when <paramref name="locations"/> is set, the storage locations that hold
    /// the goods. Lines that already name a batch, items without tracking, and any quantity that is not in stock stay as they are.
    /// </summary>
    public static async Task<List<Dictionary<string, object?>>> AllocateAsync(Masters m, Document doc, List<Dictionary<string, object?>> rows, Func<Dictionary<string, object?>, string?> warehouse,
        bool locations, bool serials, CancellationToken ct)
    {
        async Task<bool> NeedsAsync(Dictionary<string, object?> r)
        {
            var item = await m.GetAsync("Item", r.Str("item"), ct);
            return item is not null && Stock.Qty(r) > 0 && ((item.Data.Bool("has_batch_no") && r.Str("batch_no") is null) || (locations && r.Str("location") is null)
                || (serials && item.Data.Bool("has_serial_no") && Stock.Serials(r).Count == 0));
        }
        var any = false;
        foreach (var r in rows) any |= await NeedsAsync(r);
        if (!any) return rows;

        var moves = await Stock.AllAsync(m, doc.DocType, doc.Name, ct);
        var available = Stock.Details(moves);
        var serialsAt = Stock.SerialsAt(moves);
        var date = Stock.DateOf(doc);
        // Lines that already name a batch or location take their share first.
        foreach (var r in rows.Where(r => r.Str("batch_no") is not null || r.Str("location") is not null))
            if (warehouse(r) is { } w) { var k = (r.Str("item") ?? "", w, r.Str("batch_no"), r.Str("location")); available[k] = available.GetValueOrDefault(k) - Stock.Qty(r); }
        var result = new List<Dictionary<string, object?>>();
        foreach (var r in rows)
        {
            if (warehouse(r) is not { } wh || !await NeedsAsync(r)) { result.Add(r); continue; }
            var item = (await m.GetAsync("Item", r.Str("item"), ct))!;
            var left = Stock.Qty(r);
            Dictionary<string, object?> Part(decimal stockQty)
            {
                var (qty, uom, factor) = Uoms.Express(item, stockQty, r.Str("uom"));
                return new(r) { ["qty"] = qty, ["uom"] = uom, ["conversion_factor"] = factor, ["stock_qty"] = stockQty };
            }
            if (item.Data.Bool("has_batch_no") && r.Str("batch_no") is null || locations && r.Str("location") is null)
            {
                var options = new List<((string Item, string Wh, string? Batch, string? Location) Key, DateOnly Expiry, decimal Sequence)>();
                foreach (var key in available.Where(kv => kv.Value > 0 && kv.Key.Item == item.Name && kv.Key.Wh == wh && (r.Str("batch_no") is null || kv.Key.Batch == r.Str("batch_no"))).Select(kv => kv.Key))
                {
                    var master = key.Batch is null ? null : await FindAsync(m, item.Name, key.Batch, ct);
                    var expiry = master?.Data.Date("expiry_date") ?? DateOnly.MaxValue;
                    if (expiry < date || master?.Data.Bool("is_blocked") == true) continue;
                    options.Add((key, expiry, (await m.GetAsync("StorageLocation", key.Location, ct))?.Data.Dec("pick_sequence") ?? 0m));
                }
                foreach (var o in options.OrderBy(o => o.Expiry).ThenBy(o => o.Sequence).ThenBy(o => o.Key.Batch, StringComparer.Ordinal).ThenBy(o => o.Key.Location, StringComparer.Ordinal))
                {
                    if (left <= 0) break;
                    var take = Math.Min(left, available[o.Key]);
                    available[o.Key] -= take; left -= take;
                    var part = Part(take);
                    part["batch_no"] = o.Key.Batch;
                    if (locations || o.Key.Location is not null) part["location"] = o.Key.Location;
                    result.Add(part);
                }
                if (left > 0) result.Add(Part(left));
            }
            else result.Add(r);
        }
        if (serials)
            foreach (var r in result.Where(r => Stock.Serials(r).Count == 0 && warehouse(r) is not null))
            {
                if ((await m.GetAsync("Item", r.Str("item"), ct))?.Data.Bool("has_serial_no") != true) continue;
                var free = serialsAt.Where(kv => kv.Key.Item == r.Str("item") && kv.Value == warehouse(r)).Select(kv => kv.Key).OrderBy(k => k.Serial, StringComparer.Ordinal).Take((int)Stock.Qty(r)).ToList();
                if (free.Count != Stock.Qty(r)) continue;
                r["serial_nos"] = string.Join("\n", free.Select(k => k.Serial));
                foreach (var k in free) serialsAt.Remove(k);
            }
        return result;
    }
}

/// <summary>Batch: one record per item and batch number; available quantity is computed when opened.</summary>
public sealed class BatchHook(IDocumentStore store) : IBeforeValidate<Batch>, IOnLoad<Batch>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        if (await m.GetAsync("Item", d.Str("item"), ct) is not { } item || d.Str("batch_no") is not { } batch) return;
        if (!item.Data.Bool("has_batch_no")) throw Errors.One("item", $"{item.Name} is not tracked by batch (tick 'Track batches' on the item)");
        if (await Batches.FindAsync(m, item.Name, batch, ct) is { } other && other.Name != c.Doc.Name)
            throw Errors.One("batch_no", $"Batch {batch} of {item.Name} already exists as {other.Name}");
    }

    public async Task OnLoadAsync(HookContext c, CancellationToken ct) =>
        c.Doc.Data["available_qty"] = (await Stock.AllAsync(new Masters(store, c.Doc.TenantId), null, null, ct))
            .Where(x => x.Item == c.Doc.Data.Str("item") && x.Batch == c.Doc.Data.Str("batch_no")).Sum(x => x.Qty);
}

/// <summary>Serial number: unique per item; place, status and last customer are computed when opened.</summary>
public sealed class SerialNumberHook(IDocumentStore store) : IBeforeValidate<SerialNumber>, IOnLoad<SerialNumber>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        if (await m.GetAsync("Item", d.Str("item"), ct) is not { } item || d.Str("serial_no") is not { } sn) return;
        if (!item.Data.Bool("has_serial_no")) throw Errors.One("item", $"{item.Name} is not tracked by serial number (tick 'Track serial numbers' on the item)");
        if ((await m.QueryAsync("SerialNumber", [new FilterClause("item", "=", item.Name), new FilterClause("serial_no", "=", sn)], ct, take: 2)).Any(x => x.Name != c.Doc.Name))
            throw Errors.One("serial_no", $"Serial number {sn} of {item.Name} already exists");
    }

    public async Task OnLoadAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var item = d.Str("item") ?? ""; var sn = d.Str("serial_no") ?? "";
        var moves = (await Stock.AllAsync(m, null, null, ct)).Where(x => x.Item == item && x.Serials?.Contains(sn) == true).ToList();
        d["warehouse"] = Stock.SerialsAt(moves).GetValueOrDefault((item, sn));
        d["status"] = d.Str("warehouse") is null ? "Not in stock" : "In stock";
        d["source"] = moves.FirstOrDefault(x => x.Qty > 0) is { } first ? $"{first.DocType} {first.DocName}" : null;
        if (d.Str("customer") is null && moves.LastOrDefault() is { DocType: "DeliveryNote" } last)
            d["customer"] = await m.StrAsync("DeliveryNote", last.DocName, "customer", ct);
    }
}

/// <summary>Items that need inspection cannot be received or delivered without a submitted inspection that accepts the quantity.</summary>
internal static class QualityGate
{
    public static async Task CheckAsync(Masters m, Document doc, string itemFlag, IEnumerable<IDictionary<string, object?>> rows, CancellationToken ct)
    {
        if (!await Scm.OnAsync(m, Scm.Quality, ct)) return;
        var errors = new Errors();
        List<Document>? inspections = null;
        foreach (var g in rows.GroupBy(r => r.Str("item")))
        {
            if ((await m.GetAsync("Item", g.Key, ct))?.Data.Bool(itemFlag) != true) continue;
            inspections ??= (await m.QueryAsync("QualityInspection", [new FilterClause("reference_name", "=", doc.Name)], ct, take: 1000))
                .Where(q => q.DocStatus == DocStatus.Submitted && q.Data.Str("reference_type") == doc.DocType).ToList();
            var needed = g.Sum(r => Stock.Qty(r, doc.DocType == "GoodsReceipt" ? "received_qty" : "qty"));
            var accepted = inspections.Where(q => q.Data.Str("item") == g.Key).Sum(q => q.Data.Dec("accepted_qty"));
            if (accepted < needed) errors.Add("items", $"{g.Key} needs a quality inspection: {accepted:0.###} accepted, {needed:0.###} on this document");
        }
        errors.ThrowIfAny();
    }
}

/// <summary>Two-step transfers: Transit Dispatch puts goods into the transit warehouse, Transit Receipt takes them out at the destination.</summary>
internal static class TransitTransfers
{
    public static async Task PrepareAsync(Masters m, Document doc, CancellationToken ct)
    {
        var d = doc.Data;
        var purpose = d.Str("purpose");
        if (purpose is not ("Transit Dispatch" or "Transit Receipt")) return;
        await Scm.RequireAsync(m, Scm.Transit, ct);
        var transit = (await Scm.SettingsAsync(m, ct)).Str("transit_warehouse") ?? throw Errors.One("purpose", "Set the transit warehouse in Supply Chain Settings");
        if (purpose == "Transit Dispatch") { d["to_warehouse"] = transit; foreach (var r in d.Rows("items")) r["t_warehouse"] = null; return; }

        d["from_warehouse"] = transit;
        foreach (var r in d.Rows("items")) r["s_warehouse"] = null;
        var dispatch = await m.RequireAsync("StockEntry", d.Str("transit_entry"), "transit_entry", "Dispatch", ct);
        if (dispatch.DocStatus != DocStatus.Submitted || dispatch.Data.Str("purpose") != "Transit Dispatch") throw Errors.One("transit_entry", $"{dispatch.Name} is not a submitted dispatch");
        static (string?, string?, string?) Key(Dictionary<string, object?> r) => (r.Str("item"), r.Str("batch_no"), string.Join('\n', Stock.Serials(r)));
        static (string?, string?) Short(Dictionary<string, object?> r) => (r.Str("item"), r.Str("batch_no"));
        var received = (await m.QueryAsync("StockEntry", [new FilterClause("transit_entry", "=", dispatch.Name)], ct, take: 1000))
            .Where(x => x.DocStatus == DocStatus.Submitted && x.Name != doc.Name).SelectMany(x => x.Data.Rows("items")).ToList();
        var open = dispatch.Data.Rows("items").GroupBy(Short).ToDictionary(g => g.Key, g => g.Sum(r => Stock.Qty(r)) - received.Where(r => Short(r) == g.Key).Sum(r => Stock.Qty(r)));
        if (d.Rows("items").Count == 0)
        {
            var got = received.Select(Key).ToHashSet();
            d["items"] = dispatch.Data.Rows("items").Where(r => open[Short(r)] > 0 && (Stock.Serials(r).Count == 0 || !got.Contains(Key(r)))).DistinctBy(r => Stock.Serials(r).Count > 0 ? Key(r) : (r.Str("item"), r.Str("batch_no"), ""))
                .Select(r => new Dictionary<string, object?>
                {
                    ["item"] = r.Str("item"), ["qty"] = Stock.Serials(r).Count > 0 ? Stock.Qty(r) : open[Short(r)], ["batch_no"] = r.Str("batch_no"), ["serial_nos"] = r.Str("serial_nos"),
                }).ToList();
        }
        foreach (var g in d.Rows("items").GroupBy(Short))
        {
            var item = await m.GetAsync("Item", g.Key.Item1, ct);
            var qty = g.Sum(r => r.Dec("qty") * (item is null ? 1m : Uoms.Factor(item, r.Str("uom")) ?? 1m));
            if (qty > open.GetValueOrDefault(g.Key)) throw Errors.One("items", $"{g.Key.Item1}: only {open.GetValueOrDefault(g.Key):0.###} of {dispatch.Name} not yet received");
        }
    }
}

/// <summary>Quantities ordered, delivered and reserved per sales order. All in stock UOM.</summary>
internal static class Fulfilment
{
    public sealed record Line(int No, string Item, decimal Ordered, decimal Delivered, IDictionary<string, object?> Row)
    {
        public decimal Open => Math.Max(0, Ordered - Delivered);
    }

    /// <summary>Stock lines of a sales order with the quantity already delivered (delivery notes, and invoices that updated stock).</summary>
    public static async Task<List<Line>> LinesAsync(Masters m, Document so, string? exceptNote, CancellationToken ct)
    {
        var ordered = new List<(int No, string Item, decimal Qty, IDictionary<string, object?> Row)>();
        var rows = so.Data.Rows("items");
        for (var i = 0; i < rows.Count; i++)
            if (await m.GetAsync("Item", rows[i].Str("item"), ct) is { } item && item.Data.Bool("is_stock_item"))
                ordered.Add((i + 1, item.Name, Stock.Qty(rows[i]), rows[i]));
        var delivered = new Dictionary<int, decimal>();
        void Add(int no, decimal qty) => delivered[no] = delivered.GetValueOrDefault(no) + qty;
        void Spread(string item, decimal qty) // documents without a line number: fill the lines of the item in order
        {
            foreach (var l in ordered.Where(l => l.Item == item))
            {
                var take = l.No == ordered.Last(x => x.Item == item).No ? qty : Math.Min(qty, Math.Max(0, l.Qty - delivered.GetValueOrDefault(l.No)));
                Add(l.No, take); qty -= take;
                if (qty == 0) return;
            }
        }
        var notes = (await m.QueryAsync("DeliveryNote", [new FilterClause("sales_order", "=", so.Name)], ct, take: 5000)).Where(n => n.DocStatus == DocStatus.Submitted && n.Name != exceptNote).ToList();
        foreach (var note in notes)
        {
            var noteRows = note.Data.Rows("items");
            foreach (var r in noteRows)
                if (r.Dec("so_line") > 0) Add((int)r.Dec("so_line"), Stock.Qty(r)); else Spread(r.Str("item") ?? "", Stock.Qty(r));
            foreach (var ret in (await m.QueryAsync("SalesReturn", [new FilterClause("delivery_note", "=", note.Name)], ct, take: 1000)).Where(x => x.DocStatus == DocStatus.Submitted && x.Data.Bool("replacement")))
                foreach (var r in ret.Data.Rows("items"))
                {
                    var no = (int)r.Dec("dn_line");
                    if (no >= 1 && no <= noteRows.Count && noteRows[no - 1].Dec("so_line") > 0) Add((int)noteRows[no - 1].Dec("so_line"), -Stock.Qty(r));
                    else Spread(r.Str("item") ?? "", -Stock.Qty(r));
                }
        }
        foreach (var inv in (await m.QueryAsync("SalesInvoice", [new FilterClause("sales_order", "=", so.Name), new FilterClause("update_stock", "=", true)], ct, take: 5000)).Where(x => x.DocStatus == DocStatus.Submitted))
            foreach (var r in inv.Data.Rows("items").Where(Stock.HasStock)) Spread(r.Str("item") ?? "", Stock.Qty(r));
        return ordered.Select(l => new Line(l.No, l.Item, l.Qty, delivered.GetValueOrDefault(l.No), l.Row)).ToList();
    }

    /// <summary>Lines still to deliver, in the order's unit where possible.</summary>
    public static async Task<List<Dictionary<string, object?>>> OpenRowsAsync(Masters m, IEnumerable<Line> lines, CancellationToken ct)
    {
        var rows = new List<Dictionary<string, object?>>();
        foreach (var l in lines.Where(l => l.Open > 0))
        {
            var (qty, uom, _) = Uoms.Express((await m.GetAsync("Item", l.Item, ct))!, l.Open, l.Row.Str("uom"));
            rows.Add(new() { ["so_line"] = (long)l.No, ["item"] = l.Item, ["uom"] = uom, ["qty"] = qty });
        }
        return rows;
    }

    public static string Status(List<Line> lines) => lines.Count == 0 ? "Not applicable"
        : lines.All(l => l.Open <= 0) ? "Fully delivered" : lines.Any(l => l.Delivered > 0) ? "Partly delivered" : "Not delivered";

    public static async Task CheckUpdateStockAsync(Masters m, Document doc, CancellationToken ct)
    {
        var d = doc.Data;
        if (d.Str("delivery_note") is { } dn) throw Errors.One("update_stock", $"The goods already left with {dn}; untick 'Update stock'");
        if (d.Str("sales_return") is { } ret) throw Errors.One("update_stock", $"The goods already came back with {ret}; untick 'Update stock'");
        if (doc.DocType == "SalesInvoice" && d.Str("sales_order") is { } so
            && (await m.QueryAsync("DeliveryNote", [new FilterClause("sales_order", "=", so)], ct, take: 200)).FirstOrDefault(n => n.DocStatus == DocStatus.Submitted) is { } note)
            throw Errors.One("update_stock", $"{so} is delivered with delivery notes ({note.Name}); untick 'Update stock' so the goods are not issued twice");
        if (doc.DocType == "SalesCreditNote" && d.Str("return_against") is { } inv
            && (await m.QueryAsync("SalesReturn", [new FilterClause("sales_invoice", "=", inv)], ct, take: 200)).FirstOrDefault(n => n.DocStatus == DocStatus.Submitted) is { } back)
            throw Errors.One("update_stock", $"The goods of {inv} already came back with {back.Name}; untick 'Update stock'");
    }

    /// <summary>A sales invoice with stock items that nothing delivers: tell the user that no cost of goods sold is posted.</summary>
    public static async Task WarnNotDeliveredAsync(HookContext c, Masters m, CancellationToken ct)
    {
        var d = c.Doc.Data;
        if (c.Doc.DocType != "SalesInvoice" || d.Str("delivery_note") is not null) return;
        var stock = new List<string>();
        foreach (var r in d.Rows("items"))
            if ((await m.GetAsync("Item", r.Str("item"), ct)) is { } item && item.Data.Bool("is_stock_item")) stock.Add(item.Name);
        if (stock.Count == 0) return;
        if (await m.GetAsync("SalesOrder", d.Str("sales_order"), ct) is { } so && (await LinesAsync(m, so, null, ct)).Any(l => l.Delivered > 0)) return;
        c.Messages.Add($"{string.Join(", ", stock.Distinct())}: stock items without a delivery. No stock or cost of goods sold is posted by this invoice"
            + (await Scm.OnAsync(m, Scm.DeliveryNotes, ct) ? "; create a delivery note" : "; tick 'Update stock' to deliver with it"));
    }

    /// <summary>Order lines not yet billed (matched by item and rate, invoices have no line number).</summary>
    public static async Task<List<Dictionary<string, object?>>> UnbilledAsync(Masters m, Document so, CancellationToken ct)
    {
        var billed = (await m.QueryAsync("SalesInvoice", [new FilterClause("sales_order", "=", so.Name)], ct, take: 5000)).Where(i => i.DocStatus == DocStatus.Submitted)
            .SelectMany(i => i.Data.Rows("items")).GroupBy(Key).ToDictionary(g => g.Key, g => g.Sum(r => r.Dec("qty")));
        var result = new List<Dictionary<string, object?>>();
        foreach (var r in CrmLines.Copy(so.Data.Rows("items")))
        {
            var done = Math.Min(r.Dec("qty"), billed.GetValueOrDefault(Key(r)));
            billed[Key(r)] = billed.GetValueOrDefault(Key(r)) - done;
            if (r.Dec("qty") - done <= 0) continue;
            r["qty"] = r.Dec("qty") - done;
            result.Add(r);
        }
        return result;
        static string Key(IDictionary<string, object?> r) => $"{r.Str("item") ?? r.Str("item_name")}|{r.Str("uom")}";
    }
}

/// <summary>Open stock reservations of sales orders.</summary>
internal static class Reservations
{
    /// <summary>Reserved and not yet delivered, per item and warehouse, without the reservations of one order.</summary>
    public static async Task<Dictionary<(string Item, string Wh), decimal>> OpenAsync(Masters m, string? exceptOrder, CancellationToken ct, string? exceptReservation = null) =>
        (await ListAsync(m, ct, exceptReservation)).Where(x => x.Order != exceptOrder).GroupBy(x => (x.Item, x.Wh)).ToDictionary(g => g.Key, g => g.Sum(x => x.Qty));

    public static async Task<List<(string Reservation, int Row, string Order, string Item, string Wh, decimal Qty)>> ListAsync(Masters m, CancellationToken ct, string? exceptReservation = null)
    {
        var result = new List<(string, int, string, string, string, decimal)>();
        if (!await Scm.OnAsync(m, Scm.Reservations, ct)) return result;
        var today = D.Iso(DateOnly.FromDateTime(DateTime.UtcNow));
        var docs = (await m.QueryAsync("StockReservation", [], ct, take: 50_000)).Where(r => r.DocStatus == DocStatus.Submitted && r.Name != exceptReservation
            && (r.Data.Str("valid_until") is not { } until || string.CompareOrdinal(until, today) >= 0));
        foreach (var g in docs.GroupBy(r => r.Data.Str("sales_order")))
        {
            if (await m.GetAsync("SalesOrder", g.Key, ct) is not { DocStatus: DocStatus.Submitted } so) continue;
            // Delivery releases: never more than what the order still has to deliver.
            var open = (await Fulfilment.LinesAsync(m, so, null, ct)).GroupBy(l => l.Item).ToDictionary(x => x.Key, x => x.Sum(l => l.Open));
            foreach (var doc in g.OrderByDescending(x => x.Created))
            {
                var rows = doc.Data.Rows("items");
                for (var i = 0; i < rows.Count; i++)
                {
                    var item = rows[i].Str("item") ?? "";
                    var take = Math.Min(rows[i].Dec("qty"), open.GetValueOrDefault(item));
                    if (take <= 0) continue;
                    open[item] -= take;
                    result.Add((doc.Name, i, so.Name, item, rows[i].Str("warehouse") ?? "", take));
                }
            }
        }
        return result;
    }
}

/// <summary>Clears "stock received not billed" exactly: the difference between receipt value and supplier bill goes to purchase price variance.</summary>
internal static class Grni
{
    public static async Task PostInvoiceVarianceAsync(HookContext c, Masters m, CancellationToken ct)
    {
        var d = c.Doc.Data;
        if (await m.GetAsync("PurchaseOrder", d.Str("purchase_order"), ct) is not { } po) return;
        var fx = d.Dec("exchange_rate") is > 0m and var x ? x : 1m;
        var receipts = (await m.QueryAsync("GoodsReceipt", [new FilterClause("purchase_order", "=", po.Name)], ct, take: 5000)).Where(g => g.DocStatus == DocStatus.Submitted)
            .SelectMany(g => g.Data.Rows("items")).Where(r => r.Bool("is_stock_item")).ToList();
        decimal variance = 0;
        foreach (var g in d.Rows("items").Where(r => r.Str("item") is not null).GroupBy(r => r.Str("item")!))
        {
            if ((await m.GetAsync("Item", g.Key, ct))?.Data.Bool("is_stock_item") != true) continue;
            var qty = g.Sum(r => Stock.Qty(r));
            var got = receipts.Where(r => r.Str("item") == g.Key).ToList();
            var gotQty = got.Sum(r => Stock.Qty(r, "received_qty"));
            decimal unit;
            if (gotQty > 0) unit = got.Sum(r => r.Dec("amount")) / gotQty;
            else
            {
                // Billed before receipt: the receipt will be booked at the order rate.
                var lines = po.Data.Rows("items").Where(r => r.Str("item") == g.Key).ToList();
                var lineQty = lines.Sum(r => Stock.Qty(r));
                if (lineQty <= 0) continue;
                unit = lines.Sum(r => Procure.LineNet(r)) * fx / lineQty;
            }
            variance += D.R2(g.Sum(r => r.Dec("amount")) * fx) - D.R2(qty * unit);
        }
        await PostAsync(c, m, variance, "Purchase price variance", ct);
    }

    public static async Task PostReturnVarianceAsync(HookContext c, Masters m, CancellationToken ct)
    {
        var d = c.Doc.Data;
        if (await m.GetAsync("PurchaseReturn", d.Str("purchase_return"), ct) is not { } ret) return;
        var fx = d.Dec("exchange_rate") is > 0m and var x ? x : 1m;
        decimal variance = 0;
        foreach (var g in d.Rows("items").Where(r => r.Str("item") is not null).GroupBy(r => r.Str("item")!))
        {
            var back = ret.Data.Rows("items").Where(r => r.Str("item") == g.Key).ToList();
            var backQty = back.Sum(r => Stock.Qty(r));
            if (backQty <= 0) continue;
            variance += D.R2(back.Sum(r => r.Dec("receipt_value")) * g.Sum(r => Stock.Qty(r)) / backQty) - D.R2(g.Sum(r => r.Dec("amount")) * fx);
        }
        await PostAsync(c, m, variance, "Purchase price variance on return", ct);
    }

    /// <summary>Positive: Dr variance / Cr received not billed.</summary>
    private static async Task PostAsync(HookContext c, Masters m, decimal variance, string remarks, CancellationToken ct)
    {
        if (variance == 0) return;
        var posting = new Posting(Stock.DateOf(c.Doc), $"{remarks} {c.Doc.Name}");
        posting.Dr(await Stock.VarianceAccountAsync(m, ct), variance, costCenter: c.Doc.Data.Str("cost_center"));
        posting.Cr(await Stock.SettingAccountAsync(m, "grni_account", "Stock received not billed", ct), variance);
        c.AddLedgers(StockPosting.Build(posting));
    }
}
