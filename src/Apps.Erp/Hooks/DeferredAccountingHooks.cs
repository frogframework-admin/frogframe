using Framework.Accounting;
using Framework.Documents;
using Framework.Hooks;
using Framework.Persistence;

namespace Apps.Erp.Hooks;

/// <summary>
/// Buku pengakuan pendapatan/beban ditangguhkan (Deferred Revenue &amp; Deferred Expense).
/// Jadwal yang sudah di-submit bersifat immutable; status "sudah diakui" diturunkan langsung
/// dari dokumen DeferredRecognitionRun yang berstatus Submitted.
/// </summary>
internal static class DeferredBook
{
    public sealed record Posted(string Schedule, string ScheduleDate, decimal Amount, string Run);

    public static async Task<List<Posted>> PostedAsync(Masters m, string? company, CancellationToken ct)
    {
        var filters = company is null ? new List<FilterClause>() : [new FilterClause("company", "=", company)];
        var runs = await m.QueryAsync("DeferredRecognitionRun", filters, ct, take: 5000);
        return runs.Where(r => r.DocStatus == DocStatus.Submitted)
            .SelectMany(r => r.Data.Rows("items").Select(i => new Posted(
                i.Str("deferred_schedule") ?? "",
                i.Str("schedule_date") ?? "",
                i.Dec("amount"),
                r.Name)))
            .ToList();
    }

    public static DateOnly MonthEnd(DateOnly d) => new(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month));

    /// <summary>
    /// Menyusun jadwal pengakuan bulanan (akhir bulan) antara start dan end.
    /// - Monthly Straight Line: dibagi rata per bulan, sisa pembulatan masuk bulan terakhir.
    /// - Daily Pro-Rata: proporsional jumlah hari kalender aktif di tiap bulan, sisa pembulatan masuk bulan terakhir.
    /// </summary>
    public static List<Dictionary<string, object?>> BuildSchedule(string method, DateOnly start, DateOnly end, decimal totalAmount)
    {
        var rows = new List<Dictionary<string, object?>>();
        if (end < start || totalAmount <= 0m) return rows;

        var buckets = new List<(DateOnly PeriodEnd, int Days)>();
        var cursor = start;
        while (cursor <= end)
        {
            var mEnd = MonthEnd(cursor);
            var sliceEnd = mEnd < end ? mEnd : end;
            var days = sliceEnd.DayNumber - cursor.DayNumber + 1;
            buckets.Add((mEnd, days));
            cursor = mEnd.AddDays(1);
        }

        var totalDays = buckets.Sum(b => b.Days);
        var count = buckets.Count;
        decimal cumulative = 0m;

        for (var i = 0; i < count; i++)
        {
            decimal amount;
            if (i == count - 1)
            {
                amount = D.R2(totalAmount - cumulative);
            }
            else if (string.Equals(method, "Daily Pro-Rata", StringComparison.OrdinalIgnoreCase))
            {
                amount = D.R2(totalAmount * buckets[i].Days / totalDays);
            }
            else
            {
                amount = D.R2(totalAmount / count);
            }

            cumulative = D.R2(cumulative + amount);
            rows.Add(new()
            {
                ["schedule_date"] = D.Iso(buckets[i].PeriodEnd),
                ["amount"] = amount,
                ["cumulative_amount"] = cumulative,
                ["recognition_run"] = null,
                ["is_posted"] = false,
            });
        }

        return rows;
    }
}

