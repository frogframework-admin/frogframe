using Apps.Erp.Accounting;
using Framework.Accounting;
using Framework.Actions;
using Framework.Documents;
using Framework.Hooks;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Hooks;

public sealed class SalesReturn { }
public sealed class PurchaseReturn { }
public sealed class LandedCostVoucher { }
public sealed class QualityInspection { }
public sealed class StockClosing { }

/// <summary>Customer return: goods come back at the cost they left with (Dr inventory / Cr cost of goods sold); damaged goods go to their own warehouse.</summary>
public sealed class SalesReturnHook(ILedgerReader ledger, IDocumentStore store, TimeProvider clock, IStockGuard guard)
    : IBeforeValidate<SalesReturn>, IAfterSave<SalesReturn>, IOnCancel<SalesReturn>
{
    private static async Task<Dictionary<int, decimal>> ReturnedAsync(Masters m, string note, string? except, CancellationToken ct) =>
        (await m.QueryAsync("SalesReturn", [new FilterClause("delivery_note", "=", note)], ct, take: 1000)).Where(x => x.DocStatus == DocStatus.Submitted && x.Name != except)
            .SelectMany(x => x.Data.Rows("items")).GroupBy(r => (int)r.Dec("dn_line")).ToDictionary(g => g.Key, g => g.Sum(r => Stock.Qty(r)));

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var note = await m.RequireAsync("DeliveryNote", d.Str("delivery_note"), "delivery_note", "Delivery note", ct);
        if (note.DocStatus != DocStatus.Submitted) throw Errors.One("delivery_note", $"{note.Name} is not submitted or has been cancelled");
        d["customer"] = note.Data.Str("customer");
        d.SetIfEmpty("company", note.Data.Str("company"));
        d.SetIfEmpty("warehouse", note.Data.Str("warehouse"));
        d.SetIfEmpty("damaged_warehouse", (await Scm.SettingsAsync(m, ct)).Str("damaged_warehouse"));
        d.SetIfEmpty("sales_invoice", (await Delivered.InvoiceOfAsync(m, note.Name, ct))?.Name);
        if (await m.GetAsync("SalesInvoice", d.Str("sales_invoice"), ct) is { } inv && inv.Data.Str("customer") != d.Str("customer")) throw Errors.One("sales_invoice", $"{inv.Name} belongs to another customer");
        var lines = note.Data.Rows("items");
        var returned = await ReturnedAsync(m, note.Name, c.Doc.Name, ct);
        decimal Left(int no) => Stock.Qty(lines[no - 1]) - returned.GetValueOrDefault(no);
        if (d.Rows("items").Count == 0)
            d["items"] = Enumerable.Range(1, lines.Count).Where(no => Left(no) > 0).Select(no => new Dictionary<string, object?>
            {
                ["dn_line"] = (long)no, ["item"] = lines[no - 1].Str("item"), ["qty"] = Left(no), ["batch_no"] = lines[no - 1].Str("batch_no"),
                ["serial_nos"] = returned.GetValueOrDefault(no) == 0 ? lines[no - 1].Str("serial_nos") : null, ["condition"] = "Resalable",
            }).ToList();
        var rows = d.Rows("items");
        if (rows.Count == 0) throw Errors.One("items", $"Everything on {note.Name} has been returned");
        await Uoms.ApplyAllAsync(m, d, ct);
        var errors = new Errors();
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.Dec("dn_line") <= 0) r["dn_line"] = (long)(lines.FindIndex(l => l.Str("item") == r.Str("item") && (r.Str("batch_no") is null || l.Str("batch_no") == r.Str("batch_no"))) + 1);
            var no = (int)r.Dec("dn_line");
            if (no < 1 || no > lines.Count || lines[no - 1].Str("item") != r.Str("item")) { errors.Add($"items[{i}].item", $"{r.Str("item")} is not on line {no} of {note.Name}"); continue; }
            r.SetIfEmpty("batch_no", lines[no - 1].Str("batch_no"));
            if (r.Dec("qty") <= 0) errors.Add($"items[{i}].qty", "Quantity must be greater than 0");
            if (Stock.Serials(r).Except(Stock.Serials(lines[no - 1])).FirstOrDefault() is { } sn) errors.Add($"items[{i}].serial_nos", $"Serial number {sn} was not delivered with {note.Name}");
            var target = r.Str("condition") == "Damaged" ? "damaged_warehouse" : "warehouse";
            if (d.Str(target) is null) errors.Add(target, r.Str("condition") == "Damaged" ? "Choose the warehouse for damaged goods" : "Choose the warehouse for resalable goods");
        }
        foreach (var g in rows.GroupBy(r => (int)r.Dec("dn_line")).Where(g => g.Key >= 1 && g.Key <= lines.Count))
            if (g.Sum(r => Stock.Qty(r)) > Left(g.Key)) errors.Add("items", $"{lines[g.Key - 1].Str("item")}: only {Left(g.Key):0.###} of {note.Name} not yet returned");
        errors.ThrowIfAny();
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) return;
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var date = Stock.DateOf(c.Doc);
        await Periods.CheckAsync(m, c.User, date, Periods.LockReceivable, "posting_date", ct);
        var lines = (await m.RequireAsync("DeliveryNote", d.Str("delivery_note"), "delivery_note", "Delivery note", ct)).Data.Rows("items");
        var plan = await StockPlan.CreateAsync(m, guard, c.Doc, ct);
        var cogs = await Stock.SettingAccountAsync(m, "cogs_account", "Cost of goods sold", ct);
        var posting = new Posting(date, $"Goods returned {c.Doc.Name}");
        var rows = d.Rows("items");
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i]; var line = lines[(int)r.Dec("dn_line") - 1]; var qty = Stock.Qty(r);
            var wh = d.Str(r.Str("condition") == "Damaged" ? "damaged_warehouse" : "warehouse")!;
            var value = qty == Stock.Qty(line) ? line.Dec("stock_amount") : D.R2(line.Dec("stock_amount") * qty / Stock.Qty(line));
            await plan.InAsync(r.Str("item")!, wh, qty, value, $"items[{i}].qty", ct, r, r.Str("location"));
            r["valuation_rate"] = qty > 0 ? Math.Round(value / qty, 4) : 0m; r["stock_amount"] = value;
            posting.Dr(await Stock.InventoryAccountAsync(m, wh, ct), value, costCenter: line.Str("cost_center"));
            posting.Cr(cogs, value, costCenter: line.Str("cost_center"));
        }
        plan.Lock("DeliveryNote", d.Str("delivery_note"));
        plan.Finish(c);
        c.AddLedgers(StockPosting.Build(posting));
    }

    public async Task OnCancelAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        await Stock.CheckCancelAsync(c, m, guard, ct);
        await Reversal.ApplyAsync(c, ledger, m, clock, ct);
    }
}

