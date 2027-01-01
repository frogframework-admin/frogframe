using Apps.Erp.Accounting;
using Framework.Accounting;
using Framework.Actions;
using Framework.Documents;
using Framework.Hooks;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Hooks;

public sealed class DeliveryNote { }
public sealed class PickList { }
public sealed class PackingSlip { }
public sealed class Shipment { }
public sealed class StockReservation { }

/// <summary>Shared by the form actions that create a draft document and open it.</summary>
internal static class MakeDocument
{
    public static async Task<FormActionResult> RunAsync(FormActionContext ctx, string docType, string label, Dictionary<string, object?> data, CancellationToken ct)
    {
        try
        {
            var doc = await ctx.Docs.InsertAsync(ctx.User, docType, data, $"Created from {ctx.Doc.Name}", ct);
            return FormActionResult.NavigateTo($"/app/{docType}/{doc.Name}", $"Draft {label} {doc.Name} created");
        }
        catch (Exception ex) when (ex is ValidationFailedException or PermissionDeniedException or InvalidPayloadException)
        {
            return FormActionResult.Fail($"Could not create the {label}: {ex.Message}");
        }
    }
}

/// <summary>Delivery note: lines from the open order quantities; submit issues stock at moving average (Dr cost of goods sold / Cr inventory).</summary>
public sealed class DeliveryNoteHook(ILedgerReader ledger, IDocumentStore store, TimeProvider clock, IStockGuard guard)
    : IBeforeValidate<DeliveryNote>, IAfterSave<DeliveryNote>, IOnCancel<DeliveryNote>, IOnLoad<DeliveryNote>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var errors = new Errors();
        List<Fulfilment.Line>? lines = null;
        if (await m.GetAsync("PickList", d.Str("pick_list"), ct) is { } pick)
        {
            if (pick.DocStatus != DocStatus.Submitted) throw Errors.One("pick_list", $"{pick.Name} is not submitted or has been cancelled");
            d["sales_order"] = pick.Data.Str("sales_order");
            d.SetIfEmpty("warehouse", pick.Data.Str("warehouse"));
            if ((await m.QueryAsync("DeliveryNote", [new FilterClause("pick_list", "=", pick.Name)], ct, take: 50)).FirstOrDefault(x => x.Name != c.Doc.Name && x.DocStatus != DocStatus.Cancelled) is { } used)
                throw Errors.One("pick_list", $"{pick.Name} is already delivered with {used.Name}");
            if (d.Rows("items").Count == 0)
                d["items"] = pick.Data.Rows("items").Where(r => r.Dec("picked_qty") > 0).Select(r => new Dictionary<string, object?>
                {
                    ["so_line"] = r.TryGetValue("so_line", out var no) ? no : null, ["item"] = r.Str("item"), ["qty"] = r.Dec("picked_qty"), ["uom"] = r.Str("uom"),
                    ["location"] = r.Str("location"), ["batch_no"] = r.Str("batch_no"), ["serial_nos"] = r.Str("serial_nos"),
                }).ToList();
        }
        if (await m.GetAsync("SalesOrder", d.Str("sales_order"), ct) is { } so)
        {
            if (so.DocStatus != DocStatus.Submitted) throw Errors.One("sales_order", $"{so.Name} is not submitted or has been cancelled");
            d.SetIfEmpty("customer", so.Data.Str("customer"));
            d.SetIfEmpty("company", so.Data.Str("company"));
            if (so.Data.Str("customer") != d.Str("customer")) throw Errors.One("sales_order", $"{so.Name} belongs to another customer");
            lines = await Fulfilment.LinesAsync(m, so, c.Doc.Name, ct);
            if (d.Rows("items").Count == 0)
                d["items"] = await Fulfilment.OpenRowsAsync(m, lines, ct);
            if (d.Rows("items").Count == 0) throw Errors.One("sales_order", $"Nothing left to deliver on {so.Name}");
        }
        d.SetIfEmpty("warehouse", (await Stock.SettingsAsync(m, ct)).Str("default_warehouse"));
        var rows = d.Rows("items");
        if (rows.Count == 0) throw Errors.One("items", "At least one item line is required");
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var item = await Stock.StockItemAsync(m, r.Str("item"), $"items[{i}].item", ct);
            await Uoms.ApplyAsync(m, r, $"items[{i}]", errors, ct);
            if (r.Dec("qty") <= 0) errors.Add($"items[{i}].qty", "Quantity must be greater than 0");
            if ((r.Str("warehouse") ?? d.Str("warehouse")) is null) errors.Add($"items[{i}].warehouse", $"Choose the warehouse for {item.Name}");
        }
        errors.ThrowIfAny();
        if (c.Doc.DocStatus == DocStatus.Draft || c.Previous?.DocStatus == DocStatus.Draft)
            d["items"] = rows = await Batches.AllocateAsync(m, c.Doc, rows, r => r.Str("warehouse") ?? d.Str("warehouse"), false, false, ct);

        if (lines is not null)
        {
            var tolerance = 1 + (await Scm.SettingsAsync(m, ct)).Dec("over_delivery_percent") / 100m;
            foreach (var r in rows.Where(r => r.Dec("so_line") <= 0))
                r["so_line"] = (long?)(lines.FirstOrDefault(l => l.Item == r.Str("item") && l.Open > 0) ?? lines.FirstOrDefault(l => l.Item == r.Str("item")))?.No;
            foreach (var g in rows.GroupBy(r => (int)r.Dec("so_line")))
            {
                var line = lines.FirstOrDefault(l => l.No == g.Key);
                if (line is null || g.Any(r => r.Str("item") != line.Item)) { errors.Add("items", $"{g.First().Str("item")} is not on line {g.Key} of {d.Str("sales_order")}"); continue; }
                var qty = g.Sum(r => Stock.Qty(r));
                if (line.Delivered + qty > line.Ordered * tolerance) errors.Add("items", $"{line.Item}: only {line.Open:0.###} left to deliver on {d.Str("sales_order")}, {qty:0.###} entered");
            }
        }
        errors.ThrowIfAny();
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) return;
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var date = Stock.DateOf(c.Doc);
        await Periods.CheckAsync(m, c.User, date, Periods.LockReceivable, "posting_date", ct);
        var rows = d.Rows("items");
        await QualityGate.CheckAsync(m, c.Doc, "inspect_on_delivery", rows, ct);
        var plan = await StockPlan.CreateAsync(m, guard, c.Doc, ct, d.Str("sales_order"));
        var cogs = await Stock.SettingAccountAsync(m, "cogs_account", "Cost of goods sold", ct);
        var posting = new Posting(date, $"Cost of goods delivered {c.Doc.Name}");
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i]; var wh = (r.Str("warehouse") ?? d.Str("warehouse"))!; var qty = Stock.Qty(r);
            var value = await plan.OutAsync(r.Str("item")!, wh, qty, $"items[{i}].qty", ct, r);
            r["valuation_rate"] = qty > 0 ? Math.Round(value / qty, 4) : 0m;
            r["stock_amount"] = value;
            posting.Dr(cogs, value, costCenter: r.Str("cost_center"));
            posting.Cr(await Stock.InventoryAccountAsync(m, wh, ct), value, costCenter: r.Str("cost_center"));
        }
        plan.Lock("SalesOrder", d.Str("sales_order"));
        plan.Finish(c);
        c.AddLedgers(StockPosting.Build(posting));
    }

    public async Task OnCancelAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        await Stock.CheckCancelAsync(c, m, guard, ct);
        await Reversal.ApplyAsync(c, ledger, m, clock, ct);
    }

    public async Task OnLoadAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        c.Doc.Data["billing_status"] = await Delivered.InvoiceOfAsync(m, c.Doc.Name, ct) is null ? "Not billed" : "Billed";
        c.Doc.Data["shipping_status"] = (await m.QueryAsync("Shipment", [], ct, "ship_date", "desc", 2000))
            .FirstOrDefault(s => s.Data.Str("status") != "Cancelled" && s.Data.Rows("deliveries").Any(r => r.Str("delivery_note") == c.Doc.Name)) is { } sh ? $"{sh.Data.Str("status")} ({sh.Name})" : null;
    }
}

