using Apps.Erp;
using Apps.Erp.Hooks;
using Framework.Accounting;
using Framework.Actions;
using Framework.Documents;
using Framework.Jobs;
using Framework.Navigation;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

/// <summary>Supply chain: industry presets, stock engine, delivery, returns, costing, planning, sourcing and manufacturing (docs/guides/supply-chain.md).</summary>
sealed partial class Tests
{
    /// <summary>One company with accounts, warehouses and items, on today's date.</summary>
    private sealed class ScmWorld(ServiceProvider provider) : IAsyncDisposable
    {
        public DocumentService Docs { get; } = provider.GetRequiredService<DocumentService>();
        public IDocumentStore Store { get; } = provider.GetRequiredService<IDocumentStore>();
        public ILedgerReader Ledger { get; } = provider.GetRequiredService<ILedgerReader>();
        public IServiceProvider Services => provider;
        public UserContext Sys { get; } = UserContext.System("acme");
        public static string Day(int offset = 0) => D.Iso(DateOnly.FromDateTime(DateTime.Now).AddDays(offset));

        public static Dictionary<string, object?> Row(params (string, object?)[] cells) => cells.ToDictionary(x => x.Item1, x => x.Item2);
        public static List<Dictionary<string, object?>> Rows(params Dictionary<string, object?>[] rows) => [.. rows];

        /// <summary>Master data written directly to the store: their own rules are not under test here.</summary>
        public async Task RawAsync(string docType, string name, params (string, object?)[] data)
        {
            var old = await Store.GetAsync("acme", docType, name);
            var values = old?.Data ?? new Dictionary<string, object?>();
            foreach (var (k, v) in data) values[k] = v;
            var uow = new UnitOfWork();
            uow.Upserts.Add((new Document { DocType = docType, Name = name, TenantId = "acme", Owner = "system", ModifiedBy = "system", Created = old?.Created ?? DateTimeOffset.UtcNow, Modified = DateTimeOffset.UtcNow, Version = (old?.Version ?? 0) + 1, SchemaVersion = 1, Data = values }, old?.Version));
            await Store.CommitAsync(uow);
        }

        public Task<Document> Insert(string docType, params (string, object?)[] data) => Docs.InsertAsync(Sys, docType, Row(data));
        public async Task<Document> Act(Document d, string action = "submit") { var now = await Docs.GetAsync(Sys, d.DocType, d.Name); return await Docs.RunActionAsync(Sys, d.DocType, d.Name, action, now.Version, null); }
        public async Task<Document> Submit(string docType, params (string, object?)[] data) => await Act(await Insert(docType, data));
        public Task<Document> Get(Document d) => Docs.GetAsync(Sys, d.DocType, d.Name);

        public async Task<decimal> Balance(string account) => (await Ledger.GetBalancesAsync("acme", null, DateOnly.FromDateTime(DateTime.Now), default)).Where(x => x.Account == account).Sum(x => x.Debit - x.Credit);
        public async Task<(decimal Qty, decimal Value)> Bin(string item, string wh)
        {
            var b = Stock.Bins(await Stock.AllAsync(new Masters(Store, "acme"), null, null, default)).GetValueOrDefault((item, wh));
            return (b?.Qty ?? 0, b?.Value ?? 0);
        }
        /// <summary>Stock value per warehouse account must always equal the ledger.</summary>
        public async Task CheckLedger(string when)
        {
            var bins = Stock.Bins(await Stock.AllAsync(new Masters(Store, "acme"), null, null, default));
            foreach (var (account, whs) in new[] { ("INV", new[] { "MAIN", "SHOP", "TRANSIT", "DAMAGED" }), ("WIP", new[] { "WIP" }) })
                Assert.Equal(bins.Where(kv => whs.Contains(kv.Key.Wh)).Sum(kv => kv.Value.Value), await Balance(account), $"{when}: stock value = ledger {account}");
        }

        public Task Features(params string[] on) => RawAsync("SupplyChainSettings", "SupplyChainSettings",
            [("industry", "Custom"), .. Scm.Features.Select(f => (Scm.Prefix + f, (object?)(f == Scm.Inventory || on.Contains(f)))),
             ("transit_warehouse", "TRANSIT"), ("damaged_warehouse", "DAMAGED"), ("price_variance_account", "PPV"), ("landed_cost_account", "LANDED"), ("overhead_account", "OVERHEAD")]);

        public Task Item(string code, params (string, object?)[] more) => RawAsync("Item", code,
            [("item_code", code), ("item_name", code), ("item_type", "Goods"), ("item_group", "ALL"), ("uom", "PCS"), ("is_active", true), ("is_stock_item", true), ("is_purchase_item", true), ("is_sales_item", true), .. more]);

        public async Task Receive(string item, decimal qty, decimal rate, string wh = "MAIN", params (string, object?)[] more) =>
            await Submit("StockEntry", ("purpose", "Material Receipt"), ("company", "ACME"), ("to_warehouse", wh), ("offset_account", "EQUITY"), ("items", Rows(Row([("item", item), ("qty", qty), ("basic_rate", rate), .. more]))));

        public async Task<Document> Order(string item, decimal qty, decimal rate, string uom = "PCS") =>
            await Submit("SalesOrder", ("company", "ACME"), ("customer", "CUST"), ("currency", "IDR"), ("sales_rep", "EMP"), ("items", Rows(Row(("item", item), ("item_name", item), ("qty", qty), ("uom", uom), ("rate", rate)))));

        public async Task<Document> Purchase(string item, decimal qty, decimal rate, params (string, object?)[] more)
        {
            var po = await Insert("PurchaseOrder", [("company", "ACME"), ("vendor", "VEND"), ("currency", "IDR"), ("items", Rows(Row(("item", item), ("item_name", item), ("qty", qty), ("rate", rate)))), .. more]);
            return await Docs.RunActionAsync(Sys, "PurchaseOrder", po.Name, po.Data.Dec("base_grand_total") <= 10_000_000 ? "Submit & approve" : "Submit for approval", po.Version, null);
        }

