using Apps.Erp.Accounting;
using Framework.Accounting;
using Framework.Actions;
using Framework.Documents;
using Framework.Hooks;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Hooks;

public sealed class BillOfMaterials { }
public sealed class Routing { }
public sealed class Workstation { }
public sealed class WorkOrder { }
public sealed class ProductionEntry { }
public sealed class JobCard { }

internal static class Production
{
    public sealed record Progress(decimal Finished, Dictionary<string, decimal> Issued, Dictionary<string, decimal> Consumed, decimal OperationsAbsorbed);

    /// <summary>Materials for a quantity, including expected loss, in stock UOM.</summary>
    public static List<(string Item, decimal Qty)> Requirements(Document bom, decimal qty)
    {
        var makes = bom.Data.Dec("qty") is > 0m and var q ? q : 1m;
        return bom.Data.Rows("items").Where(r => r.Str("item") is not null).GroupBy(r => r.Str("item")!)
            .Select(g => (g.Key, Math.Round(g.Sum(r => Stock.Qty(r) * (1 + r.Dec("scrap_percent") / 100m)) * qty / makes, 6))).ToList();
    }

    /// <summary>Finished, issued (net of returns) and consumed quantities from submitted production entries.</summary>
    public static async Task<Progress> ProgressAsync(Masters m, Document wo, string? except, CancellationToken ct)
    {
        decimal finished = 0, absorbed = 0;
        Dictionary<string, decimal> issued = new(StringComparer.Ordinal), consumed = new(StringComparer.Ordinal);
        foreach (var e in (await m.QueryAsync("ProductionEntry", [new FilterClause("work_order", "=", wo.Name)], ct, take: 10_000)).Where(x => x.DocStatus == DocStatus.Submitted && x.Name != except))
        {
            var type = e.Data.Str("entry_type");
            if (type == "Finish goods") { finished += e.Data.Dec("qty"); absorbed += e.Data.Dec("operating_cost"); }
            foreach (var r in e.Data.Rows("items").Where(r => r.Str("line_type") == "Material"))
            {
                var map = type == "Finish goods" ? consumed : issued;
                map[r.Str("item")!] = map.GetValueOrDefault(r.Str("item")!) + (type == "Return materials" ? -1 : 1) * Stock.Qty(r);
            }
        }
        return new(finished, issued, consumed, absorbed);
    }
}

/// <summary>Bill of materials: no cycles, one default per item, cost from sub-bills or moving average.</summary>
public sealed class BillOfMaterialsHook(IDocumentStore store) : IBeforeValidate<BillOfMaterials>
{
    internal static async Task FillOperationsAsync(Masters m, List<Dictionary<string, object?>> rows, CancellationToken ct)
    {
        foreach (var r in rows)
        {
            if (r.Dec("hourly_rate") == 0) r["hourly_rate"] = (await m.GetAsync("Workstation", r.Str("workstation"), ct))?.Data.Dec("hourly_rate") ?? 0m;
            r["cost"] = D.R2(r.Dec("minutes") / 60m * r.Dec("hourly_rate"));
        }
    }

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var item = await Stock.StockItemAsync(m, d.Str("item"), "item", ct);
        d["item_name"] = item.Data.Str("item_name");
        if (d.Dec("qty") <= 0) throw Errors.One("qty", "The quantity must be greater than 0");
        await Uoms.ApplyAllAsync(m, d, ct);
        var all = (await m.QueryAsync("BillOfMaterials", [], ct, take: 100_000)).Where(b => b.Name != c.Doc.Name && b.Data.Bool("is_active") && b.Data.Str("company") == d.Str("company")).ToList();
        if (d.Bool("is_active") && d.Bool("is_default") && all.FirstOrDefault(b => b.Data.Bool("is_default") && b.Data.Str("item") == item.Name) is { } other)
            throw Errors.One("is_default", $"{other.Name} is already the default bill of {item.Name}; untick it there first");
        var defaults = all.Where(b => b.Data.Bool("is_default")).GroupBy(b => b.Data.Str("item") ?? "").ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        // A material may not, at any depth, need the item this bill makes.
        void Check(string material, List<string> path)
        {
            if (material == item.Name) throw Errors.One("items", $"Circular bill of materials: {string.Join(" → ", path.Prepend(item.Name).Append(material))}");
            if (path.Contains(material) || !defaults.TryGetValue(material, out var bom)) return;
            foreach (var r in bom.Data.Rows("items")) Check(r.Str("item") ?? "", [.. path, material]);
        }
        var rows = d.Rows("items");
        foreach (var r in rows) Check(r.Str("item") ?? "", []);

