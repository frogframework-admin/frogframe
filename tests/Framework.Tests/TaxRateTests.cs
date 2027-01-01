using Apps.Erp.Hooks;
using Apps.Erp.Reports;
using Framework.Documents;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;
using Apps.Erp;

/// <summary>Tax documents of foreign-currency invoices are in rupiah, at the tax rate (docs/guides/foreign-currency-tax.md).</summary>
sealed partial class Tests
{
    private static async Task<ScmWorld> TaxWorldAsync()
    {
        var w = await ScmAsync();
        foreach (var (code, root, type) in new[] { ("VATOUT", "Liability", "Tax"), ("VATIN", "Asset", "Tax"), ("WHT", "Liability", "Tax") })
            await w.RawAsync("Account", code, ("account_code", code), ("account_name", code), ("root_type", root), ("account_type", type), ("is_group", false), ("is_active", true));
        await w.RawAsync("TaxCode", "OUT11", ("tax_code", "OUT11"), ("tax_name", "Output"), ("tax_type", "Output VAT"), ("rate", 11m), ("account", "VATOUT"), ("dpp_factor", 1m), ("is_withholding", false), ("is_active", true));
        await w.RawAsync("TaxCode", "IN11", ("tax_code", "IN11"), ("tax_name", "Input"), ("tax_type", "Input VAT"), ("rate", 11m), ("account", "VATIN"), ("dpp_factor", 1m), ("is_withholding", false), ("is_active", true));
        await w.RawAsync("TaxCode", "PPH23", ("tax_code", "PPH23"), ("tax_name", "PPh 23"), ("tax_type", "PPh 23"), ("rate", 2m), ("account", "WHT"), ("is_withholding", true), ("is_active", true));
        return w;
    }

    private static (string, object?)[] TaxedInvoice(string party, string vat, string account, string currency, decimal rate, params (string, object?)[] more)
    {
        var line = ScmWorld.Row(("item_name", "Consulting"), ("qty", 1m), ("rate", 1000m), (account == "SALES" ? "income_account" : "expense_account", account));
        if (party == "VEND") line["is_wht_applicable"] = true;
        return [("company", "ACME"), (party == "CUST" ? "customer" : "vendor", party), ("posting_date", ScmWorld.Day(0)), ("due_date", ScmWorld.Day(0)), ("currency", currency), ("exchange_rate", rate), ("vat_code", vat),
         ("items", ScmWorld.Rows(line)), .. more];
    }

    private static Task RateAsync(ScmWorld w, string name, string type, int day, decimal rate, int? until = null) =>
        w.RawAsync("CurrencyExchangeRate", name, ("from_currency", "USD"), ("to_currency", "IDR"), ("rate_type", type), ("rate_date", ScmWorld.Day(day)), ("exchange_rate", rate), ("valid_until", type == Rates.TaxType ? ScmWorld.Day(until ?? day + 6) : null));

    private static async Task<Document> TaxDocAsync(ScmWorld w, string type, Document source)
    {
        await w.Drain();
        return (await new Masters(w.Store, "acme").QueryAsync(type, [new("reference_name", "=", source.Name)], default)).Single();
    }

    private sealed class TaxUsers(UserContext user) : IUserDirectory
    {
        public Task<UserContext?> FindAsync(string userId, CancellationToken ct = default) => Task.FromResult(userId == user.Id ? user : null);
        public Task<IReadOnlyList<UserContext>> ListAsync(string tenantId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<UserContext>>([user]);
    }