        private readonly HashSet<Guid> _handled = [];
        /// <summary>Runs outbox events (batch masters, menus).</summary>
        public async Task Drain()
        {
            var handler = provider.GetServices<IEventHandler>().OfType<ErpEventHandler>().Single();
            var outbox = provider.GetRequiredService<IOutboxStore>();
            for (var i = 0; i < 5; i++)
                foreach (var e in outbox.Snapshot().ToList())
                    if (_handled.Add(e.Id) && handler.CanHandle(e.Type)) await handler.HandleAsync(e, default);
        }

        public async Task<FormActionResult> Click(string actionId, Document d)
        {
            var action = provider.GetServices<IFormAction>().Single(a => a.ActionId == actionId);
            var doc = await Get(d);
            Assert.True(action.IsVisible(Sys, doc), $"{actionId} is visible on {doc.Name}");
            return await action.ExecuteAsync(new FormActionContext { User = Sys, Doc = doc, Docs = Docs, Meta = default!, Services = provider }, default);
        }
        public async Task<Document> ClickMake(string actionId, Document d)
        {
            var r = await Click(actionId, d);
            Assert.True(r.Success, $"{actionId}: {r.Message}");
            var parts = r.RedirectUrl!.Split('/');
            return await Docs.GetAsync(Sys, parts[2], parts[3]);
        }
        public async Task Rejected(Func<Task> act, string part, string why)
        {
            try { await act(); }
            catch (ValidationFailedException ex) { Assert.True(ex.Message.Contains(part) || ex.Errors.Any(e => e.Message.Contains(part)), $"{why}: expected '{part}', got {string.Join("; ", ex.Errors.Select(e => e.Message))}"); return; }
            Assert.True(false, $"{why}: nothing was rejected");
        }
        public ValueTask DisposeAsync() => provider.DisposeAsync();
    }

    private static async Task<ScmWorld> ScmAsync(params string[] features)
    {
        var w = new ScmWorld(BuildErpProvider());
        var year = DateTime.Now.Year;
        await w.RawAsync("Currency", "IDR", ("currency_code", "IDR")); await w.RawAsync("Currency", "USD", ("currency_code", "USD"));
        await w.RawAsync("Company", "ACME", ("company_code", "ACME"), ("company_name", "ACME"), ("base_currency", "IDR"), ("default_receivable_account", "AR"), ("default_payable_account", "AP"), ("default_income_account", "SALES"), ("default_expense_account", "EXP"), ("round_off_account", "EXP"));
        foreach (var y in new[] { year - 1, year })
        {
            await w.RawAsync("FiscalYear", $"FY{y}", ("start_date", $"{y}-01-01"), ("end_date", $"{y}-12-31"), ("status", "Open"));
            await w.RawAsync("AccountingPeriod", $"P{y}", ("period_name", $"P{y}"), ("fiscal_year", $"FY{y}"), ("start_date", $"{y}-01-01"), ("end_date", $"{y}-12-31"), ("status", "Open"));
        }
        foreach (var (code, root, type) in new[] { ("INV", "Asset", "Inventory"), ("WIP", "Asset", "Inventory"), ("AR", "Asset", "Receivable"), ("AP", "Liability", "Payable"), ("GRNI", "Liability", ""), ("LANDED", "Liability", ""), ("EQUITY", "Equity", ""),
                     ("SALES", "Income", ""), ("COGS", "Expense", "Cost of Goods Sold"), ("ADJ", "Expense", ""), ("PPV", "Expense", ""), ("EXP", "Expense", ""), ("OVERHEAD", "Expense", "") })
            await w.RawAsync("Account", code, ("account_code", code), ("account_name", code), ("root_type", root), ("account_type", type == "" ? null : type), ("is_group", false), ("is_active", true));
        await w.RawAsync("StockSettings", "StockSettings", ("default_warehouse", "MAIN"), ("inventory_account", "INV"), ("cogs_account", "COGS"), ("stock_adjustment_account", "ADJ"), ("grni_account", "GRNI"));
        foreach (var (wh, type) in new[] { ("MAIN", "Storage"), ("SHOP", "Storage"), ("TRANSIT", "Transit"), ("DAMAGED", "Damaged goods"), ("WIP", "Work in progress") })
            await w.RawAsync("Warehouse", wh, ("warehouse_name", wh), ("company", "ACME"), ("is_group", false), ("is_active", true), ("warehouse_type", type), ("inventory_account", wh == "WIP" ? "WIP" : null));
        await w.RawAsync("UOM", "PCS", ("uom_code", "PCS"), ("must_be_whole_number", true)); await w.RawAsync("UOM", "BOX", ("uom_code", "BOX")); await w.RawAsync("UOM", "KG", ("uom_code", "KG"));
        await w.RawAsync("ItemGroup", "ALL", ("group_name", "ALL"), ("is_group", false));
        await w.RawAsync("Customer", "CUST", ("customer_name", "Customer One"), ("is_active", true)); await w.RawAsync("Vendor", "VEND", ("vendor_name", "Vendor One"), ("is_active", true));
        await w.RawAsync("Employee", "EMP", ("employee_number", "EMP"), ("full_name", "Emp One"), ("status", "Active"), ("company", "ACME"));
        await w.Item("A"); await w.Features(features);
        return w;
    }

