using Framework.Actions;
using Framework.Documents;
using Framework.Hooks;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Hooks;

public sealed class PurchaseRequest { }
public sealed class RequestForQuotation { }
public sealed class SupplierQuotation { }
public sealed class PurchaseOrder { }
public sealed class GoodsReceipt { }

internal static class Procure
{
    public static decimal LineNet(IDictionary<string, object?> r) => r.Dec("qty") * r.Dec("rate") * (1 - r.Dec("discount_percent") / 100m);
    public static decimal UnitNet(IDictionary<string, object?> r) => r.Dec("rate") * (1 - r.Dec("discount_percent") / 100m);

    /// <summary>
    /// Received quantity per PO line (1-based index, in the order's UOM) from submitted goods receipts, excluding one document.
    /// Goods returned to the supplier count as not received when a replacement is coming; <paramref name="allReturns"/> deducts every return.
    /// </summary>
    public static async Task<Dictionary<int, decimal>> ReceivedAsync(Masters m, string po, string? except, CancellationToken ct, bool allReturns = false)
    {
        var map = new Dictionary<int, decimal>();
        foreach (var gr in (await m.QueryAsync("GoodsReceipt", [new FilterClause("purchase_order", "=", po)], ct, take: 2000))
                 .Where(g => g.DocStatus == DocStatus.Submitted && g.Name != except))
        {
            var rows = gr.Data.Rows("items");
            foreach (var r in rows)
                map[(int)r.Dec("po_line")] = map.GetValueOrDefault((int)r.Dec("po_line")) + r.Dec("received_qty");
            foreach (var ret in (await m.QueryAsync("PurchaseReturn", [new FilterClause("goods_receipt", "=", gr.Name)], ct, take: 1000))
                     .Where(x => x.DocStatus == DocStatus.Submitted && (allReturns || x.Data.Bool("replacement"))))
                foreach (var r in ret.Data.Rows("items"))
                {
                    var no = (int)r.Dec("gr_line");
                    if (no < 1 || no > rows.Count) continue;
                    var factor = rows[no - 1].Dec("conversion_factor") is > 0m and var f ? f : 1m;
                    var line = (int)rows[no - 1].Dec("po_line");
                    map[line] = map.GetValueOrDefault(line) - Stock.Qty(r) / factor;
                }
        }
        return map;
    }

    public static async Task<decimal> ReceivedValueAsync(Masters m, Document po, CancellationToken ct)
    {
        var lines = po.Data.Rows("items");
        return (await ReceivedAsync(m, po.Name, null, ct, allReturns: true)).Where(kv => kv.Key >= 1 && kv.Key <= lines.Count)
            .Sum(kv => D.R2(kv.Value * UnitNet(lines[kv.Key - 1])));
    }

    public static async Task<decimal> BilledAsync(Masters m, string po, string? except, CancellationToken ct) =>
        (await m.QueryAsync("PurchaseInvoice", [new FilterClause("purchase_order", "=", po)], ct, take: 2000))
            .Where(i => i.DocStatus == DocStatus.Submitted && i.Name != except).Sum(i => i.Data.Dec("total"));

    /// <summary>The order was closed before full delivery (Purchase Order Closure).</summary>
    public static async Task<bool> IsClosedAsync(Masters m, string po, CancellationToken ct) =>
        (await m.QueryAsync("PurchaseOrderClosure", [new FilterClause("purchase_order", "=", po)], ct, take: 50)).Any(x => x.DocStatus == DocStatus.Submitted);

    private static string RequestKey(IDictionary<string, object?> r) => r.Str("item") ?? r.Str("item_name") ?? "";

    /// <summary>Lines of a purchase request with the quantity not yet on submitted purchase orders (in the request's UOM).</summary>
    public static async Task<List<(Dictionary<string, object?> Row, decimal Open)>> OpenRequestLinesAsync(Masters m, Document pr, string? exceptOrder, CancellationToken ct)
    {
        var ordered = (await m.QueryAsync("PurchaseOrder", [new FilterClause("purchase_request", "=", pr.Name)], ct, take: 1000))
            .Where(p => p.DocStatus == DocStatus.Submitted && p.Name != exceptOrder).SelectMany(p => p.Data.Rows("items"))
            .GroupBy(RequestKey).ToDictionary(g => g.Key, g => g.Sum(r => Stock.Qty(r)));
        var result = new List<(Dictionary<string, object?>, decimal)>();
        foreach (var r in pr.Data.Rows("items"))
        {
            var used = Math.Min(Stock.Qty(r), ordered.GetValueOrDefault(RequestKey(r)));
            ordered[RequestKey(r)] = ordered.GetValueOrDefault(RequestKey(r)) - used;
            var factor = r.Dec("conversion_factor") is > 0m and var f ? f : 1m;
            result.Add((r, Math.Round((Stock.Qty(r) - used) / factor, 6)));
        }
        return result;
    }

