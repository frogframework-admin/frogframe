using Apps.Erp.Hooks;
using Framework.Accounting;
using Framework.Documents;
using Framework.Persistence;

namespace Apps.Erp.Reports;

internal static class Rpt
{
    public static DateOnly? DateOf(IReadOnlyDictionary<string, string?> f, string key) =>
        f.GetValueOrDefault(key) is { Length: > 0 } s && DateOnly.TryParse(s[..Math.Min(10, s.Length)], out var d) ? d : null;

    public static string? Opt(IReadOnlyDictionary<string, string?> f, string key) => f.GetValueOrDefault(key) is { Length: > 0 } s ? s : null;

    public static DateOnly Today(TimeProvider clock) => DateOnly.FromDateTime(clock.GetLocalNow().Date);

    public static Dictionary<string, object?> Row(params (string Key, object? Value)[] cells) => cells.ToDictionary(c => c.Key, c => c.Value);

    /// <summary>Akun (master) per kode: nama, root type, report type, grup.</summary>
    public static async Task<Dictionary<string, Document>> AccountsAsync(Masters m, CancellationToken ct) =>
        (await m.QueryAsync("Account", [], ct, take: 10_000)).ToDictionary(a => a.Name, StringComparer.Ordinal);

    /// <summary>
    /// Saldo per akun dalam [from, to]. Bila excludeClosing, jurnal Tutup Buku Tahunan dikeluarkan supaya laba rugi periode
    /// yang mencakup akhir tahun buku tidak menjadi nol (PCV menolkan akun laba rugi ke laba ditahan).
    /// </summary>
    public static async Task<Dictionary<string, (decimal Dr, decimal Cr)>> BalancesAsync(ILedgerReader ledger, Masters m, string tenant,
        DateOnly? from, DateOnly to, bool excludeClosing, CancellationToken ct)
    {
        var map = new Dictionary<string, (decimal Dr, decimal Cr)>(StringComparer.Ordinal);
        foreach (var b in await ledger.GetBalancesAsync(tenant, from, to, ct))
        {
            var cur = map.GetValueOrDefault(b.Account);
            map[b.Account] = (cur.Dr + b.Debit, cur.Cr + b.Credit);
        }
        if (!excludeClosing) return map;
        foreach (var pcv in await m.QueryAsync("PeriodClosingVoucher", [], ct, take: 1000))
        {
            if (pcv.DocStatus == DocStatus.Draft) continue;
            foreach (var e in await ledger.GetVoucherAsync(tenant, "PeriodClosingVoucher", pcv.Name, ct))
            {
                if (e.PostingDate > to || (from is { } f && e.PostingDate < f)) continue;
                var cur = map.GetValueOrDefault(e.Account);
                map[e.Account] = (cur.Dr - e.Debit, cur.Cr - e.Credit); // pembalik PCV yang dibatalkan ikut ternetral
            }
        }
        return map;
    }

    /// <summary>
    /// Names of JournalEntry documents of type "Opening Balance" (excluding Draft).
    /// Used to separate opening balances from current-period movements in Cash Flow, Changes in Equity, and GL drill-down.
    /// </summary>
    public static async Task<HashSet<string>> OpeningVoucherNamesAsync(Masters m, CancellationToken ct)
    {
        var jes = await m.QueryAsync("JournalEntry", [new FilterClause("voucher_type", "=", "Opening Balance")], ct, take: 1000);
        return jes.Where(j => j.DocStatus != DocStatus.Draft)
            .Select(j => j.Name)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Ledger movements from JournalEntry documents of type "Opening Balance" falling within [from, to].
    /// In Cash Flow and Changes in Equity, these balances are shifted from period movements to the opening balance.
    /// </summary>
    public static async Task<Dictionary<string, (decimal Dr, decimal Cr)>> OpeningJournalBalancesAsync(
        ILedgerReader ledger, Masters m, string tenant, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var map = new Dictionary<string, (decimal Dr, decimal Cr)>(StringComparer.Ordinal);
        foreach (var name in await OpeningVoucherNamesAsync(m, ct))
        {
            foreach (var e in await ledger.GetVoucherAsync(tenant, "JournalEntry", name, ct))
            {
                if (e.PostingDate < from || e.PostingDate > to) continue;
                var cur = map.GetValueOrDefault(e.Account);
                map[e.Account] = (cur.Dr + e.Debit, cur.Cr + e.Credit);
            }
        }
        return map;
    }

    /// <summary>Shifts Opening Balance JE amounts from periodBal to openBal in a balanced manner.</summary>
    public static void ShiftOpeningBalances(
        Dictionary<string, (decimal Dr, decimal Cr)> openBal,
        Dictionary<string, (decimal Dr, decimal Cr)> periodBal,
        Dictionary<string, (decimal Dr, decimal Cr)> openingJeBal)
    {
        foreach (var (acc, (dr, cr)) in openingJeBal)
        {
            if (dr == 0m && cr == 0m) continue;
            var o = openBal.GetValueOrDefault(acc);
            openBal[acc] = (o.Dr + dr, o.Cr + cr);

            var p = periodBal.GetValueOrDefault(acc);
            periodBal[acc] = (p.Dr - dr, p.Cr - cr);
        }
    }

    public static string AccountLabel(Dictionary<string, Document> accounts, string code) =>
        accounts.TryGetValue(code, out var a) && a.Data.Str("account_name") is { } n ? $"{code} {n}" : code;
}
