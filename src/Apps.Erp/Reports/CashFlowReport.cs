using Apps.Erp.Hooks;
using Framework.Accounting;
using Framework.Documents;
using Framework.Jobs;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Reports;

/// <summary>
/// Laporan Arus Kas metode tidak langsung (PSAK 2 / IAS 7):
/// Laba bersih + penyesuaian non-kas + perubahan modal kerja + aktivitas investasi + pendanaan,
/// disertai rekonsiliasi saldo awal dan akhir Kas &amp; Setara Kas.
/// Journal entries of type "Opening Balance" within the period range are automatically shifted to the opening balance.
/// </summary>
public sealed class CashFlowReport(ILedgerReader ledger, IDocumentStore store, TimeProvider clock) : IReportProvider
{
    public string Name => "erp-cash-flow";
    public string Title => "Cash Flow Statement";
    public string Description => "Indirect method cash flow statement (PSAK 2 / IAS 7): net profit adjusted for non-cash items, working capital changes, investing, and financing activities with cash balance reconciliation.";
    public string DocType => "Account";

    public IReadOnlyList<ReportFilterDef> Filters { get; } =
    [
        new("from", "From date", "Date"),
        new("to", "To date", "Date"),
        new("detail", "Detail level", "Select", ["Grouped", "By Account"]),
    ];