internal static class Delivered
{
    public static async Task<Document?> InvoiceOfAsync(Masters m, string note, CancellationToken ct) =>
        (await m.QueryAsync("SalesInvoice", [new FilterClause("delivery_note", "=", note)], ct, take: 50)).FirstOrDefault(i => i.DocStatus == DocStatus.Submitted);
}

/// <summary>Sales order: UOM conversion on lines and delivery status.</summary>
public sealed class SalesOrderFulfilmentHook(IDocumentStore store) : IBeforeValidate<SalesOrder>, IOnLoad<SalesOrder>
{
    public Task BeforeValidateAsync(HookContext c, CancellationToken ct) => Uoms.ApplyAllAsync(new Masters(store, c.Doc.TenantId), c.Doc.Data, ct);

    public async Task OnLoadAsync(HookContext c, CancellationToken ct) =>
        c.Doc.Data["delivery_status"] = c.Doc.DocStatus != DocStatus.Submitted ? "Not delivered"
            : Fulfilment.Status(await Fulfilment.LinesAsync(new Masters(store, c.Doc.TenantId), c.Doc, null, ct));
}

/// <summary>Sales invoice for a delivery note: same customer and order, one invoice per note.</summary>
public sealed class SalesInvoiceDeliveryHook(IDocumentStore store) : IBeforeValidate<SalesInvoice>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        if (await m.GetAsync("DeliveryNote", d.Str("delivery_note"), ct) is not { } note) return;
        if (note.DocStatus != DocStatus.Submitted) throw Errors.One("delivery_note", $"{note.Name} is not submitted or has been cancelled");
        if (note.Data.Str("customer") != d.Str("customer")) throw Errors.One("delivery_note", $"{note.Name} belongs to another customer");
        d.SetIfEmpty("sales_order", note.Data.Str("sales_order"));
        if (await Delivered.InvoiceOfAsync(m, note.Name, ct) is { } inv && inv.Name != c.Doc.Name) throw Errors.One("delivery_note", $"{note.Name} is already billed with {inv.Name}");
    }
}