    /// <summary>Refuses (or warns about) an order for more than what is still open on its purchase request.</summary>
    public static async Task CheckRequestAsync(HookContext c, Masters m, Document pr, CancellationToken ct)
    {
        var open = (await OpenRequestLinesAsync(m, pr, c.Doc.Name, ct)).GroupBy(x => RequestKey(x.Row))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Open * (x.Row.Dec("conversion_factor") is > 0m and var f ? f : 1m)));
        var over = c.Doc.Data.Rows("items").GroupBy(RequestKey).Where(g => open.TryGetValue(g.Key, out var left) && g.Sum(r => Stock.Qty(r)) > left)
            .Select(g => $"{g.Key}: {g.Sum(r => Stock.Qty(r)):0.###} ordered, {open[g.Key]:0.###} still open").ToList();
        if (over.Count == 0) return;
        var message = $"More than requested on {pr.Name}. {string.Join("; ", over)}";
        if (((await Scm.SettingsAsync(m, ct)).Str("over_order_action") ?? "Stop") == "Stop") throw Errors.One("items", message);
        c.Messages.Add(message);
    }

    public static string Status(decimal done, decimal total, string none, string part, string full) =>
        done <= 0 ? none : done < total ? part : full;
}

/// <summary>Purchase Request: company &amp; cost center from requester; ordering status is computed on load.</summary>
public sealed class PurchaseRequestHook(IDocumentStore store, TimeProvider clock) : IBeforeValidate<PurchaseRequest>, IOnLoad<PurchaseRequest>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        await Uoms.ApplyAllAsync(m, d, ct);
        if (await m.GetAsync("Employee", d.Str("requested_by"), ct) is { } emp)
        {
            d.SetIfEmpty("company", emp.Data.Str("company"));
            d.SetIfEmpty("cost_center", emp.Data.Str("cost_center"));
            if (c.Doc.DocStatus == DocStatus.Draft)
            {
                // Approver availability is checked for today (when the request is approved), not for the required-by date.
                var asOf = DateOnly.FromDateTime(clock.GetLocalNow().Date);
                var resolved = await Hr.ResolveApproversAsync(m, emp, d.Str("project"), asOf, ct, "expense_approver");
                d["approver"] = resolved.LineApprover;
                d["project_approver"] = resolved.ProjectApprover;
            }
        }
    }

    public async Task OnLoadAsync(HookContext c, CancellationToken ct)
    {
        var lines = await Procure.OpenRequestLinesAsync(new Masters(store, c.Doc.TenantId), c.Doc, null, ct);
        c.Doc.Data["order_status"] = lines.All(l => l.Open >= l.Row.Dec("qty")) ? "Not ordered" : lines.Any(l => l.Open > 0) ? "Partly ordered" : "Ordered";
    }
}