        if (d.Rows("operations").Count == 0 && await m.GetAsync("Routing", d.Str("routing"), ct) is { } routing)
            d["operations"] = routing.Data.Rows("operations").Select(o => new Dictionary<string, object?> { ["operation"] = o.Str("operation"), ["workstation"] = o.Str("workstation"), ["minutes"] = o.Dec("minutes"), ["hourly_rate"] = o.Dec("hourly_rate") }).ToList();
        await FillOperationsAsync(m, d.Rows("operations"), ct);
        var stock = Stock.Bins(await Stock.AllAsync(m, null, null, ct)).GroupBy(kv => kv.Key.Item).ToDictionary(g => g.Key, g => (Qty: g.Sum(x => x.Value.Qty), Value: g.Sum(x => x.Value.Value)));
        foreach (var r in rows)
        {
            var avg = stock.TryGetValue(r.Str("item") ?? "", out var s) && s.Qty > 0 ? s.Value / s.Qty : 0m;
            var rate = defaults.TryGetValue(r.Str("item") ?? "", out var sub) ? sub.Data.Dec("unit_cost") : avg;
            r["rate"] = Math.Round(rate, 4);
            r["amount"] = D.R2(Stock.Qty(r) * (1 + r.Dec("scrap_percent") / 100m) * rate);
        }
        foreach (var r in d.Rows("scrap_items")) r.SetIfEmpty("item_name", await m.StrAsync("Item", r.Str("item"), "item_name", ct));
        d["material_cost"] = rows.Sum(r => r.Dec("amount"));
        d["operation_cost"] = d.Rows("operations").Sum(r => r.Dec("cost"));
        d["scrap_value"] = D.R2(d.Rows("scrap_items").Sum(r => r.Dec("qty") * r.Dec("rate")));
        d["total_cost"] = d.Dec("material_cost") + d.Dec("operation_cost") - d.Dec("scrap_value");
        d["unit_cost"] = Math.Round(d.Dec("total_cost") / d.Dec("qty"), 4);
    }
}

public sealed class RoutingHook(IDocumentStore store) : IBeforeValidate<Routing>
{
    public Task BeforeValidateAsync(HookContext c, CancellationToken ct) => BillOfMaterialsHook.FillOperationsAsync(new Masters(store, c.Doc.TenantId), c.Doc.Data.Rows("operations"), ct);
}

