using Apps.Erp.Accounting;
using Framework.Accounting;
using Framework.Actions;
using Framework.Documents;
using Framework.Hooks;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Hooks;

public sealed class Warehouse { }
public sealed class StockEntry { }
public sealed class StockReconciliation { }

/// <summary>
/// One stock movement (inbound positive, outbound negative) along with its value in functional currency. Quantity is always in
/// the item's stock UOM. Batch, storage location and serial numbers are set when the line has them.
/// </summary>
internal sealed record Movement(string Item, string Warehouse, DateOnly Date, DateTimeOffset Created, string DocType, string DocName, decimal Qty, decimal Value,
    string? Batch = null, string? Location = null, IReadOnlyList<string>? Serials = null);

internal sealed class Bin
{
    public decimal Qty, Value;
    public DateOnly LastDate = DateOnly.MinValue;
    public decimal Rate => Qty > 0 ? Value / Qty : 0m;
}

/// <summary>
/// Perpetual inventory with moving average (PSAK 14 weighted average). There is no separate stock ledger table: balances are computed from
/// submitted movement documents since the last Stock Closing. Each line's value is locked on its document upon submit. So moving-average
/// values never need recomputing: backdated posting before an item-warehouse's last movement is rejected, and cancellation is only
/// allowed when no subsequent movement exists. Concurrent postings are caught by the stock guard at commit.
/// </summary>
internal static class Stock
{
    public const string ClosingDocType = "StockClosing";

    /// <summary>Documents that move stock, with the field that holds their posting date.</summary>
    public static readonly (string DocType, string DateField)[] Sources =
    [
        ("StockEntry", "posting_date"), ("GoodsReceipt", "receipt_date"), ("SalesInvoice", "posting_date"), ("SalesCreditNote", "posting_date"),
        ("PurchaseInvoice", "posting_date"), ("StockReconciliation", "posting_date"), ("DeliveryNote", "posting_date"), ("SalesReturn", "posting_date"),
        ("PurchaseReturn", "posting_date"), ("LandedCostVoucher", "posting_date"), ("ProductionEntry", "posting_date"),
    ];

    public static bool HasStock(IDictionary<string, object?> row) => row.TryGetValue("stock_amount", out var v) && v is not null;

    public static DateOnly DateOf(Document d) =>
        d.Data.Date("posting_date") ?? d.Data.Date("receipt_date") ?? DateOnly.FromDateTime(d.Created.UtcDateTime);

    /// <summary>Quantity in stock UOM; documents from before UOM conversion have no stock_qty, their quantity is the stock quantity.</summary>
    public static decimal Qty(IDictionary<string, object?> r, string field = "qty") => r.Dec("stock_qty") is > 0m and var q ? q : r.Dec(field);