    [Test]
    public async Task Scm_industry_preset_switches_features_menus_and_documents()
    {
        await using var w = await ScmAsync();
        var menus = w.Services.GetRequiredService<INavigationMenuStore>();
        async Task<bool> Shown(string id) => (await menus.ListAsync("acme")).Single(x => x.Id == $"menu_acme_{id}").IsActive;
        Assert.True(!await Shown("work_order") && !await Shown("delivery_note") && await Shown("stock_entry"), "a tenant that chose nothing sees the original menus");
        await w.Rejected(() => w.Insert("DeliveryNote", ("customer", "CUST"), ("company", "ACME")), "switched off", "feature off");

        var s = await w.Docs.GetAsync(w.Sys, "SupplyChainSettings", "SupplyChainSettings");
        s = await w.Docs.UpdateAsync(w.Sys, s.DocType, s.Name, s.Version, ScmWorld.Row(("industry", "Food & Beverage")));
        await w.Drain();
        Assert.True(s.Data.Bool("feature_manufacturing") && s.Data.Bool("feature_batch_tracking") && !s.Data.Bool("feature_serial_tracking"), "food preset");
        Assert.True(await Shown("work_order") && await Shown("batch") && !await Shown("serial_number"), "menus follow");
        Assert.True((await menus.ListModulesAsync("acme")).Single(m => m.Code == "MANUFACTURING").IsActive, "manufacturing module shown");

        s = await w.Docs.UpdateAsync(w.Sys, s.DocType, s.Name, s.Version, ScmWorld.Row(("feature_manufacturing", false)));
        Assert.True(!s.Data.Bool("feature_manufacturing") && s.Data.Bool("feature_batch_tracking"), "one feature can be changed without resetting the preset");
        s = await w.Docs.UpdateAsync(w.Sys, s.DocType, s.Name, s.Version, ScmWorld.Row(("industry", "Professional Services")));
        await w.Drain();
        Assert.True(!await Shown("stock_entry") && !await Shown("work_order"), "services hide stock");
        s = await w.Docs.UpdateAsync(w.Sys, s.DocType, s.Name, s.Version, ScmWorld.Row(("industry", "Custom"), ("feature_picking_packing", true)));
        Assert.True(s.Data.Bool("feature_delivery_notes") && s.Data.Bool("feature_inventory"), "needed features are switched on too");
        Assert.True(Scm.Presets.Values.SelectMany(x => x).All(Scm.Features.Contains) && Scm.Menus.Keys.All(Scm.Features.Contains), "presets and menus name known features");
        var ids = (await menus.ListAsync("acme")).Select(x => x.Id).ToHashSet();
        Assert.Equal("", string.Join(",", Scm.Menus.Values.SelectMany(x => x).Where(x => x is not ("stock_goods_receipt" or "stock_item") && !ids.Contains($"menu_acme_{x}"))), "every feature menu exists");
    }

