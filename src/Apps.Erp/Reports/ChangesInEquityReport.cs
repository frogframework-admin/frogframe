using Apps.Erp.Hooks;
using Framework.Accounting;
using Framework.Documents;
using Framework.Jobs;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Reports;

/// <summary>
/// Laporan Perubahan Ekuitas (PSAK 1 / IAS 1):
/// Saldo awal ekuitas (termasuk laba belum ditutup periode sebelumnya) + laba/rugi bersih periode berjalan
/// + mutasi langsung akun ekuitas (setoran modal, dividen, cadangan/OCI) = saldo akhir ekuitas,
/// direkonsiliasi otomatis terhadap Total Ekuitas di Neraca.
/// </summary>
public sealed class ChangesInEquityReport(ILedgerReader ledger, IDocumentStore store, TimeProvider clock) : IReportProvider
{
    public string Name => "erp-changes-in-equity";
    public string Title => "Statement of Changes in Equity";
    public string Description => "PSAK 1 / IAS 1 equity roll-forward: opening equity, profit (loss) for the period, direct capital/dividend/reserve movements, and closing equity reconciled to the Balance Sheet.";
    public string DocType => "Account";

    public IReadOnlyList<ReportFilterDef> Filters { get; } =
    [
        new("from", "From date", "Date"),
        new("to", "To date", "Date"),
    ];