public sealed class SalesOrderMakeDeliveryAction : IFormAction<SalesOrder>
{
    public string ActionId => "erp.salesorder.deliver";
    public string Label => "Create delivery note";
    public string Icon => "truck";
    public bool IsVisible(UserContext user, Document doc) =>
        doc.DocStatus == DocStatus.Submitted && doc.Data.Str("delivery_status") is "Not delivered" or "Partly delivered" && user.HasRole(ErpRoles.StockKeeper);
    public Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct) =>
        MakeDocument.RunAsync(ctx, "DeliveryNote", "delivery note", new() { ["sales_order"] = ctx.Doc.Name, ["customer"] = ctx.Doc.Data.Str("customer"), ["company"] = ctx.Doc.Data.Str("company") }, ct);
}

public sealed class SalesOrderMakePickListAction(IDocumentStore store) : IFormAction<SalesOrder>
{
    public string ActionId => "erp.salesorder.pick";
    public string Label => "Create pick list";
    public string Icon => "list-checks";
    public bool IsVisible(UserContext user, Document doc) =>
        doc.DocStatus == DocStatus.Submitted && doc.Data.Str("delivery_status") is "Not delivered" or "Partly delivered" && user.HasRole(ErpRoles.StockKeeper);
    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct)
    {
        var wh = (await Stock.SettingsAsync(new Masters(store, ctx.Doc.TenantId), ct)).Str("default_warehouse");
        if (wh is null) return FormActionResult.Fail("Set the default warehouse in Stock Settings, or create the pick list by hand");
        return await MakeDocument.RunAsync(ctx, "PickList", "pick list", new() { ["sales_order"] = ctx.Doc.Name, ["company"] = ctx.Doc.Data.Str("company"), ["warehouse"] = wh }, ct);
    }
}