public sealed class DeliveryNoteReturnAction : IFormAction<DeliveryNote>
{
    public string ActionId => "erp.deliverynote.return";
    public string Label => "Return goods";
    public string Icon => "undo-2";
    public bool IsVisible(UserContext user, Document doc) => doc.DocStatus == DocStatus.Submitted && user.HasRole(ErpRoles.StockKeeper);
    public Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct) =>
        MakeDocument.RunAsync(ctx, "SalesReturn", "customer return", new() { ["delivery_note"] = ctx.Doc.Name, ["company"] = ctx.Doc.Data.Str("company") }, ct);
}

/// <summary>Draft credit note for returned goods, at the invoice's prices.</summary>
public sealed class SalesReturnMakeCreditNoteAction(IDocumentStore store, TimeProvider clock) : IFormAction<SalesReturn>
{
    public string ActionId => "erp.salesreturn.credit_note";
    public string Label => "Create credit note";
    public string Icon => "file-minus";
    public bool IsVisible(UserContext user, Document doc) => doc.DocStatus == DocStatus.Submitted && !doc.Data.Bool("replacement") && user.HasRole(ErpRoles.FinanceReceivable);
    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct)
    {
        var m = new Masters(store, ctx.Doc.TenantId);
        if (await m.GetAsync("SalesInvoice", ctx.Doc.Data.Str("sales_invoice"), ct) is not { } inv) return FormActionResult.Fail("The delivery is not billed yet: there is nothing to credit");
        if ((await m.QueryAsync("SalesCreditNote", [new FilterClause("sales_return", "=", ctx.Doc.Name)], ct, take: 10)).FirstOrDefault(x => x.DocStatus != DocStatus.Cancelled) is { } used)
            return FormActionResult.Fail($"{used.Name} already credits this return");
        return await MakeDocument.RunAsync(ctx, "SalesCreditNote", "credit note", new()
        {
            ["company"] = inv.Data.Str("company"), ["customer"] = inv.Data.Str("customer"), ["return_against"] = inv.Name, ["sales_return"] = ctx.Doc.Name, ["reason"] = "Goods return",
            ["posting_date"] = D.Iso(DateOnly.FromDateTime(clock.GetLocalNow().Date)), ["items"] = ReturnLines.AtInvoicePrice(ctx.Doc.Data.Rows("items"), inv.Data.Rows("items")),
        }, ct);
    }
}