    public async Task<ReportResult> RunAsync(UserContext user, IReadOnlyDictionary<string, string?> f, DocumentService documents, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var to = Rpt.DateOf(f, "to") ?? Rpt.Today(clock);
        var from = Rpt.DateOf(f, "from") ?? new DateOnly(to.Year, 1, 1);

        var accounts = await Rpt.AccountsAsync(m, ct);
        var openBal = await Rpt.BalancesAsync(ledger, m, user.TenantId, null, from.AddDays(-1), excludeClosing: false, ct);
        var periodBal = await Rpt.BalancesAsync(ledger, m, user.TenantId, from, to, excludeClosing: true, ct);
        var closeBal = await Rpt.BalancesAsync(ledger, m, user.TenantId, null, to, excludeClosing: false, ct);

        string Root(string code) => accounts.TryGetValue(code, out var a) ? a.Data.Str("root_type") ?? "" : "";

        // 1. Saldo awal per komponen ekuitas (as of from - 1), termasuk laba/rugi belum ditutup sebelum periode
        decimal openCapital = 0m, openRetained = 0m, openOther = 0m;
        foreach (var (code, (dr, cr)) in openBal)
        {
            var root = Root(code);
            var amount = cr - dr;
            if (amount == 0m) continue;

            if (root is "Income" or "Expense")
            {
                openRetained += amount;
                continue;
            }
            if (root != "Equity") continue;

            switch (ClassifyEquity(accounts.GetValueOrDefault(code)))
            {
                case EquityBucket.ShareCapital: openCapital += amount; break;
                case EquityBucket.RetainedEarnings: openRetained += amount; break;
                default: openOther += amount; break;
            }
        }

        // 2. Laba / Rugi bersih periode berjalan (jurnal tutup buku dikecualikan agar tidak nol / double count)
        var netProfit = periodBal
            .Where(kv => Root(kv.Key) is "Income" or "Expense")
            .Sum(kv => kv.Value.Cr - kv.Value.Dr);

        // 3. Mutasi langsung akun ekuitas selama periode (setoran modal, dividen, cadangan/OCI; PCV dikecualikan)
        var equityMovements = new List<(string Code, EquityBucket Bucket, decimal Amount)>();
        foreach (var (code, (dr, cr)) in periodBal.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (Root(code) != "Equity") continue;
            var amount = cr - dr;
            if (amount == 0m) continue;
            equityMovements.Add((code, ClassifyEquity(accounts.GetValueOrDefault(code)), amount));
        }

        var rows = new List<Dictionary<string, object?>>();

        // --- OPENING BALANCE ---
        var openTotal = openCapital + openRetained + openOther;
        var openRow = MatrixRow($"Opening balance (as of {D.Iso(from.AddDays(-1))})", openCapital, openRetained, openOther, "report-summary");
        openRow["__link:total_equity"] = $"/reports/erp-balance-sheet?as_of={D.Iso(from.AddDays(-1))}";
        rows.Add(openRow);

        // --- COMPREHENSIVE INCOME ---
        var pnlUrl = $"/reports/erp-profit-and-loss?from={D.Iso(from)}&to={D.Iso(to)}";
        var profitRow = MatrixRow("    Profit (loss) for the period", 0m, netProfit, 0m);
        profitRow["__link:label"] = pnlUrl;
        profitRow["__link:retained_earnings"] = pnlUrl;
        profitRow["__link:total_equity"] = pnlUrl;
        rows.Add(profitRow);

        // --- DIRECT EQUITY MOVEMENTS ---
        decimal moveCapital = 0m, moveRetained = 0m, moveOther = 0m;
        foreach (var (code, bucket, amount) in equityMovements)
        {
            var cap = bucket == EquityBucket.ShareCapital ? amount : 0m;
            var ret = bucket == EquityBucket.RetainedEarnings ? amount : 0m;
            var oth = bucket == EquityBucket.OtherEquity ? amount : 0m;
            moveCapital += cap;
            moveRetained += ret;
            moveOther += oth;

            var glUrl = $"/reports/erp-general-ledger?account={Uri.EscapeDataString(code)}&from={D.Iso(from)}&to={D.Iso(to)}&exclude_closing=true";
            var moveRow = MatrixRow($"    {Rpt.AccountLabel(accounts, code)}", cap, ret, oth);
            moveRow["__link:label"] = glUrl;
            moveRow["__link:total_equity"] = glUrl;
            if (cap != 0m) moveRow["__link:share_capital"] = glUrl;
            if (ret != 0m) moveRow["__link:retained_earnings"] = glUrl;
            if (oth != 0m) moveRow["__link:other_equity"] = glUrl;
            rows.Add(moveRow);
        }

        // --- TOTAL CHANGES IN PERIOD ---
        var periodRetained = netProfit + moveRetained;
        rows.Add(MatrixRow("Total changes in equity for the period", moveCapital, periodRetained, moveOther, "report-summary"));

        // --- CLOSING BALANCE ---
        var closeCapital = openCapital + moveCapital;
        var closeRetained = openRetained + periodRetained;
        var closeOther = openOther + moveOther;
        var closeTotal = closeCapital + closeRetained + closeOther;

        var closeRow = MatrixRow($"Closing balance (as of {D.Iso(to)})", closeCapital, closeRetained, closeOther, "report-summary-total");
        closeRow["__link:total_equity"] = $"/reports/erp-balance-sheet?as_of={D.Iso(to)}";
        rows.Add(closeRow);

        // --- RECONCILIATION TO BALANCE SHEET ---
        var bsTotalEquity = closeBal
            .Where(kv => Root(kv.Key) is "Equity" or "Income" or "Expense")
            .Sum(kv => kv.Value.Cr - kv.Value.Dr);
        var variance = closeTotal - bsTotalEquity;
        var checkLabel = variance == 0m
            ? "Check: reconciled to Balance Sheet Total Equity"
            : "Check: VARIANCE vs Balance Sheet Total Equity (check closing account root type)";
        var checkRow = Rpt.Row(
            ("label", checkLabel),
            ("share_capital", null),
            ("retained_earnings", null),
            ("other_equity", null),
            ("total_equity", variance));
        checkRow["__row_class"] = "report-summary";
        rows.Add(checkRow);

        return new ReportResult(
        [
            new("label", "Description"),
            new("share_capital", "Share Capital", "Currency"),
            new("retained_earnings", "Retained Earnings", "Currency"),
            new("other_equity", "Other Equity / Reserves", "Currency"),
            new("total_equity", "Total Equity", "Currency"),
        ], rows);
    }

    private enum EquityBucket
    {
        ShareCapital,
        RetainedEarnings,
        OtherEquity,
    }

    private static EquityBucket ClassifyEquity(Document? account) =>
        account?.Data.Str("account_type") switch
        {
            "Capital" => EquityBucket.ShareCapital,
            "Retained Earnings" or "Income Summary" => EquityBucket.RetainedEarnings,
            _ => EquityBucket.OtherEquity,
        };

    private static Dictionary<string, object?> MatrixRow(string label, decimal capital, decimal retained, decimal other, string? rowClass = null)
    {
        var row = Rpt.Row(
            ("label", label),
            ("share_capital", capital),
            ("retained_earnings", retained),
            ("other_equity", other),
            ("total_equity", capital + retained + other));
        if (rowClass is not null) row["__row_class"] = rowClass;
        return row;
    }
}
