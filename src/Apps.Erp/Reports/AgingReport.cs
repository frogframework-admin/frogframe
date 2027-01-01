using Apps.Erp.Hooks;
using Framework.Accounting;
using Framework.Documents;
using Framework.Jobs;
using Framework.Metadata;
using Framework.Security;

namespace Apps.Erp.Reports;

/// <summary>Aging piutang/utang per tanggal dari buku besar: sisa tiap faktur (setelah pembayaran, nota, alokasi) per umur jatuh tempo, plus uang muka.</summary>
public abstract class AgingReport(ILedgerReader ledger, TimeProvider clock) : IReportProvider
{
    protected abstract string InvoiceDocType { get; }
    protected abstract string PartyType { get; }
    protected abstract string PartyField { get; }
    protected abstract bool DebitBalance { get; } // piutang bersaldo debit, utang bersaldo kredit
    public abstract string Name { get; }
    public abstract string Title { get; }
    public string Description => "Open amount per invoice as of a date (after payments, notes, and allocations), aged by due date; unallocated advances shown separately. Functional currency.";
    public string DocType => InvoiceDocType;
    public IReadOnlyList<ReportFilterDef> Filters =>
    [
        new("as_of", "As of date", "Date"),
        new("view", "View", "Select", ["Per invoice", "Per party"]),
        new("party", PartyType, "Data"),
        new("bucket", "Bucket", "Select", ["Not yet due", "1-30", "31-60", "61-90", "> 90", "Advance"]),
    ];

    private static readonly string[] Buckets = ["current", "d1_30", "d31_60", "d61_90", "d90_plus"];
    private static readonly string[] AllBuckets = ["current", "d1_30", "d31_60", "d61_90", "d90_plus", "advance"];

