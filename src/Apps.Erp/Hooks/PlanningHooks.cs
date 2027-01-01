using Framework.Actions;
using Framework.Documents;
using Framework.Hooks;
using Framework.Jobs;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Apps.Erp.Hooks;

public sealed class DemandForecast { }
public sealed class ReplenishmentPlan { }

/// <summary>Demand forecast: average monthly outbound quantity of past months, with growth, for the coming months. Lines can be edited.</summary>
public sealed class DemandForecastHook(IDocumentStore store) : IBeforeValidate<DemandForecast>
{
    private static readonly string[] Consumption = ["DeliveryNote", "SalesInvoice", "ProductionEntry"];

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        if (d.Date("start_month") is not { } start) return;
        start = new DateOnly(start.Year, start.Month, 1);
        d["start_month"] = D.Iso(start);
        if (d.Rows("items").Count == 0) d["items"] = await GenerateAsync(m, d, start, ct);
        var errors = new Errors();
        var rows = d.Rows("items");
        if (rows.Count == 0) throw Errors.One("items", "No outbound stock movements in the history period; enter the lines by hand");
        for (var i = 0; i < rows.Count; i++)
        {
            rows[i].SetIfEmpty("item_name", await m.StrAsync("Item", rows[i].Str("item"), "item_name", ct));
            if (rows[i].Date("period_start") is { } p) rows[i]["period_start"] = D.Iso(new DateOnly(p.Year, p.Month, 1));
            if (rows.Take(i).Any(r => r.Str("item") == rows[i].Str("item") && r.Str("period_start") == rows[i].Str("period_start"))) errors.Add($"items[{i}].item", $"{rows[i].Str("item")} is listed twice for {rows[i].Str("period_start")}");
        }
        errors.ThrowIfAny();
    }

    private static async Task<List<Dictionary<string, object?>>> GenerateAsync(Masters m, IDictionary<string, object?> d, DateOnly start, CancellationToken ct)
    {
        var months = Math.Max(1, (int)d.Dec("history_months"));
        var from = start.AddMonths(-months);
        var history = (await Stock.AllAsync(m, null, null, ct, from)).Where(x => x.Date >= from && x.Date < start && x.Qty < 0 && Consumption.Contains(x.DocType));
        var rows = new List<Dictionary<string, object?>>();
        foreach (var g in history.GroupBy(x => x.Item).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var qty = Math.Round(-g.Sum(x => x.Qty) / months * (1 + d.Dec("growth_percent") / 100m), 3);
            if (qty <= 0) continue;
            for (var i = 0; i < Math.Max(1, (int)d.Dec("horizon_months")); i++)
                rows.Add(new() { ["item"] = g.Key, ["period_start"] = D.Iso(start.AddMonths(i)), ["qty"] = qty });
        }
        return rows;
    }
}

internal static class Replenishment
{
    private static readonly string[] NotAvailable = ["Transit", "Damaged goods", "Work in progress", "Consignment at customer"];