    public static IReadOnlyList<string> Serials(IDictionary<string, object?> r) =>
        (r.Str("serial_nos") ?? "").Split(['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Movements recorded on a single document (from values locked on submit).</summary>
    public static IEnumerable<Movement> Extract(Document doc)
    {
        var d = doc.Data; var date = DateOf(doc);
        Movement Mv(string? item, string? wh, decimal qty, decimal value, IDictionary<string, object?>? r = null, string? location = null) =>
            new(item ?? "", wh ?? "", date, doc.Created, doc.DocType, doc.Name, qty, value, r?.Str("batch_no"), location ?? r?.Str("location"), r is null ? null : Serials(r));
        switch (doc.DocType)
        {
            case "StockEntry":
                var purpose = d.Str("purpose");
                foreach (var r in d.Rows("items"))
                {
                    var s = purpose == "Material Receipt" ? null : r.Str("s_warehouse") ?? d.Str("from_warehouse");
                    var t = purpose == "Material Issue" ? null : r.Str("t_warehouse") ?? d.Str("to_warehouse");
                    if (s is not null) yield return Mv(r.Str("item"), s, -Qty(r), -r.Dec("amount"), r);
                    if (t is not null) yield return Mv(r.Str("item"), t, Qty(r), r.Dec("amount"), r) with { Location = r.Str("to_location") ?? (s is null ? r.Str("location") : null) };
                }
                break;
            case "GoodsReceipt":
                foreach (var r in d.Rows("items").Where(r => r.Bool("is_stock_item")))
                    yield return Mv(r.Str("item"), d.Str("warehouse"), Qty(r, "received_qty"), r.Dec("amount"), r);
                break;
            case "SalesInvoice":
            case "SalesCreditNote":
            case "PurchaseInvoice":
                if (!d.Bool("update_stock")) break;
                var sign = doc.DocType == "SalesInvoice" ? -1m : 1m;
                foreach (var r in d.Rows("items").Where(HasStock))
                    yield return Mv(r.Str("item"), d.Str("warehouse"), sign * Qty(r), sign * r.Dec("stock_amount"), r);
                break;
            case "StockReconciliation":
                foreach (var r in d.Rows("items"))
                    yield return Mv(r.Str("item"), d.Str("warehouse"), r.Dec("qty_difference"), r.Dec("amount_difference"), r);
                break;
            case "DeliveryNote":
            case "PurchaseReturn":
                foreach (var r in d.Rows("items"))
                    yield return Mv(r.Str("item"), r.Str("warehouse") ?? d.Str("warehouse"), -Qty(r), -r.Dec("stock_amount"), r);
                break;
            case "SalesReturn":
                foreach (var r in d.Rows("items"))
                    yield return Mv(r.Str("item"), d.Str(r.Str("condition") == "Damaged" ? "damaged_warehouse" : "warehouse"), Qty(r), r.Dec("stock_amount"), r);
                break;
            case "LandedCostVoucher":
                foreach (var r in d.Rows("items").Where(r => r.Dec("stock_amount") != 0))
                    yield return Mv(r.Str("item"), r.Str("warehouse"), 0m, r.Dec("stock_amount"));
                break;
            case "ProductionEntry":
                foreach (var r in d.Rows("items"))
                {
                    if (r.Str("line_type") != "Material") { yield return Mv(r.Str("item"), r.Str("warehouse"), Qty(r), r.Dec("stock_amount"), r); continue; }
                    // Issue / return: between the materials and work in progress warehouses. Finish: consumed.
                    yield return Mv(r.Str("item"), r.Str("warehouse"), -Qty(r), -r.Dec("stock_amount"), r);
                    if (d.Str("entry_type") != "Finish goods") yield return Mv(r.Str("item"), d.Str("other_warehouse"), Qty(r), r.Dec("stock_amount"), r) with { Location = null };
                }
                break;
        }
    }

    /// <summary>Latest submitted Stock Closing, optionally the latest one before a date.</summary>
    public static async Task<Document?> LastClosingAsync(Masters m, DateOnly? before, CancellationToken ct) =>
        (await m.QueryAsync(ClosingDocType, [], ct, "closing_date", "desc", 1000))
            .FirstOrDefault(d => d.DocStatus == DocStatus.Submitted && (before is null || d.Data.Date("closing_date") < before));

    /// <summary>
    /// All movements from submitted documents (excluding one document), ordered by date then creation time. Starts from the balances of the
    /// last Stock Closing; pass <paramref name="from"/> when individual movements since that date are needed (reports).
    /// </summary>
    public static async Task<List<Movement>> AllAsync(Masters m, string? exceptType, string? exceptName, CancellationToken ct, DateOnly? from = null)
    {
        var all = new List<Movement>();
        var closing = await LastClosingAsync(m, from, ct);
        var since = closing?.Data.Date("closing_date");
        foreach (var r in closing?.Data.Rows("items") ?? [])
            all.Add(new(r.Str("item") ?? "", r.Str("warehouse") ?? "", r.Date("last_date") ?? since!.Value, DateTimeOffset.MinValue, ClosingDocType, closing!.Name,
                r.Dec("qty"), r.Dec("amount"), r.Str("batch_no"), r.Str("location"), Serials(r)));
        foreach (var (type, dateField) in Sources)
        {
            var filter = new List<FilterClause>();
            if (type is "SalesInvoice" or "SalesCreditNote" or "PurchaseInvoice") filter.Add(new FilterClause("update_stock", "=", true));
            if (since is { } day) filter.Add(new FilterClause(dateField, ">", D.Iso(day)));
            foreach (var doc in await m.AllAsync(type, filter, ct, 200_000)) // more: run a Stock Closing, older movements are then not read
                if (doc.DocStatus == DocStatus.Submitted && !(doc.DocType == exceptType && doc.Name == exceptName))
                    all.AddRange(Extract(doc));
        }
        return all.Where(x => x.Item != "" && x.Warehouse != "").OrderBy(x => x.Date).ThenBy(x => x.Created).ToList();
    }

    public static Dictionary<(string Item, string Wh), Bin> Bins(IEnumerable<Movement> moves, DateOnly? asOf = null)
    {
        var bins = new Dictionary<(string, string), Bin>();
        foreach (var x in moves.Where(x => asOf is null || x.Date <= asOf))
        {
            if (!bins.TryGetValue((x.Item, x.Warehouse), out var b)) bins[(x.Item, x.Warehouse)] = b = new Bin();
            b.Qty += x.Qty; b.Value += x.Value;
            if (x.Date > b.LastDate) b.LastDate = x.Date;
        }
        return bins;
    }

    /// <summary>Quantity per item, warehouse, batch and storage location.</summary>
    public static Dictionary<(string Item, string Wh, string? Batch, string? Location), decimal> Details(IEnumerable<Movement> moves) =>
        moves.GroupBy(x => (x.Item, x.Warehouse, x.Batch, x.Location)).ToDictionary(g => g.Key, g => g.Sum(x => x.Qty));

    /// <summary>Warehouse that holds each serial number now.</summary>
    public static Dictionary<(string Item, string Serial), string> SerialsAt(IEnumerable<Movement> moves)
    {
        var at = new Dictionary<(string, string), string>();
        // Within one transfer the outbound row comes first, so the inbound row decides the final place.
        foreach (var x in moves.Where(x => x.Serials is { Count: > 0 }))
            foreach (var sn in x.Serials!)
                if (x.Qty > 0) at[(x.Item, sn)] = x.Warehouse;
                else if (at.GetValueOrDefault((x.Item, sn)) == x.Warehouse) at.Remove((x.Item, sn));
        return at;
    }

    public static async Task<IDictionary<string, object?>> SettingsAsync(Masters m, CancellationToken ct) => await m.SingleAsync("StockSettings", ct);

    public static async Task<string> InventoryAccountAsync(Masters m, string warehouse, CancellationToken ct) =>
        await m.StrAsync("Warehouse", warehouse, "inventory_account", ct)
        ?? (await SettingsAsync(m, ct)).Str("inventory_account")
        ?? throw Errors.One("name", $"Set the inventory account on warehouse {warehouse} or in Stock Settings");

    public static async Task<string> SettingAccountAsync(Masters m, string field, string label, CancellationToken ct) =>
        (await SettingsAsync(m, ct)).Str(field) ?? throw Errors.One("name", $"Set '{label}' in Stock Settings");

    /// <summary>Account from Supply Chain Settings, else the stock adjustment account.</summary>
    public static async Task<string> VarianceAccountAsync(Masters m, CancellationToken ct) =>
        (await Scm.SettingsAsync(m, ct)).Str("price_variance_account") ?? await SettingAccountAsync(m, "stock_adjustment_account", "Stock adjustment", ct);

    public static async Task<Document> StockItemAsync(Masters m, string? item, string path, CancellationToken ct)
    {
        var doc = await m.RequireAsync("Item", item, path, "Item", ct);
        if (!doc.Data.Bool("is_stock_item")) throw Errors.One(path, $"{doc.Name} is not a stock item (tick 'Maintain stock' on the item)");
        return doc;
    }

    /// <summary>Cancel only when there is no movement for the same item-warehouse after this document, and the date is not closed.</summary>
    public static async Task CheckCancelAsync(HookContext c, Masters m, IStockGuard guard, CancellationToken ct)
    {
        var doc = c.Doc;
        var mine = Extract(doc).Select(x => (x.Item, x.Warehouse)).ToHashSet();
        if (mine.Count == 0) return;
        var versions = await guard.ReadAsync(doc.TenantId, ct);
        var date = DateOf(doc);
        if (await LastClosingAsync(m, null, ct) is { } closing && date <= closing.Data.Date("closing_date"))
            throw Errors.One("name", $"Stock is closed up to {closing.Data.Str("closing_date")} ({closing.Name}); cancel the closing first");
        var later = (await AllAsync(m, doc.DocType, doc.Name, ct))
            .FirstOrDefault(x => mine.Contains((x.Item, x.Warehouse)) && (x.Date > date || (x.Date == date && x.Created > doc.Created)));
        if (later is not null)
            throw Errors.One("name", $"{later.DocType} {later.DocName} moved {later.Item} in {later.Warehouse} after this document; cancel it first");
        c.Extensions.Add(new StockGuardCheck(mine.Select(x => StockGuardKeys.Bin(x.Item, x.Warehouse)).Distinct().ToDictionary(k => k, k => versions.GetValueOrDefault(k))));
    }
}

/// <summary>Quantities in other units of measure: sets conversion_factor and stock_qty on a line from the item's UOM table.</summary>
internal static class Uoms
{
    public static decimal? Factor(Document item, string? uom) =>
        uom is null || uom == item.Data.Str("uom") ? 1m
            : item.Data.Rows("uoms").FirstOrDefault(u => u.Str("uom") == uom)?.Dec("conversion_factor") is > 0m and var f ? f : null;

    /// <summary>
    /// A stock quantity in the given unit, or in the stock unit when it does not fit exactly (5 pieces are not a clean number of boxes of 12).
    /// </summary>
    public static (decimal Qty, string? Uom, decimal Factor) Express(Document item, decimal stockQty, string? uom)
    {
        var factor = Factor(item, uom) ?? 1m;
        var qty = Math.Round(stockQty / factor, 3);
        return qty * factor == stockQty ? (qty, uom ?? item.Data.Str("uom"), factor) : (stockQty, item.Data.Str("uom"), 1m);
    }

    public static async Task ApplyAsync(Masters m, IDictionary<string, object?> r, string path, Errors errors, CancellationToken ct, string qtyField = "qty")
    {
        if (await m.GetAsync("Item", r.Str("item"), ct) is not { } item) { r["conversion_factor"] = null; r["stock_qty"] = null; return; }
        r.SetIfEmpty("item_name", item.Data.Str("item_name"));
        r.SetIfEmpty("uom", item.Data.Str("uom"));
        var uom = r.Str("uom");
        var factor = Factor(item, uom);
        if (factor is null)
        {
            // Services and expenses may be bought in any unit; stock needs a conversion.
            if (item.Data.Bool("is_stock_item")) errors.Add($"{path}.uom", $"{item.Name} has no conversion from {uom} to {item.Data.Str("uom")}; add it under 'Other units of measure' on the item");
            factor = 1m;
        }
        var stockQty = Math.Round(r.Dec(qtyField) * factor.Value, 4);
        r["conversion_factor"] = factor.Value; r["stock_qty"] = stockQty;
        if (!item.Data.Bool("is_stock_item")) return;
        foreach (var (unit, qty) in new[] { (uom, r.Dec(qtyField)), (item.Data.Str("uom"), stockQty) })
            if (qty != Math.Truncate(qty) && (await m.GetAsync("UOM", unit, ct))?.Data.Bool("must_be_whole_number") == true)
            { errors.Add($"{path}.{qtyField}", $"{unit} must be a whole number"); break; }
    }

    public static async Task ApplyAllAsync(Masters m, IDictionary<string, object?> d, CancellationToken ct, string table = "items", string qtyField = "qty")
    {
        var errors = new Errors();
        var rows = d.Rows(table);
        for (var i = 0; i < rows.Count; i++) await ApplyAsync(m, rows[i], $"{table}[{i}]", errors, ct, qtyField);
        errors.ThrowIfAny();
    }
}

/// <summary>
/// Valuation planner for a document being submitted: checks sufficient stock, batches, serial numbers, storage locations, reservations and
/// backdating, and computes the moving-average outgoing value. Finish with <see cref="Finish"/>, which also adds the stock guard.
/// </summary>
internal sealed class StockPlan
{
    private readonly Masters _m;
    private readonly Dictionary<(string, string), Bin> _bins;
    private readonly Dictionary<(string Item, string Wh, string? Batch, string? Location), decimal> _details;
    private readonly Dictionary<(string Item, string Serial), string> _serials;
    private readonly Dictionary<(string Item, string Wh), decimal> _reserved;
    private readonly IReadOnlyDictionary<string, long> _versions;
    private readonly DateOnly _date;
    private readonly DateOnly? _closed;
    private readonly bool _allowNegative;
    private readonly HashSet<string> _touched = new(StringComparer.Ordinal);
    public Errors Errors { get; } = new();

    private StockPlan(Masters m, List<Movement> moves, IReadOnlyDictionary<string, long> versions, Dictionary<(string, string), decimal> reserved, DateOnly date, DateOnly? closed, bool allowNegative)
    {
        _m = m; _bins = Stock.Bins(moves); _details = Stock.Details(moves); _serials = Stock.SerialsAt(moves); _reserved = reserved;
        _versions = versions; _date = date; _closed = closed; _allowNegative = allowNegative;
    }

    /// <param name="forOrder">Sales order whose own reservations this document may use.</param>
    public static async Task<StockPlan> CreateAsync(Masters m, IStockGuard guard, Document doc, CancellationToken ct, string? forOrder = null)
    {
        var versions = await guard.ReadAsync(doc.TenantId, ct); // before the balances: a posting in between is then detected at commit
        var moves = await Stock.AllAsync(m, doc.DocType, doc.Name, ct);
        var reserved = await Reservations.OpenAsync(m, forOrder, ct);
        var closed = (await Stock.LastClosingAsync(m, null, ct))?.Data.Date("closing_date");
        return new(m, moves, versions, reserved, Stock.DateOf(doc), closed, (await Stock.SettingsAsync(m, ct)).Bool("allow_negative_stock"));
    }

    public Bin Get(string item, string wh) => _bins.TryGetValue((item, wh), out var b) ? b : _bins[(item, wh)] = new Bin();

    /// <summary>Also locks a source document (order, receipt), so that two documents cannot use up the same open quantity.</summary>
    public void Lock(string docType, string? name) { if (name is not null) _touched.Add(StockGuardKeys.Source(docType, name)); }

    /// <summary>Throws the collected errors, or adds the stock guard for everything that was moved.</summary>
    public void Finish(HookContext c)
    {
        Errors.ThrowIfAny();
        if (_touched.Count > 0) c.Extensions.Add(new StockGuardCheck(_touched.ToDictionary(k => k, k => _versions.GetValueOrDefault(k))));
    }

    private bool Backdated(string item, string wh, string path)
    {
        if (_closed is { } closed && _date <= closed)
        {
            Errors.Add(path, $"Stock is closed up to {D.Iso(closed)}; use a later date");
            return true;
        }
        var b = Get(item, wh);
        if (b.LastDate <= _date) return false;
        Errors.Add(path, $"{item} in {wh} already has stock movements on {D.Iso(b.LastDate)}; stock postings before that date are not allowed");
        return true;
    }

    private async Task<bool> TrackingOkAsync(string item, string wh, decimal qty, string path, IDictionary<string, object?>? row, bool outbound, bool allowExpired, string? location, CancellationToken ct)
    {
        var master = await _m.GetAsync("Item", item, ct);
        var batch = row?.Str("batch_no"); var ok = true;
        void Fail(string message) { Errors.Add(path, message); ok = false; }

        if (location is not null && await _m.StrAsync("StorageLocation", location, "warehouse", ct) is { } locationWh && locationWh != wh)
            Fail($"Storage location {location} is in {locationWh}, not in {wh}");
        if (master?.Data.Bool("has_batch_no") == true)
        {
            if (batch is null) Fail($"{item} is tracked by batch: enter the batch number");
            else if (outbound && await Batches.FindAsync(_m, item, batch, ct) is { } b)
            {
                if (b.Data.Bool("is_blocked") && !allowExpired) Fail($"Batch {batch} of {item} is blocked");
                if (b.Data.Date("expiry_date") is { } exp && exp < _date && !allowExpired) Fail($"Batch {batch} of {item} expired on {D.Iso(exp)}");
            }
        }
        if (master?.Data.Bool("has_serial_no") == true && row is not null)
        {
            var serials = Stock.Serials(row);
            if (serials.Count != qty) Fail($"{item} needs {qty:0.###} serial numbers, {serials.Count} entered");
            if (serials.Distinct(StringComparer.Ordinal).Count() != serials.Count) Fail($"{item}: a serial number is entered twice");
            foreach (var sn in serials)
            {
                var at = _serials.GetValueOrDefault((item, sn));
                if (outbound && at != wh) Fail(at is null ? $"Serial number {sn} of {item} is not in stock" : $"Serial number {sn} of {item} is in {at}, not in {wh}");
                if (!outbound && at is not null) Fail($"Serial number {sn} of {item} is already in stock in {at}");
            }
        }
        if (outbound && ok && !_allowNegative)
        {
            decimal Sum(Func<(string Item, string Wh, string? Batch, string? Location), bool> f) => _details.Where(kv => kv.Key.Item == item && kv.Key.Wh == wh && f(kv.Key)).Sum(kv => kv.Value);
            if (batch is not null && Sum(k => k.Batch == batch) is var inBatch && inBatch < qty) Fail($"Only {inBatch:0.###} of {item} batch {batch} available in {wh}");
            else if (location is not null && Sum(k => k.Location == location && (batch is null || k.Batch == batch)) is var inLoc && inLoc < qty) Fail($"Only {inLoc:0.###} of {item} available in storage location {location}");
        }
        return ok;
    }

    private void Move(string item, string wh, decimal qty, IDictionary<string, object?>? row, string? location)
    {
        _touched.Add(StockGuardKeys.Bin(item, wh));
        var key = (item, wh, row?.Str("batch_no"), location);
        _details[key] = _details.GetValueOrDefault(key) + qty;
        if (row is null) return;
        foreach (var sn in Stock.Serials(row))
            if (qty > 0) _serials[(item, sn)] = wh; else _serials.Remove((item, sn));
    }

    /// <summary>Issue qty (stock UOM); value = qty × moving average (zeroing balance = entire remaining value). Returns a positive value.</summary>
    public async Task<decimal> OutAsync(string item, string wh, decimal qty, string path, CancellationToken ct, IDictionary<string, object?>? row = null, bool allowExpired = false)
    {
        if (qty <= 0 || Backdated(item, wh, path)) return 0m;
        var location = row?.Str("location");
        var b = Get(item, wh);
        if (qty > b.Qty && !_allowNegative) { Errors.Add(path, $"Only {b.Qty:0.###} of {item} available in {wh}"); return 0m; }
        var reserved = _reserved.GetValueOrDefault((item, wh));
        if (reserved > 0 && qty > b.Qty - reserved && !_allowNegative)
        {
            Errors.Add(path, $"Only {Math.Max(0, b.Qty - reserved):0.###} of {item} free in {wh}; {reserved:0.###} reserved for other sales orders");
            return 0m;
        }
        if (!await TrackingOkAsync(item, wh, qty, path, row, true, allowExpired, location, ct)) return 0m;
        var value = qty == b.Qty ? b.Value : D.R2(qty * b.Rate);
        b.Qty -= qty; b.Value -= value; b.LastDate = _date;
        Move(item, wh, -qty, row, location);
        return value;
    }

    public async Task InAsync(string item, string wh, decimal qty, decimal value, string path, CancellationToken ct, IDictionary<string, object?>? row = null, string? location = null)
    {
        if (Backdated(item, wh, path)) return;
        if (qty > 0 && row is not null && !await TrackingOkAsync(item, wh, qty, path, row, false, true, location, ct)) return;
        var b = Get(item, wh);
        b.Qty += qty; b.Value += value; b.LastDate = _date;
        Move(item, wh, qty, row, location);
    }

    /// <summary>Checks the date only (stock count: quantities are set, not moved).</summary>
    public void Touch(string item, string wh, string path) { if (!Backdated(item, wh, path)) _touched.Add(StockGuardKeys.Bin(item, wh)); }
}

/// <summary>Simple stock posting: skips if all lines net to zero (e.g., transfer within the same inventory account).</summary>
internal static class StockPosting
{
    public static IReadOnlyList<LedgerLine> Build(Posting p)
    {
        try { return p.Build(); }
        catch (ValidationFailedException) { return []; }
    }
}

/// <summary>Stock Entry: receipt, issue, transfer. Submit: valuation + inventory journal.</summary>
public sealed class StockEntryHook(ILedgerReader ledger, IDocumentStore store, TimeProvider clock, IStockGuard guard)
    : IBeforeValidate<StockEntry>, IAfterSave<StockEntry>, IOnCancel<StockEntry>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var purpose = d.Str("purpose");
        var errors = new Errors();
        await TransitTransfers.PrepareAsync(m, c.Doc, ct);
        var rows = d.Rows("items");
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i]; var p = $"items[{i}]";
            var item = await Stock.StockItemAsync(m, r.Str("item"), $"{p}.item", ct);
            r["item_name"] = item.Data.Str("item_name");
            await Uoms.ApplyAsync(m, r, p, errors, ct);
            var s = r.Str("s_warehouse") ?? d.Str("from_warehouse"); var t = r.Str("t_warehouse") ?? d.Str("to_warehouse");
            if (purpose != "Material Receipt" && s is null) errors.Add($"{p}.s_warehouse", "Set the source warehouse");
            if (purpose != "Material Issue" && t is null) errors.Add($"{p}.t_warehouse", "Set the target warehouse");
            if (purpose == "Material Transfer" && s == t && (r.Str("to_location") is null || r.Str("to_location") == r.Str("location")))
                errors.Add($"{p}.t_warehouse", "Source and target warehouses must differ");
            if (purpose is "Transit Dispatch" or "Transit Receipt" && s == t) errors.Add($"{p}.t_warehouse", "Source and target warehouses must differ");
            if (purpose == "Material Receipt") Batches.SetExpiry(item, r, Stock.DateOf(c.Doc));
            if (purpose == "Material Receipt" && r.Dec("basic_rate") <= 0) errors.Add($"{p}.basic_rate", "Enter the cost per unit for a receipt");
        }
        errors.ThrowIfAny();
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) return;
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var purpose = d.Str("purpose");
        var date = Stock.DateOf(c.Doc);
        await Periods.CheckAsync(m, c.User, date, null, "posting_date", ct);
        var plan = await StockPlan.CreateAsync(m, guard, c.Doc, ct);
        var offset = d.Str("offset_account");
        var posting = new Posting(date, d.Str("remarks") ?? $"{purpose} {c.Doc.Name}");
        var rows = d.Rows("items");
        decimal total = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i]; var p = $"items[{i}]";
            var item = r.Str("item")!; var qty = Stock.Qty(r);
            var s = purpose == "Material Receipt" ? null : r.Str("s_warehouse") ?? d.Str("from_warehouse");
            var t = purpose == "Material Issue" ? null : r.Str("t_warehouse") ?? d.Str("to_warehouse");
            var cc = r.Str("cost_center") ?? d.Str("cost_center");
            // Issues may use expired or blocked batches: that is how they are written off.
            var value = s is not null ? await plan.OutAsync(item, s, qty, $"{p}.qty", ct, r, allowExpired: purpose != "Transit Receipt") : D.R2(r.Dec("qty") * r.Dec("basic_rate"));
            if (t is not null) await plan.InAsync(item, t, qty, value, $"{p}.qty", ct, r, r.Str("to_location") ?? (s is null ? r.Str("location") : null));
            r["valuation_rate"] = qty > 0 ? Math.Round(value / qty, 4) : 0m;
            r["amount"] = value;
            total += value;
            var other = r.Str("expense_account") ?? offset ?? await Stock.SettingAccountAsync(m, "stock_adjustment_account", "Stock adjustment", ct);
            if (t is not null) posting.Dr(await Stock.InventoryAccountAsync(m, t, ct), value, costCenter: cc);
            else posting.Dr(other, value, costCenter: cc);
            if (s is not null) posting.Cr(await Stock.InventoryAccountAsync(m, s, ct), value, costCenter: cc);
            else posting.Cr(other, value, costCenter: cc);
        }
        plan.Lock("StockEntry", d.Str("transit_entry"));
        plan.Finish(c);
        if (purpose == "Material Receipt") Batches.EmitMasters(c);
        d["total_value"] = total;
        var lines = StockPosting.Build(posting);
        if (purpose == "Material Issue") await BudgetControl.CheckAsync(c, m, ledger, lines, d.Str("company"), ct);
        c.AddLedgers(lines);
    }

    public async Task OnCancelAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        await Stock.CheckCancelAsync(c, m, guard, ct);
        await Reversal.ApplyAsync(c, ledger, m, clock, ct);
    }
}

