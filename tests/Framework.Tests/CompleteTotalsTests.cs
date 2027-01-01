using Apps.Erp;
using Apps.Erp.Hooks;
using Apps.Erp.Reports;
using Framework.Accounting;
using Framework.Documents;
using Framework.Persistence;
using Framework.Security;

/// <summary>Totals and checks use every document, however many there are (docs/guides/complete-totals.md).</summary>
sealed partial class Tests
{
    private static int _ledgerSeq = 1_000_000;

    /// <summary>Ledger line of an earlier voucher, without its document.</summary>
    private static Task LedgerLineAsync(ScmWorld w, string type, string name, string account, decimal net, string? partyType = null, string? party = null, string? againstType = null, string? against = null, int day = 0)
    {
        var seq = Interlocked.Increment(ref _ledgerSeq);
        return w.RawAsync(Ledger.InMemoryEntryDocType, $"L{seq}", ("entry", new LedgerEntry(Guid.NewGuid(), "acme", seq, DateOnly.FromDateTime(DateTime.Now).AddDays(day), "P", account,
            Math.Max(net, 0), Math.Max(-net, 0), type, name, 1, 1, partyType, party, againstType, against, null, null, null, "", "", "t", DateTimeOffset.Now)));
    }

    [Test]
    public async Task Credit_limit_counts_every_open_invoice()
    {
        await using var w = await ScmAsync();
        await w.RawAsync("Customer", "CUST", ("credit_limit", 350_500m));
        for (var i = 0; i < 700; i++)
        {
            await LedgerLineAsync(w, "SalesInvoice", $"OLD-{i}", "AR", 1000m, "Customer", "CUST", "SalesInvoice", $"OLD-{i}");
            if (i % 2 == 0) await LedgerLineAsync(w, "PaymentEntry", $"P-{i}", "AR", -1000m, "Customer", "CUST", "SalesInvoice", $"OLD-{i}");
        }
        await LedgerLineAsync(w, "SalesInvoice", "OTHER", "AR", 9_000_000m, "Customer", "ELSE", "SalesInvoice", "OTHER");
        var inv = await w.Submit("SalesInvoice", ("company", "ACME"), ("customer", "CUST"), ("currency", "IDR"), ("posting_date", ScmWorld.Day(0)), ("due_date", ScmWorld.Day(0)),
            ("items", ScmWorld.Rows(ScmWorld.Row(("item_name", "Service"), ("qty", 1m), ("rate", 1000m), ("income_account", "SALES")))));
        Assert.True(inv.TransientMessages.Any(x => x.Contains($"{351_000m:N2}")), "350 unpaid invoices + this one: " + string.Join(" | ", inv.TransientMessages));
    }

    [Test]
    public async Task Open_balances_match_the_balance_of_each_voucher()
    {
        await using var w = await ScmAsync();
        var random = new Random(7);
        for (var i = 0; i < 60; i++)
        {
            var party = "C" + i % 5;
            await LedgerLineAsync(w, "SalesInvoice", $"S{i}", "AR", random.Next(1, 500), "Customer", party, "SalesInvoice", $"S{i}", -random.Next(0, 90));
            for (var k = random.Next(0, 4); k > 0; k--)
                await LedgerLineAsync(w, "PaymentEntry", $"P{i}-{k}", k == 3 ? "SALES" : "AR", -random.Next(1, 200), "Customer", party, "SalesInvoice", $"S{i}", -random.Next(0, 60));
        }
        await LedgerLineAsync(w, "PaymentEntry", "ORPHAN", "AR", -50, "Customer", "C1", "SalesInvoice", "NOWHERE");
        var all = (await w.Ledger.GetOpenBalancesAsync("acme", "SalesInvoice", "Customer", null, null)).ToDictionary(b => b.Voucher, b => b.Net);
        for (var i = 0; i < 60; i++)
            Assert.Equal((await OpenItems.GetAsync(w.Ledger, "acme", "SalesInvoice", $"S{i}", "Customer", "C" + i % 5, default))!.NetBase, all.GetValueOrDefault($"S{i}"), $"S{i}");
        Assert.True(!all.ContainsKey("NOWHERE"), "a payment without the invoice's own line is not an open invoice");
    }

    [Test]
    public async Task Aging_report_lists_open_invoices_as_of_the_date()
    {
        await using var w = await ScmAsync();
        Task Invoice(string name, int posted, int due, string customer = "CUST") => w.RawAsync("SalesInvoice", name, ("customer", customer), ("posting_date", ScmWorld.Day(posted)), ("due_date", ScmWorld.Day(due)), ("company", "ACME"));
        foreach (var (name, posted, due) in new[] { ("A1", -80, -40), ("A2", -10, 20), ("A3", -5, 5) }) { await Invoice(name, posted, due); await LedgerLineAsync(w, "SalesInvoice", name, "AR", 1000m, "Customer", "CUST", "SalesInvoice", name, posted); }
        await LedgerLineAsync(w, "PaymentEntry", "PAY", "AR", -400m, "Customer", "CUST", "SalesInvoice", "A1", -3);
        await LedgerLineAsync(w, "PaymentEntry", "PAY", "AR", -1000m, "Customer", "CUST", "SalesInvoice", "A3", -3);
        foreach (var n in new[] { "A1", "A2", "A3" }) await SubmittedAsync(w, "SalesInvoice", n);
        var report = new ReceivableAgingReport(w.Ledger, TimeProvider.System);
        async Task<string> Run(int day) => string.Join(",", (await report.RunAsync(w.Sys, new Dictionary<string, string?> { ["as_of"] = ScmWorld.Day(day) }, w.Docs, default)).Rows
            .Where(r => r["voucher"] is string v && v.StartsWith('A')).Select(r => $"{r["voucher"]}={(decimal)r["open"]!:0}"));
        Assert.Equal("A1=600,A2=1000", await Run(0), "today: A3 is paid");
        Assert.Equal("A1=1000,A3=1000,A2=1000", await Run(-4), "before the payments");
    }