    /// <summary>Suggestions for a plan: reorder point per item, or time-independent requirements (demand within the horizon) with BOM explosion.</summary>
    public static async Task<List<Dictionary<string, object?>>> CalculateAsync(Masters m, IDictionary<string, object?> plan, CancellationToken ct)
    {
        var mrp = plan.Str("method") == "Requirements (MRP)";
        var today = plan.Date("plan_date") ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var until = today.AddDays(Math.Max(1, (int)plan.Dec("horizon_days")));
        var company = plan.Str("company");
        var items = (await m.QueryAsync("Item", [new FilterClause("is_stock_item", "=", true)], ct, take: 100_000)).Where(i => !(i.Data.TryGetValue("is_active", out var a) && a is false)).ToDictionary(i => i.Name, StringComparer.Ordinal);

        var excluded = (await m.QueryAsync("Warehouse", [], ct, take: 10_000)).Where(w => NotAvailable.Contains(w.Data.Str("warehouse_type")) || (w.Data.Str("company") is { } wc && wc != company)).Select(w => w.Name).ToHashSet(StringComparer.Ordinal);
        var onHand = Stock.Bins(await Stock.AllAsync(m, null, null, ct)).Where(kv => !excluded.Contains(kv.Key.Wh)).GroupBy(kv => kv.Key.Item).ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value.Qty), StringComparer.Ordinal);
        Dictionary<string, decimal> incoming = new(StringComparer.Ordinal), demand = new(StringComparer.Ordinal);
        static void Add(Dictionary<string, decimal> map, string? item, decimal qty) { if (item is not null && qty > 0) map[item] = map.GetValueOrDefault(item) + qty; }

        // Supply: open purchase orders, purchase requests not ordered yet (drafts included, so planning twice does not order twice), open work orders.
        foreach (var po in (await m.QueryAsync("PurchaseOrder", [new FilterClause("company", "=", company)], ct, take: 100_000)).Where(p => p.DocStatus != DocStatus.Cancelled))
        {
            if (po.DocStatus == DocStatus.Draft && po.Data.Str("purchase_request") is not null) continue; // still counted on its request
            if (await Procure.IsClosedAsync(m, po.Name, ct)) continue;
            var received = await Procure.ReceivedAsync(m, po.Name, null, ct);
            var lines = po.Data.Rows("items");
            for (var i = 0; i < lines.Count; i++) Add(incoming, lines[i].Str("item"), (lines[i].Dec("qty") - received.GetValueOrDefault(i + 1)) * (lines[i].Dec("conversion_factor") is > 0m and var f ? f : 1m));
        }
        foreach (var pr in (await m.QueryAsync("PurchaseRequest", [new FilterClause("company", "=", company)], ct, take: 100_000)).Where(p => p.DocStatus != DocStatus.Cancelled))
            foreach (var (row, open) in await Procure.OpenRequestLinesAsync(m, pr, null, ct)) Add(incoming, row.Str("item"), open * (row.Dec("conversion_factor") is > 0m and var f ? f : 1m));
        foreach (var wo in (await m.QueryAsync("WorkOrder", [new FilterClause("company", "=", company)], ct, take: 100_000)).Where(w => w.DocStatus != DocStatus.Cancelled))
        {
            var p = await Production.ProgressAsync(m, wo, null, ct);
            Add(incoming, wo.Data.Str("item"), wo.Data.Dec("qty") - p.Finished);
            foreach (var r in wo.Data.Rows("required_items")) Add(demand, r.Str("item"), r.Dec("required_qty") - p.Issued.GetValueOrDefault(r.Str("item") ?? "") - (wo.Data.Str("wip_warehouse") is null ? p.Consumed.GetValueOrDefault(r.Str("item") ?? "") : 0m));
        }
        // Demand: undelivered sales orders due in the horizon.
        var orders = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var so in (await m.QueryAsync("SalesOrder", [new FilterClause("company", "=", company)], ct, take: 100_000)).Where(s => s.DocStatus == DocStatus.Submitted && (s.Data.Date("delivery_date") ?? today) <= until))
            foreach (var l in await Fulfilment.LinesAsync(m, so, null, ct)) Add(orders, l.Item, l.Open);
        if (mrp)
        {
            // Forecast is consumed by orders: the larger of the two counts. A month partly inside the horizon counts for its days.
            var forecast = new Dictionary<string, decimal>(StringComparer.Ordinal);
            var latest = new Dictionary<(string?, string?), decimal>();
            foreach (var f in (await m.QueryAsync("DemandForecast", [], ct, take: 1000)).Where(f => f.DocStatus == DocStatus.Submitted).OrderBy(f => f.Created))
                foreach (var r in f.Data.Rows("items")) latest[(r.Str("item"), r.Str("period_start"))] = r.Dec("qty"); // a newer forecast replaces an older one
            foreach (var ((item, period), qty) in latest)
            {
                if (D.ToDate(period) is not { } first) continue;
                var end = first.AddMonths(1);
                var days = Math.Min(until.DayNumber + 1, end.DayNumber) - Math.Max(today.DayNumber, first.DayNumber);
                if (days > 0) Add(forecast, item, Math.Round(qty * days / (end.DayNumber - first.DayNumber), 3));
            }
            foreach (var item in orders.Keys.Union(forecast.Keys)) Add(demand, item, Math.Max(orders.GetValueOrDefault(item), forecast.GetValueOrDefault(item)));
        }
        else foreach (var (item, qty) in orders) Add(demand, item, qty);

        var manufacturing = await Scm.OnAsync(m, Scm.Manufacturing, ct);
        var boms = manufacturing ? (await m.QueryAsync("BillOfMaterials", [], ct, take: 100_000)).Where(b => b.Data.Bool("is_active") && b.Data.Bool("is_default") && b.Data.Str("company") == company)
            .GroupBy(b => b.Data.Str("item") ?? "").ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal) : [];
        var rows = new List<Dictionary<string, object?>>();
        // Finished goods first, then their materials, so that a material sees the demand of every product that uses it.
        foreach (var name in LowLevelOrder(items.Keys, boms))
        {
            var item = items[name].Data;
            var minimum = item.Dec("reorder_level") > 0 ? item.Dec("reorder_level") : item.Dec("safety_stock");
            if (mrp) minimum = item.Dec("safety_stock");
            var projected = onHand.GetValueOrDefault(name) + incoming.GetValueOrDefault(name) - demand.GetValueOrDefault(name);
            if (projected >= minimum) continue;
            var bom = boms.GetValueOrDefault(name);
            if (bom is null && item.TryGetValue("is_purchase_item", out var buyable) && buyable is false) continue; // neither bought nor made here
            var qty = minimum - projected;
            if (!mrp) qty = Math.Max(qty, item.Dec("reorder_qty"));
            qty = Math.Max(qty, item.Dec("min_order_qty"));
            if (item.Dec("order_multiple") is > 0m and var multiple) qty = Math.Ceiling(qty / multiple) * multiple;
            if ((await m.GetAsync("UOM", item.Str("uom"), ct))?.Data.Bool("must_be_whole_number") == true) qty = Math.Ceiling(qty);
            rows.Add(new()
            {
                ["include"] = true, ["item"] = name, ["item_name"] = item.Str("item_name"), ["on_hand"] = onHand.GetValueOrDefault(name), ["incoming"] = incoming.GetValueOrDefault(name),
                ["demand"] = demand.GetValueOrDefault(name), ["safety_stock"] = minimum, ["qty"] = qty, ["action"] = bom is null ? "Purchase" : "Manufacture", ["bom"] = bom?.Name,
                ["vendor"] = bom is null ? item.Str("preferred_vendor") : null, ["required_by"] = D.Iso(today.AddDays((int)item.Dec("lead_time_days"))),
            });
            if (bom is null || !mrp) continue;
            foreach (var r in Production.Requirements(bom, qty)) Add(demand, r.Item, r.Qty);
        }
        return rows;
    }

    private static IEnumerable<string> LowLevelOrder(IEnumerable<string> items, Dictionary<string, Document> boms)
    {
        var level = items.ToDictionary(i => i, _ => 0, StringComparer.Ordinal);
        void Visit(string item, int depth, HashSet<string> path)
        {
            if (!level.ContainsKey(item) || !path.Add(item)) return;
            level[item] = Math.Max(level[item], depth);
            if (boms.TryGetValue(item, out var bom)) foreach (var r in bom.Data.Rows("items")) Visit(r.Str("item") ?? "", depth + 1, path);
            path.Remove(item);
        }
        foreach (var item in boms.Keys) Visit(item, 0, []);
        return level.OrderBy(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key);
    }

    /// <summary>Creates draft purchase requests (one per supplier) and draft work orders for the included lines. Runs once per plan.</summary>
    public static async Task<List<string>> CreateDocumentsAsync(DocumentService docs, UserContext user, Masters m, Document plan, CancellationToken ct)
    {
        var d = plan.Data;
        var lines = d.Rows("items").Where(r => r.Bool("include") && r.Dec("qty") > 0).ToList();
        var created = new List<string>();
        var buy = lines.Where(r => r.Str("action") != "Manufacture").ToList();
        var requester = d.Str("requested_by") ?? (await Scm.SettingsAsync(m, ct)).Str("replenishment_requester");
        if (buy.Count > 0 && requester is null) throw Errors.One("requested_by", "Choose the employee who requests the purchase");
        foreach (var g in buy.GroupBy(r => r.Str("vendor")))
        {
            var pr = await docs.InsertAsync(user, "PurchaseRequest", new Dictionary<string, object?>
            {
                ["requested_by"] = requester, ["company"] = d.Str("company"), ["suggested_vendor"] = g.Key, ["replenishment_plan"] = plan.Name,
                ["required_by"] = g.Select(r => r.Str("required_by")).OfType<string>().DefaultIfEmpty(D.Iso(DateOnly.FromDateTime(DateTime.UtcNow))).Min(StringComparer.Ordinal), ["purpose"] = $"Replenishment {plan.Name}",
                ["items"] = g.Select(r => new Dictionary<string, object?> { ["item"] = r.Str("item"), ["item_name"] = r.Str("item_name"), ["qty"] = r.Dec("qty"), ["required_by"] = r.Str("required_by") }).ToList(),
            }, $"Created from {plan.Name}", ct);
            created.Add(pr.Name);
        }
        foreach (var r in lines.Where(r => r.Str("action") == "Manufacture"))
            created.Add((await docs.InsertAsync(user, "WorkOrder", new Dictionary<string, object?>
            {
                ["company"] = d.Str("company"), ["item"] = r.Str("item"), ["bom"] = r.Str("bom"), ["qty"] = r.Dec("qty"), ["start_date"] = d.Str("plan_date"), ["due_date"] = r.Str("required_by"), ["replenishment_plan"] = plan.Name,
            }, $"Created from {plan.Name}", ct)).Name);
        return created;
    }

    public static async Task<List<Document>> CreatedAsync(Masters m, string plan, CancellationToken ct) =>
    [
        .. (await m.QueryAsync("PurchaseRequest", [new FilterClause("replenishment_plan", "=", plan)], ct)).Where(x => x.DocStatus != DocStatus.Cancelled),
        .. (await m.QueryAsync("WorkOrder", [new FilterClause("replenishment_plan", "=", plan)], ct)).Where(x => x.DocStatus != DocStatus.Cancelled),
    ];
}

