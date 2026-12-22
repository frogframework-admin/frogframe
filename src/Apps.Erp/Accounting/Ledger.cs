using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Framework.Documents;
using Framework.Persistence;

namespace Framework.Accounting;

/// <summary>
/// Satu baris buku besar yang diajukan hook (mis. saat dokumen di-submit). Identitas voucher (DocType, nama, versi)
/// diisi otomatis dari dokumen yang sedang disimpan. Baris ditulis dalam TRANSAKSI YANG SAMA dengan dokumen.
/// </summary>
public sealed record LedgerLine(
    DateOnly PostingDate, string Account, decimal Debit, decimal Credit,
    string? PartyType = null, string? Party = null,
    string? AgainstVoucherType = null, string? AgainstVoucherName = null,
    string? Department = null, string? Remarks = null, Guid? ReversalOf = null,
    IReadOnlyDictionary<string, string>? Dimensions = null);

/// <summary>Baris buku besar yang sudah tersimpan (append-only).</summary>
public sealed record LedgerEntry(
    Guid Id, string TenantId, long Seq, DateOnly PostingDate, string PeriodId, string Account, decimal Debit, decimal Credit,
    string VoucherType, string VoucherName, int VoucherVersion, int LineNumber,
    string? PartyType, string? Party, string? AgainstVoucherType, string? AgainstVoucherName,
    string? Department, string? Remarks, Guid? ReversalOf, string PrevHash, string EntryHash, string CreatedBy, DateTimeOffset CreatedAt,
    IReadOnlyDictionary<string, string>? Dimensions = null);

/// <summary>Jumlah mutasi satu akun (per department/dimensi) dalam rentang tanggal.</summary>
public sealed record LedgerBalance(string Account, string? Department, decimal Debit, decimal Credit)
{
    public decimal Net => Debit - Credit;
}

/// <summary>Hasil verifikasi rantai hash: null bila utuh, atau seq pertama yang tidak cocok beserta alasannya.</summary>
public sealed record ChainBreak(long Seq, string Reason);

public interface ILedgerReader
{
    Task<IReadOnlyList<LedgerEntry>> GetVoucherAsync(string tenantId, string voucherType, string voucherName, CancellationToken ct = default);
    Task<ChainBreak?> VerifyChainAsync(string tenantId, CancellationToken ct = default);
    Task<bool> AccountUsedAsync(string tenantId, string account, CancellationToken ct = default);
    Task<IReadOnlyList<LedgerEntry>> GetAgainstAsync(string tenantId, string againstType, string againstName, CancellationToken ct = default);
    Task<IReadOnlyList<LedgerBalance>> GetBalancesAsync(string tenantId, DateOnly? from, DateOnly to, CancellationToken ct = default);
    Task<IReadOnlyList<LedgerEntry>> GetEntriesAsync(string tenantId, string? account, DateOnly? from, DateOnly to, CancellationToken ct = default);
}

public sealed class LedgerException(string message) : Exception(message);

public sealed record LedgerPosting(IReadOnlyList<LedgerLine> Lines) : IUnitOfWorkExtension;

public static class Ledger
{
    public const string PeriodDocType = "AccountingPeriod";
    public static readonly string[] OpenPeriodStatuses = ["Open", "Terbuka"];
    public static bool IsOpenPeriodStatus(object? status) => status is string s && Array.IndexOf(OpenPeriodStatuses, s) >= 0;
    public const string AccountDocType = "Account";
    public const string InMemoryEntryDocType = "_ErpLedgerEntry";
    public const string Genesis = "0000000000000000000000000000000000000000000000000000000000000000";

