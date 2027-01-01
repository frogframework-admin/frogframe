using Apps.Erp.Hooks;
using Framework.Imports;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Reports;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

/// <summary>Import of the downloaded rate files (docs/examples/exchange-rates) into Currency Exchange Rate.</summary>
sealed partial class Tests
{
    private static byte[] RateFileBytes(string name) => File.ReadAllBytes(Path.Combine(FindRepoRoot(), "docs", "examples", "exchange-rates", name));
    private static RateFile KmkFile() => RateFileReader.Read(RateFileBytes("kurs-pajak-20261230-20270105.xlsx"), "kurs-pajak.xlsx");
    private static RateFile BiFile() => RateFileReader.Read(RateFileBytes("Kurs_Transaksi_bi.xlsx"), "Kurs_Transaksi_bi.xlsx");
    private static ExchangeRateImport RateImporter(ScmWorld w) => new(w.Docs, w.Store, w.Services.GetRequiredService<IPermissionService>(), w.Services.GetRequiredService<IMetadataProvider>(), new RateClock());
    private sealed class RateClock : TimeProvider { public override DateTimeOffset GetUtcNow() => new(2026, 12, 30, 5, 0, 0, TimeSpan.Zero); }

    [Test]
    public async Task Rate_files_are_read_as_downloaded()
    {
        await Task.CompletedTask;
        var kmk = KmkFile();
        Assert.Equal("Tax Rate (KMK)|KMK Nomor 62/MK/EF.2/2026|2026-12-30|2027-01-05|25", $"{kmk.RateType}|{kmk.Reference}|{kmk.Start:yyyy-MM-dd}|{kmk.End:yyyy-MM-dd}|{kmk.Rows.Count}", "decree");
        decimal Rate(RateFile f, string c) => f.Rows.Single(r => r.Currency == c).Rate;
        Assert.True(Rate(kmk, "USD") == 18436m && Rate(kmk, "AUD") == 11994.83m && Rate(kmk, "KRW") == 13.79m, "tax rates");
        Assert.Equal(113.9431m, Rate(kmk, "JPY"), "yen is quoted per 100");

        var bi = BiFile();
        Assert.True(bi.RateType == "BI Middle Rate" && bi.Start is null && bi.Rows.Count == 26, "the bank file has no date");
        Assert.True(Rate(bi, "USD") == 18487m && Rate(bi, "VND") == 0.715m, "middle of sell and buy");
        Assert.Equal(113.64035m, Rate(bi, "JPY"), "yen per 100");

        byte[] Sheet(params object?[][] rows) => XlsxWriter.Build([new XlsxSheet { Name = "S", Headers = ["Kode", "Nilai"], Rows = [.. rows] }]);
        void Refused(byte[] file, string part) { try { RateFileReader.Read(file, "x.xlsx"); } catch (TemplateException ex) { Assert.True(ex.Message.Contains(part), ex.Message); return; } Assert.True(false, "accepted: " + part); }
        Refused(Sheet(["USD", 1m]), "period");
        Refused(XlsxWriter.Build([new XlsxSheet { Name = "S", Headers = ["Item", "Price"], Rows = [["A", 1m]] }]), "not a rate file");
        Refused(XlsxWriter.Build([new XlsxSheet { Name = "S", Headers = ["Mata Uang", "Nilai", "Kurs Jual", "Kurs Beli"], Rows = [["USD", "1,00", "n/a", "18.000,00"]] }]), "USD cannot be read");
    }

    [Test]
    public async Task Rate_import_saves_known_currencies_once_and_feeds_tax_invoices()
    {
        await using var w = await TaxWorldAsync();
        await w.RawAsync("Currency", "JPY", ("currency_code", "JPY"), ("is_active", true)); await w.RawAsync("Currency", "EUR", ("currency_code", "EUR"), ("is_active", false));
        var import = RateImporter(w);
        var plan = await import.PlanAsync(w.Sys, KmkFile(), null);
        Assert.True(plan.ToSave == 2 && plan.Lines.Single(l => l.Row.Currency == "EUR").Status == RateImportStatus.NoCurrency, "USD and JPY only; inactive currencies are skipped");
        Assert.Equal(0, (await new Masters(w.Store, "acme").QueryAsync("CurrencyExchangeRate", [], default)).Count, "a preview saves nothing");
        var saved = await import.SaveAsync(w.Sys, plan);
        Assert.True(saved is { Created: 2, Updated: 0, Errors.Count: 0 }, string.Join("; ", saved.Errors));
        var m = new Masters(w.Store, "acme");
        Assert.True(await Rates.TaxRateAsync(m, "USD", "IDR", new(2027, 1, 5), default) == 18436m && await Rates.TaxRateAsync(m, "USD", "IDR", new(2027, 1, 6), default) is null, "in force for the period of the decree");
        Assert.Equal(0, (await import.PlanAsync(w.Sys, KmkFile(), null)).ToSave, "the same file again changes nothing");

        // Bank Indonesia: the date comes from the user, an existing rate is replaced, a large change is pointed out.
        await w.Rejected(() => import.PlanAsync(w.Sys, BiFile(), null), "Choose the date", "no date");
        await w.Rejected(() => import.PlanAsync(w.Sys, BiFile(), new(2027, 3, 1)), "future", "future date");
        await w.Insert("CurrencyExchangeRate", ("rate_date", "2026-12-30"), ("rate_type", "BI Middle Rate"), ("from_currency", "USD"), ("to_currency", "IDR"), ("exchange_rate", 18000m));
        await w.Insert("CurrencyExchangeRate", ("rate_date", "2026-12-29"), ("rate_type", "BI Middle Rate"), ("from_currency", "JPY"), ("to_currency", "IDR"), ("exchange_rate", 11300m));
        var bi = await import.PlanAsync(w.Sys, BiFile(), new(2026, 12, 30));
        Assert.True(bi.Lines.Single(l => l.Row.Currency == "USD") is { Status: RateImportStatus.Changed, Existing: 18000m, Warning: null }, "replaces");
        Assert.True(bi.Lines.Single(l => l.Row.Currency == "JPY").Warning!.StartsWith("Very different"), "yen entered per 100 before");
        Assert.True(await import.SaveAsync(w.Sys, bi) is { Created: 1, Updated: 1, Errors.Count: 0 }, "saved");
        var usd = (await new Masters(w.Store, "acme").QueryAsync("CurrencyExchangeRate", [new("rate_type", "=", "BI Middle Rate"), new("from_currency", "=", "USD")], default)).Single();
        Assert.Equal("18487|Kurs Transaksi BI: 18.579,44 / 18.394,56", $"{usd.Data.Dec("exchange_rate"):0.####}|{usd.Data.Str("reference")}", "rate and source");

        // A rate typed later in the same period would win over the decree.
        await w.Insert("CurrencyExchangeRate", ("rate_date", "2026-12-31"), ("rate_type", Rates.TaxType), ("from_currency", "USD"), ("to_currency", "IDR"), ("exchange_rate", 18000m));
        Assert.True((await import.PlanAsync(w.Sys, KmkFile(), null)).Lines.Single(l => l.Row.Currency == "USD").Warning!.Contains("2026-12-31"), "other rate in the period");

        var reader = new UserContext("u", "Tax", "acme", new HashSet<string> { Apps.Erp.ErpRoles.FinanceTax }, new Dictionary<string, string>());
        try { await import.PlanAsync(reader, KmkFile(), null); Assert.True(false, "read-only role may not import"); } catch (PermissionDeniedException) { }
    }
}