public sealed class ReplenishmentPlanHook(IDocumentStore store) : IBeforeValidate<ReplenishmentPlan>, IOnLoad<ReplenishmentPlan>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        if (d.Str("method") == "Requirements (MRP)") await Scm.RequireAsync(m, Scm.DemandPlanning, ct);
        if (c.Previous is not null && (await Replenishment.CreatedAsync(m, c.Doc.Name, ct)).Count > 0) throw Errors.One("name", "Documents were already created from this plan; make a new plan");
        if (d.Str("company") is null) return;
        if (d.Rows("items").Count == 0)
        {
            d["items"] = await Replenishment.CalculateAsync(m, d, ct);
            if (d.Rows("items").Count == 0) c.Messages.Add("Nothing to replenish: every item covers its demand and minimum");
        }
        foreach (var r in d.Rows("items")) r.SetIfEmpty("item_name", await m.StrAsync("Item", r.Str("item"), "item_name", ct));
    }

    public async Task OnLoadAsync(HookContext c, CancellationToken ct)
    {
        var created = await Replenishment.CreatedAsync(new Masters(store, c.Doc.TenantId), c.Doc.Name, ct);
        c.Doc.Data["status"] = created.Count > 0 ? "Documents created" : "Draft";
        foreach (var r in c.Doc.Data.Rows("items"))
            r["created_document"] = created.FirstOrDefault(x => x.DocType == "WorkOrder" ? x.Data.Str("item") == r.Str("item") : x.Data.Rows("items").Any(i => i.Str("item") == r.Str("item")))?.Name;
    }
}