internal static class ReturnLines
{
    public static List<Dictionary<string, object?>> AtInvoicePrice(List<Dictionary<string, object?>> returned, List<Dictionary<string, object?>> invoiced)
    {
        var result = new List<Dictionary<string, object?>>();
        foreach (var g in returned.GroupBy(r => r.Str("item")))
        {
            var line = invoiced.FirstOrDefault(r => r.Str("item") == g.Key);
            var factor = line?.Dec("conversion_factor") is > 0m and var f ? f : 1m;
            var stockQty = g.Sum(r => Stock.Qty(r));
            var qty = Math.Round(stockQty / factor, 3);
            var whole = qty * factor == stockQty; // otherwise credit in the stock unit
            var row = new Dictionary<string, object?>
            {
                ["item"] = g.Key, ["item_name"] = g.First().Str("item_name"), ["qty"] = whole ? qty : stockQty, ["uom"] = whole ? line?.Str("uom") : null,
                ["rate"] = whole ? line?.Dec("rate") ?? 0m : D.R2((line?.Dec("rate") ?? 0m) / factor), ["discount_percent"] = line?.Dec("discount_percent") ?? 0m, ["is_vat_applicable"] = line?.Bool("is_vat_applicable") ?? true,
            };
            result.Add(row);
        }
        return result;
    }
}