/// <summary>Stock Opname: system qty &amp; value per item (recomputed on every save), variance against physical count; submit posts the value variance.</summary>
public sealed class StockReconciliationHook(ILedgerReader ledger, IDocumentStore store, TimeProvider clock, IStockGuard guard)
    : IBeforeValidate<StockReconciliation>, IAfterSave<StockReconciliation>, IOnCancel<StockReconciliation>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var wh = d.Str("warehouse");
        if (wh is null) return;
        var moves = await Stock.AllAsync(m, c.Doc.DocType, c.Doc.Name, ct);
        var bins = Stock.Bins(moves);
        var details = Stock.Details(moves);
        var rows = d.Rows("items");
        var errors = new Errors();
        foreach (var g in rows.GroupBy(r => (Item: r.Str("item"), Batch: r.Str("batch_no"), Location: r.Str("location"))).Where(g => g.Key.Item is not null && g.Count() > 1))
            errors.Add("items", $"{g.Key.Item} is listed more than once");
        foreach (var g in rows.GroupBy(r => r.Str("item")).Where(g => g.Key is not null && g.Select(r => (r.Str("batch_no") is null, r.Str("location") is null)).Distinct().Count() > 1))
            errors.Add("items", $"{g.Key}: count every line by batch and storage location in the same way");
        decimal total = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var item = await Stock.StockItemAsync(m, r.Str("item"), $"items[{i}].item", ct);
            var b = bins.GetValueOrDefault((item.Name, wh)) ?? new Bin();
            var rate = r.Dec("new_rate") > 0 ? r.Dec("new_rate") : b.Rate;
            var newValue = D.R2(r.Dec("counted_qty") * rate);
            string? batch = r.Str("batch_no"), location = r.Str("location");
            var split = batch is not null || location is not null; // one batch or location of the item's balance
            var current = split ? details.Where(kv => kv.Key.Item == item.Name && kv.Key.Wh == wh && (batch is null || kv.Key.Batch == batch) && (location is null || kv.Key.Location == location)).Sum(kv => kv.Value) : b.Qty;
            var currentValue = split ? D.R2(current * b.Rate) : b.Value;
            r["item_name"] = item.Data.Str("item_name");
            r["current_qty"] = current; r["current_rate"] = Math.Round(b.Rate, 4);
            r["qty_difference"] = r.Dec("counted_qty") - current;
            r["amount_difference"] = newValue - currentValue;
            total += newValue - currentValue;
            if (item.Data.Bool("has_batch_no") && batch is null) errors.Add($"items[{i}].batch_no", $"{item.Name} is tracked by batch: count each batch on its own line");
            if (item.Data.Bool("has_serial_no") && r.Dec("qty_difference") != 0)
                errors.Add($"items[{i}].counted_qty", $"{item.Name} is tracked by serial number: correct the difference with a stock entry that names the serial numbers");
            if (r.Dec("counted_qty") > 0 && rate <= 0) errors.Add($"items[{i}].new_rate", $"{item.Name} has no valuation rate yet; enter the cost per unit");
        }
        d["total_difference"] = total;
        errors.ThrowIfAny();
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) return;
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var wh = d.Str("warehouse")!;
        var date = Stock.DateOf(c.Doc);
        await Periods.CheckAsync(m, c.User, date, null, "posting_date", ct);
        var plan = await StockPlan.CreateAsync(m, guard, c.Doc, ct);
        var rows = d.Rows("items");
        for (var i = 0; i < rows.Count; i++) plan.Touch(rows[i].Str("item")!, wh, $"items[{i}].item"); // only check backdating
        plan.Finish(c);
        var total = rows.Sum(r => r.Dec("amount_difference"));
        if (total == 0) return;
        var inventory = await Stock.InventoryAccountAsync(m, wh, ct);
        var diffAccount = d.Str("difference_account") ?? await Stock.SettingAccountAsync(m, "stock_adjustment_account", "Stock adjustment", ct);
        var posting = new Posting(date, d.Str("remarks") ?? $"Stock count {wh} {c.Doc.Name}");
        posting.Dr(inventory, total); posting.Cr(diffAccount, total); // negative amounts are automatically flipped by Posting
        c.AddLedgers(StockPosting.Build(posting));
    }

    public async Task OnCancelAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        await Stock.CheckCancelAsync(c, m, guard, ct);
        await Reversal.ApplyAsync(c, ledger, m, clock, ct);
    }
}