/// <summary>
/// Validasi akun &amp; sumber transaksi, generate jadwal amortisasi otomatis, cegah pembatalan bila sudah ada periode
/// yang diposting, dan hitung status + saldo diakui secara dinamis saat dokumen dimuat.
/// </summary>
public sealed class DeferredScheduleHook(IDocumentStore store)
    : IBeforeValidate<DeferredSchedule>, IAfterSave<DeferredSchedule>, IOnCancel<DeferredSchedule>, IOnLoad<DeferredSchedule>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var errors = new Errors();

        await CompanyInfo.LoadAsync(m, d.Str("company"), ct);
        var type = d.Str("schedule_type");
        var method = d.Str("recognition_method") ?? "Monthly Straight Line";
        var total = d.Dec("total_amount");
        var start = d.Date("start_date");
        var end = d.Date("end_date");

        if (d.Str("deferred_account") is { } defCode)
        {
            var defAcc = await m.RequireAsync("Account", defCode, "deferred_account", "Deferred account", ct);
            var root = defAcc.Data.Str("root_type");
            if (type == "Deferred Revenue" && root != "Liability")
                errors.Add("deferred_account", $"Deferred Revenue requires a Liability account (got {root})");
            if (type == "Deferred Expense" && root != "Asset")
                errors.Add("deferred_account", $"Deferred Expense requires an Asset account (got {root})");
        }

        if (d.Str("recognition_account") is { } recCode)
        {
            var recAcc = await m.RequireAsync("Account", recCode, "recognition_account", "Recognition account", ct);
            var root = recAcc.Data.Str("root_type");
            if (type == "Deferred Revenue" && root != "Income")
                errors.Add("recognition_account", $"Deferred Revenue recognition requires an Income account (got {root})");
            if (type == "Deferred Expense" && root != "Expense")
                errors.Add("recognition_account", $"Deferred Expense recognition requires an Expense account (got {root})");
        }

        if (d.Str("source_doctype") is { } srcType && d.Str("source_document") is { } srcDoc)
        {
            var source = await m.GetAsync(srcType, srcDoc, ct);
            if (source is null || source.DocStatus != DocStatus.Submitted)
                errors.Add("source_document", $"{srcType} {srcDoc} does not exist or is not submitted");
        }

        if (start is not null && end is not null && end < start)
            errors.Add("end_date", "Service end date must be on or after start date");

        errors.ThrowIfAny();

        if (start is null || end is null || total <= 0m) return;

        d["schedule"] = DeferredBook.BuildSchedule(method, start.Value, end.Value, total);
        d["recognized_amount"] = 0m;
        d["remaining_amount"] = total;
    }

    public Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus == DocStatus.Submitted && c.Previous?.DocStatus == DocStatus.Draft)
        {
            if (c.Doc.Data.Rows("schedule").Count == 0)
                throw Errors.One("schedule", "The deferred recognition schedule is empty");
            c.Doc.Data["status"] = "Active";
            if (c.Doc.Data.Str("source_document") is null)
                c.Messages.Add("This deferred schedule is not linked to a source invoice or journal; make sure the initial deferred balance has been booked.");
        }
        return Task.CompletedTask;
    }

    public async Task OnCancelAsync(HookContext c, CancellationToken ct)
    {
        var posted = (await DeferredBook.PostedAsync(new Masters(store, c.Doc.TenantId), c.Doc.Data.Str("company"), ct))
            .Where(p => p.Schedule == c.Doc.Name)
            .ToList();
        if (posted.Count > 0)
            throw Errors.One("name", $"Schedule {c.Doc.Name} already has recognition posted by {posted[0].Run}; cancel that run first");
    }

    public async Task OnLoadAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted) return;
        var m = new Masters(store, c.Doc.TenantId);
        var posted = (await DeferredBook.PostedAsync(m, c.Doc.Data.Str("company"), ct))
            .Where(p => p.Schedule == c.Doc.Name)
            .GroupBy(p => p.ScheduleDate)
            .ToDictionary(g => g.Key, g => g.First());

        var rows = c.Doc.Data.Rows("schedule");
        decimal recognized = 0m;
        foreach (var r in rows)
        {
            if (r.Str("schedule_date") is { } date && posted.TryGetValue(date, out var p))
            {
                r["is_posted"] = true;
                r["recognition_run"] = p.Run;
                recognized += p.Amount;
            }
        }

        var total = c.Doc.Data.Dec("total_amount");
        c.Doc.Data["recognized_amount"] = D.R2(recognized);
        c.Doc.Data["remaining_amount"] = D.R2(Math.Max(0m, total - recognized));
        c.Doc.Data["status"] = rows.Count > 0 && rows.All(r => r.Bool("is_posted")) ? "Completed" : "Active";
    }
}