    [Test]
    public async Task Tax_invoice_of_a_dollar_invoice_uses_the_kmk_rate()
    {
        await using var w = await TaxWorldAsync();
        await RateAsync(w, "K0", "Tax Rate (KMK)", -8, 15000m); await RateAsync(w, "K1", "Tax Rate (KMK)", -3, 16250.5m); await RateAsync(w, "B1", "BI Middle Rate", -1, 16100m);
        var inv = await w.Submit("SalesInvoice", TaxedInvoice("CUST", "OUT11", "SALES", "USD", 16000m));
        var tax = await TaxDocAsync(w, "TaxInvoice", inv);
        Assert.Equal("USD|16250.5|Tax Rate (KMK)", FormattableString.Invariant($"{tax.Data.Str("source_currency")}|{tax.Data.Dec("tax_exchange_rate"):0.##}|{tax.Data.Str("tax_rate_source")}"), "rate");
        Assert.True(tax.Data.Dec("tax_base") == 16_250_500m && tax.Data.Dec("vat_amount") == 1_787_555m, "tax base and VAT in rupiah");

        // The user types another rate, saves again, then goes back to the published one.
        tax = await w.Docs.UpdateAsync(w.Sys, "TaxInvoice", tax.Name, tax.Version, ScmWorld.Row(("tax_exchange_rate", 16300m)));
        tax = await w.Docs.UpdateAsync(w.Sys, "TaxInvoice", tax.Name, tax.Version, ScmWorld.Row(("tax_invoice_no", "0400002600000001")));
        Assert.True(tax.Data.Str("tax_rate_source") == "Manual" && tax.Data.Dec("vat_amount") == 1_793_000m, "a typed rate stays");
        tax = await w.Docs.UpdateAsync(w.Sys, "TaxInvoice", tax.Name, tax.Version, ScmWorld.Row(("tax_rate_source", "Tax Rate (KMK)")));
        Assert.Equal(1_787_555m, tax.Data.Dec("vat_amount"), "back to KMK");
        tax = await w.Docs.UpdateAsync(w.Sys, "TaxInvoice", tax.Name, tax.Version, ScmWorld.Row(("tax_rate_date", ScmWorld.Day(-4))));
        Assert.Equal(15000m, tax.Data.Dec("tax_exchange_rate"), "rate of the chosen day");
        await w.Act(tax);

        // A later return keeps the rate of the original tax invoice.
        var note = await w.Submit("SalesCreditNote", TaxedInvoice("CUST", "OUT11", "SALES", "USD", 16000m, ("return_against", inv.Name), ("reason", "Price correction")));
        var back = await TaxDocAsync(w, "TaxInvoice", note);
        Assert.True(back.Data.Str("tax_rate_source") == "Original tax invoice" && back.Data.Dec("tax_exchange_rate") == 15000m, "return at the original rate");

        var report = await new VatRegisterReport(TimeProvider.System).RunAsync(w.Sys, new Dictionary<string, string?>(), w.Docs, default);
        Assert.True(report.Columns.Any(c => c.Key == "source_currency") && report.Columns.Any(c => c.Key == "tax_exchange_rate")
            && report.Columns.Any(c => c.Key == "tax_rate_source"), "VAT register shows the invoice currency and tax rate");
        Assert.True(Equals(report.Rows[0]["source_currency"], "USD") && Equals(report.Rows[0]["tax_rate_source"], Rates.TaxType), "rate details are on the tax invoice row");
        Assert.Equal(0m, (decimal)report.Rows[^1]["vat_amount"]!, "invoice and full return cancel out in the register");
    }

    [Test]
    public async Task Tax_invoice_without_a_current_kmk_rate_cannot_be_submitted()
    {
        await using var w = await TaxWorldAsync();
        await RateAsync(w, "K0", "Tax Rate (KMK)", -7, 15000m);
        var tax = await TaxDocAsync(w, "TaxInvoice", await w.Submit("SalesInvoice", TaxedInvoice("CUST", "OUT11", "SALES", "USD", 16000m)));
        Assert.True(tax.Data.Str("tax_rate_source") == "Invoice rate" && tax.Data.Dec("tax_base") == 16_000_000m, "never the bare dollar amount");
        await w.Rejected(() => w.Act(tax), "No Tax Rate (KMK) exchange rate", "last week's rate is not used");
        await RateAsync(w, "K1", "Tax Rate (KMK)", 0, 16250m);
        Assert.Equal(16_250_000m, (await w.Act(tax)).Data.Dec("tax_base"), "submitting picks up the new rate");
    }

    [Test]
    public async Task Rupiah_tax_documents_are_unchanged_and_withholding_is_in_rupiah()
    {
        await using var w = await TaxWorldAsync();
        var tax = await TaxDocAsync(w, "TaxInvoice", await w.Submit("SalesInvoice", TaxedInvoice("CUST", "OUT11", "SALES", "IDR", 1m)));
        Assert.True(tax.Data.Dec("tax_base") == 1000m && tax.Data.Dec("vat_amount") == 110m && tax.Data.Str("tax_rate_source") is null, "rupiah");
        await w.Act(tax);

        var bill = await w.Submit("PurchaseInvoice", TaxedInvoice("VEND", "IN11", "EXP", "USD", 16000m, ("wht_code", "PPH23"), ("bill_no", "B-1"), ("bill_date", ScmWorld.Day(0))));
        var slip = await TaxDocAsync(w, "WithholdingCertificate", bill);
        Assert.Equal(16_000_000m, slip.Data.Dec("gross_amount"), "rate of the invoice until the KMK rate is known");
        await RateAsync(w, "K1", "Tax Rate (KMK)", 0, 16250m);
        slip = await w.Docs.UpdateAsync(w.Sys, slip.DocType, slip.Name, slip.Version, ScmWorld.Row(("certificate_no", "BP-1")));
        Assert.True(slip.Data.Dec("gross_amount") == 16_250_000m && slip.Data.Dec("tax_amount") == 325_000m, "base and PPh follow the rate");
        slip = await w.Docs.UpdateAsync(w.Sys, slip.DocType, slip.Name, slip.Version, ScmWorld.Row(("gross_amount", 16_000_000m)));
        slip = await w.Docs.UpdateAsync(w.Sys, slip.DocType, slip.Name, slip.Version, ScmWorld.Row(("certificate_no", "BP-2")));
        Assert.Equal(16_000_000m, slip.Data.Dec("gross_amount"), "a typed tax base stays");
    }