/// <summary>Stock Opname "Fetch items" action: all items with a balance in the warehouse, counted qty = system qty.</summary>
public sealed class StockReconciliationFetchAction(IDocumentStore store) : IFormAction<StockReconciliation>
{
    public string ActionId => "erp.stockopname.fetch";
    public string Label => "Fetch items";
    public string Icon => "list";

    public bool IsVisible(UserContext user, Document doc) => doc.DocStatus == DocStatus.Draft;

    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct)
    {
        var wh = ctx.Doc.Data.Str("warehouse");
        if (wh is null) return FormActionResult.Fail("Choose the warehouse first");
        var m = new Masters(store, ctx.Doc.TenantId);
        var moves = await Stock.AllAsync(m, ctx.Doc.DocType, ctx.Doc.Name, ct);
        var byLocation = await Scm.OnAsync(m, Scm.Locations, ct);
        var rows = new List<Dictionary<string, object?>>();
        foreach (var g in Stock.Details(moves).Where(kv => kv.Key.Wh == wh).GroupBy(kv => kv.Key.Item).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var byBatch = (await m.GetAsync("Item", g.Key, ct))?.Data.Bool("has_batch_no") == true;
            foreach (var line in g.GroupBy(kv => (Batch: byBatch ? kv.Key.Batch : null, Location: byLocation && g.All(x => x.Key.Location is not null || x.Value == 0) ? kv.Key.Location : null))
                         .Select(x => (x.Key, Qty: x.Sum(kv => kv.Value))).Where(x => x.Qty != 0).OrderBy(x => x.Key.Location, StringComparer.Ordinal).ThenBy(x => x.Key.Batch, StringComparer.Ordinal))
                rows.Add(new Dictionary<string, object?> { ["item"] = g.Key, ["batch_no"] = line.Key.Batch, ["location"] = line.Key.Location, ["counted_qty"] = line.Qty });
        }
        await ctx.Docs.UpdateAsync(ctx.User, ctx.Doc.DocType, ctx.Doc.Name, ctx.Doc.Version, new Dictionary<string, object?> { ["items"] = rows }, ct);
        return FormActionResult.Ok($"{rows.Count} items loaded; enter the counted quantities");
    }
}

