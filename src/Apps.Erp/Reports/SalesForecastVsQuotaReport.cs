using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Jobs;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Reports;

/// <summary>Perbandingan target penjualan (SalesQuota) vs realisasi (Sales Order / Sales Invoice) dan weighted open pipeline (Opportunity).</summary>
public sealed class SalesForecastVsQuotaReport(IDocumentStore store, TimeProvider clock) : IReportProvider
{
    public string Name => "erp-sales-forecast-vs-quota";
    public string Title => "Sales Forecast vs. Quota";
    public string Description => "Submitted sales quotas compared against actual sales (Sales Order bookings or billed Sales Invoices) and weighted open pipeline forecast.";
    public string DocType => "SalesQuota";
    public IReadOnlyList<ReportFilterDef> Filters { get; } =
    [
        new("from", "Period from", "Date"),
        new("to", "Period to", "Date"),
        new("actual_source", "Actual basis", "Select", ["Sales Order (Bookings)", "Sales Invoice (Billed)"]),
        new("sales_rep", "Sales rep", "Data"),
    ];

    public async Task<ReportResult> RunAsync(UserContext user, IReadOnlyDictionary<string, string?> f, DocumentService documents, CancellationToken ct)
    {
        var today = Rpt.Today(clock);
        var from = Rpt.DateOf(f, "from") ?? new DateOnly(today.Year, 1, 1);
        var to = Rpt.DateOf(f, "to") ?? new DateOnly(today.Year, 12, 31);
        var actualSource = Rpt.Opt(f, "actual_source") ?? "Sales Order (Bookings)";
        var repFilter = Rpt.Opt(f, "sales_rep")?.Trim();

        var m = new Masters(store, user.TenantId);
        var quotas = (await documents.QueryForReportAsync(user, DocType, [], ct: ct))
            .Where(q => q.DocStatus == DocStatus.Submitted
                        && q.Data.Date("start_date") is { } qs && q.Data.Date("end_date") is { } qe
                        && qs <= to && qe >= from
                        && (string.IsNullOrEmpty(repFilter) || string.Equals(q.Data.Str("sales_rep"), repFilter, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(q => q.Data.Date("start_date"))
            .ThenBy(q => q.Data.Str("sales_rep") ?? "", StringComparer.Ordinal)
            .ToList();

        var cols = new List<ReportColumn>
        {
            new("quota_no", "Quota"),
            new("period", "Period"),
            new("sales_rep", "Sales rep"),
            new("territory", "Territory"),
            new("quota_amount", "Quota", "Currency"),
            new("actual", actualSource == "Sales Invoice (Billed)" ? "Actual (Billed)" : "Actual (Bookings)", "Currency"),
            new("open_pipeline", "Open pipeline", "Currency"),
            new("weighted_forecast", "Weighted forecast", "Currency"),
            new("projected_total", "Projected total", "Currency"),
            new("variance", "Variance vs. quota", "Currency"),
            new("attainment_pct", "Actual %", "Float"),
            new("forecast_pct", "Forecast %", "Float"),
        };

        if (quotas.Count == 0)
            return new ReportResult(cols, []);

        var minStart = quotas.Min(q => q.Data.Date("start_date")!.Value);
        var maxEnd = quotas.Max(q => q.Data.Date("end_date")!.Value);

        var customers = (await m.QueryAsync("Customer", [], ct, take: 5000))
            .ToDictionary(c => c.Name, c => c.Data.Str("territory"), StringComparer.Ordinal);

        string? CustomerTerritory(string? customerCode) =>
            !string.IsNullOrEmpty(customerCode) && customers.TryGetValue(customerCode, out var t) ? t : null;

        var openOpps = (await m.QueryAsync("Opportunity",
                [new FilterClause("expected_close_date", ">=", D.Iso(minStart)), new FilterClause("expected_close_date", "<=", D.Iso(maxEnd))], ct, take: 5000))
            .Where(o => o.Data.Str("stage_type") is not ("Won" or "Lost"))
            .ToList();

        List<Document> salesOrders = [];
        List<Document> salesInvoices = [];
        List<Document> creditNotes = [];

        if (actualSource == "Sales Invoice (Billed)")
        {
            salesInvoices = (await m.QueryAsync("SalesInvoice",
                    [new FilterClause("posting_date", ">=", D.Iso(minStart)), new FilterClause("posting_date", "<=", D.Iso(maxEnd))], ct, take: 5000))
                .Where(d => d.DocStatus == DocStatus.Submitted).ToList();
            creditNotes = (await m.QueryAsync("SalesCreditNote",
                    [new FilterClause("posting_date", ">=", D.Iso(minStart)), new FilterClause("posting_date", "<=", D.Iso(maxEnd))], ct, take: 5000))
                .Where(d => d.DocStatus == DocStatus.Submitted).ToList();
        }
        else
        {
            salesOrders = (await m.QueryAsync("SalesOrder",
                    [new FilterClause("order_date", ">=", D.Iso(minStart)), new FilterClause("order_date", "<=", D.Iso(maxEnd))], ct, take: 5000))
                .Where(d => d.DocStatus == DocStatus.Submitted).ToList();
        }

        var rows = new List<Dictionary<string, object?>>(quotas.Count + 1);
        decimal totQuota = 0, totActual = 0, totPipe = 0, totWeighted = 0;

        foreach (var q in quotas)
        {
            var company = q.Data.Str("company");
            var rep = q.Data.Str("sales_rep");
            var repLabel = !string.IsNullOrEmpty(q.Data.Str("sales_rep_name")) ? q.Data.Str("sales_rep_name")! : (rep ?? "(all reps)");
            var terr = q.Data.Str("territory");
            var qs = q.Data.Date("start_date")!.Value;
            var qe = q.Data.Date("end_date")!.Value;
            var quotaAmt = q.Data.Dec("quota_amount");

            bool MatchesScope(Document doc, DateOnly? dt, string? docTerr) =>
                dt is { } d0 && d0 >= qs && d0 <= qe
                && (string.IsNullOrEmpty(company) || doc.Data.Str("company") == company)
                && (string.IsNullOrEmpty(rep) || doc.Data.Str("sales_rep") == rep)
                && (string.IsNullOrEmpty(terr) || docTerr == terr);

            decimal actual;
            if (actualSource == "Sales Invoice (Billed)")
            {
                var billed = salesInvoices
                    .Where(inv => MatchesScope(inv, inv.Data.Date("posting_date"), CustomerTerritory(inv.Data.Str("customer"))))
                    .Sum(inv => inv.Data.Dec("total") * (inv.Data.Dec("exchange_rate") is > 0m and var r ? r : 1m));
                var returns = creditNotes
                    .Where(cn => MatchesScope(cn, cn.Data.Date("posting_date"), CustomerTerritory(cn.Data.Str("customer"))))
                    .Sum(cn => cn.Data.Dec("total") * (cn.Data.Dec("exchange_rate") is > 0m and var r ? r : 1m));
                actual = D.R2(billed - returns);
            }
            else
            {
                actual = D.R2(salesOrders
                    .Where(so => MatchesScope(so, so.Data.Date("order_date"), CustomerTerritory(so.Data.Str("customer"))))
                    .Sum(so => so.Data.Dec("total")));
            }

            var matchingOpps = openOpps
                .Where(o => MatchesScope(o, o.Data.Date("expected_close_date"), o.Data.Str("territory") ?? CustomerTerritory(o.Data.Str("customer"))))
                .ToList();

            var openPipe = D.R2(matchingOpps.Sum(o => o.Data.Dec("amount")));
            var weighted = D.R2(matchingOpps.Sum(o => o.Data.Dec("weighted_amount")));
            var projected = D.R2(actual + weighted);
            var variance = D.R2(projected - quotaAmt);
            decimal? attPct = quotaAmt > 0m ? Math.Round(actual / quotaAmt * 100m, 1) : null;
            decimal? fcstPct = quotaAmt > 0m ? Math.Round(projected / quotaAmt * 100m, 1) : null;

            totQuota += quotaAmt;
            totActual += actual;
            totPipe += openPipe;
            totWeighted += weighted;

            var pipeUrl = $"/reports/erp-sales-pipeline?from={D.Iso(qs)}&to={D.Iso(qe)}&status=Open+only&group_by=Sales+rep";
            var row = Rpt.Row(
                ("quota_no", q.Name),
                ("period", $"{D.Iso(qs)} – {D.Iso(qe)}"),
                ("sales_rep", repLabel),
                ("territory", terr ?? "(all)"),
                ("quota_amount", quotaAmt),
                ("actual", actual),
                ("open_pipeline", openPipe),
                ("weighted_forecast", weighted),
                ("projected_total", projected),
                ("variance", variance),
                ("attainment_pct", attPct),
                ("forecast_pct", fcstPct));
            row["__link:quota_no"] = $"/app/SalesQuota/{Uri.EscapeDataString(q.Name)}";
            row["__link:open_pipeline"] = pipeUrl;
            row["__link:weighted_forecast"] = pipeUrl;
            rows.Add(row);
        }

        var totProjected = D.R2(totActual + totWeighted);
        var totalRow = Rpt.Row(
            ("quota_no", "Total"),
            ("period", null),
            ("sales_rep", null),
            ("territory", null),
            ("quota_amount", totQuota),
            ("actual", totActual),
            ("open_pipeline", totPipe),
            ("weighted_forecast", totWeighted),
            ("projected_total", totProjected),
            ("variance", D.R2(totProjected - totQuota)),
            ("attainment_pct", totQuota > 0m ? (object?)Math.Round(totActual / totQuota * 100m, 1) : null),
            ("forecast_pct", totQuota > 0m ? (object?)Math.Round(totProjected / totQuota * 100m, 1) : null));
        totalRow["__row_class"] = "report-summary-total";
        rows.Add(totalRow);

        return new ReportResult(cols, rows);
    }
}
