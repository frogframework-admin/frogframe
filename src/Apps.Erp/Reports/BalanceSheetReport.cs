using Apps.Erp.Hooks;
using Framework.Accounting;
using Framework.Documents;
using Framework.Jobs;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Reports;

/// <summary>Neraca per tanggal: aset = kewajiban + ekuitas + laba (rugi) yang belum ditutup.</summary>
public sealed class BalanceSheetReport(ILedgerReader ledger, IDocumentStore store, TimeProvider clock) : IReportProvider
{
    public string Name => "erp-balance-sheet";
    public string Title => "Balance Sheet";
    public string Description => "Assets, liabilities, and equity as of a date. Profit not yet closed to retained earnings is shown as current year earnings.";
    public string DocType => "Account";
    public IReadOnlyList<ReportFilterDef> Filters { get; } = [new("as_of", "As of date", "Date")];

    public async Task<ReportResult> RunAsync(UserContext user, IReadOnlyDictionary<string, string?> f, DocumentService documents, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var asOf = Rpt.DateOf(f, "as_of") ?? Rpt.Today(clock);
        var accounts = await Rpt.AccountsAsync(m, ct);
        var bal = await Rpt.BalancesAsync(ledger, m, user.TenantId, null, asOf, false, ct);
        string Root(string code) => accounts.TryGetValue(code, out var a) ? a.Data.Str("root_type") ?? "" : "";
        var rows = new List<Dictionary<string, object?>>();
        var totals = new Dictionary<string, decimal>();
        foreach (var root in new[] { "Asset", "Liability", "Equity" })
        {
            var rootUrl = $"/reports/erp-general-ledger?root_type={Uri.EscapeDataString(root)}&to={D.Iso(asOf)}";
            var headerRow = Rpt.Row(("label", root.ToUpperInvariant()), ("amount", null));
            headerRow["__link:label"] = rootUrl;
            headerRow["__row_class"] = "report-summary";
            rows.Add(headerRow);
            decimal sub = 0;
            foreach (var code in bal.Keys.Where(c => Root(c) == root).OrderBy(c => c, StringComparer.Ordinal))
            {
                var (dr, cr) = bal[code];
                var amount = root == "Asset" ? dr - cr : cr - dr;
                if (amount == 0) continue;
                sub += amount;
                var accUrl = $"/reports/erp-general-ledger?account={Uri.EscapeDataString(code)}&to={D.Iso(asOf)}";
                var row = Rpt.Row(("label", $"    {Rpt.AccountLabel(accounts, code)}"), ("amount", amount));
                row["__link:label"] = accUrl;
                row["__link:amount"] = accUrl;
                rows.Add(row);
            }
            if (root == "Equity")
            {
                // Laba (rugi) akun laba rugi yang belum ditutup lewat Tutup Buku Tahunan.
                var unclosed = bal.Where(kv => Root(kv.Key) is "Income" or "Expense").Sum(kv => kv.Value.Cr - kv.Value.Dr);
                if (unclosed != 0)
                {
                    sub += unclosed;
                    var fy = (await m.QueryAsync("FiscalYear", [], ct, take: 200))
                        .FirstOrDefault(y => y.Data.Date("start_date") <= asOf && y.Data.Date("end_date") >= asOf);
                    var pnlFrom = fy?.Data.Date("start_date") ?? new DateOnly(asOf.Year, 1, 1);
                    var pnlUrl = $"/reports/erp-profit-and-loss?from={D.Iso(pnlFrom)}&to={D.Iso(asOf)}";
                    var cyeRow = Rpt.Row(("label", "    Current year earnings (not yet closed)"), ("amount", unclosed));
                    cyeRow["__link:label"] = pnlUrl;
                    cyeRow["__link:amount"] = pnlUrl;
                    rows.Add(cyeRow);
                }
            }
            totals[root] = sub;
            var subRow = Rpt.Row(("label", $"Total {root.ToLowerInvariant()}"), ("amount", sub));
            subRow["__link:label"] = rootUrl;
            subRow["__link:amount"] = rootUrl;
            subRow["__row_class"] = "report-summary";
            rows.Add(subRow);
        }
        var diff = totals["Asset"] - totals["Liability"] - totals["Equity"];
        var totalLeRow = Rpt.Row(("label", "Total liabilities and equity"), ("amount", totals["Liability"] + totals["Equity"]));
        totalLeRow["__row_class"] = "report-summary-total";
        rows.Add(totalLeRow);
        var checkRow = Rpt.Row(("label", diff == 0 ? "Check: balanced" : "Check: OUT OF BALANCE (accounts without a root type?)"), ("amount", diff));
        checkRow["__row_class"] = "report-summary";
        rows.Add(checkRow);
        return new ReportResult([new("label", "Account"), new("amount", "Amount", "Currency")], rows);
    }
}