    private static readonly Dictionary<string, string> BucketLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["current"] = "Not yet due",
        ["d1_30"] = "1-30",
        ["d31_60"] = "31-60",
        ["d61_90"] = "61-90",
        ["d90_plus"] = "> 90",
        ["advance"] = "Advance",
    };

    private static string? ResolveBucketKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        if (BucketLabels.ContainsKey(trimmed)) return trimmed.ToLowerInvariant();
        foreach (var (key, label) in BucketLabels)
            if (string.Equals(label, trimmed, StringComparison.OrdinalIgnoreCase))
                return key;
        return null;
    }

    private static string Bucket(int daysOverdue) => daysOverdue switch
    {
        <= 0 => "current", <= 30 => "d1_30", <= 60 => "d31_60", <= 90 => "d61_90", _ => "d90_plus",
    };

    /// <summary>Unsettled vouchers as of the date with their open amount (positive = owed), read from the ledger in one query; the documents with the permissions of the user.</summary>
    private async Task<List<(Document Doc, decimal Open)>> OpenAsOfAsync(UserContext user, DocumentService documents, string type, DateOnly asOf, CancellationToken ct)
    {
        var open = (await ledger.GetOpenBalancesAsync(user.TenantId, type, PartyType, null, asOf, ct)).ToDictionary(b => (b.Voucher, b.Party), b => DebitBalance ? b.Net : -b.Net);
        var result = new List<(Document Doc, decimal Open)>();
        foreach (var part in open.Keys.Select(k => k.Voucher).Distinct(StringComparer.Ordinal).Chunk(500).DefaultIfEmpty([])) // also when nothing is open: checks the permission
            foreach (var d in await documents.QueryAllForReportAsync(user, type, [new(StandardFields.Name, "in", part.Cast<object?>().ToList())], ct))
                if (d.Data.Str(type == InvoiceDocType ? PartyField : "party") is { } party && open.TryGetValue((d.Name, party), out var amount)) result.Add((d, amount));
        return result;
    }

    public async Task<ReportResult> RunAsync(UserContext user, IReadOnlyDictionary<string, string?> f, DocumentService documents, CancellationToken ct)
    {
        var asOf = Rpt.DateOf(f, "as_of") ?? Rpt.Today(clock);
        var asOfIso = D.Iso(asOf);
        var perParty = Rpt.Opt(f, "view") == "Per party";
        var partyFilter = Rpt.Opt(f, "party")?.Trim();
        var bucketFilter = ResolveBucketKey(Rpt.Opt(f, "bucket"));
        var lines = new List<Dictionary<string, object?>>();

        var partyNames = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (var pDoc in await documents.QueryAllForReportAsync(user, PartyType, [], ct))
            {
                var pName = pDoc.Data.Str($"{PartyField}_name");
                if (!string.IsNullOrEmpty(pName))
                    partyNames[pDoc.Name] = pName;
            }
        }
        catch (PermissionDeniedException) { }

        string GlPartyUrl(string party) =>
            $"/reports/erp-general-ledger?party_type={Uri.EscapeDataString(PartyType)}&party={Uri.EscapeDataString(party)}&to={asOfIso}";

        string PartyUrl(string party) =>
            $"/app/{Uri.EscapeDataString(PartyType)}/{Uri.EscapeDataString(party)}";

        string DocUrl(string docType, string docName) =>
            $"/app/{Uri.EscapeDataString(docType)}/{Uri.EscapeDataString(docName)}";

        foreach (var (inv, open) in (await OpenAsOfAsync(user, documents, InvoiceDocType, asOf, ct))
                 .Where(x => x.Doc.DocStatus != DocStatus.Draft && x.Doc.Data.Date("posting_date") <= asOf))
        {
            var party = inv.Data.Str(PartyField);
            if (party is null) continue;
            if (!string.IsNullOrEmpty(partyFilter) && !string.Equals(party, partyFilter, StringComparison.OrdinalIgnoreCase)) continue;
            var due = inv.Data.Date("due_date") ?? inv.Data.Date("posting_date")!.Value;
            var days = asOf.DayNumber - due.DayNumber;
            var activeBucket = Bucket(days);
            if (bucketFilter is not null && activeBucket != bucketFilter) continue;

            var partyName = inv.Data.Str($"{PartyField}_name") ?? partyNames.GetValueOrDefault(party);
            var row = Rpt.Row(("party", party), ("party_name", partyName), ("voucher", inv.Name),
                ("posting_date", inv.Data.Str("posting_date")), ("due_date", D.Iso(due)), ("days_overdue", (decimal)Math.Max(days, 0)), ("open", open));
            foreach (var b in Buckets) row[b] = 0m;
            row[activeBucket] = open;
            row["advance"] = 0m;

            var docUrl = DocUrl(InvoiceDocType, inv.Name);
            row["__link:party"] = PartyUrl(party);
            if (!string.IsNullOrEmpty(partyName)) row["__link:party_name"] = GlPartyUrl(party);
            row["__link:voucher"] = docUrl;
            row["__link:open"] = docUrl;
            row[$"__link:{activeBucket}"] = docUrl;
            lines.Add(row);
        }

        // Unallocated advances (payments not yet allocated to invoices). Skipped if caller lacks PaymentEntry report permission.
        try
        {
            foreach (var (pay, open) in (await OpenAsOfAsync(user, documents, "PaymentEntry", asOf, ct))
                     .Where(x => x.Doc.DocStatus != DocStatus.Draft && x.Doc.Data.Str("party_type") == PartyType && x.Doc.Data.Date("posting_date") <= asOf))
            {
                var party = pay.Data.Str("party");
                if (string.IsNullOrEmpty(party)) continue;
                if (!string.IsNullOrEmpty(partyFilter) && !string.Equals(party, partyFilter, StringComparison.OrdinalIgnoreCase)) continue;
                if (bucketFilter is not null && bucketFilter != "advance") continue;
                if (open >= 0) continue; // advances carry opposite balance to invoices

                var partyName = pay.Data.Str("party_name") ?? partyNames.GetValueOrDefault(party);
                var row = Rpt.Row(("party", party), ("party_name", partyName), ("voucher", pay.Name), ("posting_date", pay.Data.Str("posting_date")),
                    ("due_date", null), ("days_overdue", 0m), ("open", open));
                foreach (var b in Buckets) row[b] = 0m;
                row["advance"] = open;

                var docUrl = DocUrl("PaymentEntry", pay.Name);
                row["__link:party"] = PartyUrl(party);
                if (!string.IsNullOrEmpty(partyName)) row["__link:party_name"] = GlPartyUrl(party);
                row["__link:voucher"] = docUrl;
                row["__link:open"] = docUrl;
                row["__link:advance"] = docUrl;
                lines.Add(row);
            }
        }
        catch (PermissionDeniedException) { }

        List<Dictionary<string, object?>> rows;
        if (perParty)
        {
            rows = lines.GroupBy(l => (string)l["party"]!).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
            {
                var partyName = g.Select(x => x["party_name"]).OfType<string>().FirstOrDefault() ?? partyNames.GetValueOrDefault(g.Key);
                var r = Rpt.Row(("party", g.Key), ("party_name", partyName), ("voucher", $"{g.Count()} documents"),
                    ("posting_date", null), ("due_date", null), ("days_overdue", g.Max(x => (decimal)x["days_overdue"]!)), ("open", g.Sum(x => (decimal)x["open"]!)));
                var partyInvoicesUrl = $"/reports/{Name}?as_of={asOfIso}&view=Per+invoice&party={Uri.EscapeDataString(g.Key)}";
                r["__link:party"] = PartyUrl(g.Key);
                if (!string.IsNullOrEmpty(partyName)) r["__link:party_name"] = GlPartyUrl(g.Key);
                r["__link:voucher"] = partyInvoicesUrl;
                r["__link:open"] = partyInvoicesUrl;
                foreach (var b in AllBuckets)
                {
                    var sum = g.Sum(x => (decimal)x[b]!);
                    r[b] = sum;
                    if (sum != 0)
                        r[$"__link:{b}"] = $"{partyInvoicesUrl}&bucket={Uri.EscapeDataString(BucketLabels[b])}";
                }
                return r;
            }).ToList();
        }
        else rows = lines.OrderBy(l => (string)l["party"]!, StringComparer.Ordinal).ThenBy(l => l["due_date"] as string).ToList();

        var total = Rpt.Row(("party", "Total"), ("party_name", null), ("voucher", null), ("posting_date", null), ("due_date", null), ("days_overdue", null),
            ("open", lines.Sum(x => (decimal)x["open"]!)));
        foreach (var b in AllBuckets)
        {
            var sum = lines.Sum(x => (decimal)x[b]!);
            total[b] = sum;
            if (sum != 0)
                total[$"__link:{b}"] = $"/reports/{Name}?as_of={asOfIso}&view=Per+invoice&bucket={Uri.EscapeDataString(BucketLabels[b])}";
        }
        total["__row_class"] = "report-summary-total";
        rows.Add(total);

        return new ReportResult(
        [
            new("party", PartyType), new("party_name", "Name"), new("voucher", "Document"), new("posting_date", "Posting date"),
            new("due_date", "Due date"), new("days_overdue", "Days overdue", "Int"), new("open", "Open amount", "Currency"),
            new("current", "Not yet due", "Currency"), new("d1_30", "1-30", "Currency"), new("d31_60", "31-60", "Currency"),
            new("d61_90", "61-90", "Currency"), new("d90_plus", "> 90", "Currency"), new("advance", "Advance", "Currency"),
        ], rows);
    }
}
