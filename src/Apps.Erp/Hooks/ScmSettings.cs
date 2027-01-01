using Framework.Documents;
using Framework.Hooks;
using Framework.Navigation;
using Framework.Persistence;

namespace Apps.Erp.Hooks;

public sealed class SupplyChainSettings { }
public sealed class StorageLocation { }
public sealed class QualityTemplate { }
public sealed class ImportDeclaration { }

/// <summary>
/// Supply chain features per tenant (Supply Chain Settings). A tenant without settings keeps the original behaviour:
/// only basic inventory is on. Choosing an industry switches on its preset; every feature can still be changed.
/// </summary>
public static class Scm
{
    public const string DocType = "SupplyChainSettings", Prefix = "feature_";

    public const string Inventory = "inventory", DeliveryNotes = "delivery_notes", Returns = "returns", LandedCost = "landed_cost",
        Reservations = "reservations", Replenishment = "replenishment", DemandPlanning = "demand_planning", Batches = "batch_tracking",
        Serials = "serial_tracking", Locations = "storage_locations", Picking = "picking_packing", Shipments = "shipments",
        Quality = "quality_inspection", Transit = "transit_transfers", BlanketOrders = "blanket_orders", Scorecards = "supplier_scorecards",
        ImportDocuments = "import_documents", Manufacturing = "manufacturing";

    public static readonly IReadOnlyList<string> Features =
    [
        Inventory, DeliveryNotes, Returns, LandedCost, Reservations, Replenishment, DemandPlanning, Batches, Serials, Locations,
        Picking, Shipments, Quality, Transit, BlanketOrders, Scorecards, ImportDocuments, Manufacturing,
    ];

    /// <summary>Features switched on when an industry is chosen. "Custom" is absent: it changes nothing.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Presets = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["Trading & Distribution"] = [Inventory, DeliveryNotes, Returns, LandedCost, Reservations, Replenishment, Locations, Picking, Shipments, Transit, BlanketOrders, Scorecards, ImportDocuments],
        ["Retail"] = [Inventory, DeliveryNotes, Returns, Replenishment, DemandPlanning, Transit, BlanketOrders, Scorecards],
        ["Manufacturing"] = [Inventory, DeliveryNotes, Returns, LandedCost, Reservations, Replenishment, DemandPlanning, Batches, Quality, Transit, BlanketOrders, Scorecards, Manufacturing],
        ["Food & Beverage"] = [Inventory, DeliveryNotes, Returns, Replenishment, DemandPlanning, Batches, Picking, Quality, Transit, Scorecards, Manufacturing],
        ["Pharmaceutical & Healthcare"] = [Inventory, DeliveryNotes, Returns, LandedCost, Reservations, Replenishment, Batches, Serials, Locations, Picking, Shipments, Quality, Transit, Scorecards, ImportDocuments],
        ["Electronics & Equipment"] = [Inventory, DeliveryNotes, Returns, LandedCost, Reservations, Replenishment, Serials, Locations, Picking, Shipments, Quality, Transit, Scorecards, ImportDocuments],
        ["Construction & Projects"] = [Inventory, DeliveryNotes, Returns, Transit, BlanketOrders, Scorecards],
        ["Professional Services"] = [],
    };

    /// <summary>Documents that belong to a feature: creating one while the feature is off is refused.</summary>
    public static readonly IReadOnlyDictionary<string, string> DocTypeFeature = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["DeliveryNote"] = DeliveryNotes, ["SalesReturn"] = Returns, ["PurchaseReturn"] = Returns, ["LandedCostVoucher"] = LandedCost,
        ["StockReservation"] = Reservations, ["ReplenishmentPlan"] = Replenishment, ["DemandForecast"] = DemandPlanning,
        ["StorageLocation"] = Locations, ["PickList"] = Picking, ["PackingSlip"] = Picking, ["Shipment"] = Shipments,
        ["QualityInspection"] = Quality, ["QualityTemplate"] = Quality, ["BlanketOrder"] = BlanketOrders, ["SupplierScorecard"] = Scorecards,
        ["ImportDeclaration"] = ImportDocuments, ["BillOfMaterials"] = Manufacturing, ["Routing"] = Manufacturing,
        ["Workstation"] = Manufacturing, ["WorkOrder"] = Manufacturing, ["ProductionEntry"] = Manufacturing, ["JobCard"] = Manufacturing,
    };

    /// <summary>Menus that follow a feature (id suffix after menu_{tenant}_).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Menus = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [Inventory] = ["stock_entry", "stock_reconciliation", "stock_goods_receipt", "warehouse", "stock_item", "stock_closing"],
        [DeliveryNotes] = ["delivery_note"], [Returns] = ["sales_return", "purchase_return"], [LandedCost] = ["landed_cost_voucher"],
        [Reservations] = ["stock_reservation"], [Replenishment] = ["replenishment_plan"], [DemandPlanning] = ["demand_forecast"],
        [Batches] = ["batch"], [Serials] = ["serial_number"], [Locations] = ["storage_location"], [Picking] = ["pick_list", "packing_slip"],
        [Shipments] = ["shipment"], [Quality] = ["quality_inspection", "quality_template"], [BlanketOrders] = ["blanket_order"],
        [Scorecards] = ["supplier_scorecard"], [ImportDocuments] = ["import_declaration"],
        [Manufacturing] = ["work_order", "production_entry", "job_card", "bill_of_materials", "routing", "workstation"],
    };

    internal static async Task<IDictionary<string, object?>> SettingsAsync(Masters m, CancellationToken ct) => await m.SingleAsync(DocType, ct);

    internal static bool On(IDictionary<string, object?> settings, string feature) =>
        settings.TryGetValue(Prefix + feature, out var v) && v is bool b ? b : feature == Inventory;

    internal static async Task<bool> OnAsync(Masters m, string feature, CancellationToken ct) => On(await SettingsAsync(m, ct), feature);

    internal static async Task RequireAsync(Masters m, string feature, CancellationToken ct)
    {
        if (!await OnAsync(m, feature, ct))
            throw Errors.One("name", $"The '{Label(feature)}' feature is switched off for this company. Switch it on in Supply Chain Settings");
    }

    public static string Label(string feature) => char.ToUpperInvariant(feature[0]) + feature[1..].Replace('_', ' ');

    /// <summary>Writes an industry's preset into the settings. False when the industry has no preset (Custom).</summary>
    public static bool ApplyPreset(IDictionary<string, object?> d, string? industry)
    {
        if (industry is null || !Presets.TryGetValue(industry, out var on)) return false;
        foreach (var f in Features) d[Prefix + f] = on.Contains(f);
        return true;
    }

    /// <summary>Shows the menus of the features that are on and hides the others. Idempotent.</summary>
    internal static async Task SyncNavigationAsync(INavigationMenuStore menus, Masters m, CancellationToken ct)
    {
        var tenant = m.Tenant;
        var s = await SettingsAsync(m, ct);
        var wanted = Menus.SelectMany(kv => kv.Value.Select(id => (Id: $"menu_{tenant}_{id}", On: On(s, kv.Key)))).ToDictionary(x => x.Id, x => x.On, StringComparer.Ordinal);
        foreach (var item in await menus.ListAsync(tenant, false, ct))
            if (wanted.TryGetValue(item.Id, out var on) && item.IsActive != on) { item.IsActive = on; await menus.SaveAsync(item, ct); }
        foreach (var module in await menus.ListModulesAsync(tenant, false, ct))
            if (module.Id == ErpNavigation.ModuleManufacturingId(tenant) && module.IsActive != On(s, Manufacturing))
            {
                module.IsActive = On(s, Manufacturing);
                await menus.SaveModuleAsync(module, ct);
            }
    }
}