public sealed class SalesOrderReserveAction(IDocumentStore store) : IFormAction<SalesOrder>
{
    public string ActionId => "erp.salesorder.reserve";
    public string Label => "Reserve stock";
    public string Icon => "lock";
    public bool IsVisible(UserContext user, Document doc) =>
        doc.DocStatus == DocStatus.Submitted && doc.Data.Str("delivery_status") is "Not delivered" or "Partly delivered" && (user.HasRole(ErpRoles.StockKeeper) || user.HasRole(ErpRoles.CrmSales));
    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct) =>
        await MakeDocument.RunAsync(ctx, "StockReservation", "stock reservation", new()
        {
            ["sales_order"] = ctx.Doc.Name, ["warehouse"] = (await Stock.SettingsAsync(new Masters(store, ctx.Doc.TenantId), ct)).Str("default_warehouse"),
        }, ct);
}

public sealed class PickListMakeDeliveryAction : IFormAction<PickList>
{
    public string ActionId => "erp.picklist.deliver";
    public string Label => "Create delivery note";
    public string Icon => "truck";
    public bool IsVisible(UserContext user, Document doc) => doc.DocStatus == DocStatus.Submitted && user.HasRole(ErpRoles.StockKeeper);
    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct)
    {
        var so = await ctx.Docs.GetAsync(UserContext.System(ctx.Doc.TenantId), "SalesOrder", ctx.Doc.Data.Str("sales_order")!, ct);
        return await MakeDocument.RunAsync(ctx, "DeliveryNote", "delivery note", new()
        {
            ["pick_list"] = ctx.Doc.Name, ["sales_order"] = so.Name, ["customer"] = so.Data.Str("customer"), ["company"] = so.Data.Str("company"), ["warehouse"] = ctx.Doc.Data.Str("warehouse"),
        }, ct);
    }
}

/// <summary>Draft invoice for exactly what a delivery note delivered, at the order's prices.</summary>
public sealed class DeliveryNoteMakeInvoiceAction(IDocumentStore store, TimeProvider clock) : IFormAction<DeliveryNote>
{
    public string ActionId => "erp.deliverynote.make_invoice";
    public string Label => "Create Sales Invoice";
    public string Icon => "receipt";
    public bool IsVisible(UserContext user, Document doc) => doc.DocStatus == DocStatus.Submitted && doc.Data.Str("billing_status") != "Billed" && user.HasRole(ErpRoles.FinanceReceivable);

    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct)
    {
        var m = new Masters(store, ctx.Doc.TenantId);
        var d = ctx.Doc.Data;
        var so = await m.GetAsync("SalesOrder", d.Str("sales_order"), ct);
        var soLines = so?.Data.Rows("items") ?? [];
        var customer = await m.GetAsync("Customer", d.Str("customer"), ct);
        var priceList = so?.Data.Str("price_list") ?? customer?.Data.Str("default_price_list");
        var today = DateOnly.FromDateTime(clock.GetLocalNow().Date);
        var items = new List<Dictionary<string, object?>>();
        // Batches split a line into several rows; the invoice shows one line again.
        foreach (var g in d.Rows("items").GroupBy(r => ((int)r.Dec("so_line"), r.Str("item"), r.Str("uom"))))
        {
            var line = g.Key.Item1 >= 1 && g.Key.Item1 <= soLines.Count ? soLines[g.Key.Item1 - 1] : null;
            var factor = g.First().Dec("conversion_factor") is > 0m and var f ? f : 1m;
            var lineFactor = line?.Dec("conversion_factor") is > 0m and var lf ? lf : 1m;
            items.Add(new()
            {
                ["item"] = g.Key.Item2, ["item_name"] = g.First().Str("item_name"), ["description"] = line?.Str("description"), ["qty"] = g.Sum(r => r.Dec("qty")), ["uom"] = g.Key.Item3,
                ["rate"] = line is null ? 0m : Math.Round(line.Dec("rate") * factor / lineFactor, 2), ["discount_percent"] = line?.Dec("discount_percent") ?? 0m, ["is_vat_applicable"] = line?.Bool("is_vat_applicable") ?? true,
            });
        }
        if (so is null) await Crm.FillLinesAsync(m, items, priceList, d.Str("customer"), today, ct);
        return await MakeDocument.RunAsync(ctx, "SalesInvoice", "sales invoice", new()
        {
            ["company"] = d.Str("company"), ["customer"] = d.Str("customer"), ["posting_date"] = D.Iso(today), ["due_date"] = D.Iso(today), ["currency"] = so?.Data.Str("currency") ?? "IDR",
            ["price_list"] = priceList, ["payment_term"] = so?.Data.Str("payment_term"), ["sales_order"] = so?.Name, ["quotation"] = so?.Data.Str("quotation"), ["sales_rep"] = so?.Data.Str("sales_rep"),
            ["customer_po_no"] = so?.Data.Str("customer_po_no"), ["vat_code"] = so?.Data.Str("vat_code"), ["delivery_note"] = ctx.Doc.Name, ["items"] = items,
        }, ct);
    }
}

