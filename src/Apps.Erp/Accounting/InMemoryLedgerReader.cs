using Framework.Accounting;
using Framework.Documents;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Accounting;

public sealed class InMemoryLedgerReader(IDocumentStore store) : ILedgerReader
{
    private async Task<List<LedgerEntry>> EntriesAsync(string tenantId, CancellationToken ct)
    {
        var result = await store.QueryAsync(new StoreQuery(tenantId, Ledger.InMemoryEntryDocType, RowScope.All, [], null, [], [], 0, int.MaxValue), ct);
        return result.Items.Select(d => d.Data.GetValueOrDefault("entry")).OfType<LedgerEntry>().OrderBy(e => e.Seq).ToList();
    }

    public async Task<IReadOnlyList<LedgerEntry>> GetVoucherAsync(string tenantId, string voucherType, string voucherName, CancellationToken ct = default) =>
        (await EntriesAsync(tenantId, ct)).Where(e => e.VoucherType == voucherType && e.VoucherName == voucherName).ToList();

    public async Task<IReadOnlyList<OpenBalance>> GetOpenBalancesAsync(string tenantId, string voucherType, string partyType, string? party, DateOnly? asOf, CancellationToken ct = default) =>
        (await EntriesAsync(tenantId, ct))
            .Where(e => e.AgainstVoucherType == voucherType && e.AgainstVoucherName is not null && e.PartyType == partyType && e.Party is not null
                        && (party is null || e.Party == party) && (asOf is null || e.PostingDate <= asOf))
            .GroupBy(e => (Voucher: e.AgainstVoucherName!, Party: e.Party!))
            .Select(g => (g.Key, Own: g.FirstOrDefault(e => e.VoucherType == voucherType && e.VoucherName == g.Key.Voucher), Rows: g))
            .Where(x => x.Own is not null)
            .Select(x => new OpenBalance(x.Key.Voucher, x.Key.Party, x.Rows.Where(e => e.Account == x.Own!.Account).Sum(e => e.Debit - e.Credit)))
            .Where(b => b.Net != 0).OrderBy(b => b.Voucher, StringComparer.Ordinal).ToList();

    public async Task<IReadOnlyList<VoucherBalance>> GetVoucherBalancesAsync(string tenantId, string account, DateOnly to, CancellationToken ct = default) =>
        (await EntriesAsync(tenantId, ct)).Where(e => e.Account == account && e.PostingDate <= to)
            .GroupBy(e => (e.VoucherType, e.VoucherName))
            .Select(g => new VoucherBalance(g.Key.VoucherType, g.Key.VoucherName, g.Sum(e => e.Debit - e.Credit)))
            .Where(b => b.Net != 0).OrderBy(b => b.Voucher, StringComparer.Ordinal).ToList();

    public async Task<ChainBreak?> VerifyChainAsync(string tenantId, CancellationToken ct = default) => Ledger.Verify(await EntriesAsync(tenantId, ct));

    public async Task<bool> AccountUsedAsync(string tenantId, string account, CancellationToken ct = default) =>
        (await EntriesAsync(tenantId, ct)).Any(e => e.Account == account);

    public async Task<IReadOnlyList<LedgerEntry>> GetAgainstAsync(string tenantId, string againstType, string againstName, CancellationToken ct = default) =>
        (await EntriesAsync(tenantId, ct)).Where(e => e.AgainstVoucherType == againstType && e.AgainstVoucherName == againstName).ToList();

    public async Task<IReadOnlyList<LedgerBalance>> GetBalancesAsync(string tenantId, DateOnly? from, DateOnly to, CancellationToken ct = default) =>
        (await EntriesAsync(tenantId, ct)).Where(e => e.PostingDate <= to && (from is null || e.PostingDate >= from))
            .GroupBy(e => (e.Account, e.Department))
            .OrderBy(g => g.Key.Account, StringComparer.Ordinal)
            .Select(g => new LedgerBalance(g.Key.Account, g.Key.Department, g.Sum(e => e.Debit), g.Sum(e => e.Credit)))
            .ToList();

    public async Task<IReadOnlyList<LedgerEntry>> GetEntriesAsync(string tenantId, string? account, DateOnly? from, DateOnly to, CancellationToken ct = default) =>
        (await EntriesAsync(tenantId, ct))
            .Where(e => e.PostingDate <= to && (from is null || e.PostingDate >= from) && (string.IsNullOrEmpty(account) || e.Account == account))
            .OrderBy(e => e.PostingDate)
            .ThenBy(e => e.Seq)
            .ToList();
}