/// <summary>Purchase Order: from an approved purchase request; default payment terms &amp; input VAT; receipt &amp; billing status computed on load.</summary>
public sealed class PurchaseOrderHook(IDocumentStore store) : IBeforeValidate<PurchaseOrder>, IOnLoad<PurchaseOrder>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        if (await m.GetAsync("SupplierQuotation", d.Str("supplier_quotation"), ct) is { } sqt)
        {
            if (c.Doc.DocStatus == DocStatus.Draft && sqt.DocStatus != DocStatus.Submitted)
                throw Errors.One("supplier_quotation", $"{sqt.Name} is not submitted or has been cancelled");
            d.SetIfEmpty("company", sqt.Data.Str("company"));
            d.SetIfEmpty("vendor", sqt.Data.Str("vendor"));
            d.SetIfEmpty("purchase_request", sqt.Data.Str("purchase_request"));
            d.SetIfEmpty("currency", sqt.Data.Str("currency"));
            d.SetIfEmpty("payment_term", sqt.Data.Str("payment_term"));
            if (d.Rows("items").Count == 0)
                d["items"] = sqt.Data.Rows("items").Select(r => new Dictionary<string, object?>
                {
                    ["item"] = r.Str("item"), ["item_name"] = r.Str("item_name"), ["description"] = r.Str("description"), ["qty"] = r.Dec("qty"),
                    ["uom"] = r.Str("uom"), ["rate"] = r.Dec("rate"), ["discount_percent"] = r.Dec("discount_percent"), ["is_vat_applicable"] = true,
                }).ToList();
        }
        if (await m.GetAsync("PurchaseRequest", d.Str("purchase_request"), ct) is { } pr)
        {
            if (c.Doc.DocStatus == DocStatus.Draft && pr.WorkflowState != Approval.Approved)
                throw Errors.One("purchase_request", $"{pr.Name} is {pr.WorkflowState}, not Approved");
            d.SetIfEmpty("company", pr.Data.Str("company"));
            d.SetIfEmpty("vendor", pr.Data.Str("suggested_vendor"));
            if (d.Rows("items").Count == 0)
                d["items"] = (await Procure.OpenRequestLinesAsync(m, pr, c.Doc.Name, ct)).Where(x => x.Open > 0).Select(x => new Dictionary<string, object?>
                {
                    ["item"] = x.Row.Str("item"), ["item_name"] = x.Row.Str("item_name"), ["description"] = x.Row.Str("description"), ["qty"] = x.Open,
                    ["uom"] = x.Row.Str("uom"), ["rate"] = x.Row.Dec("estimated_rate"), ["is_vat_applicable"] = true, ["cost_center"] = pr.Data.Str("cost_center"),
                }).ToList();
            if (d.Rows("items").Count == 0) throw Errors.One("purchase_request", $"Everything on {pr.Name} is already ordered");
        }
        await PurchaseTerms.ApplyAsync(c, m, ct);
        if (await m.GetAsync("Vendor", d.Str("vendor"), ct) is { } vendor)
        {
            d.SetIfEmpty("payment_term", vendor.Data.Str("payment_term"));
            if (d.Str("vat_code") is null && vendor.Data.Bool("is_pkp"))
                d["vat_code"] = (await m.SingleAsync("FinanceSettings", ct)).Str("default_input_vat");
            if (vendor.Data.Bool("on_hold")) c.Messages.Add($"Supplier {vendor.Name} is on hold: invoices can be recorded but payments are blocked");
        }
        // The approval limit is in company currency.
        if (d.Str("company") is { } companyName) await Rates.ApplyAsync(m, c, await CompanyInfo.LoadAsync(m, companyName, ct), d.Date("order_date") ?? DateOnly.FromDateTime(DateTime.UtcNow), ct);
        if (await m.GetAsync("PurchaseRequest", d.Str("purchase_request"), ct) is { } request) await Procure.CheckRequestAsync(c, m, request, ct);
    }

    public async Task OnLoadAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        if (c.Doc.DocStatus != DocStatus.Submitted || (c.Doc.WorkflowState is not null && c.Doc.WorkflowState != Approval.Approved))
        {
            d["receipt_status"] = "Not received"; d["billing_status"] = "Not billed"; return;
        }
        var m = new Masters(store, c.Doc.TenantId);
        var total = d.Dec("total");
        var received = await Procure.ReceivedValueAsync(m, c.Doc, ct);
        var billed = await Procure.BilledAsync(m, c.Doc.Name, null, ct);
        d["received_amount"] = received; d["billed_amount"] = billed;
        d["receipt_status"] = Procure.Status(received, total * 0.999m, "Not received", "Partly received", "Fully received");
        if (d.Str("receipt_status") != "Fully received" && await Procure.IsClosedAsync(m, c.Doc.Name, ct)) d["receipt_status"] = "Closed";
        d["billing_status"] = Procure.Status(billed, total * 0.999m, "Not billed", "Partly billed", "Fully billed");
    }
}