/// <summary>Pick list: open order lines split by batch (first expired first) and storage location.</summary>
public sealed class PickListHook(IDocumentStore store) : IBeforeValidate<PickList>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var so = await m.RequireAsync("SalesOrder", d.Str("sales_order"), "sales_order", "Sales order", ct);
        if (so.DocStatus != DocStatus.Submitted) throw Errors.One("sales_order", $"{so.Name} is not submitted or has been cancelled");
        d.SetIfEmpty("company", so.Data.Str("company"));
        if (d.Rows("items").Count == 0)
        {
            d["items"] = await Fulfilment.OpenRowsAsync(m, await Fulfilment.LinesAsync(m, so, null, ct), ct);
            await Uoms.ApplyAllAsync(m, d, ct);
            d["items"] = await Batches.AllocateAsync(m, c.Doc, d.Rows("items"), _ => d.Str("warehouse"), await Scm.OnAsync(m, Scm.Locations, ct), true, ct);
        }
        else await Uoms.ApplyAllAsync(m, d, ct);
        if (d.Rows("items").Count == 0) throw Errors.One("sales_order", $"Nothing left to deliver on {so.Name}");
        if (c.Doc.DocStatus != DocStatus.Submitted) return;
        var rows = d.Rows("items");
        // Nothing entered at all = everything was picked as listed.
        if (rows.All(r => r.Dec("picked_qty") == 0)) foreach (var r in rows) r["picked_qty"] = r.Dec("qty");
        for (var i = 0; i < rows.Count; i++)
            if (rows[i].Dec("picked_qty") > rows[i].Dec("qty")) throw Errors.One($"items[{i}].picked_qty", $"{rows[i].Str("item")}: picked more than listed");
    }
}

/// <summary>Packing slip: packages of one delivery note may not contain more than the note.</summary>
public sealed class PackingSlipHook(IDocumentStore store) : IBeforeValidate<PackingSlip>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var note = await m.RequireAsync("DeliveryNote", d.Str("delivery_note"), "delivery_note", "Delivery note", ct);
        if (note.DocStatus == DocStatus.Cancelled) throw Errors.One("delivery_note", $"{note.Name} has been cancelled");
        var others = (await m.QueryAsync("PackingSlip", [new FilterClause("delivery_note", "=", note.Name)], ct, take: 5000)).Where(x => x.Name != c.Doc.Name && x.DocStatus != DocStatus.Cancelled).ToList();
        if (others.Any(x => x.Data.Dec("package_no") == d.Dec("package_no"))) throw Errors.One("package_no", $"Package {d.Dec("package_no"):0} of {note.Name} already exists");
        var errors = new Errors();
        decimal weight = 0;
        foreach (var r in d.Rows("items"))
        {
            var item = await m.GetAsync("Item", r.Str("item"), ct);
            r.SetIfEmpty("item_name", item?.Data.Str("item_name"));
            weight += r.Dec("qty") * (item?.Data.Dec("weight_kg") ?? 0m);
        }
        foreach (var g in d.Rows("items").GroupBy(r => (Item: r.Str("item"), Batch: r.Str("batch_no"))))
        {
            bool Same(IDictionary<string, object?> r) => r.Str("item") == g.Key.Item && (g.Key.Batch is null || r.Str("batch_no") == g.Key.Batch);
            var left = note.Data.Rows("items").Where(Same).Sum(r => Stock.Qty(r)) - others.SelectMany(x => x.Data.Rows("items")).Where(Same).Sum(r => r.Dec("qty"));
            if (g.Sum(r => r.Dec("qty")) > left) errors.Add("items", $"{g.Key.Item}: only {Math.Max(0, left):0.###} of {note.Name} not yet packed");
        }
        if (d.Dec("net_weight_kg") == 0 && weight > 0) d["net_weight_kg"] = Math.Round(weight, 3);
        errors.ThrowIfAny();
    }
}