    public async Task<ReportResult> RunAsync(UserContext user, IReadOnlyDictionary<string, string?> f, DocumentService documents, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var to = Rpt.DateOf(f, "to") ?? Rpt.Today(clock);
        var from = Rpt.DateOf(f, "from") ?? new DateOnly(to.Year, 1, 1);
        var byAccount = string.Equals(Rpt.Opt(f, "detail"), "By Account", StringComparison.OrdinalIgnoreCase);

        var accounts = await Rpt.AccountsAsync(m, ct);
        var periodBal = await Rpt.BalancesAsync(ledger, m, user.TenantId, from, to, excludeClosing: true, ct);
        var openBal = await Rpt.BalancesAsync(ledger, m, user.TenantId, null, from.AddDays(-1), excludeClosing: false, ct);
        var closeBal = await Rpt.BalancesAsync(ledger, m, user.TenantId, null, to, excludeClosing: false, ct);

        // Shift "Opening Balance" journal entries within [from, to] to opening balance so they are not counted as cash flow movements
        var openingJeBal = await Rpt.OpeningJournalBalancesAsync(ledger, m, user.TenantId, from, to, ct);
        var hasOpeningJeInPeriod = openingJeBal.Values.Any(v => v.Dr != 0m || v.Cr != 0m);
        if (hasOpeningJeInPeriod)
            Rpt.ShiftOpeningBalances(openBal, periodBal, openingJeBal);

        string Root(string code) => accounts.TryGetValue(code, out var a) ? a.Data.Str("root_type") ?? "" : "";

        // 1. Laba / Rugi Bersih periode berjalan: SUM(Cr - Dr) pada akun Income & Expense
        var netIncome = periodBal
            .Where(kv => Root(kv.Key) is "Income" or "Expense")
            .Sum(kv => kv.Value.Cr - kv.Value.Dr);

        // 2. Klasifikasi mutasi akun Neraca non-kas dengan rumus seragam: Cash Impact = Cr - Dr
        var operatingNonCash = new List<(string Code, string Group, decimal Amount)>();
        var operatingWorkingCapital = new List<(string Code, string Group, decimal Amount)>();
        var investing = new List<(string Code, string Group, decimal Amount)>();
        var financing = new List<(string Code, string Group, decimal Amount)>();
        var unmapped = new List<(string Code, string Group, decimal Amount)>();

        foreach (var (code, (dr, cr)) in periodBal.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var root = Root(code);
            if (root is not ("Asset" or "Liability" or "Equity")) continue;

            var impact = cr - dr;
            if (impact == 0m) continue;

            accounts.TryGetValue(code, out var accDoc);
            var section = ResolveSection(accDoc);
            if (section is "Cash and Equivalents" or "Excluded") continue;

            var group = ResolveGroup(accDoc, code, section);
            switch (section)
            {
                case "Operating - Non-Cash":
                    operatingNonCash.Add((code, group, impact));
                    break;
                case "Operating - Working Capital":
                    operatingWorkingCapital.Add((code, group, impact));
                    break;
                case "Investing":
                    investing.Add((code, group, impact));
                    break;
                case "Financing":
                    financing.Add((code, group, impact));
                    break;
                default:
                    unmapped.Add((code, group, impact));
                    break;
            }
        }

        // 3. Saldo Awal & Saldo Akhir Kas & Setara Kas: SUM(Dr - Cr)
        bool IsCashAccount(string code) =>
            accounts.TryGetValue(code, out var a) && ResolveSection(a) == "Cash and Equivalents";

        var openingCash = openBal.Where(kv => IsCashAccount(kv.Key)).Sum(kv => kv.Value.Dr - kv.Value.Cr);
        var endingCash = closeBal.Where(kv => IsCashAccount(kv.Key)).Sum(kv => kv.Value.Dr - kv.Value.Cr);
        var cashCodes = openBal.Keys.Concat(closeBal.Keys)
            .Where(IsCashAccount)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();

        var rows = new List<Dictionary<string, object?>>();

        // --- OPERATING ACTIVITIES ---
        rows.Add(SectionHeader("OPERATING ACTIVITIES"));

        var pnlUrl = $"/reports/erp-profit-and-loss?from={D.Iso(from)}&to={D.Iso(to)}";
        var netIncomeRow = Rpt.Row(("label", "    Net profit (loss)"), ("amount", netIncome));
        netIncomeRow["__link:label"] = pnlUrl;
        netIncomeRow["__link:amount"] = pnlUrl;
        rows.Add(netIncomeRow);

        var totalNonCash = AppendLines(rows, operatingNonCash, accounts, from, to, byAccount);
        var totalWorkingCapital = AppendLines(rows, operatingWorkingCapital, accounts, from, to, byAccount);
        var netOperating = netIncome + totalNonCash + totalWorkingCapital;
        rows.Add(SubtotalRow("Net cash from operating activities", netOperating));

        // --- INVESTING ACTIVITIES ---
        rows.Add(SectionHeader("INVESTING ACTIVITIES"));
        var netInvesting = AppendLines(rows, investing, accounts, from, to, byAccount);
        rows.Add(SubtotalRow("Net cash from investing activities", netInvesting));

        // --- FINANCING ACTIVITIES ---
        rows.Add(SectionHeader("FINANCING ACTIVITIES"));
        var netFinancing = AppendLines(rows, financing, accounts, from, to, byAccount);
        rows.Add(SubtotalRow("Net cash from financing activities", netFinancing));

        // --- UNMAPPED (hanya tampil jika ada akun Neraca aktif yang belum dipetakan) ---
        decimal netUnmapped = 0m;
        if (unmapped.Count > 0)
        {
            rows.Add(SectionHeader("UNMAPPED BALANCE SHEET MOVEMENTS"));
            netUnmapped = AppendLines(rows, unmapped, accounts, from, to, byAccount);
            rows.Add(SubtotalRow("Total unmapped movements (assign Cash flow section on Account)", netUnmapped));
        }

        // --- RECONCILIATION ---
        var netChange = netOperating + netInvesting + netFinancing + netUnmapped;
        var netChangeRow = Rpt.Row(("label", "Net increase (decrease) in cash and equivalents"), ("amount", netChange));
        netChangeRow["__row_class"] = "report-summary-total";
        rows.Add(netChangeRow);

        var openAsOf = hasOpeningJeInPeriod ? from : from.AddDays(-1);
        var openLabel = hasOpeningJeInPeriod
            ? $"Cash and equivalents at beginning of period ({D.Iso(from)} incl. opening entries)"
            : $"Cash and equivalents at beginning of period ({D.Iso(from.AddDays(-1))})";
        var openRow = Rpt.Row(("label", openLabel), ("amount", openingCash));
        openRow["__link:label"] = $"/reports/erp-balance-sheet?as_of={D.Iso(openAsOf)}";
        openRow["__link:amount"] = CashGlUrl(cashCodes, openAsOf) ?? $"/reports/erp-balance-sheet?as_of={D.Iso(openAsOf)}";
        rows.Add(openRow);

        var closeRow = Rpt.Row(("label", $"Cash and equivalents at end of period ({D.Iso(to)})"), ("amount", endingCash));
        closeRow["__link:label"] = $"/reports/erp-balance-sheet?as_of={D.Iso(to)}";
        closeRow["__link:amount"] = CashGlUrl(cashCodes, to) ?? $"/reports/erp-balance-sheet?as_of={D.Iso(to)}";
        closeRow["__row_class"] = "report-summary-total";
        rows.Add(closeRow);

        var variance = (openingCash + netChange) - endingCash;
        var checkLabel = variance == 0m
            ? "Check: reconciled (Opening + Net Change = Ending Cash)"
            : "Check: VARIANCE (check Excluded accounts or unbalanced GL)";
        rows.Add(SubtotalRow(checkLabel, variance));

        return new ReportResult([new("label", "Cash Flow Activity"), new("amount", "Amount", "Currency")], rows);
    }