/// <summary>Goods Receipt for stock items: enters warehouse at PO net price (converted to functional currency); Dr inventory / Cr goods received not billed.</summary>
public sealed class GoodsReceiptStockHook(ILedgerReader ledger, IDocumentStore store, TimeProvider clock, IStockGuard guard)
    : IBeforeValidate<GoodsReceipt>, IAfterSave<GoodsReceipt>, IOnCancel<GoodsReceipt>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        if (await m.GetAsync("PurchaseOrder", d.Str("purchase_order"), ct) is not { } po) return;
        var lines = po.Data.Rows("items");
        var anyStock = false;
        var errors = new Errors();
        foreach (var r in d.Rows("items"))
        {
            var line = (int)r.Dec("po_line");
            if (line < 1 || line > lines.Count) continue;
            var itemName = lines[line - 1].Str("item");
            var item = await m.GetAsync("Item", itemName, ct);
            r["item"] = itemName;
            r["is_stock_item"] = item?.Data.Bool("is_stock_item") == true;
            r["uom"] = lines[line - 1].Str("uom") ?? item?.Data.Str("uom");
            await Uoms.ApplyAsync(m, r, "items", errors, ct, "received_qty");
            if (item is not null && r.Bool("is_stock_item")) Batches.SetExpiry(item, r, Stock.DateOf(c.Doc));
            anyStock |= r.Bool("is_stock_item");
            if (anyStock && d.Str("warehouse") is null) d.SetIfEmpty("warehouse", item?.Data.Str("default_warehouse"));
        }
        errors.ThrowIfAny();
        if (anyStock) d.SetIfEmpty("warehouse", (await Stock.SettingsAsync(m, ct)).Str("default_warehouse"));
        if (anyStock && d.Str("warehouse") is null) throw Errors.One("warehouse", "Choose the warehouse that receives the stock items");
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) return;
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var stockRows = d.Rows("items").Where(r => r.Bool("is_stock_item")).ToList();
        if (stockRows.Count == 0) return;
        await QualityGate.CheckAsync(m, c.Doc, "inspect_on_receipt", stockRows, ct);
        var po = await m.RequireAsync("PurchaseOrder", d.Str("purchase_order"), "purchase_order", "Purchase order", ct);
        var date = Stock.DateOf(c.Doc);
        await Periods.CheckAsync(m, c.User, date, Periods.LockPayable, "receipt_date", ct);
        var company = await CompanyInfo.LoadAsync(m, po.Data.Str("company"), ct);
        var currency = po.Data.Str("currency") ?? company.BaseCurrency;
        var type = (await m.SingleAsync("AccountingSettings", ct)).Str("default_exchange_rate_type") ?? "BI Middle Rate";
        var fx = await Rates.GetAsync(m, currency, company.BaseCurrency, date, type, ct, c.Messages);
        var lines = po.Data.Rows("items");
        var wh = d.Str("warehouse")!;
        var plan = await StockPlan.CreateAsync(m, guard, c.Doc, ct);
        decimal total = 0;
        foreach (var r in stockRows)
        {
            var line = lines[(int)r.Dec("po_line") - 1];
            var value = D.R2(r.Dec("received_qty") * Math.Round(Procure.UnitNet(line) * fx, 4));
            var qty = Stock.Qty(r, "received_qty");
            r["valuation_rate"] = qty > 0 ? Math.Round(value / qty, 4) : 0m; r["amount"] = value;
            await plan.InAsync(r.Str("item")!, wh, qty, value, "items", ct, r, r.Str("location"));
            total += value;
        }
        plan.Lock("PurchaseOrder", po.Name);
        plan.Finish(c);
        Batches.EmitMasters(c);
        var posting = new Posting(date, $"Goods receipt {c.Doc.Name} ({po.Name})");
        posting.Dr(await Stock.InventoryAccountAsync(m, wh, ct), total);
        posting.Cr(await Stock.SettingAccountAsync(m, "grni_account", "Stock received not billed", ct), total);
        c.AddLedgers(StockPosting.Build(posting));
    }

    public async Task OnCancelAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        await Stock.CheckCancelAsync(c, m, guard, ct);
        await Reversal.ApplyAsync(c, ledger, m, clock, ct);
    }
}