/// <summary>Goods Receipt: lines from remaining PO quantities when empty; received qty cannot exceed remaining qty per line.</summary>
public sealed class GoodsReceiptHook(IDocumentStore store) : IBeforeValidate<GoodsReceipt>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var po = await m.RequireAsync("PurchaseOrder", d.Str("purchase_order"), "purchase_order", "Purchase order", ct);
        if (po.DocStatus != DocStatus.Submitted) throw Errors.One("purchase_order", $"{po.Name} is not submitted or has been cancelled");
        if (po.WorkflowState is not null && po.WorkflowState != Approval.Approved)
            throw Errors.One("purchase_order", $"{po.Name} is {po.WorkflowState}, not Approved");
        if (await Procure.IsClosedAsync(m, po.Name, ct)) throw Errors.One("purchase_order", $"{po.Name} is closed; cancel its Purchase Order Closure to receive more");
        var tolerance = (await Scm.SettingsAsync(m, ct)).Dec("over_receipt_percent") / 100m;
        var lines = po.Data.Rows("items");
        var received = await Procure.ReceivedAsync(m, po.Name, c.Doc.Name, ct);
        decimal Pending(int i) => lines[i - 1].Dec("qty") - received.GetValueOrDefault(i);
        if (d.Rows("items").Count == 0)
            d["items"] = Enumerable.Range(1, lines.Count).Where(i => Pending(i) > 0)
                .Select(i => new Dictionary<string, object?> { ["po_line"] = (long)i, ["received_qty"] = Pending(i) }).ToList();
        var errors = new Errors();
        var rows = d.Rows("items");
        if (rows.Count == 0) errors.Add("items", $"Everything on {po.Name} has been received");
        for (var k = 0; k < rows.Count; k++)
        {
            var r = rows[k]; var line = (int)r.Dec("po_line");
            if (line < 1 || line > lines.Count) { errors.Add($"items[{k}].po_line", $"{po.Name} has no line {line}"); continue; }
            r["item_name"] = lines[line - 1].Str("item_name");
            r["ordered_qty"] = lines[line - 1].Dec("qty");
            r["pending_qty"] = Pending(line);
            var listed = rows.Where(x => (int)x.Dec("po_line") == line).Sum(x => x.Dec("received_qty")); // several batches of one line
            if (listed > Pending(line) + lines[line - 1].Dec("qty") * tolerance) errors.Add($"items[{k}].received_qty", $"Line {line}: only {Pending(line):0.##} not yet received");
        }
        errors.ThrowIfAny();
    }
}

/// <summary>Purchase Invoice with PO: supplier must match, lines copied from PO when empty; 3-way match checked on submit (billed total ≤ received value).</summary>
public sealed class PurchaseInvoicePoHook(IDocumentStore store) : IBeforeValidate<PurchaseInvoice>, IAfterSave<PurchaseInvoice>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        if (await m.GetAsync("PurchaseOrder", d.Str("purchase_order"), ct) is not { } po) return;
        if (po.Data.Str("vendor") != d.Str("vendor")) throw Errors.One("purchase_order", $"{po.Name} belongs to another supplier");
        d.SetIfEmpty("payment_term", po.Data.Str("payment_term"));
        d.SetIfEmpty("vat_code", po.Data.Str("vat_code"));
        if (d.Rows("items").Count == 0)
            d["items"] = po.Data.Rows("items").Select(r => new Dictionary<string, object?>
            {
                ["item"] = r.Str("item"), ["item_name"] = r.Str("item_name"), ["description"] = r.Str("description"), ["qty"] = r.Dec("qty"),
                ["uom"] = r.Str("uom"), ["rate"] = r.Dec("rate"), ["discount_percent"] = r.Dec("discount_percent"),
                ["is_vat_applicable"] = r.Bool("is_vat_applicable"), ["cost_center"] = r.Str("cost_center"),
            }).ToList();
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) return;
        var m = new Masters(store, c.Doc.TenantId);
        if (await m.GetAsync("PurchaseOrder", c.Doc.Data.Str("purchase_order"), ct) is not { } po) return;
        var mode = (await m.SingleAsync("FinanceSettings", ct)).Str("three_way_match") ?? "Warn";
        if (mode == "Off") return;
        var received = await Procure.ReceivedValueAsync(m, po, ct);
        var billed = await Procure.BilledAsync(m, po.Name, c.Doc.Name, ct) + c.Doc.Data.Dec("total");
        if (billed <= received + 1m) return;
        var msg = $"3-way match: {po.Name} billed {billed:N0} exceeds the received value {received:N0}";
        if (mode == "Stop") throw Errors.One("purchase_order", msg + "; record the goods receipt first");
        c.Messages.Add(msg);
    }
}

/// <summary>"Create purchase order" action from an approved purchase request (Purchasing role).</summary>
public sealed class PurchaseRequestMakeOrderAction : IFormAction<PurchaseRequest>
{
    public string ActionId => "erp.purchaserequest.make_order";
    public string Label => "Create purchase order";
    public string Icon => "shopping-cart";