    public static void ValidateShape(IReadOnlyList<(Document Voucher, LedgerLine Line)> lines)
    {
        var errors = new List<FieldError>();
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i].Line;
            var p = $"ledger[{i}]";
            if (string.IsNullOrWhiteSpace(l.Account)) errors.Add(new(p, "Akun wajib diisi"));
            if (l.Debit < 0 || l.Credit < 0) errors.Add(new(p, "Debit dan kredit tidak boleh negatif"));
            if ((l.Debit > 0) == (l.Credit > 0)) errors.Add(new(p, "Setiap baris harus berisi debit ATAU kredit (tidak boleh keduanya atau kosong)"));
            if (decimal.Round(l.Debit, 2) != l.Debit || decimal.Round(l.Credit, 2) != l.Credit) errors.Add(new(p, "Nilai maksimal 2 desimal"));
        }
        foreach (var g in lines.GroupBy(x => (x.Voucher.DocType, x.Voucher.Name, x.Voucher.Version)))
        {
            var d = g.Sum(x => x.Line.Debit); var c = g.Sum(x => x.Line.Credit);
            if (d != c) errors.Add(new("ledger", $"Jurnal {g.Key.DocType} {g.Key.Name} tidak seimbang: debit {d:N2} ≠ kredit {c:N2}"));
        }
        if (errors.Count > 0) throw new ValidationFailedException(errors);
    }

    public static IReadOnlyDictionary<string, string>? NormalizeDimensions(IReadOnlyDictionary<string, string>? dimensions)
    {
        if (dimensions is null || dimensions.Count == 0) return null;
        var norm = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in dimensions)
        {
            var key = k?.Trim();
            var val = v?.Trim();
            if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(val))
                norm[key] = val;
        }
        return norm.Count == 0 ? null : norm;
    }

    public static string DimensionKey(IReadOnlyDictionary<string, string>? dimensions)
    {
        var norm = NormalizeDimensions(dimensions);
        return norm is null ? "" : string.Join(';', norm.Select(kv => $"{kv.Key}={kv.Value}"));
    }

    public static string DimensionsToJson(IReadOnlyDictionary<string, string>? dimensions)
    {
        var norm = NormalizeDimensions(dimensions);
        return norm is null ? "{}" : JsonSerializer.Serialize(norm);
    }

    public static IReadOnlyDictionary<string, string>? ParseDimensions(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "{}") return null;
        var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        return NormalizeDimensions(dict);
    }

    public static string Canonical(string tenantId, long seq, DateOnly date, string period, string account, decimal debit, decimal credit,
        string voucherType, string voucherName, int voucherVersion, int lineNumber, string? partyType, string? party,
        string? againstType, string? againstName, string? department, string? remarks, Guid? reversalOf,
        IReadOnlyDictionary<string, string>? dimensions = null)
    {
        var baseStr = string.Join('\u001f', tenantId, seq.ToString(CultureInfo.InvariantCulture), date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            period, account, debit.ToString("F2", CultureInfo.InvariantCulture), credit.ToString("F2", CultureInfo.InvariantCulture),
            voucherType, voucherName, voucherVersion.ToString(CultureInfo.InvariantCulture), lineNumber.ToString(CultureInfo.InvariantCulture),
            partyType ?? "", party ?? "", againstType ?? "", againstName ?? "", department ?? "", remarks ?? "", reversalOf?.ToString() ?? "");
        var dimKey = DimensionKey(dimensions);
        return dimKey.Length == 0 ? baseStr : baseStr + "\u001f" + dimKey;
    }

    public static string Hash(string prevHash, string canonical) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prevHash + "|" + canonical))).ToLowerInvariant();

    public static string CanonicalOf(LedgerEntry e) => Canonical(e.TenantId, e.Seq, e.PostingDate, e.PeriodId, e.Account, e.Debit, e.Credit,
        e.VoucherType, e.VoucherName, e.VoucherVersion, e.LineNumber, e.PartyType, e.Party, e.AgainstVoucherType, e.AgainstVoucherName,
        e.Department, e.Remarks, e.ReversalOf, e.Dimensions);

    public static ChainBreak? Verify(IEnumerable<LedgerEntry> ordered)
    {
        var prev = Genesis; long expectSeq = 1;
        foreach (var e in ordered)
        {
            if (e.Seq != expectSeq) return new(expectSeq, $"Nomor urut hilang: diharapkan {expectSeq}, ditemukan {e.Seq}");
            if (e.PrevHash != prev) return new(e.Seq, "prev_hash tidak cocok dengan baris sebelumnya");
            if (Hash(prev, CanonicalOf(e)) != e.EntryHash) return new(e.Seq, "Isi baris berubah (entry_hash tidak cocok)");
            prev = e.EntryHash; expectSeq++;
        }
        return null;
    }

    public static string? OpenItemViolation(IEnumerable<(string AgainstType, string AgainstName, string Account, string VoucherName, decimal Debit, decimal Credit)> lines,
        IEnumerable<(string AgainstType, string AgainstName, string Account)> touched)
    {
        var all = lines.ToList();
        foreach (var key in touched.Distinct())
        {
            var rows = all.Where(l => l.AgainstType == key.AgainstType && l.AgainstName == key.AgainstName && l.Account == key.Account).ToList();
            var own = rows.Where(r => r.VoucherName == key.AgainstName).Sum(r => r.Debit - r.Credit);
            var total = rows.Sum(r => r.Debit - r.Credit);
            if (own > 0 && total < 0 || own < 0 && total > 0 || own == 0 && total != 0)
                return $"Pembayaran melebihi sisa tagihan {key.AgainstType} {key.AgainstName}";
        }
        return null;
    }

    public static IReadOnlyList<LedgerLine> Reversal(IEnumerable<LedgerEntry> original, DateOnly postingDate) =>
        original.Where(e => e.ReversalOf is null)
            .Select(e => new LedgerLine(postingDate, e.Account, e.Credit, e.Debit, e.PartyType, e.Party, e.AgainstVoucherType, e.AgainstVoucherName,
                e.Department, $"Pembalikan {e.VoucherType} {e.VoucherName}", e.Id, e.Dimensions)).ToList();
}