/// <summary>
/// Supplier return: goods leave at moving average. "Received not billed" is debited with the receipt value (cleared by the debit note, or never billed);
/// the difference is purchase price variance.
/// </summary>
public sealed class PurchaseReturnHook(ILedgerReader ledger, IDocumentStore store, TimeProvider clock, IStockGuard guard)
    : IBeforeValidate<PurchaseReturn>, IAfterSave<PurchaseReturn>, IOnCancel<PurchaseReturn>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var gr = await m.RequireAsync("GoodsReceipt", d.Str("goods_receipt"), "goods_receipt", "Goods receipt", ct);
        if (gr.DocStatus != DocStatus.Submitted) throw Errors.One("goods_receipt", $"{gr.Name} is not submitted or has been cancelled");
        var po = await m.RequireAsync("PurchaseOrder", gr.Data.Str("purchase_order"), "goods_receipt", "Purchase order", ct);
        d["purchase_order"] = po.Name; d["vendor"] = po.Data.Str("vendor");
        d.SetIfEmpty("company", po.Data.Str("company"));
        d.SetIfEmpty("warehouse", gr.Data.Str("warehouse"));
        var lines = gr.Data.Rows("items");
        var returned = (await m.QueryAsync("PurchaseReturn", [new FilterClause("goods_receipt", "=", gr.Name)], ct, take: 1000)).Where(x => x.DocStatus == DocStatus.Submitted && x.Name != c.Doc.Name)
            .SelectMany(x => x.Data.Rows("items")).GroupBy(r => (int)r.Dec("gr_line")).ToDictionary(g => g.Key, g => g.Sum(r => Stock.Qty(r)));
        decimal Left(int no) => Stock.Qty(lines[no - 1], "received_qty") - returned.GetValueOrDefault(no);
        if (d.Rows("items").Count == 0)
            d["items"] = Enumerable.Range(1, lines.Count).Where(no => lines[no - 1].Bool("is_stock_item") && Left(no) > 0).Select(no => new Dictionary<string, object?>
            {
                ["gr_line"] = (long)no, ["item"] = lines[no - 1].Str("item"), ["qty"] = Left(no), ["batch_no"] = lines[no - 1].Str("batch_no"), ["location"] = lines[no - 1].Str("location"),
                ["serial_nos"] = returned.GetValueOrDefault(no) == 0 ? lines[no - 1].Str("serial_nos") : null,
            }).ToList();
        var rows = d.Rows("items");
        if (rows.Count == 0) throw Errors.One("items", $"No stock items left to return on {gr.Name}");
        await Uoms.ApplyAllAsync(m, d, ct);
        var errors = new Errors();
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.Dec("gr_line") <= 0) r["gr_line"] = (long)(lines.FindIndex(l => l.Str("item") == r.Str("item") && (r.Str("batch_no") is null || l.Str("batch_no") == r.Str("batch_no"))) + 1);
            var no = (int)r.Dec("gr_line");
            if (no < 1 || no > lines.Count || lines[no - 1].Str("item") != r.Str("item")) { errors.Add($"items[{i}].item", $"{r.Str("item")} is not on line {no} of {gr.Name}"); continue; }
            r.SetIfEmpty("batch_no", lines[no - 1].Str("batch_no"));
            if (r.Dec("qty") <= 0) errors.Add($"items[{i}].qty", "Quantity must be greater than 0");
        }
        foreach (var g in rows.GroupBy(r => (int)r.Dec("gr_line")).Where(g => g.Key >= 1 && g.Key <= lines.Count))
            if (g.Sum(r => Stock.Qty(r)) > Left(g.Key)) errors.Add("items", $"{lines[g.Key - 1].Str("item")}: only {Left(g.Key):0.###} of {gr.Name} not yet returned");
        errors.ThrowIfAny();
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) return;
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var date = Stock.DateOf(c.Doc);
        await Periods.CheckAsync(m, c.User, date, Periods.LockPayable, "posting_date", ct);
        var lines = (await m.RequireAsync("GoodsReceipt", d.Str("goods_receipt"), "goods_receipt", "Goods receipt", ct)).Data.Rows("items");
        var plan = await StockPlan.CreateAsync(m, guard, c.Doc, ct);
        var wh = d.Str("warehouse")!;
        decimal issued = 0, received = 0;
        var rows = d.Rows("items");
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i]; var line = lines[(int)r.Dec("gr_line") - 1]; var qty = Stock.Qty(r);
            var value = await plan.OutAsync(r.Str("item")!, wh, qty, $"items[{i}].qty", ct, r, allowExpired: true);
            var receipt = D.R2(line.Dec("amount") * qty / Stock.Qty(line, "received_qty"));
            r["valuation_rate"] = qty > 0 ? Math.Round(value / qty, 4) : 0m; r["stock_amount"] = value; r["receipt_value"] = receipt;
            issued += value; received += receipt;
        }
        plan.Lock("GoodsReceipt", d.Str("goods_receipt"));
        plan.Lock("PurchaseOrder", d.Str("purchase_order"));
        plan.Finish(c);
        var posting = new Posting(date, $"Goods returned to supplier {c.Doc.Name}");
        posting.Dr(await Stock.SettingAccountAsync(m, "grni_account", "Stock received not billed", ct), received);
        posting.Cr(await Stock.InventoryAccountAsync(m, wh, ct), issued);
        if (issued != received) posting.Dr(await Stock.VarianceAccountAsync(m, ct), issued - received);
        c.AddLedgers(StockPosting.Build(posting));
    }

    public async Task OnCancelAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        await Stock.CheckCancelAsync(c, m, guard, ct);
        await Reversal.ApplyAsync(c, ledger, m, clock, ct);
    }
}