/// <summary>
/// Industry preset: applied live when the user picks an industry, and on save when the industry changed but no feature
/// was changed with it (API, import). Features that other features need are switched on; menus follow after saving.
/// </summary>
public sealed class SupplyChainSettingsHook(IDocumentStore store) : IOnFieldChange<SupplyChainSettings>, IBeforeValidate<SupplyChainSettings>, IAfterSave<SupplyChainSettings>
{
    public Task OnFieldChangeAsync(HookContext c, string fieldName, CancellationToken ct)
    {
        if (fieldName == "industry") Scm.ApplyPreset(c.Doc.Data, c.Doc.Data.Str("industry"));
        return Task.CompletedTask;
    }

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        var stored = (await store.GetAsync(c.Doc.TenantId, Scm.DocType, Scm.DocType, ct))?.Data;
        var before = stored ?? new Dictionary<string, object?>();
        var industryChanged = d.Str("industry") != before.Str("industry");
        var featuresChanged = Scm.Features.Any(f => Scm.On(d, f) != Scm.On(before, f));
        if (industryChanged && !featuresChanged) Scm.ApplyPreset(d, d.Str("industry"));

        void Needs(string feature, string needed, string why)
        {
            if (!Scm.On(d, feature) || Scm.On(d, needed)) return;
            d[Scm.Prefix + needed] = true;
            c.Messages.Add($"'{Scm.Label(needed)}' was switched on because '{Scm.Label(feature)}' {why}");
        }
        Needs(Scm.Picking, Scm.DeliveryNotes, "ends in a delivery note");
        Needs(Scm.Shipments, Scm.DeliveryNotes, "groups delivery notes");
        Needs(Scm.Returns, Scm.DeliveryNotes, "refers to delivery notes");
        Needs(Scm.Reservations, Scm.DeliveryNotes, "is released by delivery notes");
        Needs(Scm.DemandPlanning, Scm.Replenishment, "feeds the replenishment plan");
        foreach (var f in Scm.Features.Where(f => f is not (Scm.Inventory or Scm.BlanketOrders or Scm.Scorecards or Scm.ImportDocuments)))
            Needs(f, Scm.Inventory, "works with stock");
        if (d.Bool("auto_replenish") && Scm.On(d, Scm.Replenishment) && (d.Str("replenishment_requester") is null || d.Str("planning_company") is null))
            throw Errors.One("replenishment_requester", "Choose the company and the employee who requests before running replenishment every day");
    }

    public Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        ErpEvents.Emit(c, ErpEvents.ScmNavigation, new());
        return Task.CompletedTask;
    }
}

/// <summary>Refuses new documents of a feature that is switched off for the tenant. Existing documents stay readable.</summary>
[HookOrder(1)]
public sealed class ScmFeatureGateHook<TDoc>(IDocumentStore store) : IBeforeValidate<TDoc>
{
    public Task BeforeValidateAsync(HookContext c, CancellationToken ct) =>
        c.Previous is null && Scm.DocTypeFeature.TryGetValue(typeof(TDoc).Name, out var feature)
            ? Scm.RequireAsync(new Masters(store, c.Doc.TenantId), feature, ct) : Task.CompletedTask;
}