    public bool IsVisible(UserContext user, Document doc) => doc.WorkflowState == Approval.Approved && user.HasRole(ErpRoles.ProcurementBuyer);

    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct)
    {
        if (ctx.Doc.Data.Str("suggested_vendor") is not { } vendor) return FormActionResult.Fail("Choose the suggested supplier on the request first, or create the order manually");
        try
        {
            var po = await ctx.Docs.InsertAsync(ctx.User, "PurchaseOrder", new Dictionary<string, object?>
            {
                ["purchase_request"] = ctx.Doc.Name, ["vendor"] = vendor, ["company"] = ctx.Doc.Data.Str("company"),
                ["delivery_date"] = ctx.Doc.Data.Str("required_by"),
            }, $"Created from {ctx.Doc.Name}", ct);
            return FormActionResult.NavigateTo($"/app/PurchaseOrder/{po.Name}", $"Draft purchase order {po.Name} created; check the rates");
        }
        catch (Exception ex) when (ex is ValidationFailedException or PermissionDeniedException or InvalidPayloadException)
        {
            return FormActionResult.Fail($"Purchase order creation failed: {ex.Message}");
        }
    }
}

/// <summary>"Receive" action on a PO: draft goods receipt containing all remaining quantities.</summary>
public sealed class PurchaseOrderReceiveAction : IFormAction<PurchaseOrder>
{
    public string ActionId => "erp.purchaseorder.receive";
    public string Label => "Receive";
    public string Icon => "package-check";

    public bool IsVisible(UserContext user, Document doc) =>
        doc.DocStatus == DocStatus.Submitted
        && (doc.WorkflowState is null || doc.WorkflowState == Approval.Approved)
        && doc.Data.Str("receipt_status") is not ("Fully received" or "Closed")
        && (user.HasRole(ErpRoles.ProcurementReceiving) || user.HasRole(ErpRoles.StockKeeper));

    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct)
    {
        try
        {
            var gr = await ctx.Docs.InsertAsync(ctx.User, "GoodsReceipt", new Dictionary<string, object?> { ["purchase_order"] = ctx.Doc.Name },
                $"Created from {ctx.Doc.Name}", ct);
            return FormActionResult.NavigateTo($"/app/GoodsReceipt/{gr.Name}", $"Draft goods receipt {gr.Name} created with all pending quantities");
        }
        catch (Exception ex) when (ex is ValidationFailedException or PermissionDeniedException or InvalidPayloadException)
        {
            return FormActionResult.Fail($"Goods receipt creation failed: {ex.Message}");
        }
    }
}

/// <summary>Request for Quotation: copies items from an approved Purchase Request when empty and validates suppliers.</summary>
public sealed class RequestForQuotationHook(IDocumentStore store) : IBeforeValidate<RequestForQuotation>, IOnLoad<RequestForQuotation>
{
    /// <summary>Suppliers with a quotation (draft or submitted) for this request.</summary>
    internal static async Task<HashSet<string>> QuotedAsync(Masters m, string rfq, CancellationToken ct) =>
        (await m.QueryAsync("SupplierQuotation", [new FilterClause("request_for_quotation", "=", rfq)], ct, take: 1000))
            .Where(q => q.DocStatus != DocStatus.Cancelled).Select(q => q.Data.Str("vendor")).OfType<string>().ToHashSet(StringComparer.Ordinal);