/// <summary>
/// Batch posting per periode: menarik seluruh baris jadwal Deferred Revenue / Deferred Expense yang jatuh tempo
/// s.d. tanggal posting dan belum diposting, lalu membuat jurnal pengakuan ke buku besar.
/// </summary>
public sealed class DeferredRecognitionRunHook(ILedgerReader ledger, IDocumentStore store, TimeProvider clock)
    : IBeforeValidate<DeferredRecognitionRun>, IAfterSave<DeferredRecognitionRun>, IOnCancel<DeferredRecognitionRun>
{
    private static async Task<List<Dictionary<string, object?>>> DueAsync(
        Masters m, string company, DateOnly until, string? typeFilter, string self, CancellationToken ct)
    {
        var posted = (await DeferredBook.PostedAsync(m, company, ct))
            .Where(p => p.Run != self)
            .Select(p => (p.Schedule, p.ScheduleDate))
            .ToHashSet();

        var result = new List<Dictionary<string, object?>>();
        var schedules = (await m.QueryAsync("DeferredSchedule", [new FilterClause("company", "=", company)], ct, take: 10000))
            .Where(s => s.DocStatus == DocStatus.Submitted);

        foreach (var s in schedules)
        {
            var sType = s.Data.Str("schedule_type");
            if (!string.IsNullOrEmpty(typeFilter) && typeFilter != "All" && sType != typeFilter) continue;

            foreach (var line in s.Data.Rows("schedule"))
            {
                var date = line.Str("schedule_date");
                if (date is null || line.Date("schedule_date") > until || posted.Contains((s.Name, date))) continue;
                var amt = line.Dec("amount");
                if (amt <= 0m) continue;

                result.Add(new()
                {
                    ["deferred_schedule"] = s.Name,
                    ["schedule_type"] = sType,
                    ["title"] = s.Data.Str("title"),
                    ["schedule_date"] = date,
                    ["cost_center"] = s.Data.Str("cost_center"),
                    ["amount"] = amt,
                });
            }
        }

        return result;
    }

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var company = (await CompanyInfo.LoadAsync(m, d.Str("company"), ct)).Name;
        var period = await m.RequireAsync("AccountingPeriod", d.Str("accounting_period"), "accounting_period", "Period", ct);
        d.SetIfEmpty("posting_date", period.Data.Str("end_date"));
        var date = d.Date("posting_date")!.Value;
        var typeFilter = d.Str("schedule_type") ?? "All";

        if (d.Rows("items").Count == 0)
            d["items"] = await DueAsync(m, company, date, typeFilter, c.Doc.Name, ct);
        if (d.Rows("items").Count == 0)
            throw Errors.One("items", $"No deferred recognition entries are due up to {D.Iso(date)}");
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) return;
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var date = d.Date("posting_date")!.Value;
        await Periods.CheckAsync(m, c.User, date, null, "posting_date", ct);
        var company = await CompanyInfo.LoadAsync(m, d.Str("company"), ct);

        var posted = (await DeferredBook.PostedAsync(m, company.Name, ct))
            .Where(p => p.Run != c.Doc.Name)
            .Select(p => (p.Schedule, p.ScheduleDate))
            .ToHashSet();

        var posting = new Posting(date, $"Deferred recognition {d.Str("accounting_period")}");
        var errors = new Errors();
        var items = d.Rows("items");

        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var schedName = it.Str("deferred_schedule");
            var sched = await m.GetAsync("DeferredSchedule", schedName, ct);
            if (sched is null || sched.DocStatus != DocStatus.Submitted)
            {
                errors.Add($"items[{i}].deferred_schedule", $"Deferred schedule {schedName} is not active");
                continue;
            }

            var schedDate = it.Str("schedule_date") ?? "";
            if (posted.Contains((sched.Name, schedDate)))
            {
                errors.Add($"items[{i}].deferred_schedule", $"Recognition for {sched.Name} on {schedDate} is already posted");
                continue;
            }

            var defAcc = sched.Data.Str("deferred_account");
            var recAcc = sched.Data.Str("recognition_account");
            if (defAcc is null || recAcc is null)
            {
                errors.Add($"items[{i}].deferred_schedule", $"Accounts are incomplete on {sched.Name}");
                continue;
            }

            var amount = it.Dec("amount");
            var cc = it.Str("cost_center") ?? sched.Data.Str("cost_center");
            var partyType = sched.Data.Str("party_type");
            var party = sched.Data.Str("party");
            var label = $"{sched.Data.Str("schedule_type")} {sched.Name} ({schedDate})";

            if (sched.Data.Str("schedule_type") == "Deferred Revenue")
            {
                // Dr Unearned Revenue (Liability), Cr Revenue (Income)
                posting.Dr(defAcc, amount, partyType: partyType, party: party, costCenter: cc, lineRemarks: label);
                posting.Cr(recAcc, amount, partyType: partyType, party: party, costCenter: cc, lineRemarks: label);
            }
            else
            {
                // Dr Expense, Cr Prepaid Expense (Asset)
                posting.Dr(recAcc, amount, partyType: partyType, party: party, costCenter: cc, lineRemarks: label);
                posting.Cr(defAcc, amount, partyType: partyType, party: party, costCenter: cc, lineRemarks: label);
            }
        }

        errors.ThrowIfAny();
        c.AddLedgers(posting.Build());
    }

    public Task OnCancelAsync(HookContext c, CancellationToken ct) =>
        Reversal.ApplyAsync(c, ledger, new Masters(store, c.Doc.TenantId), clock, ct);
}