/// <summary>Work order: materials and operations from the bill; progress computed when opened.</summary>
public sealed class WorkOrderHook(IDocumentStore store) : IBeforeValidate<WorkOrder>, IOnLoad<WorkOrder>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var item = await Stock.StockItemAsync(m, d.Str("item"), "item", ct);
        d["item_name"] = item.Data.Str("item_name");
        if (d.Dec("qty") <= 0) throw Errors.One("qty", "The quantity must be greater than 0");
        if (d.Str("bom") is null)
            d["bom"] = (await m.QueryAsync("BillOfMaterials", [new FilterClause("item", "=", item.Name)], ct)).FirstOrDefault(b => b.Data.Bool("is_active") && b.Data.Bool("is_default") && b.Data.Str("company") == d.Str("company"))?.Name
                ?? throw Errors.One("bom", $"{item.Name} has no default bill of materials");
        var bom = await m.RequireAsync("BillOfMaterials", d.Str("bom"), "bom", "Bill of materials", ct);
        if (bom.Data.Str("item") != item.Name) throw Errors.One("bom", $"{bom.Name} makes {bom.Data.Str("item")}, not {item.Name}");
        if (!bom.Data.Bool("is_active")) throw Errors.One("bom", $"{bom.Name} is not active");
        var settings = await Stock.SettingsAsync(m, ct);
        d.SetIfEmpty("source_warehouse", settings.Str("default_warehouse"));
        d.SetIfEmpty("target_warehouse", item.Data.Str("default_warehouse") ?? settings.Str("default_warehouse"));
        if (d.Str("source_warehouse") is null) throw Errors.One("source_warehouse", "Choose the materials warehouse");
        if (d.Str("target_warehouse") is null) throw Errors.One("target_warehouse", "Choose the finished goods warehouse");
        if (d.Str("wip_warehouse") is { } wip && wip == d.Str("source_warehouse")) throw Errors.One("wip_warehouse", "Work in progress must be another warehouse than the materials");
        var materials = new List<Dictionary<string, object?>>();
        foreach (var (name, qty) in Production.Requirements(bom, d.Dec("qty")))
            materials.Add(new() { ["item"] = name, ["item_name"] = await m.StrAsync("Item", name, "item_name", ct), ["required_qty"] = qty });
        d["required_items"] = materials;
        var makes = bom.Data.Dec("qty") is > 0m and var q ? q : 1m;
        d["operations"] = bom.Data.Rows("operations").Select(o => new Dictionary<string, object?>
        {
            ["operation"] = o.Str("operation"), ["workstation"] = o.Str("workstation"), ["planned_minutes"] = Math.Round(o.Dec("minutes") * d.Dec("qty") / makes, 2), ["hourly_rate"] = o.Dec("hourly_rate"),
        }).ToList();
    }

    public async Task OnLoadAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        if (c.Doc.DocStatus != DocStatus.Submitted) { d["status"] = c.Doc.DocStatus == DocStatus.Cancelled ? "Cancelled" : "Draft"; return; }
        var m = new Masters(store, c.Doc.TenantId);
        var p = await Production.ProgressAsync(m, c.Doc, null, ct);
        d["produced_qty"] = p.Finished;
        d["status"] = p.Finished >= d.Dec("qty") ? "Completed" : p.Finished > 0 || p.Issued.Values.Any(v => v > 0) ? "In progress" : "Not started";
        foreach (var r in d.Rows("required_items")) { r["issued_qty"] = p.Issued.GetValueOrDefault(r.Str("item") ?? ""); r["consumed_qty"] = p.Consumed.GetValueOrDefault(r.Str("item") ?? ""); }
        var cards = (await m.QueryAsync("JobCard", [new FilterClause("work_order", "=", c.Doc.Name)], ct, take: 10_000)).Where(x => x.DocStatus == DocStatus.Submitted).ToList();
        foreach (var r in d.Rows("operations")) r["actual_minutes"] = cards.Where(x => x.Data.Str("operation") == r.Str("operation")).Sum(x => x.Data.Dec("total_minutes"));
    }
}