    public async Task OnLoadAsync(HookContext c, CancellationToken ct)
    {
        var quoted = await QuotedAsync(new Masters(store, c.Doc.TenantId), c.Doc.Name, ct);
        foreach (var r in c.Doc.Data.Rows("vendors")) if (quoted.Contains(r.Str("vendor") ?? "")) r["quote_status"] = "Quoted";
    }

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        if (await m.GetAsync("PurchaseRequest", d.Str("purchase_request"), ct) is { } pr)
        {
            if (c.Doc.DocStatus == DocStatus.Draft && pr.WorkflowState != Approval.Approved)
                throw Errors.One("purchase_request", $"{pr.Name} is {pr.WorkflowState}, not Approved");
            d.SetIfEmpty("company", pr.Data.Str("company"));
            if (d.Rows("items").Count == 0)
                d["items"] = pr.Data.Rows("items").Select(r => new Dictionary<string, object?>
                {
                    ["item"] = r.Str("item"), ["item_name"] = r.Str("item_name"), ["description"] = r.Str("description"),
                    ["qty"] = r.Dec("qty"), ["uom"] = r.Str("uom"), ["required_by"] = r.Str("required_by") ?? pr.Data.Str("required_by"),
                }).ToList();
        }
        var errors = new Errors();
        var vendors = d.Rows("vendors");
        if (vendors.Count == 0) errors.Add("vendors", "Add at least one supplier");
        for (var i = 0; i < vendors.Count; i++)
        {
            var r = vendors[i];
            if (await m.GetAsync("Vendor", r.Str("vendor"), ct) is not { } vendor) continue;
            if (vendor.Data.TryGetValue("is_active", out var active) && active is false)
                errors.Add($"vendors[{i}].vendor", $"Supplier {vendor.Name} is inactive");
            r.SetIfEmpty("vendor_name", vendor.Data.Str("vendor_name"));
            r.SetIfEmpty("email", vendor.Data.Str("email"));
        }
        if (d.Rows("items").Count == 0) errors.Add("items", "Add at least one item line");
        errors.ThrowIfAny();
        await Uoms.ApplyAllAsync(m, d, ct);
    }
}

/// <summary>Supplier Quotation: inherits items and defaults from a submitted Request for Quotation or Purchase Request.</summary>
public sealed class SupplierQuotationHook(IDocumentStore store) : IBeforeValidate<SupplierQuotation>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        if (await m.GetAsync("RequestForQuotation", d.Str("request_for_quotation"), ct) is { } rfq)
        {
            if (c.Doc.DocStatus == DocStatus.Draft && rfq.DocStatus != DocStatus.Submitted)
                throw Errors.One("request_for_quotation", $"{rfq.Name} is not submitted or has been cancelled");
            d.SetIfEmpty("company", rfq.Data.Str("company"));
            d.SetIfEmpty("purchase_request", rfq.Data.Str("purchase_request"));
            if (d.Rows("items").Count == 0)
                d["items"] = rfq.Data.Rows("items").Select(r => new Dictionary<string, object?>
                {
                    ["item"] = r.Str("item"), ["item_name"] = r.Str("item_name"), ["description"] = r.Str("description"),
                    ["qty"] = r.Dec("qty"), ["uom"] = r.Str("uom"), ["rate"] = 0m,
                }).ToList();
        }
        else if (await m.GetAsync("PurchaseRequest", d.Str("purchase_request"), ct) is { } pr)
        {
            if (c.Doc.DocStatus == DocStatus.Draft && pr.WorkflowState != Approval.Approved)
                throw Errors.One("purchase_request", $"{pr.Name} is {pr.WorkflowState}, not Approved");
            d.SetIfEmpty("company", pr.Data.Str("company"));
            if (d.Rows("items").Count == 0)
                d["items"] = pr.Data.Rows("items").Select(r => new Dictionary<string, object?>
                {
                    ["item"] = r.Str("item"), ["item_name"] = r.Str("item_name"), ["description"] = r.Str("description"),
                    ["qty"] = r.Dec("qty"), ["uom"] = r.Str("uom"), ["rate"] = r.Dec("estimated_rate"),
                }).ToList();
        }
        if (await m.GetAsync("Vendor", d.Str("vendor"), ct) is { } vendor)
            d.SetIfEmpty("payment_term", vendor.Data.Str("payment_term"));
        await Uoms.ApplyAllAsync(m, d, ct);
    }
}

/// <summary>Action "Create RFQ" on an approved Purchase Request.</summary>
public sealed class PurchaseRequestCreateRfqAction : IFormAction<PurchaseRequest>
{
    public string ActionId => "erp.purchaserequest.create_rfq";
    public string Label => "Create RFQ";
    public string Icon => "file-search";