    [Test]
    public async Task Tax_rate_ends_on_tuesday_unless_the_decree_says_otherwise()
    {
        await using var w = await TaxWorldAsync();
        Task<Document> Add(string date, string type = Rates.TaxType, string? until = null) => w.Insert("CurrencyExchangeRate", ("rate_date", date), ("rate_type", type), ("from_currency", "USD"), ("to_currency", "IDR"), ("exchange_rate", 18436m), ("valid_until", until));
        var week = await Add("2026-12-30");
        Assert.Equal("2027-01-05", week.Data.Str("valid_until"), "Wednesday to Tuesday");
        Assert.Equal("2026-12-29", (await Add("2026-12-28")).Data.Str("valid_until"), "a rate entered on Monday ends the next day");
        Assert.Equal("2026-12-22", (await Add("2026-12-22")).Data.Str("valid_until"), "Tuesday");
        Assert.True((await Add("2026-12-30", "BI Middle Rate", "2027-01-05")).Data.Str("valid_until") is null, "other rates have no end date");
        week = await w.Docs.UpdateAsync(w.Sys, week.DocType, week.Name, week.Version, ScmWorld.Row(("rate_date", "2026-12-23")));
        Assert.Equal("2026-12-29", week.Data.Str("valid_until"), "the end follows a corrected start");
        week = await w.Docs.UpdateAsync(w.Sys, week.DocType, week.Name, week.Version, ScmWorld.Row(("valid_until", "2027-01-05")));
        Assert.Equal("2027-01-05", week.Data.Str("valid_until"), "two weeks");
        await w.Rejected(() => Add("2026-12-09", Rates.TaxType, "2026-12-01"), "cannot be before", "end before start");

        var m = new Masters(w.Store, "acme");
        Assert.True(await Rates.TaxRateAsync(m, "USD", "IDR", new(2027, 1, 6), default) is null && await Rates.TaxRateAsync(m, "USD", "IDR", new(2026, 12, 29), default) == 18436m, "in force");
        Assert.True(await Rates.TaxRateAsync(m, "IDR", "USD", new(2026, 12, 29), default) > 0, "inverse pair");
    }

    [Test]
    public async Task Tax_rate_reminder_comes_once_a_week_and_only_for_used_currencies()
    {
        await using var w = await TaxWorldAsync();
        var finance = new UserContext("fin", "Finance", "acme", new HashSet<string> { ErpRoles.FinanceAdmin, ErpRoles.FinanceTax }, new Dictionary<string, string>());
        var inbox = new InMemoryNotificationStore();
        await using var services = new ServiceCollection().AddSingleton<IDocumentStore>(w.Store).AddSingleton<INotificationStore>(inbox).AddSingleton<IUserDirectory>(new TaxUsers(finance)).BuildServiceProvider();
        async Task<int> Run()
        {
            await new TaxRateReminderJob().ExecuteAsync(new Framework.Jobs.ScheduledJobContext { TenantId = "acme", SystemUser = w.Sys, Docs = w.Docs, Services = services, ScheduledTime = DateTimeOffset.Now }, default);
            return inbox.ForUser("acme", finance.Id).Count(n => n.Subject.Contains("Tax rate (KMK)"));
        }
        Assert.Equal(0, await Run(), "no foreign invoices, no reminder");
        await w.Submit("SalesInvoice", TaxedInvoice("CUST", "OUT11", "SALES", "USD", 16000m));
        Assert.Equal(1, await Run(), "missing rate");
        Assert.Equal(1, await Run(), "not repeated");
        await RateAsync(w, "K1", Rates.TaxType, 0, 16250m);
        Assert.Equal(1, await Run(), "rate entered");
    }

    [Test]
    public async Task Old_accounting_rate_is_used_with_a_warning()
    {
        await using var w = await TaxWorldAsync();
        await RateAsync(w, "B1", "BI Middle Rate", -10, 16000m);
        async Task<List<string>> Save(string customer) => (await w.Insert("SalesInvoice", TaxedInvoice(customer, "OUT11", "SALES", "USD", 1m))).TransientMessages;
        Assert.True((await Save("CUST")).Any(x => x.Contains("10 days before")), "warned");
        await w.RawAsync("AccountingSettings", "AccountingSettings", ("exchange_rate_warning_days", 0));
        Assert.True(!(await Save("CUST")).Any(x => x.Contains("days before")), "switched off");
        await w.RawAsync("AccountingSettings", "AccountingSettings", ("exchange_rate_warning_days", 3));
        await RateAsync(w, "B2", "BI Middle Rate", -3, 16100m);
        Assert.True(!(await Save("CUST")).Any(x => x.Contains("days before")), "a weekend is fine");
    }
}