/// <summary>
/// Production entry. Issue materials: materials → work in progress. Finish goods: materials are consumed and finished goods enter stock at
/// material + operation cost − by-products (Dr finished goods / Cr materials or work in progress / Cr production cost absorbed).
/// </summary>
public sealed class ProductionEntryHook(ILedgerReader ledger, IDocumentStore store, TimeProvider clock, IStockGuard guard)
    : IBeforeValidate<ProductionEntry>, IAfterSave<ProductionEntry>, IOnCancel<ProductionEntry>
{
    private static string? WipOrSource(Document wo) => wo.Data.Str("wip_warehouse") ?? wo.Data.Str("source_warehouse");

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var wo = await m.RequireAsync("WorkOrder", d.Str("work_order"), "work_order", "Work order", ct);
        if (wo.DocStatus != DocStatus.Submitted) throw Errors.One("work_order", $"{wo.Name} is not submitted or has been cancelled");
        var type = d.Str("entry_type");
        var wip = wo.Data.Str("wip_warehouse");
        if (type != "Finish goods" && wip is null) throw Errors.One("entry_type", $"{wo.Name} has no work in progress warehouse: finish goods directly, the materials are consumed then");
        var bom = await m.RequireAsync("BillOfMaterials", wo.Data.Str("bom"), "work_order", "Bill of materials", ct);
        var p = await Production.ProgressAsync(m, wo, c.Doc.Name, ct);
        var ordered = wo.Data.Dec("qty");
        d["other_warehouse"] = type switch { "Issue materials" => wip, "Return materials" => wo.Data.Str("source_warehouse"), _ => null };
        var from = type switch { "Issue materials" => wo.Data.Str("source_warehouse"), "Return materials" => wip, _ => WipOrSource(wo) };
        if (d.Rows("items").Count == 0) d["items"] = await FillAsync(m, c.Doc, wo, bom, p, type!, from!, ordered, ct);
        await Uoms.ApplyAllAsync(m, d, ct);
        var rows = d.Rows("items");
        if (rows.Count == 0) throw Errors.One("items", type == "Return materials" ? "No materials left in work in progress" : $"Nothing left to do on {wo.Name}");
        foreach (var r in rows) r.SetIfEmpty("warehouse", r.Str("line_type") == "Material" ? from : wo.Data.Str("target_warehouse"));
        if (c.Doc.DocStatus == DocStatus.Draft || c.Previous?.DocStatus == DocStatus.Draft)
            d["items"] = rows = await Batches.AllocateAsync(m, c.Doc, rows, r => r.Str("line_type") == "Material" ? r.Str("warehouse") : null, false, false, ct);

        var errors = new Errors();
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.Dec("qty") <= 0) errors.Add($"items[{i}].qty", "Quantity must be greater than 0");
            if (type != "Finish goods" && r.Str("line_type") != "Material") errors.Add($"items[{i}].line_type", "Only materials can be issued or returned");
            if (r.Str("line_type") == "Finished" && r.Str("item") != wo.Data.Str("item")) errors.Add($"items[{i}].item", $"{wo.Name} makes {wo.Data.Str("item")}");
            if (r.Str("line_type") == "Material" || await m.GetAsync("Item", r.Str("item"), ct) is not { } made) continue;
            if (made.Data.Bool("has_batch_no")) r.SetIfEmpty("batch_no", wo.Name); // the work order is the lot
            Batches.SetExpiry(made, r, Stock.DateOf(c.Doc));
        }
        if (type == "Finish goods")
        {
            var finished = rows.Where(r => r.Str("line_type") == "Finished").Sum(r => Stock.Qty(r));
            if (finished <= 0) errors.Add("items", "Add a line for the finished goods");
            d["qty"] = finished;
            if (p.Finished + finished > ordered * (1 + (await Scm.SettingsAsync(m, ct)).Dec("over_production_percent") / 100m)) errors.Add("qty", $"{wo.Name}: only {Math.Max(0, ordered - p.Finished):0.###} left to make");
        }
        else foreach (var g in rows.GroupBy(r => r.Str("item") ?? ""))
        {
            var inWip = p.Issued.GetValueOrDefault(g.Key) - p.Consumed.GetValueOrDefault(g.Key);
            if (type == "Return materials" && g.Sum(r => Stock.Qty(r)) > inWip) errors.Add("items", $"{g.Key}: only {Math.Max(0, inWip):0.###} of {wo.Name} in work in progress");
        }
        errors.ThrowIfAny();
    }

    private static async Task<List<Dictionary<string, object?>>> FillAsync(Masters m, Document doc, Document wo, Document bom, Production.Progress p, string type, string from, decimal ordered, CancellationToken ct)
    {
        var d = doc.Data;
        var rows = new List<Dictionary<string, object?>>();
        void Line(string kind, string item, decimal qty, string? warehouse, decimal rate = 0m)
        {
            if (qty > 0) rows.Add(new() { ["line_type"] = kind, ["item"] = item, ["qty"] = Math.Round(qty, 6), ["warehouse"] = warehouse, ["basic_rate"] = rate });
        }
        if (type == "Return materials")
        {
            foreach (var r in wo.Data.Rows("required_items")) Line("Material", r.Str("item")!, p.Issued.GetValueOrDefault(r.Str("item")!) - p.Consumed.GetValueOrDefault(r.Str("item")!), from);
            return rows;
        }
        var qty = d.Dec("qty") > 0 ? d.Dec("qty") : Math.Max(0, ordered - p.Finished);
        if (type == "Finish goods" && qty > 0) Line("Finished", wo.Data.Str("item")!, qty, wo.Data.Str("target_warehouse"));
        foreach (var r in wo.Data.Rows("required_items"))
        {
            var item = r.Str("item")!;
            var share = r.Dec("required_qty") * qty / ordered;
            // Issue: what this quantity needs and is not in work in progress yet.
            if (type == "Issue materials") share = Math.Min(share, r.Dec("required_qty") - p.Issued.GetValueOrDefault(item));
            if ((await m.GetAsync("UOM", await m.StrAsync("Item", item, "uom", ct), ct))?.Data.Bool("must_be_whole_number") == true) share = Math.Ceiling(share);
            Line("Material", item, share, from);
        }
        var makes = bom.Data.Dec("qty") is > 0m and var q ? q : 1m;
        if (type == "Finish goods") foreach (var r in bom.Data.Rows("scrap_items")) Line("By-product", r.Str("item")!, r.Dec("qty") * qty / makes, wo.Data.Str("target_warehouse"), r.Dec("rate"));
        return rows;
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) return;
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var date = Stock.DateOf(c.Doc);
        await Periods.CheckAsync(m, c.User, date, null, "posting_date", ct);
        var wo = await m.RequireAsync("WorkOrder", d.Str("work_order"), "work_order", "Work order", ct);
        var plan = await StockPlan.CreateAsync(m, guard, c.Doc, ct, wo.Data.Str("sales_order"));
        var posting = new Posting(date, $"{d.Str("entry_type")} {wo.Name} {c.Doc.Name}");
        var rows = d.Rows("items");
        var finish = d.Str("entry_type") == "Finish goods";
        if (finish) await QualityGate.CheckAsync(m, c.Doc, "inspect_on_receipt", rows.Where(r => r.Str("line_type") == "Finished"), ct);
        void Value(Dictionary<string, object?> r, decimal value) { var q = Stock.Qty(r); r["valuation_rate"] = q > 0 ? Math.Round(value / q, 4) : 0m; r["stock_amount"] = value; }
        decimal material = 0, scrap = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.Str("line_type") != "Material") continue;
            var qty = Stock.Qty(r);
            var value = await plan.OutAsync(r.Str("item")!, r.Str("warehouse")!, qty, $"items[{i}].qty", ct, r);
            Value(r, value); material += value;
            posting.Cr(await Stock.InventoryAccountAsync(m, r.Str("warehouse")!, ct), value);
            if (finish) continue;
            var to = d.Str("other_warehouse")!;
            await plan.InAsync(r.Str("item")!, to, qty, value, $"items[{i}].qty", ct, r);
            posting.Dr(await Stock.InventoryAccountAsync(m, to, ct), value);
        }
        d["material_cost"] = material; d["operating_cost"] = 0m; d["total_cost"] = material;
        if (finish)
        {
            var p = await Production.ProgressAsync(m, wo, c.Doc.Name, ct);
            var operations = await OperationCostAsync(m, wo, p, d.Dec("qty"), ct);
            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                if (r.Str("line_type") != "By-product") continue;
                var value = D.R2(Stock.Qty(r) * r.Dec("basic_rate"));
                Value(r, value); scrap += value;
                await plan.InAsync(r.Str("item")!, r.Str("warehouse")!, Stock.Qty(r), value, $"items[{i}].qty", ct, r, r.Str("location"));
                posting.Dr(await Stock.InventoryAccountAsync(m, r.Str("warehouse")!, ct), value);
            }
            var total = material + operations - scrap;
            if (total < 0) plan.Errors.Add("items", "By-products are worth more than the materials and operations");
            var made = rows.Select((r, i) => (r, i)).Where(x => x.r.Str("line_type") == "Finished").ToList();
            decimal used = 0; var all = made.Sum(x => Stock.Qty(x.r));
            foreach (var (r, i) in made)
            {
                var value = i == made[^1].i ? total - used : D.R2(total * Stock.Qty(r) / all);
                used += value;
                Value(r, value);
                await plan.InAsync(r.Str("item")!, r.Str("warehouse")!, Stock.Qty(r), value, $"items[{i}].qty", ct, r, r.Str("location"));
                posting.Dr(await Stock.InventoryAccountAsync(m, r.Str("warehouse")!, ct), value);
            }
            if (operations != 0)
                posting.Cr((await Scm.SettingsAsync(m, ct)).Str("overhead_account") ?? throw Errors.One("name", "Set 'Production cost absorbed' in Supply Chain Settings"), operations);
            d["operating_cost"] = operations; d["total_cost"] = total;
        }
        plan.Lock("WorkOrder", wo.Name);
        plan.Finish(c);
        if (finish) Batches.EmitMasters(c);
        c.AddLedgers(StockPosting.Build(posting));
    }

    /// <summary>Planned: the order's operation cost in proportion. Actual: job card cost not yet absorbed by earlier entries.</summary>
    private static async Task<decimal> OperationCostAsync(Masters m, Document wo, Production.Progress p, decimal qty, CancellationToken ct)
    {
        if (wo.Data.Str("cost_basis") == "Actual (job cards)")
            return Math.Max(0, (await m.QueryAsync("JobCard", [new FilterClause("work_order", "=", wo.Name)], ct, take: 10_000)).Where(x => x.DocStatus == DocStatus.Submitted).Sum(x => x.Data.Dec("cost")) - p.OperationsAbsorbed);
        return D.R2(wo.Data.Rows("operations").Sum(r => r.Dec("planned_minutes") / 60m * r.Dec("hourly_rate")) * qty / wo.Data.Dec("qty"));
    }

    public async Task OnCancelAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        await Stock.CheckCancelAsync(c, m, guard, ct);
        await Reversal.ApplyAsync(c, ledger, m, clock, ct);
    }
}