/// <summary>Shipment: submitted delivery notes, each on one active shipment only.</summary>
public sealed class ShipmentHook(IDocumentStore store, TimeProvider clock) : IBeforeValidate<Shipment>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        if (d.Str("status") == "Delivered") d.SetIfEmpty("delivered_on", D.Iso(DateOnly.FromDateTime(clock.GetLocalNow().Date)));
        if (d.Str("status") == "Cancelled") return;
        var others = (await m.QueryAsync("Shipment", [], ct, "ship_date", "desc", 5000)).Where(x => x.Name != c.Doc.Name && x.Data.Str("status") is not ("Cancelled" or "Failed")).ToList();
        var errors = new Errors();
        var rows = d.Rows("deliveries");
        for (var i = 0; i < rows.Count; i++)
        {
            var name = rows[i].Str("delivery_note");
            var note = await m.RequireAsync("DeliveryNote", name, $"deliveries[{i}].delivery_note", "Delivery note", ct);
            if (note.DocStatus != DocStatus.Submitted) errors.Add($"deliveries[{i}].delivery_note", $"{name} is not submitted or has been cancelled");
            if (rows.Take(i).Any(r => r.Str("delivery_note") == name)) errors.Add($"deliveries[{i}].delivery_note", $"{name} is listed more than once");
            if (others.FirstOrDefault(x => x.Data.Rows("deliveries").Any(r => r.Str("delivery_note") == name)) is { } o) errors.Add($"deliveries[{i}].delivery_note", $"{name} is already on {o.Name}");
            rows[i]["customer_name"] = note.Data.Str("customer_name");
        }
        errors.ThrowIfAny();
    }
}

/// <summary>Stock reservation: only free stock can be reserved, up to the open order quantity.</summary>
public sealed class StockReservationHook(IDocumentStore store, IStockGuard guard) : IBeforeValidate<StockReservation>, IAfterSave<StockReservation>, IOnLoad<StockReservation>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var so = await m.RequireAsync("SalesOrder", d.Str("sales_order"), "sales_order", "Sales order", ct);
        if (so.DocStatus != DocStatus.Submitted) throw Errors.One("sales_order", $"{so.Name} is not submitted or has been cancelled");
        var open = (await Fulfilment.LinesAsync(m, so, null, ct)).GroupBy(l => l.Item).ToDictionary(g => g.Key, g => g.Sum(l => l.Open));
        foreach (var x in (await Reservations.ListAsync(m, ct, c.Doc.Name)).Where(x => x.Order == so.Name)) open[x.Item] = open.GetValueOrDefault(x.Item) - x.Qty;
        var bins = Stock.Bins(await Stock.AllAsync(m, null, null, ct));
        var reserved = await Reservations.OpenAsync(m, null, ct, c.Doc.Name);
        decimal Free(string item, string wh) => (bins.GetValueOrDefault((item, wh))?.Qty ?? 0) - reserved.GetValueOrDefault((item, wh));
        if (d.Rows("items").Count == 0)
        {
            var rows = new List<Dictionary<string, object?>>();
            foreach (var (item, qty) in open.Where(kv => kv.Value > 0))
            {
                var wh = d.Str("warehouse") ?? await m.StrAsync("Item", item, "default_warehouse", ct);
                if (wh is null) continue;
                var take = Math.Min(qty, Free(item, wh));
                if (take > 0) rows.Add(new() { ["item"] = item, ["warehouse"] = wh, ["qty"] = take });
                if (take < qty) c.Messages.Add($"{item}: {Math.Max(0, take):0.###} of {qty:0.###} can be reserved in {wh}");
            }
            if (rows.Count == 0) throw Errors.One("items", $"No free stock to reserve for {so.Name}");
            d["items"] = rows;
        }
        var errors = new Errors();
        foreach (var r in d.Rows("items")) r.SetIfEmpty("item_name", await m.StrAsync("Item", r.Str("item"), "item_name", ct));
        foreach (var g in d.Rows("items").GroupBy(r => r.Str("item") ?? ""))
        {
            if (g.Sum(r => r.Dec("qty")) > open.GetValueOrDefault(g.Key)) errors.Add("items", $"{g.Key}: only {Math.Max(0, open.GetValueOrDefault(g.Key)):0.###} left to deliver and not yet reserved on {so.Name}");
            foreach (var w in g.GroupBy(r => r.Str("warehouse") ?? ""))
                if (w.Sum(r => r.Dec("qty")) > Free(g.Key, w.Key)) errors.Add("items", $"{g.Key}: only {Math.Max(0, Free(g.Key, w.Key)):0.###} free in {w.Key}");
        }
        errors.ThrowIfAny();
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) return;
        var versions = await guard.ReadAsync(c.Doc.TenantId, ct);
        await BeforeValidateAsync(c, ct); // again, now after the versions were read
        c.Extensions.Add(new StockGuardCheck(c.Doc.Data.Rows("items").Select(r => StockGuardKeys.Bin(r.Str("item")!, r.Str("warehouse")!)).Distinct().ToDictionary(k => k, k => versions.GetValueOrDefault(k))));
    }

    public async Task OnLoadAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted) return;
        var open = (await Reservations.ListAsync(new Masters(store, c.Doc.TenantId), ct)).Where(x => x.Reservation == c.Doc.Name).ToDictionary(x => x.Row, x => x.Qty);
        var rows = c.Doc.Data.Rows("items");
        for (var i = 0; i < rows.Count; i++) rows[i]["open_qty"] = open.GetValueOrDefault(i);
    }
}