public sealed class GoodsReceiptReturnAction : IFormAction<GoodsReceipt>
{
    public string ActionId => "erp.goodsreceipt.return";
    public string Label => "Return to supplier";
    public string Icon => "undo-2";
    public bool IsVisible(UserContext user, Document doc) => doc.DocStatus == DocStatus.Submitted && doc.Data.Rows("items").Any(r => r.Bool("is_stock_item")) && user.HasRole(ErpRoles.StockKeeper);
    public Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct) =>
        MakeDocument.RunAsync(ctx, "PurchaseReturn", "supplier return", new() { ["goods_receipt"] = ctx.Doc.Name, ["company"] = ctx.Doc.Data.Str("company") }, ct);
}

public sealed class PurchaseReturnMakeDebitNoteAction(IDocumentStore store, TimeProvider clock) : IFormAction<PurchaseReturn>
{
    public string ActionId => "erp.purchasereturn.debit_note";
    public string Label => "Create debit note";
    public string Icon => "file-minus";
    public bool IsVisible(UserContext user, Document doc) => doc.DocStatus == DocStatus.Submitted && !doc.Data.Bool("replacement") && user.HasRole(ErpRoles.FinancePayable);
    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct)
    {
        var m = new Masters(store, ctx.Doc.TenantId);
        var d = ctx.Doc.Data;
        var items = d.Rows("items").Select(r => r.Str("item")).ToHashSet();
        var inv = (await m.QueryAsync("PurchaseInvoice", [new FilterClause("purchase_order", "=", d.Str("purchase_order"))], ct, "posting_date", "desc", 200))
            .FirstOrDefault(i => i.DocStatus == DocStatus.Submitted && i.Data.Rows("items").Any(r => items.Contains(r.Str("item"))));
        if (inv is null) return FormActionResult.Fail($"{d.Str("purchase_order")} is not billed yet: no debit note is needed, the supplier bills only what you kept");
        if ((await m.QueryAsync("PurchaseDebitNote", [new FilterClause("purchase_return", "=", ctx.Doc.Name)], ct, take: 10)).FirstOrDefault(x => x.DocStatus != DocStatus.Cancelled) is { } used)
            return FormActionResult.Fail($"{used.Name} already covers this return");
        return await MakeDocument.RunAsync(ctx, "PurchaseDebitNote", "debit note", new()
        {
            ["company"] = inv.Data.Str("company"), ["vendor"] = inv.Data.Str("vendor"), ["return_against"] = inv.Name, ["purchase_return"] = ctx.Doc.Name, ["reason"] = "Goods return",
            ["posting_date"] = D.Iso(DateOnly.FromDateTime(clock.GetLocalNow().Date)), ["items"] = ReturnLines.AtInvoicePrice(d.Rows("items"), inv.Data.Rows("items")),
        }, ct);
    }
}

