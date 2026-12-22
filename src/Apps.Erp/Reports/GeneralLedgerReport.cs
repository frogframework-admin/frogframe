using Apps.Erp.Hooks;
using Framework.Accounting;
using Framework.Documents;
using Framework.Jobs;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Reports;

/// <summary>General ledger: opening balance, period GL entries with running balance (or P&amp;L net amount), period total, and closing balance.</summary>
public sealed class GeneralLedgerReport(ILedgerReader ledger, IDocumentStore store, TimeProvider clock) : IReportProvider
{
    public string Name => "erp-general-ledger";
    public string Title => "General Ledger";
    public string Description => "Opening balance, posted GL entries in the selected period with running balance, period totals, and closing balance.";
    public string DocType => "Account";
    public IReadOnlyList<ReportFilterDef> Filters { get; } =
    [
        new("account", "Account", "Data"),
        new("accounts", "Accounts (comma-separated)", "Data"),
        new("root_type", "Root type", "Select", ["Asset", "Liability", "Equity", "Income", "Expense"]),
        new("cost_center", "Cost center", "Data"),
        new("dim_key", "Dimension", "Select", ["project", "location", "sales_channel"]),
        new("dim_value", "Dimension value", "Data"),
        new("party_type", "Party type", "Select", ["Customer", "Vendor", "Employee"]),
        new("party", "Party", "Data"),
        new("from", "From date", "Date"),
        new("to", "To date", "Date"),
        new("exclude_closing", "Exclude closing", "Select", ["true", "false"]),
        new("exclude_opening", "Exclude opening", "Select", ["true", "false"]),
    ];

    public async Task<ReportResult> RunAsync(UserContext user, IReadOnlyDictionary<string, string?> f, DocumentService documents, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var to = Rpt.DateOf(f, "to") ?? Rpt.Today(clock);
        var account = Rpt.Opt(f, "account")?.Trim();
        var accountsParam = Rpt.Opt(f, "accounts")?.Trim();
        HashSet<string>? accountSet = null;
        if (!string.IsNullOrEmpty(accountsParam))
        {
            var parsed = accountsParam
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.Ordinal);
            if (parsed.Count == 1 && string.IsNullOrEmpty(account))
                account = parsed.First();
            else if (parsed.Count > 0)
                accountSet = parsed;
        }

        var rootType = Rpt.Opt(f, "root_type")?.Trim();
        var costCenter = Rpt.Opt(f, "cost_center")?.Trim();
        var dimKey = Rpt.Opt(f, "dim_key")?.Trim();
        var dimValue = Rpt.Opt(f, "dim_value")?.Trim();
        // Backward compatibility with ?channel=...
        var channelCompat = Rpt.Opt(f, "channel")?.Trim();
        if (string.IsNullOrEmpty(dimKey) && !string.IsNullOrEmpty(channelCompat))
        {
            dimKey = "sales_channel";
            dimValue = channelCompat;
        }

        var partyType = Rpt.Opt(f, "party_type")?.Trim();
        var party = Rpt.Opt(f, "party")?.Trim();
        var excludeClosing = string.Equals(Rpt.Opt(f, "exclude_closing"), "true", StringComparison.OrdinalIgnoreCase);
        var excludeOpening = string.Equals(Rpt.Opt(f, "exclude_opening"), "true", StringComparison.OrdinalIgnoreCase);

        var explicitFrom = Rpt.DateOf(f, "from");
        var from = explicitFrom;
        if (from is null && string.IsNullOrEmpty(account) && accountSet is null && string.IsNullOrEmpty(party))
            from = new DateOnly(to.Year, to.Month, 1);

        var accounts = await Rpt.AccountsAsync(m, ct);

        bool MatchesAccountMeta(string code)
        {
            if (accountSet is not null && !accountSet.Contains(code)) return false;
            if (string.IsNullOrEmpty(rootType)) return true;
            return accounts.TryGetValue(code, out var a) &&
                   string.Equals(a.Data.Str("root_type"), rootType, StringComparison.OrdinalIgnoreCase);
        }

        bool MatchesCostCenter(string? dept) =>
            string.IsNullOrEmpty(costCenter) ||
            (costCenter == "(none)" ? string.IsNullOrEmpty(dept) : dept == costCenter);

