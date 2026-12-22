using Apps.Erp.Hooks;
using Framework.Accounting;
using Framework.Documents;
using Framework.Jobs;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Reports;

/// <summary>Laba rugi periode: pendapatan − beban, per akun, cost center, project, location, atau sales channel; jurnal tutup buku dikeluarkan.</summary>
public sealed class ProfitAndLossReport(ILedgerReader ledger, IDocumentStore store, TimeProvider clock) : IReportProvider
{
    public string Name => "erp-profit-and-loss";
    public string Title => "Profit and Loss";
    public string Description => "Income minus expense for the period, per account, cost center, project, location, or sales channel. Year-end closing entries are excluded.";
    public string DocType => "Account";
    public IReadOnlyList<ReportFilterDef> Filters { get; } =
    [
        new("from", "From date", "Date"), new("to", "To date", "Date"),
        new("group_by", "Group by", "Select", ["Account", "Cost center", "Project", "Location", "Channel"]),
    ];

    public async Task<ReportResult> RunAsync(UserContext user, IReadOnlyDictionary<string, string?> f, DocumentService documents, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var to = Rpt.DateOf(f, "to") ?? Rpt.Today(clock);
        var from = Rpt.DateOf(f, "from") ?? new DateOnly(to.Year, 1, 1);
        var accounts = await Rpt.AccountsAsync(m, ct);
        bool IsPl(string code) => accounts.TryGetValue(code, out var a) && a.Data.Str("report_type") == "Profit and Loss";
        string Root(string code) => accounts.TryGetValue(code, out var a) ? a.Data.Str("root_type") ?? "" : "";
        var rows = new List<Dictionary<string, object?>>();
        var groupBy = Rpt.Opt(f, "group_by");

        if (groupBy is "Project" or "Location" or "Channel")
        {
            var dimKey = groupBy switch
            {
                "Project" => "project",
                "Location" => "location",
                _ => "sales_channel",
            };

            var closingVouchers = (await m.QueryAsync("PeriodClosingVoucher", [], ct, take: 1000))
                .Where(pcv => pcv.DocStatus != DocStatus.Draft)
                .Select(pcv => pcv.Name)
                .ToHashSet(StringComparer.Ordinal);

            var entries = await ledger.GetEntriesAsync(user.TenantId, null, from, to, ct);
            var fallbackCache = new Dictionary<(string Type, string Name), string>();
            var net = new Dictionary<(string Account, string DimVal), decimal>();

            foreach (var e in entries)
            {
                if (!IsPl(e.Account)) continue;
                if (e.VoucherType == "PeriodClosingVoucher" && closingVouchers.Contains(e.VoucherName)) continue;

                string? dimVal = null;
                if (e.Dimensions is not null && e.Dimensions.TryGetValue(dimKey, out var stored) && !string.IsNullOrWhiteSpace(stored))
                {
                    dimVal = stored.Trim();
                }
                else
                {
                    // Fallback to voucher header for historical entries posted before generic dimensions migration
                    var vKey = (e.VoucherType, e.VoucherName);
                    if (!fallbackCache.TryGetValue(vKey, out var cached))
                    {
                        var doc = await m.GetAsync(e.VoucherType, e.VoucherName, ct);
                        cached = doc?.Data.Str(dimKey)?.Trim() ?? "";
                        fallbackCache[vKey] = cached;
                    }
                    if (!string.IsNullOrEmpty(cached)) dimVal = cached;
                }

                var key = (e.Account, dimVal ?? "(none)");
                net[key] = net.GetValueOrDefault(key) + (e.Debit - e.Credit);
            }

            decimal ti = 0, te = 0;
            foreach (var g in net.GroupBy(kv => kv.Key.DimVal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var income = -g.Where(kv => Root(kv.Key.Account) == "Income").Sum(kv => kv.Value);
                var expense = g.Where(kv => Root(kv.Key.Account) == "Expense").Sum(kv => kv.Value);
                if (income == 0 && expense == 0) continue;
                ti += income; te += expense;
                var encVal = Uri.EscapeDataString(g.Key);
                var row = Rpt.Row(("label", g.Key), ("income", income), ("expense", expense), ("net", income - expense));
                row["__link:label"] = $"/reports/erp-general-ledger?dim_key={Uri.EscapeDataString(dimKey)}&dim_value={encVal}&from={D.Iso(from)}&to={D.Iso(to)}&exclude_closing=true";
                row["__link:income"] = $"/reports/erp-general-ledger?dim_key={Uri.EscapeDataString(dimKey)}&dim_value={encVal}&root_type=Income&from={D.Iso(from)}&to={D.Iso(to)}&exclude_closing=true";
                row["__link:expense"] = $"/reports/erp-general-ledger?dim_key={Uri.EscapeDataString(dimKey)}&dim_value={encVal}&root_type=Expense&from={D.Iso(from)}&to={D.Iso(to)}&exclude_closing=true";
                rows.Add(row);
            }

            var dimTotalRow = Rpt.Row(("label", "Net profit (loss)"), ("income", ti), ("expense", te), ("net", ti - te));
            dimTotalRow["__link:income"] = $"/reports/erp-general-ledger?root_type=Income&from={D.Iso(from)}&to={D.Iso(to)}&exclude_closing=true";
            dimTotalRow["__link:expense"] = $"/reports/erp-general-ledger?root_type=Expense&from={D.Iso(from)}&to={D.Iso(to)}&exclude_closing=true";
            dimTotalRow["__row_class"] = "report-summary-total";
            rows.Add(dimTotalRow);
            return new ReportResult([new("label", groupBy), new("income", "Income", "Currency"), new("expense", "Expense", "Currency"), new("net", "Net", "Currency")], rows);
        }

        if (groupBy == "Cost center")
        {
            // Per cost center (LedgerLine.Department), jurnal tutup buku dikeluarkan per (akun, cost center).
            var net = new Dictionary<(string Account, string Cc), decimal>();
            foreach (var x in await ledger.GetBalancesAsync(user.TenantId, from, to, ct))
                net[(x.Account, x.Department ?? "(none)")] = net.GetValueOrDefault((x.Account, x.Department ?? "(none)")) + x.Debit - x.Credit;
            foreach (var pcv in await m.QueryAsync("PeriodClosingVoucher", [], ct, take: 1000))
                if (pcv.DocStatus != DocStatus.Draft)
                    foreach (var e in await ledger.GetVoucherAsync(user.TenantId, "PeriodClosingVoucher", pcv.Name, ct))
                        if (e.PostingDate >= from && e.PostingDate <= to)
                            net[(e.Account, e.Department ?? "(none)")] = net.GetValueOrDefault((e.Account, e.Department ?? "(none)")) - (e.Debit - e.Credit);
            decimal ti = 0, te = 0;
            foreach (var g in net.Where(kv => IsPl(kv.Key.Account)).GroupBy(kv => kv.Key.Cc).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var income = -g.Where(kv => Root(kv.Key.Account) == "Income").Sum(kv => kv.Value);
                var expense = g.Where(kv => Root(kv.Key.Account) == "Expense").Sum(kv => kv.Value);
                if (income == 0 && expense == 0) continue;
                ti += income; te += expense;
                var encCc = Uri.EscapeDataString(g.Key);
                var row = Rpt.Row(("label", g.Key), ("income", income), ("expense", expense), ("net", income - expense));
                row["__link:label"] = $"/reports/erp-general-ledger?cost_center={encCc}&from={D.Iso(from)}&to={D.Iso(to)}&exclude_closing=true";
                row["__link:income"] = $"/reports/erp-general-ledger?cost_center={encCc}&root_type=Income&from={D.Iso(from)}&to={D.Iso(to)}&exclude_closing=true";
                row["__link:expense"] = $"/reports/erp-general-ledger?cost_center={encCc}&root_type=Expense&from={D.Iso(from)}&to={D.Iso(to)}&exclude_closing=true";
                rows.Add(row);
            }
            var ccTotalRow = Rpt.Row(("label", "Net profit (loss)"), ("income", ti), ("expense", te), ("net", ti - te));
            ccTotalRow["__link:income"] = $"/reports/erp-general-ledger?root_type=Income&from={D.Iso(from)}&to={D.Iso(to)}&exclude_closing=true";
            ccTotalRow["__link:expense"] = $"/reports/erp-general-ledger?root_type=Expense&from={D.Iso(from)}&to={D.Iso(to)}&exclude_closing=true";
            ccTotalRow["__row_class"] = "report-summary-total";
            rows.Add(ccTotalRow);
            return new ReportResult([new("label", "Cost center"), new("income", "Income", "Currency"), new("expense", "Expense", "Currency"), new("net", "Net", "Currency")], rows);
        }

        var bal = await Rpt.BalancesAsync(ledger, m, user.TenantId, from, to, true, ct);
        decimal totalIncome = 0, totalExpense = 0;
        foreach (var root in new[] { "Income", "Expense" })
        {
            var rootUrl = $"/reports/erp-general-ledger?root_type={Uri.EscapeDataString(root)}&from={D.Iso(from)}&to={D.Iso(to)}&exclude_closing=true";
            var headerRow = Rpt.Row(("label", root.ToUpperInvariant()), ("amount", null));
            headerRow["__link:label"] = rootUrl;
            headerRow["__row_class"] = "report-summary";
            rows.Add(headerRow);
            decimal sub = 0;
            foreach (var code in bal.Keys.Where(c => IsPl(c) && Root(c) == root).OrderBy(c => c, StringComparer.Ordinal))
            {
                var (dr, cr) = bal[code];
                var amount = root == "Income" ? cr - dr : dr - cr;
                if (amount == 0) continue;
                sub += amount;
                var accUrl = $"/reports/erp-general-ledger?account={Uri.EscapeDataString(code)}&from={D.Iso(from)}&to={D.Iso(to)}&exclude_closing=true";
                var row = Rpt.Row(("label", $"    {Rpt.AccountLabel(accounts, code)}"), ("amount", amount));
                row["__link:label"] = accUrl;
                row["__link:amount"] = accUrl;
                rows.Add(row);
            }
            var subRow = Rpt.Row(("label", $"Total {root.ToLowerInvariant()}"), ("amount", sub));
            subRow["__link:label"] = rootUrl;
            subRow["__link:amount"] = rootUrl;
            subRow["__row_class"] = "report-summary";
            rows.Add(subRow);
            if (root == "Income") totalIncome = sub; else totalExpense = sub;
        }
        var netRow = Rpt.Row(("label", "Net profit (loss)"), ("amount", totalIncome - totalExpense));
        netRow["__row_class"] = "report-summary-total";
        rows.Add(netRow);
        return new ReportResult([new("label", "Account"), new("amount", "Amount", "Currency")], rows);
    }
}