/// <summary>
/// Landed cost: charges spread over received items by value, quantity or weight. Goods still in stock carry their share (Dr inventory);
/// the share of goods already gone is expensed (Dr cost of goods sold); the charge accounts are credited.
/// </summary>
public sealed class LandedCostVoucherHook(ILedgerReader ledger, IDocumentStore store, TimeProvider clock, IStockGuard guard)
    : IBeforeValidate<LandedCostVoucher>, IAfterSave<LandedCostVoucher>, IOnCancel<LandedCostVoucher>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var bins = Stock.Bins(await Stock.AllAsync(m, c.Doc.DocType, c.Doc.Name, ct));
        await AllocateAsync(m, c.Doc.Data, (i, w) => bins.GetValueOrDefault((i, w))?.Qty ?? 0m, ct);
    }

    private static async Task AllocateAsync(Masters m, IDictionary<string, object?> d, Func<string, string, decimal> onHand, CancellationToken ct)
    {
        var errors = new Errors();
        var receipts = d.Rows("receipts");
        var by = d.Str("distribute_by") ?? "Value";
        var rows = new List<Dictionary<string, object?>>();
        for (var i = 0; i < receipts.Count; i++)
        {
            var gr = await m.RequireAsync("GoodsReceipt", receipts[i].Str("goods_receipt"), $"receipts[{i}].goods_receipt", "Goods receipt", ct);
            if (gr.DocStatus != DocStatus.Submitted) errors.Add($"receipts[{i}].goods_receipt", $"{gr.Name} is not submitted or has been cancelled");
            if (receipts.Take(i).Any(r => r.Str("goods_receipt") == gr.Name)) { errors.Add($"receipts[{i}].goods_receipt", $"{gr.Name} is listed more than once"); continue; }
            foreach (var g in gr.Data.Rows("items").Where(r => r.Bool("is_stock_item")).GroupBy(r => r.Str("item")!))
            {
                var qty = g.Sum(r => Stock.Qty(r, "received_qty"));
                var weight = (await m.GetAsync("Item", g.Key, ct))?.Data.Dec("weight_kg") ?? 0m;
                if (by == "Weight" && weight <= 0) errors.Add("distribute_by", $"Set the weight of {g.Key}, or distribute by value or quantity");
                rows.Add(new()
                {
                    ["goods_receipt"] = gr.Name, ["item"] = g.Key, ["warehouse"] = gr.Data.Str("warehouse"), ["qty"] = qty,
                    ["basis"] = by switch { "Quantity" => qty, "Weight" => qty * weight, _ => g.Sum(r => r.Dec("amount")) },
                });
            }
        }
        var total = d.Rows("charges").Sum(r => r.Dec("amount"));
        var basis = rows.Sum(r => r.Dec("basis"));
        if (rows.Count == 0) errors.Add("receipts", "The receipts have no stock items");
        else if (basis <= 0) errors.Add("distribute_by", $"The receipts have no {by.ToLowerInvariant()} to distribute by");
        if (total <= 0) errors.Add("charges", "Enter at least one charge");
        errors.ThrowIfAny();
        decimal used = 0;
        var left = new Dictionary<(string, string), decimal>();
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var share = i == rows.Count - 1 ? total - used : D.R2(total * r.Dec("basis") / basis); // last line takes the rounding
            used += share;
            var key = (r.Str("item")!, r.Str("warehouse")!);
            var available = left.TryGetValue(key, out var l) ? l : Math.Max(0, onHand(key.Item1, key.Item2));
            var inStock = Math.Min(available, r.Dec("qty"));
            left[key] = available - inStock;
            var capital = r.Dec("qty") > 0 ? D.R2(share * inStock / r.Dec("qty")) : 0m;
            r["allocated"] = share; r["stock_amount"] = capital; r["expensed"] = share - capital;
        }
        d["items"] = rows;
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) return;
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var date = Stock.DateOf(c.Doc);
        await Periods.CheckAsync(m, c.User, date, Periods.LockPayable, "posting_date", ct);
        var plan = await StockPlan.CreateAsync(m, guard, c.Doc, ct);
        await AllocateAsync(m, d, (i, w) => plan.Get(i, w).Qty, ct);
        var posting = new Posting(date, $"Landed cost {c.Doc.Name}");
        foreach (var r in d.Rows("items"))
        {
            var wh = r.Str("warehouse")!;
            if (r.Dec("stock_amount") != 0)
            {
                await plan.InAsync(r.Str("item")!, wh, 0m, r.Dec("stock_amount"), "items", ct);
                posting.Dr(await Stock.InventoryAccountAsync(m, wh, ct), r.Dec("stock_amount"));
            }
            if (r.Dec("expensed") != 0) posting.Dr(await Stock.SettingAccountAsync(m, "cogs_account", "Cost of goods sold", ct), r.Dec("expensed"));
        }
        foreach (var r in d.Rows("charges").Where(r => r.Dec("amount") != 0))
            posting.Cr(r.Str("account") ?? (await Scm.SettingsAsync(m, ct)).Str("landed_cost_account") ?? throw Errors.One("charges", "Choose the credit account of each charge, or set the landed cost clearing account in Supply Chain Settings"), r.Dec("amount"));
        plan.Finish(c);
        c.AddLedgers(StockPosting.Build(posting));
    }

    public async Task OnCancelAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        await Stock.CheckCancelAsync(c, m, guard, ct);
        await Reversal.ApplyAsync(c, ledger, m, clock, ct);
    }
}