public sealed class ReplenishmentCalculateAction : IFormAction<ReplenishmentPlan>
{
    public string ActionId => "erp.replenishment.calculate";
    public string Label => "Calculate again";
    public string Icon => "calculator";
    public bool IsVisible(UserContext user, Document doc) => doc.Version > 0 && doc.Data.Str("status") != "Documents created";
    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct)
    {
        // The hook calculates when there are no lines.
        var doc = await ctx.Docs.UpdateAsync(ctx.User, "ReplenishmentPlan", ctx.Doc.Name, ctx.Doc.Version, new Dictionary<string, object?> { ["items"] = new List<Dictionary<string, object?>>() }, ct);
        return FormActionResult.Ok($"{doc.Data.Rows("items").Count} items to replenish");
    }
}

public sealed class ReplenishmentCreateAction(IDocumentStore store) : IFormAction<ReplenishmentPlan>
{
    public string ActionId => "erp.replenishment.create";
    public string Label => "Create documents";
    public string Icon => "file-plus";
    public string Tone => "positive";
    public bool IsVisible(UserContext user, Document doc) => doc.Version > 0 && doc.Data.Str("status") != "Documents created" && doc.Data.Rows("items").Count > 0;
    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct)
    {
        var m = new Masters(store, ctx.Doc.TenantId);
        if ((await Replenishment.CreatedAsync(m, ctx.Doc.Name, ct)).Count > 0) return FormActionResult.Fail("Documents were already created from this plan");
        try
        {
            var created = await Replenishment.CreateDocumentsAsync(ctx.Docs, ctx.User, m, ctx.Doc, ct);
            return created.Count == 0 ? FormActionResult.Fail("No line is selected") : FormActionResult.Ok($"Drafts created: {string.Join(", ", created)}");
        }
        catch (Exception ex) when (ex is ValidationFailedException or PermissionDeniedException or InvalidPayloadException)
        {
            return FormActionResult.Fail($"Could not create all documents: {ex.Message}");
        }
    }
}