        bool MatchesParty(LedgerEntry e) =>
            (string.IsNullOrEmpty(partyType) || string.Equals(e.PartyType, partyType, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrEmpty(party) || string.Equals(e.Party, party, StringComparison.OrdinalIgnoreCase));

        var dimFallbackCache = new Dictionary<(string Type, string Name, string Key), string?>();
        async Task<bool> MatchesDimensionAsync(LedgerEntry e)
        {
            if (string.IsNullOrEmpty(dimKey) || string.IsNullOrEmpty(dimValue)) return true;
            string? val = null;
            if (e.Dimensions is not null && e.Dimensions.TryGetValue(dimKey, out var stored))
                val = stored;
            else
            {
                var cacheKey = (e.VoucherType, e.VoucherName, dimKey);
                if (!dimFallbackCache.TryGetValue(cacheKey, out val))
                {
                    var doc = await m.GetAsync(e.VoucherType, e.VoucherName, ct);
                    val = doc?.Data.Str(dimKey)?.Trim();
                    dimFallbackCache[cacheKey] = val;
                }
            }
            return dimValue == "(none)"
                ? string.IsNullOrEmpty(val)
                : string.Equals(val, dimValue, StringComparison.OrdinalIgnoreCase);
        }

        HashSet<string>? closingVouchers = null;
        if (excludeClosing)
        {
            closingVouchers = (await m.QueryAsync("PeriodClosingVoucher", [], ct, take: 1000))
                .Where(pcv => pcv.DocStatus != DocStatus.Draft)
                .Select(pcv => pcv.Name)
                .ToHashSet(StringComparer.Ordinal);
        }

        HashSet<string>? openingVouchers = null;
        if (excludeOpening)
            openingVouchers = await Rpt.OpeningVoucherNamesAsync(m, ct);

        bool IsExcludedVoucher(LedgerEntry e) =>
            (closingVouchers is not null && e.VoucherType == "PeriodClosingVoucher" && closingVouchers.Contains(e.VoucherName)) ||
            (openingVouchers is not null && e.VoucherType == "JournalEntry" && openingVouchers.Contains(e.VoucherName));

        var rawEntries = await ledger.GetEntriesAsync(user.TenantId, account, from, to, ct);
        var entries = new List<LedgerEntry>();
        foreach (var e in rawEntries)
        {
            if (MatchesAccountMeta(e.Account) && MatchesCostCenter(e.Department) && MatchesParty(e) && !IsExcludedVoucher(e) && await MatchesDimensionAsync(e))
                entries.Add(e);
        }

        var hasDimFilter = !string.IsNullOrEmpty(dimKey) && !string.IsNullOrEmpty(dimValue);
        decimal openNet = 0m;
        if (!excludeClosing && from is { } fromDate)
        {
            if (!string.IsNullOrEmpty(party) || !string.IsNullOrEmpty(partyType) || hasDimFilter)
            {
                var priorEntries = await ledger.GetEntriesAsync(user.TenantId, account, null, fromDate.AddDays(-1), ct);
                foreach (var e in priorEntries)
                {
                    if (MatchesAccountMeta(e.Account) && MatchesCostCenter(e.Department) && MatchesParty(e) && await MatchesDimensionAsync(e))
                        openNet += e.Debit - e.Credit;
                }
            }
            else
            {
                var prior = await ledger.GetBalancesAsync(user.TenantId, null, fromDate.AddDays(-1), ct);
                foreach (var b in prior)
                {
                    if ((string.IsNullOrEmpty(account) || b.Account == account) && MatchesAccountMeta(b.Account) && MatchesCostCenter(b.Department))
                        openNet += b.Debit - b.Credit;
                }
            }
        }

        if (openNet == 0m && entries.Count == 0)
            return new ReportResult(Columns(excludeClosing), []);

        var voucherCache = await LoadVoucherCacheAsync(user.TenantId, entries, ct);
        var accountLabel = !string.IsNullOrEmpty(account) ? Rpt.AccountLabel(accounts, account) : null;

        string AppendCommonParams(string url)
        {
            if (explicitFrom is { } ef) url += $"&from={D.Iso(ef)}";
            if (hasDimFilter) url += $"&dim_key={Uri.EscapeDataString(dimKey!)}&dim_value={Uri.EscapeDataString(dimValue!)}";
            if (excludeClosing) url += "&exclude_closing=true";
            if (excludeOpening) url += "&exclude_opening=true";
            return url;
        }

        string AccountFilterUrl(string code) =>
            AppendCommonParams($"/reports/erp-general-ledger?account={Uri.EscapeDataString(code)}&to={D.Iso(to)}");

        string? AgainstFilterUrl(LedgerEntry e)
        {
            if (!string.IsNullOrEmpty(e.Party))
            {
                var url = $"/reports/erp-general-ledger?party={Uri.EscapeDataString(e.Party)}&to={D.Iso(to)}";
                if (!string.IsNullOrEmpty(e.PartyType)) url += $"&party_type={Uri.EscapeDataString(e.PartyType)}";
                return AppendCommonParams(url);
            }
            var contra = ContraAccounts(e, voucherCache);
            return contra.Count == 1 ? AccountFilterUrl(contra[0]) : null;
        }

        if (excludeClosing)
            return BuildPeriodNetResult(entries, voucherCache, accounts, rootType, accountLabel, from, to, AccountFilterUrl, AgainstFilterUrl);

        var openRemarks = from is { } fd2
            ? (explicitFrom is null
                ? $"Balance before {D.Iso(fd2)} (default month-to-date; set From date to override)"
                : $"Balance before {D.Iso(fd2)}")
            : $"Opening balance (all-time up to {D.Iso(to)})";

        var rows = new List<Dictionary<string, object?>>(entries.Count + 3)
        {
            Row(
                postingDate: from is { } fd ? D.Iso(fd) : null,
                account: accountLabel,
                voucherType: "Opening Balance",
                voucherNo: null,
                against: null,
                costCenter: costCenter,
                dimensions: hasDimFilter ? $"{dimKey}: {dimValue}" : null,
                remarks: openRemarks,
                debit: Math.Max(openNet, 0m),
                credit: Math.Max(-openNet, 0m),
                balanceKey: "running_balance",
                balanceValue: openNet,
                rowClass: "report-summary")
        };

        var running = openNet;
        decimal periodDr = 0m, periodCr = 0m;
        foreach (var e in entries)
        {
            running += e.Debit - e.Credit;
            periodDr += e.Debit;
            periodCr += e.Credit;

            var row = Row(
                postingDate: D.Iso(e.PostingDate),
                account: Rpt.AccountLabel(accounts, e.Account),
                voucherType: e.VoucherType,
                voucherNo: e.VoucherName,
                against: FormatAgainst(e, voucherCache, accounts),
                costCenter: e.Department,
                dimensions: FormatDimensions(e.Dimensions),
                remarks: e.Remarks,
                debit: e.Debit,
                credit: e.Credit,
                balanceKey: "running_balance",
                balanceValue: running);
            row["__link:account"] = AccountFilterUrl(e.Account);
            row["__link:voucher_no"] = $"/app/{Uri.EscapeDataString(e.VoucherType)}/{Uri.EscapeDataString(e.VoucherName)}";
            if (AgainstFilterUrl(e) is { } againstUrl) row["__link:against"] = againstUrl;
            rows.Add(row);
        }

        rows.Add(Row(
            postingDate: null,
            account: accountLabel,
            voucherType: "Total Period Movement",
            voucherNo: null,
            against: null,
            costCenter: costCenter,
            dimensions: null,
            remarks: from is { } fd3 ? $"{D.Iso(fd3)} to {D.Iso(to)}" : $"Up to {D.Iso(to)}",
            debit: periodDr,
            credit: periodCr,
            balanceKey: "running_balance",
            balanceValue: periodDr - periodCr,
            rowClass: "report-summary"));

        rows.Add(Row(
            postingDate: D.Iso(to),
            account: accountLabel,
            voucherType: "Closing Balance",
            voucherNo: null,
            against: null,
            costCenter: costCenter,
            dimensions: null,
            remarks: $"As of {D.Iso(to)}",
            debit: Math.Max(running, 0m),
            credit: Math.Max(-running, 0m),
            balanceKey: "running_balance",
            balanceValue: running,
            rowClass: "report-summary-total"));

        return new ReportResult(Columns(false), rows);
    }