    private static string? CashGlUrl(List<string> cashCodes, DateOnly asOf) => cashCodes.Count switch
    {
        0 => null,
        1 => $"/reports/erp-general-ledger?account={Uri.EscapeDataString(cashCodes[0])}&to={D.Iso(asOf)}",
        _ => $"/reports/erp-general-ledger?accounts={Uri.EscapeDataString(string.Join(",", cashCodes))}&to={D.Iso(asOf)}",
    };

    private static string PeriodGlUrl(List<string> codes, DateOnly from, DateOnly to) => codes.Count == 1
        ? $"/reports/erp-general-ledger?account={Uri.EscapeDataString(codes[0])}&from={D.Iso(from)}&to={D.Iso(to)}&exclude_closing=true&exclude_opening=true"
        : $"/reports/erp-general-ledger?accounts={Uri.EscapeDataString(string.Join(",", codes))}&from={D.Iso(from)}&to={D.Iso(to)}&exclude_closing=true&exclude_opening=true";

    private static decimal AppendLines(
        List<Dictionary<string, object?>> rows,
        List<(string Code, string Group, decimal Amount)> items,
        Dictionary<string, Document> accounts,
        DateOnly from,
        DateOnly to,
        bool byAccount)
    {
        decimal total = 0m;
        if (byAccount)
        {
            foreach (var item in items.OrderBy(i => i.Code, StringComparer.Ordinal))
            {
                total += item.Amount;
                var url = PeriodGlUrl([item.Code], from, to);
                var row = Rpt.Row(("label", $"    {Rpt.AccountLabel(accounts, item.Code)}"), ("amount", item.Amount));
                row["__link:label"] = url;
                row["__link:amount"] = url;
                rows.Add(row);
            }
            return total;
        }

        foreach (var g in items.GroupBy(i => i.Group, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var sum = g.Sum(x => x.Amount);
            if (sum == 0m) continue;
            total += sum;
            var codes = g.Select(x => x.Code).Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToList();
            var url = PeriodGlUrl(codes, from, to);
            var row = Rpt.Row(("label", $"    {g.Key}"), ("amount", sum));
            row["__link:label"] = url;
            row["__link:amount"] = url;
            rows.Add(row);
        }
        return total;
    }

    private static Dictionary<string, object?> SectionHeader(string title)
    {
        var row = Rpt.Row(("label", title), ("amount", null));
        row["__row_class"] = "report-summary";
        return row;
    }

    private static Dictionary<string, object?> SubtotalRow(string title, decimal amount)
    {
        var row = Rpt.Row(("label", title), ("amount", amount));
        row["__row_class"] = "report-summary";
        return row;
    }

    private static string ResolveSection(Document? account)
    {
        if (account is null) return "Unmapped";
        var explicitSection = account.Data.Str("cash_flow_section");
        if (!string.IsNullOrWhiteSpace(explicitSection)) return explicitSection;

        return account.Data.Str("account_type") switch
        {
            "Cash" or "Bank" => "Cash and Equivalents",
            "Accumulated Depreciation" => "Operating - Non-Cash",
            "Receivable" or "Payable" or "Advance" or "Inventory" or "Prepaid Expense"
                or "Tax" or "Accrual" or "Unearned Revenue" => "Operating - Working Capital",
            "Fixed Asset" or "Capital Work in Progress" => "Investing",
            "Capital" or "Retained Earnings" => "Financing",
            _ => "Unmapped",
        };
    }

    private static string ResolveGroup(Document? account, string code, string section)
    {
        var explicitGroup = account?.Data.Str("cash_flow_group");
        if (!string.IsNullOrWhiteSpace(explicitGroup)) return explicitGroup;

        var accType = account?.Data.Str("account_type");
        return accType switch
        {
            "Accumulated Depreciation" => "Depreciation & Amortization",
            "Receivable" => "Change in Accounts Receivable",
            "Payable" => "Change in Accounts Payable",
            "Inventory" => "Change in Inventory",
            "Prepaid Expense" => "Change in Prepaid Expenses",
            "Advance" => "Change in Advances",
            "Tax" => "Change in Tax Balances",
            "Accrual" => "Change in Accrued Liabilities",
            "Unearned Revenue" => "Change in Unearned Revenue",
            "Fixed Asset" or "Capital Work in Progress" => "Purchase / Disposal of Fixed Assets",
            "Capital" => "Issuance / Changes in Share Capital",
            "Retained Earnings" => "Dividends & Retained Earnings Adjustments",
            _ => account?.Data.Str("account_name") ?? code,
        };
    }
}