/// <summary>Quality inspection: readings from the item's template; pass or fail per reading; result from the quantities.</summary>
public sealed class QualityInspectionHook(IDocumentStore store) : IBeforeValidate<QualityInspection>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        d.SetIfEmpty("template", await m.StrAsync("Item", d.Str("item"), "quality_template", ct));
        if (d.Rows("readings").Count == 0 && await m.GetAsync("QualityTemplate", d.Str("template"), ct) is { } template)
            d["readings"] = template.Data.Rows("parameters").Select(p => new Dictionary<string, object?>
            {
                ["parameter"] = p.Str("parameter"), ["min_value"] = p.GetValueOrDefault("min_value"), ["max_value"] = p.GetValueOrDefault("max_value"), ["expected"] = p.Str("expected"), ["passed"] = false,
            }).ToList();
        var errors = new Errors();
        if (await m.GetAsync(d.Str("reference_type") ?? "", d.Str("reference_name"), ct) is { } source)
        {
            var qty = source.Data.Rows("items").Where(r => r.Str("item") == d.Str("item")).Sum(r => Stock.Qty(r, source.DocType == "GoodsReceipt" ? "received_qty" : "qty") + (source.DocType == "GoodsReceipt" ? r.Dec("rejected_qty") : 0m));
            if (qty == 0) errors.Add("item", $"{d.Str("item")} is not on {source.Name}");
            else if (d.Dec("accepted_qty") + d.Dec("rejected_qty") > qty) errors.Add("accepted_qty", $"{source.Name} has {qty:0.###}; accepted and rejected add up to more");
        }
        var submitting = c.Doc.DocStatus == DocStatus.Submitted;
        var rows = d.Rows("readings");
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var has = r.TryGetValue("reading", out var v) && v is not null;
            decimal? min = r.GetValueOrDefault("min_value") is { } lo ? D.ToDec(lo) : null, max = r.GetValueOrDefault("max_value") is { } hi ? D.ToDec(hi) : null;
            if (min is not null || max is not null)
            {
                r["passed"] = has && (min is null || r.Dec("reading") >= min) && (max is null || r.Dec("reading") <= max);
                if (submitting && !has) errors.Add($"readings[{i}].reading", $"Enter the reading for {r.Str("parameter")}");
            }
            else if (r.Str("expected") is { } expected) r["passed"] = string.Equals(expected, r.Str("observed"), StringComparison.OrdinalIgnoreCase);
        }
        d["result"] = d.Dec("accepted_qty") <= 0 ? "Rejected" : d.Dec("rejected_qty") > 0 ? "Partly accepted" : "Accepted";
        if (submitting && d.Dec("accepted_qty") + d.Dec("rejected_qty") <= 0) errors.Add("accepted_qty", "Enter the accepted or rejected quantity");
        if (submitting && d.Str("result") == "Accepted" && rows.Any(r => !r.Bool("passed")) && d.Str("remarks") is null)
            errors.Add("remarks", "A reading failed: explain in the remarks why everything is accepted");
        errors.ThrowIfAny();
    }
}