    [Test]
    public async Task Scm_concurrent_issues_cannot_take_the_same_stock()
    {
        await using var w = await ScmAsync();
        await w.Receive("A", 10, 100);
        var drafts = new List<Document>();
        for (var i = 0; i < 8; i++) drafts.Add(await w.Insert("StockEntry", ("purpose", "Material Issue"), ("company", "ACME"), ("from_warehouse", "MAIN"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "A"), ("qty", 6m))))));
        var results = await Task.WhenAll(drafts.Select(d => Task.Run(async () => { try { await w.Act(d); return true; } catch (ValidationFailedException) { return false; } })));
        Assert.Equal(1, results.Count(x => x), "only one of eight simultaneous issues of 6 fits in 10");
        Assert.Equal(4m, (await w.Bin("A", "MAIN")).Qty, "balance");

        // Deterministic: two plans read the same version, the second commit loses.
        var guard = w.Services.GetRequiredService<Apps.Erp.Accounting.IStockGuard>();
        var before = await guard.ReadAsync("acme", default);
        await w.Receive("A", 1, 100);
        var uow = new UnitOfWork();
        uow.Extensions.Add(new UnitOfWorkExtension(drafts[0], new Apps.Erp.Accounting.StockGuardCheck(before)));
        await Assert.Throws<UnitOfWorkValidationException>(() => w.Store.CommitAsync(uow), "stale version is refused");
        await w.CheckLedger("after issues");
    }

    [Test]
    public async Task Scm_delivery_in_boxes_partial_invoice_and_return()
    {
        await using var w = await ScmAsync(Scm.DeliveryNotes, Scm.Returns);
        await w.Item("A", ("uoms", ScmWorld.Rows(ScmWorld.Row(("uom", "BOX"), ("conversion_factor", 12m)))));
        await w.Receive("A", 5, 1200, more: [("uom", "BOX")]);
        Assert.Equal((60m, 6000m), await w.Bin("A", "MAIN"), "5 boxes = 60 pieces at 100");
        await w.Rejected(() => w.Receive("A", 1, 5, more: [("uom", "KG")]), "no conversion", "unknown unit");

        var so = await w.Order("A", 3, 3000, "BOX");
        Assert.Equal("Not delivered", (await w.Get(so)).Data.Str("delivery_status"), "new order");
        var dn = await w.ClickMake("erp.salesorder.deliver", so);
        Assert.Equal(3m, dn.Data.Rows("items")[0].Dec("qty"), "open quantity in the order's unit");
        dn = await w.Docs.UpdateAsync(w.Sys, dn.DocType, dn.Name, dn.Version, ScmWorld.Row(("items", ScmWorld.Rows(ScmWorld.Row(("so_line", 1L), ("item", "A"), ("qty", 2m), ("uom", "BOX"))))));
        dn = await w.Act(dn);
        Assert.Equal(2400m, await w.Balance("COGS"), "cost posted at delivery");
        Assert.Equal("Partly delivered", (await w.Get(so)).Data.Str("delivery_status"), "2 of 3");
        await w.Rejected(() => w.Insert("DeliveryNote", ("sales_order", so.Name), ("customer", "CUST"), ("company", "ACME"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "A"), ("qty", 2m), ("uom", "BOX"))))), "left to deliver", "over-delivery");

        var inv = await w.ClickMake("erp.deliverynote.make_invoice", dn);
        Assert.Equal(6000m, inv.Data.Dec("total"), "2 boxes at 3,000");
        await w.Rejected(() => w.Docs.UpdateAsync(w.Sys, inv.DocType, inv.Name, inv.Version, ScmWorld.Row(("update_stock", true), ("warehouse", "MAIN"))), "already left", "no second issue");
        inv = await w.Act(inv);
        Assert.Equal(2400m, await w.Balance("COGS"), "invoice posts no cost again");
        var rest = await w.ClickMake("erp.salesorder.make_invoice", so);
        Assert.Equal(1m, rest.Data.Rows("items").Sum(r => r.Dec("qty")), "only the unbilled box");

        var ret = await w.ClickMake("erp.deliverynote.return", dn);
        ret = await w.Docs.UpdateAsync(w.Sys, ret.DocType, ret.Name, ret.Version, ScmWorld.Row(("items", ScmWorld.Rows(ScmWorld.Row(("dn_line", 1L), ("item", "A"), ("qty", 10m), ("condition", "Resalable")), ScmWorld.Row(("dn_line", 1L), ("item", "A"), ("qty", 2m), ("condition", "Damaged"))))));
        ret = await w.Act(ret);
        Assert.Equal(1200m, await w.Balance("COGS"), "12 pieces back at original cost");
        Assert.Equal(2m, (await w.Bin("A", "DAMAGED")).Qty, "damaged goods kept apart");
        var cn = await w.Act(await w.ClickMake("erp.salesreturn.credit_note", ret));
        Assert.Equal(3000m, cn.Data.Dec("total"), "one box credited");
        await w.CheckLedger("after return");
        await Assert.Throws<LinkedDocumentException>(() => w.Act(dn, "cancel"), "a returned delivery cannot be cancelled");
    }

    [Test]
    public async Task Scm_batches_fefo_expiry_serials_and_locations()
    {
        await using var w = await ScmAsync(Scm.DeliveryNotes, Scm.Batches, Scm.Serials, Scm.Locations, Scm.Picking);
        await w.Item("MILK", ("has_batch_no", true)); await w.Item("PHONE", ("has_serial_no", true));
        await w.Insert("StorageLocation", ("location_code", "R1"), ("warehouse", "MAIN")); await w.Insert("StorageLocation", ("location_code", "R2"), ("warehouse", "MAIN"));
        await w.Rejected(() => w.Receive("MILK", 1, 10), "enter the batch number", "batch required");
        await w.Receive("MILK", 5, 10, "MAIN", ("batch_no", "OLD"), ("expiry_date", ScmWorld.Day(-1)));
        await w.Receive("MILK", 5, 10, "MAIN", ("batch_no", "LATE"), ("expiry_date", ScmWorld.Day(90)), ("location", "R2"));
        await w.Receive("MILK", 5, 10, "MAIN", ("batch_no", "SOON"), ("expiry_date", ScmWorld.Day(10)), ("location", "R1"));
        await w.Receive("PHONE", 2, 1000, "MAIN", ("serial_nos", "SN1\nSN2"));
        await w.Drain();
        Assert.Equal(3, (await w.Store.QueryAsync(new StoreQuery("acme", "Batch", RowScope.All, [], null, [], [], 0, 50))).Items.Count, "batch masters created");

        var so = await w.Order("MILK", 7, 20);
        var pick = await w.Insert("PickList", ("sales_order", so.Name), ("company", "ACME"), ("warehouse", "MAIN"));
        Assert.Equal("SOON:5:R1,LATE:2:R2", string.Join(",", pick.Data.Rows("items").Select(r => $"{r.Str("batch_no")}:{r.Dec("qty"):0}:{r.Str("location")}")), "first expired first, expired batch skipped");
        pick = await w.Act(pick);
        var dn = await w.Act(await w.ClickMake("erp.picklist.deliver", pick));
        Assert.Equal(2, dn.Data.Rows("items").Count, "one line per batch");
        await w.Rejected(() => w.Submit("DeliveryNote", ("customer", "CUST"), ("company", "ACME"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "MILK"), ("qty", 1m), ("batch_no", "OLD"))))), "expired", "expired batch");
        await w.Rejected(() => w.Submit("DeliveryNote", ("customer", "CUST"), ("company", "ACME"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "MILK"), ("qty", 4m), ("batch_no", "LATE"))))), "Only 3", "batch quantity");

        await w.Rejected(() => w.Receive("PHONE", 1, 1000, "MAIN", ("serial_nos", "SN1")), "already in stock", "serial twice");
        await w.Submit("DeliveryNote", ("customer", "CUST"), ("company", "ACME"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "PHONE"), ("qty", 1m), ("serial_nos", "SN1")))));
        await w.Rejected(() => w.Submit("DeliveryNote", ("customer", "CUST"), ("company", "ACME"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "PHONE"), ("qty", 1m), ("serial_nos", "SN1"))))), "not in stock", "serial gone");
        var sn = (await w.Store.QueryAsync(new StoreQuery("acme", "SerialNumber", RowScope.All, [new FilterClause("serial_no", "=", "SN1")], null, [], [], 0, 5))).Items.Single();
        Assert.Equal("CUST", (await w.Get(sn)).Data.Str("customer"), "serial number shows its customer");

        var count = await w.Insert("StockReconciliation", ("company", "ACME"), ("warehouse", "MAIN"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "MILK"), ("batch_no", "LATE"), ("counted_qty", 1m)))));
        Assert.Equal(-2m, count.Data.Rows("items")[0].Dec("qty_difference"), "count per batch");
        await w.Act(count);
        await w.CheckLedger("after batch count");

        // One box of 12 taken from two batches: the parts are booked in pieces, because 5 pieces are not a clean number of boxes.
        await w.Item("JUICE", ("has_batch_no", true), ("uoms", ScmWorld.Rows(ScmWorld.Row(("uom", "BOX"), ("conversion_factor", 12m)))));
        await w.Receive("JUICE", 5, 10, "MAIN", ("batch_no", "J1")); await w.Receive("JUICE", 19, 10, "MAIN", ("batch_no", "J2"));
        var box = await w.Order("JUICE", 1, 240, "BOX");
        var split = await w.Act(await w.ClickMake("erp.salesorder.deliver", box));
        Assert.Equal("J1:5:PCS,J2:7:PCS", string.Join(",", split.Data.Rows("items").Select(r => $"{r.Str("batch_no")}:{r.Dec("qty"):0.###}:{r.Str("uom")}")), "split box");
        Assert.Equal(240m, (await w.ClickMake("erp.deliverynote.make_invoice", split)).Data.Dec("total"), "billed as one box");
    }

    [Test]
    public async Task Scm_reservation_transit_and_stock_closing()
    {
        await using var w = await ScmAsync(Scm.DeliveryNotes, Scm.Reservations, Scm.Transit);
        await w.Submit("StockEntry", ("purpose", "Material Receipt"), ("company", "ACME"), ("posting_date", ScmWorld.Day(-5)), ("to_warehouse", "MAIN"), ("offset_account", "EQUITY"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "A"), ("qty", 10m), ("basic_rate", 7m)))));
        var close = await w.Submit("StockClosing", ("closing_date", ScmWorld.Day(-3)));
        Assert.Equal(70m, close.Data.Dec("total_value"), "closed value");
        Assert.Equal((10m, 70m), await w.Bin("A", "MAIN"), "balance starts from the closing");
        await w.Rejected(() => w.Submit("StockEntry", ("purpose", "Material Receipt"), ("company", "ACME"), ("posting_date", ScmWorld.Day(-4)), ("to_warehouse", "SHOP"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "A"), ("qty", 1m), ("basic_rate", 7m))))), "closed up to", "closed date");

        var so1 = await w.Order("A", 8, 20); var so2 = await w.Order("A", 5, 20);
        var res = await w.Act(await w.ClickMake("erp.salesorder.reserve", so1));
        await w.Rejected(async () => await w.Act(await w.ClickMake("erp.salesorder.deliver", so2)), "reserved for other", "reserved stock");
        await w.Act(await w.ClickMake("erp.salesorder.deliver", so1));
        Assert.Equal(0m, (await w.Get(res)).Data.Rows("items")[0].Dec("open_qty"), "delivery releases the reservation");

        var send = await w.Submit("StockEntry", ("purpose", "Transit Dispatch"), ("company", "ACME"), ("from_warehouse", "MAIN"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "A"), ("qty", 2m)))));
        Assert.Equal(2m, (await w.Bin("A", "TRANSIT")).Qty, "goods in transit");
        await w.Rejected(() => w.Insert("StockEntry", ("purpose", "Transit Receipt"), ("company", "ACME"), ("transit_entry", send.Name), ("to_warehouse", "SHOP"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "A"), ("qty", 3m))))), "not yet received", "more than dispatched");
        await w.Submit("StockEntry", ("purpose", "Transit Receipt"), ("company", "ACME"), ("transit_entry", send.Name), ("to_warehouse", "SHOP"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "A"), ("qty", 2m)))));
        Assert.Equal((2m, 14m), await w.Bin("A", "SHOP"), "received at the same value");
        await w.CheckLedger("after transit");
        await Assert.Throws<LinkedDocumentException>(() => w.Act(send, "cancel"), "a received dispatch cannot be cancelled");
    }

    [Test]
    public async Task Scm_purchase_variance_return_landed_cost_and_closure()
    {
        await using var w = await ScmAsync(Scm.Returns, Scm.DeliveryNotes, Scm.LandedCost);
        var po = await w.Purchase("A", 10, 100);
        var gr = await w.Submit("GoodsReceipt", ("purchase_order", po.Name));
        Assert.Equal(-1000m, await w.Balance("GRNI"), "received not billed");
        var bill = await w.Submit("PurchaseInvoice", ("company", "ACME"), ("vendor", "VEND"), ("currency", "IDR"), ("purchase_order", po.Name), ("bill_no", "B1"), ("bill_date", ScmWorld.Day()), ("due_date", ScmWorld.Day()),
            ("items", ScmWorld.Rows(ScmWorld.Row(("item", "A"), ("item_name", "A"), ("qty", 10m), ("rate", 110m)))));
        Assert.Equal(0m, await w.Balance("GRNI"), "cleared although the bill was higher");
        Assert.Equal(100m, await w.Balance("PPV"), "difference is price variance");

        await w.Submit("DeliveryNote", ("customer", "CUST"), ("company", "ACME"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "A"), ("qty", 4m)))));
        var lcv = await w.Submit("LandedCostVoucher", ("company", "ACME"), ("receipts", ScmWorld.Rows(ScmWorld.Row(("goods_receipt", gr.Name)))), ("charges", ScmWorld.Rows(ScmWorld.Row(("description", "Freight"), ("amount", 100m)))));
        Assert.Equal((6m, 660m), await w.Bin("A", "MAIN"), "6 of 10 still in stock carry 60 of the freight");
        Assert.Equal(440m, await w.Balance("COGS"), "400 delivered + 40 freight on goods sold");
        Assert.Equal(-100m, await w.Balance("LANDED"), "clearing account");

        var ret = await w.Submit("PurchaseReturn", ("company", "ACME"), ("goods_receipt", gr.Name), ("items", ScmWorld.Rows(ScmWorld.Row(("gr_line", 1L), ("item", "A"), ("qty", 2m)))));
        Assert.Equal((4m, 440m), await w.Bin("A", "MAIN"), "2 left at average cost 110");
        await w.Act(await w.ClickMake("erp.purchasereturn.debit_note", ret));
        Assert.Equal(0m, await w.Balance("GRNI"), "debit note clears the return");
        Assert.Equal(-(1100m - 220m), await w.Balance("AP"), "supplier is owed what was kept");
        await w.CheckLedger("after supplier return");

        var po2 = await w.Purchase("A", 10, 100);
        await w.Submit("GoodsReceipt", ("purchase_order", po2.Name), ("items", ScmWorld.Rows(ScmWorld.Row(("po_line", 1L), ("received_qty", 4m)))));
        await w.Submit("PurchaseOrderClosure", ("purchase_order", po2.Name), ("reason", "Supplier cannot deliver"));
        Assert.Equal("Closed", (await w.Get(po2)).Data.Str("receipt_status"), "closed short");
        await w.Rejected(() => w.Insert("GoodsReceipt", ("purchase_order", po2.Name)), "is closed", "no receipt after closure");
    }

    [Test]
    public async Task Scm_purchase_order_approval_currency_request_and_blanket()
    {
        await using var w = await ScmAsync(Scm.BlanketOrders);
        await w.RawAsync("CurrencyExchangeRate", "R1", ("from_currency", "USD"), ("to_currency", "IDR"), ("rate_type", "BI Middle Rate"), ("rate_date", ScmWorld.Day(-1)), ("exchange_rate", 16000m));
        var po = await w.Insert("PurchaseOrder", ("company", "ACME"), ("vendor", "VEND"), ("currency", "USD"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "A"), ("item_name", "A"), ("qty", 1m), ("rate", 9000m)))));
        Assert.Equal(144_000_000m, po.Data.Dec("base_grand_total"), "USD 9,000 in rupiah");
        await Assert.Throws<PermissionDeniedException>(() => w.Docs.RunActionAsync(w.Sys, "PurchaseOrder", po.Name, "Submit & approve", po.Version, null), "needs approval");
        po = await w.Docs.RunActionAsync(w.Sys, "PurchaseOrder", po.Name, "Submit for approval", po.Version, null);
        Assert.Equal("Pending Approval", po.WorkflowState, "goes to the approver");

        await w.RawAsync("PurchaseRequest", "PR1", ("company", "ACME"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "A"), ("item_name", "A"), ("qty", 10m), ("uom", "PCS"), ("estimated_rate", 5m)))));
        var pr = (await w.Store.GetAsync("acme", "PurchaseRequest", "PR1"))!;
        pr.WorkflowState = "Approved"; pr.DocStatus = DocStatus.Submitted; pr.Version++;
        var uow = new UnitOfWork(); uow.Upserts.Add((pr, pr.Version - 1)); await w.Store.CommitAsync(uow);
        await w.Purchase("A", 6, 5, ("purchase_request", "PR1"));
        var second = await w.Insert("PurchaseOrder", ("company", "ACME"), ("vendor", "VEND"), ("currency", "IDR"), ("purchase_request", "PR1"));
        Assert.Equal(4m, second.Data.Rows("items")[0].Dec("qty"), "only what is not ordered yet");
        await w.Rejected(() => w.Purchase("A", 5, 5, ("purchase_request", "PR1")), "More than requested", "over-ordering");

        var bpo = await w.Submit("BlanketOrder", ("company", "ACME"), ("vendor", "VEND"), ("currency", "IDR"), ("valid_from", ScmWorld.Day(-1)), ("valid_to", ScmWorld.Day(30)), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "A"), ("qty", 20m), ("rate", 77m)))));
        var call = await w.Purchase("A", 15, 0, ("blanket_order", bpo.Name));
        Assert.Equal(77m, call.Data.Rows("items")[0].Dec("rate"), "agreed rate");
        await w.Rejected(() => w.Purchase("A", 6, 0, ("blanket_order", bpo.Name)), "only 5", "agreed quantity");
    }

    [Test]
    public async Task Scm_quality_inspection_and_supplier_scorecard()
    {
        await using var w = await ScmAsync(Scm.Quality, Scm.Scorecards);
        await w.Insert("QualityTemplate", ("template_name", "Size"), ("parameters", ScmWorld.Rows(ScmWorld.Row(("parameter", "Length"), ("min_value", 9m), ("max_value", 11m)))));
        await w.Item("Q", ("inspect_on_receipt", true), ("quality_template", "Size"));
        var po = await w.Purchase("Q", 10, 100, ("order_date", ScmWorld.Day(-2)), ("delivery_date", ScmWorld.Day()));
        var gr = await w.Insert("GoodsReceipt", ("purchase_order", po.Name), ("items", ScmWorld.Rows(ScmWorld.Row(("po_line", 1L), ("received_qty", 8m), ("rejected_qty", 2m)))));
        await w.Rejected(() => w.Act(gr), "needs a quality inspection", "no inspection yet");
        var qi = await w.Insert("QualityInspection", ("reference_type", "GoodsReceipt"), ("reference_name", gr.Name), ("item", "Q"), ("accepted_qty", 8m), ("rejected_qty", 2m));
        Assert.Equal("Length", qi.Data.Rows("readings")[0].Str("parameter"), "readings from the template");
        await w.Rejected(() => w.Act(qi), "Enter the reading", "reading missing");
        qi = await w.Docs.UpdateAsync(w.Sys, qi.DocType, qi.Name, qi.Version, ScmWorld.Row(("readings", ScmWorld.Rows(ScmWorld.Row(("parameter", "Length"), ("min_value", 9m), ("max_value", 11m), ("reading", 10m))))));
        qi = await w.Act(qi);
        Assert.True(qi.Data.Rows("readings")[0].Bool("passed") && qi.Data.Str("result") == "Partly accepted", "result");
        await w.Act(gr);
        var card = await w.Insert("SupplierScorecard", ("vendor", "VEND"), ("period_from", ScmWorld.Day(-10)), ("period_to", ScmWorld.Day(1)));
        Assert.Equal(80m, card.Data.Dec("quality_percent"), "8 of 10 accepted");
        Assert.Equal(0m, card.Data.Dec("in_full_percent"), "not in full");
        Assert.Equal("At risk", card.Data.Str("standing"), "standing");
    }

    [Test]
    public async Task Scm_manufacturing_cost_batches_and_mrp()
    {
        await using var w = await ScmAsync(Scm.Manufacturing, Scm.Replenishment, Scm.DemandPlanning, Scm.DeliveryNotes, Scm.Batches);
        await w.Item("RAW", ("uom", "KG"), ("preferred_vendor", "VEND"), ("lead_time_days", 5L)); await w.Item("PART"); await w.Item("CAKE", ("has_batch_no", true), ("shelf_life_days", 3L));
        await w.Insert("Workstation", ("workstation_name", "Oven"), ("hourly_rate", 60m));
        await w.Insert("BillOfMaterials", ("item", "PART"), ("qty", 1m), ("company", "ACME"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "RAW"), ("qty", 2m)))));
        var bom = await w.Insert("BillOfMaterials", ("item", "CAKE"), ("qty", 10m), ("company", "ACME"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "RAW"), ("qty", 5m)), ScmWorld.Row(("item", "PART"), ("qty", 10m)))),
            ("operations", ScmWorld.Rows(ScmWorld.Row(("operation", "Bake"), ("workstation", "Oven"), ("minutes", 30m)))));
        await w.Rejected(() => w.Insert("BillOfMaterials", ("item", "RAW"), ("qty", 1m), ("company", "ACME"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "CAKE"), ("qty", 1m))))), "Circular", "cycle");
        await w.Receive("RAW", 100, 10); await w.Receive("PART", 20, 50);

        var wo = await w.Submit("WorkOrder", ("company", "ACME"), ("item", "CAKE"), ("qty", 10m), ("wip_warehouse", "WIP"));
        await w.Act(await w.ClickMake("erp.workorder.issue", wo));
        Assert.Equal(550m, await w.Balance("WIP"), "5 kg and 10 parts in progress");
        await w.CheckLedger("materials issued");
        var half = await w.Insert("ProductionEntry", ("work_order", wo.Name), ("entry_type", "Finish goods"), ("qty", 4m));
        half = await w.Act(half);
        Assert.Equal(4 * 55m + 12m, half.Data.Dec("total_cost"), "materials + 12 minutes of oven");
        Assert.Equal("In progress", (await w.Get(wo)).Data.Str("status"), "status");
        await w.Act(await w.ClickMake("erp.workorder.finish", wo));
        Assert.Equal((10m, 580m), await w.Bin("CAKE", "MAIN"), "finished at material + operation cost");
        Assert.Equal(0m, await w.Balance("WIP"), "nothing left in progress");
        Assert.Equal("Completed", (await w.Get(wo)).Data.Str("status"), "completed");
        await w.Rejected(() => w.Insert("ProductionEntry", ("work_order", wo.Name), ("entry_type", "Finish goods"), ("qty", 1m)), "left to make", "over-production");
        await w.Drain();
        await w.CheckLedger("finished");

        // MRP: 40 cakes ordered, 10 in stock → make 30: 30 parts (10 in stock → make 20) and 15 + 40 kg raw, 95 in stock → nothing to buy; order more.
        await w.Order("CAKE", 40, 100);
        var plan = await w.Insert("ReplenishmentPlan", ("company", "ACME"), ("method", "Requirements (MRP)"), ("requested_by", "EMP"), ("horizon_days", 30L));
        Assert.Equal("CAKE:30:Manufacture,PART:20:Manufacture", string.Join(",", plan.Data.Rows("items").Select(r => $"{r.Str("item")}:{r.Dec("qty"):0}:{r.Str("action")}")), "multi-level requirements");
        await w.Order("CAKE", 40, 100);
        Assert.True((await w.Click("erp.replenishment.calculate", plan)).Success, "recalculated");
        plan = await w.Get(plan);
        Assert.Equal("CAKE:70,PART:60,RAW:60", string.Join(",", plan.Data.Rows("items").Select(r => $"{r.Str("item")}:{r.Dec("qty"):0}")), "35 + 120 kg needed, 95 in stock");
        var made = await w.Click("erp.replenishment.create", plan);
        Assert.True(made.Success, made.Message ?? "");
        Assert.Equal("Documents created", (await w.Get(plan)).Data.Str("status"), "status");
        var again = await w.Insert("ReplenishmentPlan", ("company", "ACME"), ("method", "Requirements (MRP)"), ("requested_by", "EMP"), ("horizon_days", 30L));
        Assert.Equal(0, again.Data.Rows("items").Count, "planning again does not order twice");
    }

    [Test]
    public async Task Scm_reorder_point_job_and_forecast()
    {
        await using var w = await ScmAsync(Scm.Replenishment, Scm.DemandPlanning, Scm.DeliveryNotes);
        await w.Item("A", ("reorder_level", 20m), ("reorder_qty", 50m), ("preferred_vendor", "VEND"), ("order_multiple", 12m));
        await w.Receive("A", 10, 5);
        await w.RawAsync("SupplyChainSettings", "SupplyChainSettings", ("auto_replenish", true), ("replenishment_requester", "EMP"), ("planning_company", "ACME"));
        var job = new ReplenishmentJob();
        var ctx = new ScheduledJobContext { TenantId = "acme", SystemUser = w.Sys, Docs = w.Docs, Services = w.Services, ScheduledTime = DateTimeOffset.Now };
        await job.ExecuteAsync(ctx, default); await job.ExecuteAsync(ctx, default);
        var requests = (await w.Store.QueryAsync(new StoreQuery("acme", "PurchaseRequest", RowScope.All, [], null, [], [], 0, 50))).Items;
        Assert.Equal(1, requests.Count, "one draft request, the second night sees it as incoming");
        Assert.Equal(60m, requests[0].Data.Rows("items")[0].Dec("qty"), "50 rounded up to a multiple of 12");
        Assert.Equal("VEND", requests[0].Data.Str("suggested_vendor"), "preferred supplier");

        var month = new DateOnly(DateTime.Now.Year, DateTime.Now.Month, 1).AddMonths(1);
        await w.Submit("DeliveryNote", ("customer", "CUST"), ("company", "ACME"), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "A"), ("qty", 6m)))));
        var forecast = await w.Insert("DemandForecast", ("title", "Next"), ("start_month", D.Iso(month)), ("history_months", 3L), ("horizon_months", 2L), ("growth_percent", 50m));
        Assert.Equal("3,3", string.Join(",", forecast.Data.Rows("items").Select(r => $"{r.Dec("qty"):0.##}")), "6 in 3 months, +50%");
    }

    [Test]
    public async Task Scm_barcode_packing_shipment_and_rfq_status()
    {
        await using var w = await ScmAsync(Scm.DeliveryNotes, Scm.Picking, Scm.Shipments);
        await w.Item("A", ("barcode", "899123"), ("weight_kg", 0.5m)); await w.Receive("A", 10, 5);
        var form = ScmWorld.Row(("scan_barcode", "899123"), ("items", new List<Dictionary<string, object?>>()));
        await w.Docs.ApplyFieldChangeAsync(w.Sys, "DeliveryNote", form, "scan_barcode"); form["scan_barcode"] = "A"; await w.Docs.ApplyFieldChangeAsync(w.Sys, "DeliveryNote", form, "scan_barcode");
        Assert.Equal(2m, form.Rows("items").Single().Dec("qty"), "two scans, one line");
        var dn = await w.Submit("DeliveryNote", ("customer", "CUST"), ("company", "ACME"), ("items", form["items"]));
        var pack = await w.Submit("PackingSlip", ("delivery_note", dn.Name), ("package_no", 1L), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "A"), ("qty", 1m)))));
        Assert.Equal(0.5m, pack.Data.Dec("net_weight_kg"), "weight from the item");
        await w.Rejected(() => w.Insert("PackingSlip", ("delivery_note", dn.Name), ("package_no", 2L), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "A"), ("qty", 2m))))), "not yet packed", "overpacking");
        await w.Insert("Shipment", ("company", "ACME"), ("deliveries", ScmWorld.Rows(ScmWorld.Row(("delivery_note", dn.Name)))));
        Assert.True((await w.Get(dn)).Data.Str("shipping_status")!.StartsWith("Planned"), "status on the delivery note");
        await w.Rejected(() => w.Insert("Shipment", ("company", "ACME"), ("deliveries", ScmWorld.Rows(ScmWorld.Row(("delivery_note", dn.Name))))), "already on", "one shipment");

        await w.RawAsync("Vendor", "VEND2", ("vendor_name", "Vendor Two"), ("is_active", true));
        var rfq = await w.Submit("RequestForQuotation", ("company", "ACME"), ("vendors", ScmWorld.Rows(ScmWorld.Row(("vendor", "VEND")), ScmWorld.Row(("vendor", "VEND2")))), ("items", ScmWorld.Rows(ScmWorld.Row(("item", "A"), ("item_name", "A"), ("qty", 5m)))));
        Assert.Equal("VEND", (await w.ClickMake("erp.rfq.create_quote", rfq)).Data.Str("vendor"), "first supplier");
        Assert.Equal("VEND2", (await w.ClickMake("erp.rfq.create_quote", rfq)).Data.Str("vendor"), "then the next one");
        Assert.Equal("Quoted,Quoted", string.Join(",", (await w.Get(rfq)).Data.Rows("vendors").Select(r => r.Str("quote_status"))), "status");
        foreach (var report in w.Services.GetServices<IReportProvider>().Where(r => r.Name is "erp-stock-batches" or "erp-order-fulfilment" or "erp-quotation-comparison" or "erp-stock-balance" or "erp-stock-ledger"))
            Assert.True((await report.RunAsync(w.Sys, new Dictionary<string, string?>(), w.Docs, default)).Columns.Count > 0, report.Name);
    }

    [Test]
    public async Task Scm_roles_can_do_their_part_and_no_more()
    {
        await using var w = await ScmAsync(Scm.DeliveryNotes, Scm.Quality, Scm.Manufacturing);
        await w.Receive("A", 10, 5);
        UserContext As(params string[] roles) => new("u-" + roles[0], roles[0], "acme", new HashSet<string>(roles) { ErpRoles.Employee }, new Dictionary<string, string>());
        var so = await w.Order("A", 4, 20);
        var keeper = As(ErpRoles.StockKeeper);
        var dn = await w.Docs.InsertAsync(keeper, "DeliveryNote", ScmWorld.Row(("sales_order", so.Name), ("customer", "CUST"), ("company", "ACME")));
        dn = await w.Docs.RunActionAsync(keeper, "DeliveryNote", dn.Name, "submit", dn.Version, null);
        Assert.Equal(DocStatus.Submitted, dn.DocStatus, "stock keeper delivers");
        await Assert.Throws<PermissionDeniedException>(() => w.Docs.InsertAsync(As(ErpRoles.CrmSales), "DeliveryNote", ScmWorld.Row(("customer", "CUST"), ("company", "ACME"))), "sales does not move stock");
        await Assert.Throws<PermissionDeniedException>(() => w.Docs.InsertAsync(keeper, "QualityInspection", ScmWorld.Row(("item", "A"))), "the keeper does not approve quality");
        await Assert.Throws<PermissionDeniedException>(() => w.Docs.InsertAsync(As(ErpRoles.ManufacturingOperator), "BillOfMaterials", ScmWorld.Row(("item", "A"))), "operators do not change bills");
        var s = await w.Docs.GetAsync(w.Sys, "SupplyChainSettings", "SupplyChainSettings");
        await Assert.Throws<PermissionDeniedException>(() => w.Docs.UpdateAsync(keeper, s.DocType, s.Name, s.Version, ScmWorld.Row(("industry", "Retail"))), "only administrators choose the industry");
    }

    [Test]
    public async Task Scm_off_keeps_invoice_with_stock_working()
    {
        await using var w = await ScmAsync();
        await w.Receive("A", 10, 100);
        var so = await w.Order("A", 4, 250);
        var inv = await w.ClickMake("erp.salesorder.make_invoice", so);
        Assert.True(inv.Data.Bool("update_stock"), "without delivery notes the invoice delivers");
        await w.Act(inv);
        Assert.Equal(400m, await w.Balance("COGS"), "cost of goods sold");
        Assert.Equal("Fully delivered", (await w.Get(so)).Data.Str("delivery_status"), "delivered by the invoice");
        await w.CheckLedger("invoice");
        await w.Act(inv, "cancel");
        Assert.Equal(10m, (await w.Bin("A", "MAIN")).Qty, "cancelled");
        await w.CheckLedger("cancelled");
    }
}