/// <summary>
/// Sales invoices &amp; credit notes with Update stock: goods issued (invoice) / returned (credit note) at warehouse moving average;
/// Dr COGS / Cr inventory (credit note: the reverse). Reversal on cancel follows the invoice journal (invoice Reversal hook).
/// </summary>
public sealed class SalesStockHook(IDocumentStore store, IStockGuard guard) : IBeforeValidate<SalesInvoice>, IAfterSave<SalesInvoice>, IOnCancel<SalesInvoice>,
    IBeforeValidate<SalesCreditNote>, IAfterSave<SalesCreditNote>, IOnCancel<SalesCreditNote>
{
    private async Task PrepareAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        var m = new Masters(store, c.Doc.TenantId);
        await Uoms.ApplyAllAsync(m, d, ct);
        if (!d.Bool("update_stock"))
        {
            foreach (var r in d.Rows("items")) { r["valuation_rate"] = null; r["stock_amount"] = null; }
            await Fulfilment.WarnNotDeliveredAsync(c, m, ct);
            return;
        }
        await Fulfilment.CheckUpdateStockAsync(m, c.Doc, ct);
        d.SetIfEmpty("warehouse", (await Stock.SettingsAsync(m, ct)).Str("default_warehouse"));
        if (d.Str("warehouse") is null) throw Errors.One("warehouse", "Choose the warehouse for 'Update stock'");
    }

    private async Task PostAsync(HookContext c, bool isReturn, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft || !c.Doc.Data.Bool("update_stock")) return;
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var wh = d.Str("warehouse")!;
        var plan = await StockPlan.CreateAsync(m, guard, c.Doc, ct, d.Str("sales_order"));
        var original = isReturn ? await m.GetAsync("SalesInvoice", d.Str("return_against"), ct) : null;
        var cogs = await Stock.SettingAccountAsync(m, "cogs_account", "Cost of goods sold", ct);
        var inventory = await Stock.InventoryAccountAsync(m, wh, ct);
        var posting = new Posting(Stock.DateOf(c.Doc), $"Cost of goods {(isReturn ? "returned" : "sold")} {c.Doc.Name}");
        var rows = d.Rows("items");
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var item = await m.GetAsync("Item", r.Str("item"), ct);
            if (item?.Data.Bool("is_stock_item") != true) { r["valuation_rate"] = null; r["stock_amount"] = null; continue; }
            var qty = Stock.Qty(r);
            decimal value;
            if (!isReturn) value = await plan.OutAsync(item.Name, wh, qty, $"items[{i}].qty", ct, r);
            else
            {
                // Returns are valued at the original invoice's COGS if available, otherwise at the current warehouse moving average.
                var origRate = original?.Data.Rows("items").FirstOrDefault(x => x.Str("item") == item.Name && Stock.HasStock(x))?.Dec("valuation_rate");
                value = D.R2(qty * (origRate is > 0m ? origRate.Value : plan.Get(item.Name, wh).Rate));
                await plan.InAsync(item.Name, wh, qty, value, $"items[{i}].qty", ct, r, r.Str("location"));
            }
            r["valuation_rate"] = qty > 0 ? Math.Round(value / qty, 4) : 0m;
            r["stock_amount"] = value;
            var cc = r.Str("cost_center");
            if (!isReturn) { posting.Dr(cogs, value, costCenter: cc); posting.Cr(inventory, value, costCenter: cc); }
            else { posting.Dr(inventory, value, costCenter: cc); posting.Cr(cogs, value, costCenter: cc); }
        }
        plan.Finish(c);
        c.AddLedgers(StockPosting.Build(posting));
    }

    Task IBeforeValidate<SalesInvoice>.BeforeValidateAsync(HookContext c, CancellationToken ct) => PrepareAsync(c, ct);
    Task IAfterSave<SalesInvoice>.AfterSaveAsync(HookContext c, CancellationToken ct) => PostAsync(c, false, ct);
    Task IOnCancel<SalesInvoice>.OnCancelAsync(HookContext c, CancellationToken ct) => Stock.CheckCancelAsync(c, new Masters(store, c.Doc.TenantId), guard, ct);
    Task IBeforeValidate<SalesCreditNote>.BeforeValidateAsync(HookContext c, CancellationToken ct) => PrepareAsync(c, ct);
    Task IAfterSave<SalesCreditNote>.AfterSaveAsync(HookContext c, CancellationToken ct) => PostAsync(c, true, ct);
    Task IOnCancel<SalesCreditNote>.OnCancelAsync(HookContext c, CancellationToken ct) => Stock.CheckCancelAsync(c, new Masters(store, c.Doc.TenantId), guard, ct);
}