/// <summary>Nightly replenishment for tenants that switched it on: a reorder-point plan and its draft documents.</summary>
public sealed class ReplenishmentJob : IScheduledJob
{
    public string Name => "Erp.Replenishment";
    public string Schedule => "@daily";

    public async Task ExecuteAsync(ScheduledJobContext context, CancellationToken ct)
    {
        var m = new Masters(context.Services.GetRequiredService<IDocumentStore>(), context.TenantId);
        var s = await Scm.SettingsAsync(m, ct);
        if (!s.Bool("auto_replenish") || !Scm.On(s, Scm.Replenishment) || s.Str("planning_company") is not { } company) return;
        var date = D.Iso(DateOnly.FromDateTime(context.ScheduledTime.Date));
        var probe = new Dictionary<string, object?> { ["company"] = company, ["method"] = "Reorder point", ["plan_date"] = date, ["horizon_days"] = 30L };
        if ((await Replenishment.CalculateAsync(m, probe, ct)).Count == 0) return; // no empty plan every night
        var sys = new SystemDocs(context.Docs, context.TenantId);
        var plan = await sys.InsertAsync("ReplenishmentPlan", new Dictionary<string, object?>
        {
            ["company"] = company, ["method"] = "Reorder point", ["plan_date"] = date, ["horizon_days"] = 30L, ["requested_by"] = s.Str("replenishment_requester"),
        }, "Nightly replenishment", ct);
        await Replenishment.CreateDocumentsAsync(context.Docs, sys.User, m, plan, ct);
    }
}