public sealed class JobCardHook(IDocumentStore store) : IBeforeValidate<JobCard>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var wo = await m.RequireAsync("WorkOrder", d.Str("work_order"), "work_order", "Work order", ct);
        if (wo.DocStatus != DocStatus.Submitted) throw Errors.One("work_order", $"{wo.Name} is not submitted or has been cancelled");
        var operations = wo.Data.Rows("operations");
        if (operations.FirstOrDefault(o => string.Equals(o.Str("operation"), d.Str("operation"), StringComparison.OrdinalIgnoreCase)) is not { } op)
            throw Errors.One("operation", $"{wo.Name} has these operations: {string.Join(", ", operations.Select(o => o.Str("operation")))}");
        d["operation"] = op.Str("operation");
        d.SetIfEmpty("workstation", op.Str("workstation"));
        d["hourly_rate"] = d.Str("workstation") == op.Str("workstation") ? op.Dec("hourly_rate") : (await m.GetAsync("Workstation", d.Str("workstation"), ct))?.Data.Dec("hourly_rate") ?? 0m;
    }
}

public abstract class WorkOrderEntryAction(string id, string label, string icon, string type) : IFormAction<WorkOrder>
{
    public string ActionId => id;
    public string Label => label;
    public string Icon => icon;
    public bool IsVisible(UserContext user, Document doc) => doc.DocStatus == DocStatus.Submitted && doc.Data.Str("status") != "Completed" && user.HasRole(ErpRoles.ManufacturingOperator)
        && (type == "Finish goods" || doc.Data.Str("wip_warehouse") is not null);
    public Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct) => MakeDocument.RunAsync(ctx, "ProductionEntry", "production entry", new() { ["work_order"] = ctx.Doc.Name, ["entry_type"] = type }, ct);
}

public sealed class WorkOrderIssueAction() : WorkOrderEntryAction("erp.workorder.issue", "Issue materials", "package-minus", "Issue materials");
public sealed class WorkOrderFinishAction() : WorkOrderEntryAction("erp.workorder.finish", "Finish goods", "package-check", "Finish goods");
