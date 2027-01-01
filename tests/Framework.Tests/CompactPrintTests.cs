using Framework.Documents;
using Framework.Localization;
using Framework.Metadata;
using Framework.Security;
using Framework.Web;
using Framework.Web.Printing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

/// <summary>Compact print layout of the transaction documents (docs/guides/compact-print.md).</summary>
sealed partial class Tests
{
    private static async Task<(ScmWorld World, PrintService Print)> PrintWorldAsync(bool translated = false)
    {
        var w = await ScmAsync();
        await w.RawAsync("Address", "ADR-1", ("address_title", "Head office"), ("address_line1", "Jl. Sudirman Kav. 21"), ("address_line2", null), ("city", "Jakarta Selatan"), ("province", "DKI Jakarta"), ("postal_code", "12920"), ("country", "Indonesia"));
        foreach (var (type, name) in new[] { ("Customer", "CUST"), ("Vendor", "VEND") })
            await w.RawAsync(type, name, ("primary_address", "ADR-1"), ("phone", "+62 21 555 0123"), ("tax_id", "01.234.567.8-012.000"));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Print:Letterheads:acme:CompanyName"] = "PT Contoh Sejahtera", ["Print:Letterheads:acme:Address"] = "Jl. Raya Industri 8, Cikarang", ["Print:Letterheads:acme:Contact"] = "finance@contoh.example",
        }).Build();
        var s = w.Services;
        return (w, new PrintService(w.Docs, s.GetRequiredService<IMetadataProvider>(), s.GetRequiredService<IPermissionService>(), new ConfigLetterheadProvider(config), TimeProvider.System,
            translations: translated ? new TranslationCatalog(PrintTranslations(), new InMemoryTranslationStore()) : null, config: config));
    }

    private static List<TranslationFile> PrintTranslations()
    {
        var src = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src"));
        return new[] { "Framework.Web/Localization/framework.id", "Apps.Erp/Metadata/print.id", "Apps.Erp/Metadata/print.en" }
            .Select(f => TranslationFile.Parse(File.ReadAllText(Path.Combine(src, f + ".translations.json")), f)).ToList();
    }

    private static List<Dictionary<string, object?>> PrintLines() => ScmWorld.Rows(
        ScmWorld.Row(("item", "A"), ("item_name", "Storage box"), ("description", "Green and blue"), ("qty", 2m), ("uom", "PCS"), ("rate", 125_000m), ("discount_percent", 0m), ("amount", 250_000m),
            ("income_account", "SALES"), ("valuation_rate", 77_777m), ("stock_amount", 155_554m), ("cost_center", null)),
        ScmWorld.Row(("item", null), ("item_name", "Installation"), ("description", "Installation"), ("qty", 1m), ("uom", null), ("rate", 1_500_000m), ("discount_percent", 0m), ("amount", 1_500_000m), ("income_account", "SALES")));

    [Test]
    public async Task Compact_invoice_prints_what_the_customer_needs_and_no_internal_data()
    {
        var (w, print) = await PrintWorldAsync();
        await using var _ = w;
        await w.RawAsync("SalesInvoice", "SI-1", ("company", "ACME"), ("customer", "CUST"), ("posting_date", "2026-12-30"), ("due_date", "2027-01-29"), ("currency", "IDR"), ("exchange_rate", 1m), ("items", PrintLines()),
            ("total", 1_750_000m), ("vat_amount", 192_500m), ("grand_total", 1_942_500m), ("debit_to", "AR"), ("remarks", "Please mention the invoice number."),
            ("payment_schedule", ScmWorld.Rows(ScmWorld.Row(("due_date", "2027-01-29"), ("payment_amount", 1_942_500m)))));
        var m = await print.BuildAsync(w.Sys, "SalesInvoice", "SI-1");
        Assert.True(m.Compact, "compact layout");
        Assert.Equal("Customer One|Jl. Sudirman Kav. 21|Jakarta Selatan DKI Jakarta 12920|Indonesia|Phone: +62 21 555 0123|Tax ID number: 01.234.567.8-012.000", string.Join("|", m.Party), "party");
        Assert.Equal("Posting date,Due date", string.Join(",", m.Info.Select(f => f.Label)), "empty references are left out");
        var t = m.Tables.Single();
        Assert.Equal("Description,Quantity,UOM,Rate,Amount", string.Join(",", t.Columns.Select(c => c.Label)), "no unused discount column, one instalment needs no schedule");
        Assert.Equal("[A] Storage box\nGreen and blue", t.Rows[0][0], "code, name and description together");
        Assert.Equal("Installation", t.Rows[1][0], "a description equal to the name is not repeated");
        var everything = string.Join("\n", t.Rows.SelectMany(r => r).Concat(m.Party).Concat(m.Info.Concat(m.Totals).Concat(m.Sections.SelectMany(s => s.Fields)).Select(f => f.Label + f.Value)));
        Assert.True(!everything.Contains("77.777") && !everything.Contains("155.554") && !everything.Contains("AR") && !everything.Contains("SALES"), "no cost price and no accounts on paper");
        Assert.True(m.Totals[^1] is { Strong: true, Value: "Rp1.942.500" } && m.AmountInWords is not null, "total");
        Assert.Equal("Please mention the invoice number.", m.Sections.Single().Fields.Single().Value, "notes");
    }

    [Test]
    public async Task Compact_print_uses_the_currency_of_the_document()
    {
        var (w, print) = await PrintWorldAsync();
        await using var _ = w;
        await w.RawAsync("PurchaseOrder", "PO-1", ("company", "ACME"), ("vendor", "VEND"), ("order_date", "2026-12-30"), ("currency", "USD"), ("items", PrintLines()), ("total", 1_750m), ("vat_amount", 0m), ("grand_total", 1_750m), ("terms", "<p>First</p><ul><li>One &amp; two</li></ul>"));
        var m = await print.BuildAsync(w.Sys, "PurchaseOrder", "PO-1");
        Assert.True(m.Totals.All(t => t.Value.StartsWith("USD ", StringComparison.Ordinal)) && m.AmountInWords is null, "dollars are not printed as rupiah");
        Assert.Equal(2, m.Totals.Count, "zero VAT is left out");
        Assert.True(m.Totals[^1].Value == "USD 1.750,00" && m.Tables[0].Rows[0][^1] == "250.000,00", "two decimals in every amount");
        Assert.Equal("First\n• One & two", m.Sections.Single().Fields.Single().Value, "terms keep their lines");
    }

    [Test]
    public async Task Compact_request_for_quotation_does_not_name_the_other_suppliers()
    {
        var (w, print) = await PrintWorldAsync();
        await using var _ = w;
        await w.RawAsync("RequestForQuotation", "RFQ-1", ("company", "ACME"), ("rfq_date", "2026-12-30"), ("vendors", ScmWorld.Rows(ScmWorld.Row(("vendor", "VEND"), ("vendor_name", "Vendor One"), ("email", "sales@vendor.example")))), ("items", PrintLines()));
        var m = await print.BuildAsync(w.Sys, "RequestForQuotation", "RFQ-1");
        Assert.True(m.Tables.Single().Title == "Items" && !m.Tables[0].Rows.SelectMany(r => r).Any(c => c.Contains("vendor", StringComparison.OrdinalIgnoreCase)), "items only");
        Assert.Equal("Description,Quantity,UOM", string.Join(",", m.Tables[0].Columns.Select(c => c.Label)), "columns");
    }

    [Test]
    public async Task Print_language_is_indonesian_unless_the_customer_or_the_user_chose_another()
    {
        var (w, print) = await PrintWorldAsync(translated: true);
        await using var _ = w;
        await w.RawAsync("SalesInvoice", "SI-1", ("company", "ACME"), ("customer", "CUST"), ("posting_date", "2026-12-30"), ("due_date", "2027-05-29"), ("currency", "IDR"), ("items", PrintLines()),
            ("total", 1_750_000m), ("vat_amount", 192_500m), ("grand_total", 1_942_500m), ("remarks", "Text of the user"));
        var m = await print.BuildAsync(w.Sys, "SalesInvoice", "SI-1");
        Assert.Equal("id|Faktur|Tanggal=30 Des 2026,Jatuh tempo=29 Mei 2027", $"{m.Language}|{m.Title}|{string.Join(",", m.Info.Select(f => f.Label + "=" + f.Value))}", "Indonesian by default");
        Assert.Equal("Keterangan,Kuantitas,Satuan,Harga satuan,Jumlah", string.Join(",", m.Tables[0].Columns.Select(c => c.Label)), "columns");
        Assert.True(m.Totals[^1].Value == "Rp1.942.500" && m.AmountInWords is not null && m.Text("Page") == "Halaman", "total and fixed texts");

        await w.RawAsync("Customer", "CUST", ("print_language", "English"));
        m = await print.BuildAsync(w.Sys, "SalesInvoice", "SI-1");
        Assert.Equal("en|Invoice|Posting date=30 Dec 2026,Due date=29 May 2027", $"{m.Language}|{m.Title}|{string.Join(",", m.Info.Select(f => f.Label + "=" + f.Value))}", "language of the customer");
        Assert.True(m.Totals[^1].Value == "Rp1,942,500" && m.Totals[1].Label == "VAT" && m.AmountInWords is null, "English numbers, no Indonesian words");
        Assert.Equal("Text of the user", m.Sections.Single().Fields.Single().Value, "typed text is never translated");

        Assert.Equal("Faktur", (await print.BuildAsync(w.Sys, "SalesInvoice", "SI-1", null, "id")).Title, "choice on the print page wins");
    }

    /// <summary>Every text a compact format prints has an Indonesian translation, so no document comes out half English.</summary>
    [Test]
    public async Task Compact_formats_have_an_indonesian_text_for_every_label()
    {
        var (w, _) = await PrintWorldAsync();
        await using var __ = w;
        var known = PrintTranslations().Where(f => f.Language == "id").SelectMany(f => f.Translations.Keys).ToHashSet();
        var meta = w.Services.GetRequiredService<IMetadataProvider>().Current;
        var missing = new SortedSet<string>();
        void Need(string? text) { if (!string.IsNullOrEmpty(text) && !known.Contains("print:" + text) && !known.Contains(text)) missing.Add(text); }
        void Field(CompiledField f) { Need(f.Label); if (f.Def.Type == "Select") foreach (var o in f.Def.Options ?? []) Need(o); }
        foreach (var d in meta.DocTypes.Values.Where(d => d.Def.PrintFormat is { Compact: true }))
        {
            var pf = d.Def.PrintFormat!;
            Need(pf.Title); Need(pf.FooterNote); pf.SignLines.ForEach(Need);
            foreach (var n in pf.InfoFields.Concat(pf.TotalFields)) Field(d.ByName[n]);
            foreach (var s in pf.Sections ?? []) Need(s.Title);
            foreach (var (table, columns) in pf.TableColumns ?? [])
            {
                Need(d.ByName[table].Label);
                foreach (var c in columns) Field(meta.Get(d.ByName[table].Def.ChildDocType!).ByName[c]);
            }
        }
        Assert.Equal("", string.Join(", ", missing), "texts without an Indonesian translation");
    }

    [Test]
    public async Task Amounts_on_screen_use_the_currency_of_their_document()
    {
        var (w, _) = await PrintWorldAsync();
        await using var __ = w;
        var meta = w.Services.GetRequiredService<IMetadataProvider>().Current;
        var invoice = meta.Get("SalesInvoice").ByName;
        var line = meta.Get("SalesInvoiceItem").ByName;
        var usd = new Dictionary<string, object?> { ["currency"] = "USD" };
        Assert.Equal("USD 1.750,5", Fmt.Value(invoice["grand_total"], 1750.5m, usd), "document");
        Assert.Equal("Rp1.750", Fmt.Value(invoice["grand_total"], 1750m, new Dictionary<string, object?> { ["currency"] = "IDR" }), "rupiah");
        Assert.Equal("USD 12,5", Fmt.Value(line["rate"], 12.5m, new Dictionary<string, object?>(), usd), "line uses its document");
        Assert.Equal("Rp27.000", Fmt.Value(invoice["base_grand_total"], 27000m, usd), "amount in the currency of the books");
        Assert.Equal("1.750", Fmt.Value(invoice["grand_total"], 1750m), "currency unknown: no wrong symbol");
        foreach (var (typed, value) in new[] { ("1.234.567", "1234567"), ("12.500", "12500"), ("12,5", "12.5"), ("12.50", "12.50"), ("1.234,50", "1234.50"), ("1,234.50", "1234.50"), ("Rp 1.000", "1000") })
            Assert.Equal(value, Fmt.CleanAmount(typed), typed);
    }
}