    private static ReportResult BuildPeriodNetResult(
        List<LedgerEntry> entries,
        Dictionary<(string Type, string Name), IReadOnlyList<LedgerEntry>> voucherCache,
        Dictionary<string, Document> accounts,
        string? rootType,
        string? accountLabel,
        DateOnly? from,
        DateOnly to,
        Func<string, string> accountFilterUrl,
        Func<LedgerEntry, string?> againstFilterUrl)
    {
        var rows = new List<Dictionary<string, object?>>(entries.Count + 1);
        decimal totalDr = 0m, totalCr = 0m, totalNet = 0m;

        foreach (var e in entries)
        {
            var entryRoot = accounts.TryGetValue(e.Account, out var accDoc) ? accDoc.Data.Str("root_type") : rootType;
            var net = string.Equals(entryRoot, "Income", StringComparison.OrdinalIgnoreCase)
                ? e.Credit - e.Debit
                : e.Debit - e.Credit;
            totalDr += e.Debit;
            totalCr += e.Credit;
            totalNet += net;

            var row = Row(
                postingDate: D.Iso(e.PostingDate),
                account: Rpt.AccountLabel(accounts, e.Account),
                voucherType: e.VoucherType,
                voucherNo: e.VoucherName,
                against: FormatAgainst(e, voucherCache, accounts),
                costCenter: e.Department,
                dimensions: FormatDimensions(e.Dimensions),
                remarks: e.Remarks,
                debit: e.Debit,
                credit: e.Credit,
                balanceKey: "net_amount",
                balanceValue: net);
            row["__link:account"] = accountFilterUrl(e.Account);
            row["__link:voucher_no"] = $"/app/{Uri.EscapeDataString(e.VoucherType)}/{Uri.EscapeDataString(e.VoucherName)}";
            if (againstFilterUrl(e) is { } againstUrl) row["__link:against"] = againstUrl;
            rows.Add(row);
        }

        rows.Add(Row(
            postingDate: null,
            account: accountLabel,
            voucherType: "Total",
            voucherNo: null,
            against: null,
            costCenter: null,
            dimensions: null,
            remarks: from is { } fd ? $"{D.Iso(fd)} to {D.Iso(to)}" : $"Up to {D.Iso(to)}",
            debit: totalDr,
            credit: totalCr,
            balanceKey: "net_amount",
            balanceValue: totalNet,
            rowClass: "report-summary-total"));

        return new ReportResult(Columns(true), rows);
    }