/// <summary>Stock closing: stores all balances at a date and locks stock postings up to it.</summary>
public sealed class StockClosingHook(IDocumentStore store, TimeProvider clock, IStockGuard guard) : IBeforeValidate<StockClosing>, IAfterSave<StockClosing>, IOnCancel<StockClosing>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        if (c.Doc.Data.Date("closing_date") is not { } date) return;
        if (date >= DateOnly.FromDateTime(clock.GetLocalNow().Date)) throw Errors.One("closing_date", "The closing date must be in the past");
        if (await Stock.LastClosingAsync(m, null, ct) is { } last && last.Name != c.Doc.Name && date <= last.Data.Date("closing_date")) throw Errors.One("closing_date", $"Stock is already closed up to {last.Data.Str("closing_date")} ({last.Name})");
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) return;
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var date = d.Date("closing_date")!.Value;
        var versions = await guard.ReadAsync(c.Doc.TenantId, ct);
        var moves = (await Stock.AllAsync(m, null, null, ct)).Where(x => x.Date <= date).ToList();
        var bins = Stock.Bins(moves);
        var serials = Stock.SerialsAt(moves);
        // A serial number belongs to the batch and location it was received with.
        var lastIn = moves.Where(x => x.Qty > 0 && x.Serials is { Count: > 0 }).SelectMany(x => x.Serials!.Select(sn => (Key: (x.Item, sn), Move: x))).GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Last().Move);
        var rows = new List<Dictionary<string, object?>>();
        foreach (var g in Stock.Details(moves).GroupBy(kv => (kv.Key.Item, kv.Key.Wh)).OrderBy(g => g.Key.Item, StringComparer.Ordinal).ThenBy(g => g.Key.Wh, StringComparer.Ordinal))
        {
            var bin = bins[g.Key];
            var parts = g.Where(kv => kv.Value != 0).OrderBy(kv => kv.Key.Batch, StringComparer.Ordinal).ThenBy(kv => kv.Key.Location, StringComparer.Ordinal).ToList();
            decimal used = 0;
            for (var i = 0; i < parts.Count; i++)
            {
                var amount = i == parts.Count - 1 ? bin.Value - used : D.R2(bin.Qty == 0 ? 0 : bin.Value * parts[i].Value / bin.Qty);
                used += amount;
                var mine = serials.Where(s => s.Key.Item == g.Key.Item && s.Value == g.Key.Wh && lastIn[s.Key].Batch == parts[i].Key.Batch && lastIn[s.Key].Location == parts[i].Key.Location).Select(s => s.Key.Serial);
                rows.Add(Row(g.Key, parts[i].Key.Batch, parts[i].Key.Location, parts[i].Value, amount, bin.LastDate, mine));
            }
            // Zero balance: keep the date so nothing can be backdated, and any residual value.
            if (parts.Count == 0 && bin.Value != 0) rows.Add(Row(g.Key, null, null, 0m, bin.Value, bin.LastDate, []));
        }
        d["items"] = rows;
        d["total_value"] = D.R2(bins.Values.Sum(b => b.Value));
        c.Extensions.Add(new StockGuardCheck(bins.Keys.Select(k => StockGuardKeys.Bin(k.Item, k.Wh)).Distinct().ToDictionary(k => k, k => versions.GetValueOrDefault(k))));
    }

    private static Dictionary<string, object?> Row((string Item, string Wh) key, string? batch, string? location, decimal qty, decimal amount, DateOnly last, IEnumerable<string> serials) => new()
    {
        ["item"] = key.Item, ["warehouse"] = key.Wh, ["batch_no"] = batch, ["location"] = location, ["qty"] = qty, ["amount"] = amount, ["last_date"] = D.Iso(last), ["serial_nos"] = string.Join("\n", serials),
    };

    public async Task OnCancelAsync(HookContext c, CancellationToken ct)
    {
        if (await Stock.LastClosingAsync(new Masters(store, c.Doc.TenantId), null, ct) is { } last && last.Name != c.Doc.Name)
            throw Errors.One("name", $"{last.Name} closes a later date; cancel it first");
    }
}