    public bool IsVisible(UserContext user, Document doc) => doc.WorkflowState == Approval.Approved && user.HasRole(ErpRoles.ProcurementBuyer);

    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct)
    {
        var vendors = new List<Dictionary<string, object?>>();
        if (ctx.Doc.Data.Str("suggested_vendor") is { } vendor)
            vendors.Add(new Dictionary<string, object?> { ["vendor"] = vendor, ["quote_status"] = "Pending" });
        if (vendors.Count == 0)
            return FormActionResult.Fail("Set a suggested supplier on the request first, or create the RFQ manually and add suppliers");
        try
        {
            var rfq = await ctx.Docs.InsertAsync(ctx.User, "RequestForQuotation", new Dictionary<string, object?>
            {
                ["purchase_request"] = ctx.Doc.Name,
                ["company"] = ctx.Doc.Data.Str("company"),
                ["response_deadline"] = ctx.Doc.Data.Str("required_by"),
                ["vendors"] = vendors,
            }, $"Created from {ctx.Doc.Name}", ct);
            return FormActionResult.NavigateTo($"/app/RequestForQuotation/{rfq.Name}", $"Draft RFQ {rfq.Name} created; add any additional suppliers before submitting");
        }
        catch (Exception ex) when (ex is ValidationFailedException or PermissionDeniedException or InvalidPayloadException)
        {
            return FormActionResult.Fail($"RFQ creation failed: {ex.Message}");
        }
    }
}

/// <summary>Action "Record supplier quote" on a submitted Request for Quotation.</summary>
public sealed class RequestForQuotationCreateQuoteAction(IDocumentStore store) : IFormAction<RequestForQuotation>
{
    public string ActionId => "erp.rfq.create_quote";
    public string Label => "Record supplier quote";
    public string Icon => "file-plus";

    public bool IsVisible(UserContext user, Document doc) => doc.DocStatus == DocStatus.Submitted && user.HasRole(ErpRoles.ProcurementBuyer);

    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct)
    {
        var vendors = ctx.Doc.Data.Rows("vendors");
        var quoted = await RequestForQuotationHook.QuotedAsync(new Masters(store, ctx.Doc.TenantId), ctx.Doc.Name, ct);
        if (vendors.Count == 0) return FormActionResult.Fail("No supplier listed on this RFQ");
        var target = vendors.FirstOrDefault(v => v.Str("quote_status") != "Declined" && !quoted.Contains(v.Str("vendor") ?? ""));
        if (target?.Str("vendor") is not { } vendor)
            return FormActionResult.Fail("Every supplier on this RFQ has quoted or declined");
        try
        {
            var sqt = await ctx.Docs.InsertAsync(ctx.User, "SupplierQuotation", new Dictionary<string, object?>
            {
                ["request_for_quotation"] = ctx.Doc.Name,
                ["purchase_request"] = ctx.Doc.Data.Str("purchase_request"),
                ["company"] = ctx.Doc.Data.Str("company"),
                ["vendor"] = vendor,
            }, $"Created from {ctx.Doc.Name}", ct);
            return FormActionResult.NavigateTo($"/app/SupplierQuotation/{sqt.Name}", $"Draft supplier quotation {sqt.Name} created for {vendor}");
        }
        catch (Exception ex) when (ex is ValidationFailedException or PermissionDeniedException or InvalidPayloadException)
        {
            return FormActionResult.Fail($"Supplier quotation creation failed: {ex.Message}");
        }
    }
}

/// <summary>Action "Create purchase order" on a submitted Supplier Quotation.</summary>
public sealed class SupplierQuotationMakeOrderAction : IFormAction<SupplierQuotation>
{
    public string ActionId => "erp.supplierquotation.make_order";
    public string Label => "Create purchase order";
    public string Icon => "shopping-cart";

    public bool IsVisible(UserContext user, Document doc) => doc.DocStatus == DocStatus.Submitted && user.HasRole(ErpRoles.ProcurementBuyer);

    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct)
    {
        try
        {
            var po = await ctx.Docs.InsertAsync(ctx.User, "PurchaseOrder", new Dictionary<string, object?>
            {
                ["supplier_quotation"] = ctx.Doc.Name,
                ["purchase_request"] = ctx.Doc.Data.Str("purchase_request"),
                ["vendor"] = ctx.Doc.Data.Str("vendor"),
                ["company"] = ctx.Doc.Data.Str("company"),
                ["currency"] = ctx.Doc.Data.Str("currency"),
                ["payment_term"] = ctx.Doc.Data.Str("payment_term"),
            }, $"Created from {ctx.Doc.Name}", ct);
            return FormActionResult.NavigateTo($"/app/PurchaseOrder/{po.Name}", $"Draft purchase order {po.Name} created from {ctx.Doc.Name}");
        }
        catch (Exception ex) when (ex is ValidationFailedException or PermissionDeniedException or InvalidPayloadException)
        {
            return FormActionResult.Fail($"Purchase order creation failed: {ex.Message}");
        }
    }
}