/// <summary>
/// Purchase invoices &amp; stock items. Update stock: stock lines are posted to the warehouse inventory account (inbound at line amount × exchange rate).
/// With PO and without Update stock: stock lines go to the goods-received-not-billed account (receipt is via Goods Receipt).
/// Debit notes (return to supplier) do not change stock: the goods leave with a Supplier Return.
/// Registered before PurchaseInvoiceHook so line accounts are populated when the invoice hook fills in the remaining accounts.
/// </summary>
public sealed class PurchaseStockHook(IDocumentStore store, IStockGuard guard) : IBeforeValidate<PurchaseInvoice>, IAfterSave<PurchaseInvoice>, IOnCancel<PurchaseInvoice>,
    IBeforeValidate<PurchaseDebitNote>, IAfterSave<PurchaseDebitNote>
{
    async Task IBeforeValidate<PurchaseInvoice>.BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var update = d.Bool("update_stock");
        await Uoms.ApplyAllAsync(m, d, ct);
        if (update)
        {
            d.SetIfEmpty("warehouse", (await Stock.SettingsAsync(m, ct)).Str("default_warehouse"));
            if (d.Str("warehouse") is null) throw Errors.One("warehouse", "Choose the warehouse for 'Update stock'");
            if (d.Str("purchase_order") is { } po && (await m.QueryAsync("GoodsReceipt", [new FilterClause("purchase_order", "=", po)], ct, take: 50))
                    .Any(g => g.DocStatus == DocStatus.Submitted && g.Data.Rows("items").Any(r => r.Bool("is_stock_item"))))
                throw Errors.One("update_stock", $"{po} is already received with goods receipts; untick 'Update stock' so the invoice clears 'stock received not billed'");
        }
        var rows = d.Rows("items");
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var item = await m.GetAsync("Item", r.Str("item"), ct);
            if (item?.Data.Bool("is_stock_item") != true) { r["valuation_rate"] = null; r["stock_amount"] = null; continue; }
            if (update) Batches.SetExpiry(item, r, Stock.DateOf(c.Doc));
            if (update) r["expense_account"] = await Stock.InventoryAccountAsync(m, d.Str("warehouse")!, ct);
            else if (d.Str("purchase_order") is not null) r["expense_account"] = await Stock.SettingAccountAsync(m, "grni_account", "Stock received not billed", ct);
            else c.Messages.Add($"{item.Name} is a stock item but this invoice does not update stock; it is booked to {r.Str("expense_account") ?? "the expense account"}");
        }
    }

    async Task IAfterSave<PurchaseInvoice>.AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) return;
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        if (!d.Bool("update_stock")) { await Grni.PostInvoiceVarianceAsync(c, m, ct); return; }
        var wh = d.Str("warehouse")!;
        var fx = d.Dec("exchange_rate") is > 0m and var x ? x : 1m;
        var plan = await StockPlan.CreateAsync(m, guard, c.Doc, ct);
        var rows = d.Rows("items");
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if ((await m.GetAsync("Item", r.Str("item"), ct))?.Data.Bool("is_stock_item") != true) continue;
            var value = D.R2(r.Dec("amount") * fx); // matches the amount debited to the inventory account by the invoice journal
            r["stock_amount"] = value;
            var qty = Stock.Qty(r);
            r["valuation_rate"] = qty > 0 ? Math.Round(value / qty, 4) : 0m;
            await plan.InAsync(r.Str("item")!, wh, qty, value, $"items[{i}].qty", ct, r, r.Str("location"));
        }
        plan.Finish(c);
        Batches.EmitMasters(c);
    }

    Task IOnCancel<PurchaseInvoice>.OnCancelAsync(HookContext c, CancellationToken ct) => Stock.CheckCancelAsync(c, new Masters(store, c.Doc.TenantId), guard, ct);

    async Task IBeforeValidate<PurchaseDebitNote>.BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        if (d.Bool("update_stock")) throw Errors.One("update_stock", "Debit notes do not move stock; return the goods with a Supplier Return, or issue them with a Material Issue stock entry");
        var m = new Masters(store, c.Doc.TenantId);
        await Uoms.ApplyAllAsync(m, d, ct);
        if (d.Str("purchase_return") is null) return;
        // The return debited "received not billed"; the debit note clears it.
        foreach (var r in d.Rows("items"))
            if ((await m.GetAsync("Item", r.Str("item"), ct))?.Data.Bool("is_stock_item") == true)
                r["expense_account"] = await Stock.SettingAccountAsync(m, "grni_account", "Stock received not billed", ct);
    }

    async Task IAfterSave<PurchaseDebitNote>.AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus == DocStatus.Submitted && c.Previous?.DocStatus == DocStatus.Draft)
            await Grni.PostReturnVarianceAsync(c, new Masters(store, c.Doc.TenantId), ct);
    }
}