    private static async Task SubmittedAsync(ScmWorld w, string type, string name)
    {
        var d = (await w.Store.GetAsync("acme", type, name))!;
        var uow = new UnitOfWork();
        d.DocStatus = DocStatus.Submitted;
        var version = d.Version;
        d.Version = version + 1;
        uow.Upserts.Add((d, version));
        await w.Store.CommitAsync(uow);
    }

    [Test]
    public async Task Bank_reconciliation_reads_the_vouchers_of_its_account()
    {
        await using var w = await ScmAsync();
        await w.RawAsync("Account", "BANK", ("account_code", "BANK"), ("account_name", "Bank"), ("root_type", "Asset"), ("account_type", "Bank"), ("is_group", false), ("is_active", true));
        await w.RawAsync("BankAccount", "BCA", ("bank_account_code", "BCA"), ("company", "ACME"), ("currency", "IDR"), ("gl_account", "BANK"), ("is_active", true));
        Task<Document> Journal(string debit, string credit, decimal amount, int day) => w.Submit("JournalEntry", ("company", "ACME"), ("voucher_type", "Journal Entry"), ("remarks", "x"), ("posting_date", ScmWorld.Day(day)), ("currency", "IDR"),
            ("accounts", ScmWorld.Rows(ScmWorld.Row(("account", debit), ("debit", amount)), ScmWorld.Row(("account", credit), ("credit", amount)))));
        var first = await Journal("BANK", "EQUITY", 1000m, -5); await Journal("EXP", "EQUITY", 77m, -5); var second = await Journal("EXP", "BANK", 300m, -4); await Journal("BANK", "EQUITY", 5000m, -1);
        var rec = await w.Insert("BankReconciliation", ("bank_account", "BCA"), ("period_end", ScmWorld.Day(-3)), ("statement_balance", 700m));
        Assert.Equal($"{first.Name}=1000,{second.Name}=-300|700", string.Join(",", rec.Data.Rows("items").Select(r => $"{r.Str("voucher_no")}={r.Dec("amount"):0}")) + $"|{rec.Data.Dec("book_balance"):0}", "only this account, up to the date");
    }

    [Test]
    public async Task Commission_includes_returns_of_invoices_from_earlier_months()
    {
        await using var w = await ScmAsync();
        await w.RawAsync("CommissionPlan", "PLAN", ("plan_name", "PLAN"), ("rate", 10m), ("is_active", true), ("valid_from", $"{DateTime.Now.Year - 1}-01-01"));
        var y = DateTime.Now.Year;
        async Task Doc(string type, string name, string date, decimal total, params (string, object?)[] more)
        {
            await w.RawAsync(type, name, [("company", "ACME"), ("customer", "CUST"), ("posting_date", date), ("total", total), ("exchange_rate", 1m), .. more]);
            await SubmittedAsync(w, type, name);
        }
        await Doc("SalesInvoice", "OLD", $"{y - 1}-10-05", 400m, ("sales_rep", "EMP")); await Doc("SalesInvoice", "NOW", $"{y - 1}-11-30", 1000m, ("sales_rep", "EMP"));
        await Doc("SalesInvoice", "NEXT", $"{y - 1}-12-01", 9000m, ("sales_rep", "EMP")); await Doc("SalesInvoice", "ELSE", $"{y - 1}-11-10", 9000m, ("sales_rep", "X"));
        await Doc("SalesCreditNote", "CN1", $"{y - 1}-11-20", 150m, ("return_against", "OLD")); await Doc("SalesCreditNote", "CN2", $"{y - 1}-11-20", 60m, ("return_against", "ELSE"));
        var s = await w.Insert("CommissionStatement", ("company", "ACME"), ("sales_rep", "EMP"), ("period", $"{y - 1}-11"), ("commission_plan", "PLAN"));
        Assert.Equal("NOW,CN1|850|85", $"{string.Join(",", s.Data.Rows("lines").Select(l => l.Str("voucher_no")))}|{s.Data.Dec("total_base"):0}|{s.Data.Dec("total_commission"):0}", "own sales of the month less the return of October's invoice");
    }

    [Test]
    public async Task A_total_is_refused_when_not_every_document_can_be_read()
    {
        await using var w = await ScmAsync();
        var m = new Masters(w.Store, "acme");
        Assert.Equal(3, (await m.AllAsync("UOM", [], default, 3)).Count, "exactly the maximum");
        await w.Rejected(() => m.AllAsync("UOM", [], default, 2), "incomplete", "one too many");
        Assert.Equal("BOX,PCS", string.Join(",", (await m.ByNamesAsync("UOM", ["PCS", "BOX", "PCS", "NONE"], default)).Select(d => d.Name).Order()), "by name");
    }
}