    private async Task<Dictionary<(string Type, string Name), IReadOnlyList<LedgerEntry>>> LoadVoucherCacheAsync(
        string tenantId, IReadOnlyList<LedgerEntry> entries, CancellationToken ct)
    {
        var cache = new Dictionary<(string Type, string Name), IReadOnlyList<LedgerEntry>>();
        foreach (var key in entries.Select(e => (e.VoucherType, e.VoucherName)).Distinct().Take(500))
            cache[key] = await ledger.GetVoucherAsync(tenantId, key.VoucherType, key.VoucherName, ct);
        return cache;
    }

    private static List<string> ContraAccounts(
        LedgerEntry e,
        Dictionary<(string Type, string Name), IReadOnlyList<LedgerEntry>> voucherCache)
    {
        if (!voucherCache.TryGetValue((e.VoucherType, e.VoucherName), out var voucherLines))
            return [];
        var sameVersion = voucherLines.Where(x => x.VoucherVersion == e.VoucherVersion && x.Account != e.Account).ToList();
        var opposite = sameVersion.Where(x => e.Debit > 0 ? x.Credit > 0 : x.Debit > 0).ToList();
        return (opposite.Count > 0 ? opposite : sameVersion)
            .Select(x => x.Account)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static string? FormatAgainst(
        LedgerEntry e,
        Dictionary<(string Type, string Name), IReadOnlyList<LedgerEntry>> voucherCache,
        Dictionary<string, Document> accounts)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(e.Party))
            parts.Add(string.IsNullOrEmpty(e.PartyType) ? e.Party : $"{e.PartyType}: {e.Party}");

        var contra = ContraAccounts(e, voucherCache);
        if (contra.Count > 0)
        {
            var shown = contra.Take(2).Select(c => Rpt.AccountLabel(accounts, c));
            var text = string.Join(", ", shown);
            if (contra.Count > 2) text += $" (+{contra.Count - 2} more)";
            parts.Add(text);
        }

        if (!string.IsNullOrEmpty(e.AgainstVoucherName))
        {
            var av = string.IsNullOrEmpty(e.AgainstVoucherType) ? e.AgainstVoucherName : $"{e.AgainstVoucherType} {e.AgainstVoucherName}";
            parts.Add(av);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? FormatDimensions(IReadOnlyDictionary<string, string>? dimensions) =>
        dimensions is null || dimensions.Count == 0
            ? null
            : string.Join(" · ", dimensions.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}: {kv.Value}"));

    private static string? Clip(string? text, int maxLen = 48) =>
        string.IsNullOrEmpty(text) || text.Length <= maxLen ? text : string.Concat(text.AsSpan(0, maxLen - 1), "…");

    private static Dictionary<string, object?> Row(
        string? postingDate, string? account, string? voucherType, string? voucherNo,
        string? against, string? costCenter, string? dimensions, string? remarks, decimal debit, decimal credit,
        string balanceKey, decimal balanceValue, string? rowClass = null)
    {
        var row = Rpt.Row(
            ("posting_date", postingDate),
            ("account", account),
            ("voucher_type", voucherType),
            ("voucher_no", voucherNo),
            ("against", Clip(against, 40)),
            ("cost_center", costCenter),
            ("dimensions", Clip(dimensions, 36)),
            ("remarks", Clip(remarks, 44)),
            ("debit", debit),
            ("credit", credit),
            (balanceKey, balanceValue));
        if (rowClass is not null) row["__row_class"] = rowClass;
        return row;
    }

    private static IReadOnlyList<ReportColumn> Columns(bool periodNet) =>
    [
        new("posting_date", "Posting Date"),
        new("account", "Account"),
        new("voucher_type", "Voucher Type"),
        new("voucher_no", "Voucher No"),
        new("against", "Against Account / Party"),
        new("cost_center", "Cost Center"),
        new("dimensions", "Dimensions"),
        new("remarks", "Remarks"),
        new("debit", "Debit", "Currency"),
        new("credit", "Credit", "Currency"),
        periodNet ? new("net_amount", "Net Amount", "Currency") : new("running_balance", "Running Balance", "Currency"),
    ];
}