/// <summary>Barcode scanning on stock documents: adds the scanned item, or one more unit of it. Accepts barcode, serial number or item code.</summary>
public sealed class BarcodeScanHook<TDoc>(IDocumentStore store) : IOnFieldChange<TDoc>, IBeforeValidate<TDoc>
{
    public async Task OnFieldChangeAsync(HookContext c, string fieldName, CancellationToken ct)
    {
        var d = c.Doc.Data;
        if (fieldName != "scan_barcode" || d.Str("scan_barcode")?.Trim() is not { Length: > 0 } code) return;
        d["scan_barcode"] = null;
        var m = new Masters(store, c.Doc.TenantId);
        var item = (await m.QueryAsync("Item", [new FilterClause("barcode", "=", code)], ct, take: 1)).FirstOrDefault() ?? await m.GetAsync("Item", code, ct);
        string? serial = null;
        if (item is null && (await m.QueryAsync("SerialNumber", [new FilterClause("serial_no", "=", code)], ct, take: 1)).FirstOrDefault() is { } sn)
        {
            item = await m.GetAsync("Item", sn.Data.Str("item"), ct);
            serial = code;
        }
        if (item is null || !item.Data.Bool("is_stock_item")) return;
        var field = typeof(TDoc).Name == "StockReconciliation" ? "counted_qty" : "qty";
        var rows = d.Rows("items");
        var row = rows.FirstOrDefault(r => r.Str("item") == item.Name && (r.Str("uom") is null || r.Str("uom") == item.Data.Str("uom")));
        if (row is null)
        {
            rows.Add(row = new Dictionary<string, object?> { ["item"] = item.Name, ["item_name"] = item.Data.Str("item_name"), [field] = 0m });
            if (field == "qty") row["uom"] = item.Data.Str("uom");
        }
        if (serial is not null)
        {
            if (Stock.Serials(row).Contains(serial)) return;
            row["serial_nos"] = string.Join("\n", Stock.Serials(row).Append(serial));
        }
        row[field] = row.Dec(field) + 1;
        d["items"] = rows;
    }

    public Task BeforeValidateAsync(HookContext c, CancellationToken ct) { c.Doc.Data["scan_barcode"] = null; return Task.CompletedTask; }
}
