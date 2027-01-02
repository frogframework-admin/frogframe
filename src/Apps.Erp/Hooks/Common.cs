using System.Globalization;
using Framework.Accounting;
using Framework.Documents;
using Framework.Hooks;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Hooks;

// ---------------------------------------------------------------------------------------------
// Marker DocType: class name = DocType name (DocHookRegistration uses typeof(TDoc).Name).
// ---------------------------------------------------------------------------------------------
public sealed class Account { }
public sealed class AccountingPeriod { }
public sealed class FiscalYear { }
public sealed class JournalEntry { }
public sealed class SalesInvoice { }
public sealed class SalesCreditNote { }
public sealed class PurchaseInvoice { }
public sealed class PurchaseDebitNote { }
public sealed class PaymentEntry { }
public sealed class CurrencyExchangeRate { }
public sealed class Address { }
public sealed class Contact { }
public sealed class PeriodClosingVoucher { }
public sealed class TaxInvoice { }
public sealed class WithholdingCertificate { }
public sealed class Asset { }
public sealed class DepreciationRun { }
public sealed class AssetDisposal { }
public sealed class DeferredSchedule { }
public sealed class DeferredRecognitionRun { }
public sealed class ExpenseClaim { }
public sealed class EmployeeAdvance { }
public sealed class BankStatement { }
public sealed class BankReconciliation { }
public sealed class PaymentReconciliation { }
public sealed class Employee { }
public sealed class Position { }
public sealed class OrganizationUnit { }
public sealed class OrganizationUnitType { }
public sealed class EmployeeAssignment { }
public sealed class JobChange { }
public sealed class EmployeeSeparation { }
public sealed class OnboardingList { }
public sealed class OffboardingList { }
public sealed class ProbationEvaluation { }
public sealed class EmploymentContract { }
public sealed class LeaveAllocation { }
public sealed class LeaveApplication { }
public sealed class LeaveCancellation { }
public sealed class ApprovalDelegation { }
public sealed class TaxCertificate { }
public sealed class ShiftGroup { }
public sealed class ShiftPattern { }
public sealed class ShiftAssignment { }
public sealed class EmployeeDailySchedule { }
public sealed class ScheduleGeneration { }
public sealed class WorkScheduleRule { }
public sealed class ShiftOverride { }
public sealed class ShiftSwapRequest { }
public sealed class ShiftRequirement { }
public sealed class ShiftPreference { }
public sealed class ScheduleOptimization { }
public sealed class Project { }
public sealed class Lead { }
public sealed class Opportunity { }
public sealed class Quotation { }

/// <summary>Safe access to Document.Data (values normalized by the framework: decimal, bool, "yyyy-MM-dd", List&lt;Dictionary&gt;).</summary>
internal static class D
{
    public static string? Str(this IDictionary<string, object?> d, string key) =>
        d.TryGetValue(key, out var v) && v is string { Length: > 0 } s ? s : null;

    public static decimal Dec(this IDictionary<string, object?> d, string key) =>
        d.TryGetValue(key, out var v) ? ToDec(v) : 0m;

    public static bool Bool(this IDictionary<string, object?> d, string key) => d.TryGetValue(key, out var v) && v is true;

    public static DateOnly? Date(this IDictionary<string, object?> d, string key) => d.TryGetValue(key, out var v) ? ToDate(v) : null;

    public static List<Dictionary<string, object?>> Rows(this IDictionary<string, object?> d, string key) =>
        d.TryGetValue(key, out var v) && v is IEnumerable<Dictionary<string, object?>> rows ? rows.ToList() : [];

    public static decimal ToDec(object? v) => v switch
    {
        null => 0m,
        decimal x => x,
        long x => x,
        int x => x,
        double x => (decimal)x,
        string s when decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var r) => r,
        _ => 0m,
    };

    public static DateOnly? ToDate(object? v) => v switch
    {
        DateOnly x => x,
        string s when DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var r) => r,
        _ => null,
    };

    /// <summary>Sets the value if the field is missing/empty. (Do not use d[key] ??= v: Dictionary getter throws if the key does not exist.)</summary>
    public static void SetIfEmpty(this IDictionary<string, object?> d, string key, object? value)
    {
        if (value is null) return;
        if (!d.TryGetValue(key, out var current) || current is null || current is string { Length: 0 }) d[key] = value;
    }

    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Matches the round() function in metadata expressions (AwayFromZero).</summary>
    public static decimal R2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
}

/// <summary>Per-field error collector; thrown all at once so the user sees every issue.</summary>
internal sealed class Errors
{
    private readonly List<FieldError> _list = [];
    public void Add(string path, string message) => _list.Add(new FieldError(path, message));
    public bool Any => _list.Count > 0;
    public void ThrowIfAny() { if (_list.Count > 0) throw new ValidationFailedException(_list); }
    public static Exception One(string path, string message) => new ValidationFailedException([new FieldError(path, message)]);
}

/// <summary>
/// Direct master reader from store (scoped to tenant, not restricted by user role). Hooks must be able to read Account/Company/TaxCode
/// even when the user saving a document (e.g., Sales, Employee) lacks read permission on those masters. Cached per operation.
/// </summary>
internal sealed class Masters(IDocumentStore store, string tenant)
{
    private readonly Dictionary<(string, string), Document?> _cache = new();
    public string Tenant => tenant;
    public IDocumentStore Store => store;

    public async Task<Document?> GetAsync(string docType, string? name, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (_cache.TryGetValue((docType, name), out var hit)) return hit;
        var doc = await store.GetAsync(tenant, docType, name, ct);
        _cache[(docType, name)] = doc;
        return doc;
    }

    public async Task<Document> RequireAsync(string docType, string? name, string path, string label, CancellationToken ct) =>
        await GetAsync(docType, name, ct) ?? throw Errors.One(path, $"{label} '{name}' not found");

    public async Task<string?> StrAsync(string docType, string? name, string field, CancellationToken ct) =>
        (await GetAsync(docType, name, ct))?.Data.Str(field);

    /// <summary>Single DocType: document name = DocType name. Not yet populated = empty.</summary>
    public async Task<IDictionary<string, object?>> SingleAsync(string docType, CancellationToken ct) =>
        (await GetAsync(docType, docType, ct))?.Data ?? new Dictionary<string, object?>();

    public async Task<IReadOnlyList<Document>> QueryAsync(string docType, IReadOnlyList<FilterClause> filters, CancellationToken ct,
        string? sortField = null, string direction = "asc", int take = 500)
    {
        var sort = new List<SortDef>();
        if (sortField is not null) sort.Add(new SortDef { Field = sortField, Direction = direction });
        // Callers use the rows only: skip the total count round trip.
        return (await store.QueryAsync(new StoreQuery(tenant, docType, RowScope.All, filters, null, [], sort, 0, take) { CountTotal = false }, ct)).Items;
    }

    /// <summary>Above this many documents a total is refused instead of being calculated from a part of them.</summary>
    public const int MaxAll = 50_000;

    /// <summary>
    /// Every matching document, for totals and checks. Unlike <see cref="QueryAsync"/> it never returns a part without
    /// saying so: more than <paramref name="max"/> documents is an error. Filter in the query, not afterwards.
    /// </summary>
    public async Task<IReadOnlyList<Document>> AllAsync(string docType, IReadOnlyList<FilterClause> filters, CancellationToken ct, int max = MaxAll)
    {
        var rows = await QueryAsync(docType, filters, ct, take: max + 1);
        return rows.Count <= max ? rows
            : throw Errors.One("", $"More than {max:N0} {docType} documents are needed for this calculation. Nothing was calculated, because the result would be incomplete");
    }

    /// <summary>Documents by name, read in batches; names that do not exist are left out.</summary>
    public async Task<IReadOnlyList<Document>> ByNamesAsync(string docType, IEnumerable<string> names, CancellationToken ct)
    {
        var result = new List<Document>();
        foreach (var part in names.Distinct(StringComparer.Ordinal).Chunk(500))
            result.AddRange(await QueryAsync(docType, [new FilterClause(StandardFields.Name, "in", part.Cast<object?>().ToList())], ct, take: part.Length));
        return result;
    }
}

/// <summary>Company: functional currency and default accounts.</summary>
internal sealed record CompanyInfo(string Name, string BaseCurrency, IDictionary<string, object?> Data)
{
    public static async Task<CompanyInfo> LoadAsync(Masters m, string? company, CancellationToken ct)
    {
        var doc = await m.RequireAsync("Company", company, "company", "Company", ct);
        return new(doc.Name, doc.Data.Str("base_currency") ?? "IDR", doc.Data);
    }

    public string? Default(string field) => Data.Str(field);
}

internal static class Rates
{
    /// <summary>Weekly rate of the Minister of Finance, the only type with an end date.</summary>
    public const string TaxType = "Tax Rate (KMK)";

    /// <summary>Days an accounting rate may be old before the user is warned (empty setting).</summary>
    private const int DefaultWarningDays = 3;

    public sealed record Found(decimal Rate, DateOnly Start, DateOnly? ValidUntil);

    /// <summary>Tax rates are in force from Wednesday to Tuesday: without an end date, up to the first Tuesday.</summary>
    public static DateOnly TaxRateEnd(DateOnly start) => start.AddDays(((int)DayOfWeek.Tuesday - (int)start.DayOfWeek + 7) % 7);

    /// <summary>Latest from→to exchange rate on or before the date for a given rate type; tries the inverse pair if needed.</summary>
    public static async Task<decimal> GetAsync(Masters m, string from, string to, DateOnly date, string rateType, CancellationToken ct, List<string>? messages = null)
    {
        if (from == to) return 1m;
        var found = await LatestAsync(m, from, to, date, rateType, ct)
            ?? throw Errors.One("exchange_rate", $"No {rateType} exchange rate {from}→{to} for {D.Iso(date)}. Add a Currency Exchange Rate or type the rate manually.");
        if (messages is not null)
        {
            var setting = (await m.SingleAsync("AccountingSettings", ct)).TryGetValue("exchange_rate_warning_days", out var v) && v is not null
                ? (int)(Framework.Expressions.Values.ToDecimal(v) ?? DefaultWarningDays) : DefaultWarningDays;
            var age = date.DayNumber - found.Start.DayNumber;
            if (setting > 0 && (found.ValidUntil is { } end ? date > end : age > setting))
                messages.Add($"The {rateType} exchange rate {from}→{to} used is from {D.Iso(found.Start)}, {age} days before {D.Iso(date)}. Check the rate, or add a newer Currency Exchange Rate");
        }
        return found.Rate;
    }

    /// <summary>Tax rate in force on the date; null when there is none.</summary>
    public static async Task<decimal?> TaxRateAsync(Masters m, string from, string to, DateOnly date, CancellationToken ct) =>
        from == to ? 1m : await LatestAsync(m, from, to, date, TaxType, ct) is { } found && date <= found.ValidUntil ? found.Rate : null;

    private static async Task<Found?> LatestAsync(Masters m, string from, string to, DateOnly date, string rateType, CancellationToken ct)
    {
        async Task<Found?> Find(string a, string b)
        {
            var row = (await m.QueryAsync("CurrencyExchangeRate",
                [new FilterClause("from_currency", "=", a), new FilterClause("to_currency", "=", b),
                 new FilterClause("rate_type", "=", rateType), new FilterClause("rate_date", "<=", D.Iso(date))], ct, "rate_date", "desc", 1)).FirstOrDefault()?.Data;
            if (row is null || row.Dec("exchange_rate") <= 0 || row.Date("rate_date") is not { } start) return null;
            return new(row.Dec("exchange_rate"), start, rateType == TaxType ? row.Date("valid_until") ?? TaxRateEnd(start) : null);
        }
        if (await Find(from, to) is { } direct) return direct;
        return await Find(to, from) is { } inverse ? inverse with { Rate = Math.Round(1m / inverse.Rate, 6, MidpointRounding.AwayFromZero) } : null;
    }

    /// <summary>Populates document exchange_rate: 1 when currency = functional currency; from exchange rate master if still 1/empty.</summary>
    public static async Task ApplyAsync(Masters m, HookContext c, CompanyInfo company, DateOnly date, CancellationToken ct)
    {
        var d = c.Doc.Data;
        var currency = d.Str("currency") ?? company.BaseCurrency;
        if (currency == company.BaseCurrency) { d["exchange_rate"] = 1m; return; }
        var current = d.Dec("exchange_rate");
        if (current > 0 && current != 1m) return; // manually entered rate is respected
        var type = (await m.SingleAsync("AccountingSettings", ct)).Str("default_exchange_rate_type") ?? "BI Middle Rate";
        d["exchange_rate"] = await GetAsync(m, currency, company.BaseCurrency, date, type, ct, c.Messages);
    }
}

internal static class Periods
{
    public const string LockReceivable = "lock_receivable", LockPayable = "lock_payable", LockFixedAsset = "lock_fixed_asset",
        LockPayroll = "lock_payroll";

    /// <summary>
    /// Open period containing the date, plus subledger lock and accounting freeze date.
    /// The framework also checks periods on posting; this check provides earlier per-field messages.
    /// </summary>
    public static async Task CheckAsync(Masters m, UserContext user, DateOnly date, string? lockField, string path, CancellationToken ct)
    {
        var periods = await m.QueryAsync(Ledger.PeriodDocType, [], ct);
        var period = periods.FirstOrDefault(p => p.Data.Date("start_date") <= date && date <= p.Data.Date("end_date"));
        if (period is null) throw Errors.One(path, $"No accounting period exists for {D.Iso(date)}");
        if (period.Data.Str("status") != "Open") throw Errors.One(path, $"Period {period.Name} is closed");
        if (lockField is not null && period.Data.Bool(lockField) && !user.IsAdmin)
            throw Errors.One(path, $"Period {period.Name} is locked for this transaction (subledger close)");

        var settings = await m.SingleAsync("AccountingSettings", ct);
        if (settings.Date("books_frozen_until") is { } frozen && date <= frozen && !user.IsAdmin)
            throw Errors.One(path, $"Books are frozen until {D.Iso(frozen)}");
    }

    public static async Task CheckFutureAsync(Masters m, DateOnly date, DateOnly today, string path, CancellationToken ct)
    {
        if (date > today && !(await m.SingleAsync("AccountingSettings", ct)).Bool("allow_future_posting"))
            throw Errors.One(path, "The posting date cannot be in the future (see Accounting Settings)");
    }
}

/// <summary>
/// Ledger line builder in functional currency. Merges lines with the same key, drops zeroes,
/// and balances rounding/exchange-rate differences to the specified account.
/// Dimensions: cost center is passed as LedgerLine.Department until LedgerLine supports generic dimensions.
/// </summary>
internal sealed class Posting(DateOnly date, string? remarks)
{
    private readonly List<LedgerLine> _lines = [];

    public void Dr(string account, decimal amount, string? partyType = null, string? party = null,
        string? againstType = null, string? againstName = null, string? costCenter = null, string? lineRemarks = null)
    {
        amount = D.R2(amount);
        if (amount == 0) return;
        if (amount < 0) { Cr(account, -amount, partyType, party, againstType, againstName, costCenter, lineRemarks); return; }
        _lines.Add(new LedgerLine(date, account, amount, 0m, partyType, party, againstType, againstName, costCenter, lineRemarks ?? remarks));
    }

    public void Cr(string account, decimal amount, string? partyType = null, string? party = null,
        string? againstType = null, string? againstName = null, string? costCenter = null, string? lineRemarks = null)
    {
        amount = D.R2(amount);
        if (amount == 0) return;
        if (amount < 0) { Dr(account, -amount, partyType, party, againstType, againstName, costCenter, lineRemarks); return; }
        _lines.Add(new LedgerLine(date, account, 0m, amount, partyType, party, againstType, againstName, costCenter, lineRemarks ?? remarks));
    }

    public decimal Difference => _lines.Sum(l => l.Debit) - _lines.Sum(l => l.Credit);

    /// <summary>Difference (debit − credit) is posted to the balancing account. A difference above tolerance indicates a calculation bug.</summary>
    public void Balance(string? account, string? costCenter, decimal tolerance, string what)
    {
        var diff = Difference;
        if (diff == 0) return;
        if (Math.Abs(diff) > tolerance)
            throw Errors.One("name", $"Entry is out of balance by {diff:N2} (exceeds the {what} tolerance of {tolerance:N2})");
        if (account is null)
            throw Errors.One("company", $"There is a {what} difference of {diff:N2}; set the {what} account on the Company");
        if (diff > 0) Cr(account, diff, costCenter: costCenter, lineRemarks: $"{what} difference");
        else Dr(account, -diff, costCenter: costCenter, lineRemarks: $"{what} difference");
    }

    /// <summary>Final lines: merged per key and netted to one side.</summary>
    public IReadOnlyList<LedgerLine> Build()
    {
        if (_lines.Count < 2) throw Errors.One("name", "A posting needs at least 2 lines");
        return _lines
            .GroupBy(l => (l.Account, l.PartyType, l.Party, l.AgainstVoucherType, l.AgainstVoucherName, l.Department, l.Remarks))
            .Select(g =>
            {
                var net = g.Sum(l => l.Debit) - g.Sum(l => l.Credit);
                var k = g.Key;
                return new LedgerLine(date, k.Account, net > 0 ? net : 0m, net < 0 ? -net : 0m,
                    k.PartyType, k.Party, k.AgainstVoucherType, k.AgainstVoucherName, k.Department, k.Remarks);
            })
            .Where(l => l.Debit != 0 || l.Credit != 0)
            .ToList();
    }
}

internal static class Reversal
{
    /// <summary>
    /// Reversal lines for a cancelled voucher: original date if its period is still Open, otherwise the cancellation date.
    /// Matches Apps.Sample behavior (spec 4.7).
    /// </summary>
    public static async Task ApplyAsync(HookContext c, ILedgerReader ledger, Masters m, TimeProvider clock, CancellationToken ct)
    {
        var original = await ledger.GetVoucherAsync(c.Doc.TenantId, c.Doc.DocType, c.Doc.Name, ct);
        if (original.Count == 0) return;
        var origDate = original[0].PostingDate;
        var periods = await m.QueryAsync(Ledger.PeriodDocType, [], ct);
        var stillOpen = periods.Any(p => p.Data.Str("status") == "Open"
            && p.Data.Date("start_date") <= origDate && origDate <= p.Data.Date("end_date"));
        c.AddLedgers(Ledger.Reversal(original, stillOpen ? origDate : DateOnly.FromDateTime(clock.GetLocalNow().Date)));
    }
}

/// <summary>Open item from the ledger: party lines referencing the voucher as "against".</summary>
internal static class OpenItems
{
    public sealed record Item(string Account, decimal NetBase, IReadOnlyList<LedgerEntry> Rows);

    /// <summary>Open balance (debit − credit, functional currency) of a voucher for one party, per control account of that voucher.</summary>
    public static async Task<Item?> GetAsync(ILedgerReader ledger, string tenant, string voucherType, string voucherName,
        string? partyType, string? party, CancellationToken ct)
    {
        var rows = (await ledger.GetAgainstAsync(tenant, voucherType, voucherName, ct))
            .Where(e => partyType is null || (e.PartyType == partyType && e.Party == party)).ToList();
        var own = rows.FirstOrDefault(e => e.VoucherType == voucherType && e.VoucherName == voucherName);
        if (own is null) return null;
        var onAccount = rows.Where(e => e.Account == own.Account).ToList();
        return new(own.Account, onAccount.Sum(e => e.Debit - e.Credit), onAccount);
    }

    /// <summary>
    /// Voucher open item for one party on accounts with matching balance direction (positive = debit/receivable side, negative = credit/payable side).
    /// Used for vouchers with two open items, e.g. Employee Advance (advance receivable + disbursement payable).
    /// </summary>
    public static async Task<Item?> GetForDirectionAsync(ILedgerReader ledger, string tenant, string voucherType, string voucherName,
        string partyType, string party, bool wantDebitBalance, CancellationToken ct)
    {
        var rows = (await ledger.GetAgainstAsync(tenant, voucherType, voucherName, ct))
            .Where(e => e.PartyType == partyType && e.Party == party).ToList();
        foreach (var account in rows.Where(e => e.VoucherType == voucherType && e.VoucherName == voucherName).Select(e => e.Account).Distinct())
        {
            var onAccount = rows.Where(e => e.Account == account).ToList();
            var ownNet = onAccount.Where(e => e.VoucherType == voucherType && e.VoucherName == voucherName).Sum(e => e.Debit - e.Credit);
            if (ownNet > 0 == wantDebitBalance && ownNet != 0) return new(account, onAccount.Sum(e => e.Debit - e.Credit), onAccount);
        }
        return null;
    }

    /// <summary>There is already a settlement/note from another non-cancelled voucher.</summary>
    public static async Task<bool> HasSettlementAsync(ILedgerReader ledger, string tenant, string voucherType, string voucherName, CancellationToken ct) =>
        (await ledger.GetAgainstAsync(tenant, voucherType, voucherName, ct))
            .Where(e => !(e.VoucherType == voucherType && e.VoucherName == voucherName))
            .GroupBy(e => (e.VoucherType, e.VoucherName))
            .Any(g => g.Sum(e => e.Debit - e.Credit) != 0);
}

/// <summary>ERP outbox events (processed by ErpEventHandler after commit; must be idempotent).</summary>
internal static class ErpEvents
{
    public const string Prefix = "erp.";
    public const string PositionSync = "erp.position.sync", OrgManagerChanged = "erp.org.manager_changed",
        OrgPositionTemplate = "erp.org.position_template",
        JobChangeApply = "erp.jobchange.apply", SeparationApply = "erp.separation.apply", FiscalYearStatus = "erp.fiscalyear.status",
        TaxInvoiceCreate = "erp.taxinvoice.create", PurchaseFollowUps = "erp.purchase.followups",
        QuotationWon = "erp.quotation.won", QuotationBilled = "erp.quotation.billed", AdvanceTouch = "erp.touch",
        EmployeeUser = "erp.employee.user", EmployeeSalaryDraft = "erp.employee.salary_draft", PaymentRunExecute = "erp.paymentrun.execute",
        FaceActivated = "erp.face.activated", AttendanceCorrectionApply = "erp.attendance.correction", BiodataApply = "erp.biodata.apply",
        LeaveCancellationApply = "erp.leave.cancellation", DelegationChanged = "erp.approval.delegation",
        StockMasters = "erp.stock.masters", ScmNavigation = "erp.scm.navigation";

    public static void Emit(HookContext c, string type, Dictionary<string, string?> payload)
    {
        payload["docType"] = c.Doc.DocType; payload["name"] = c.Doc.Name;
        c.Events.Add(new OutboxMessage
        {
            TenantId = c.Doc.TenantId, Type = type, Payload = payload, CreatedAt = DateTimeOffset.UtcNow,
            IdempotencyKey = $"{c.Doc.TenantId}:{c.Doc.DocType}:{c.Doc.Name}:v{c.Doc.Version}:{type}:{string.Join('|', payload.Values)}",
        });
    }
}

/// <summary>
/// Document operations as the system user for event handlers, jobs, and automated actions. Always goes through DocumentService
/// (validation, hooks, audit, and outbox still run). Read-only fields cannot be sent via update; the target document
/// computes them itself in its hook, so it only needs to be "touched" (update without changes).
/// </summary>
internal sealed class SystemDocs(DocumentService docs, string tenant)
{
    public UserContext User { get; } = UserContext.System(tenant);
    public DocumentService Service => docs;

    public async Task<Document?> TryGetAsync(string docType, string name, CancellationToken ct)
    {
        try { return await docs.GetAsync(User, docType, name, ct); }
        catch (DocumentNotFoundException) { return null; }
    }

    public async Task<Document?> UpdateAsync(string docType, string name, IDictionary<string, object?> patch, CancellationToken ct)
    {
        var current = await TryGetAsync(docType, name, ct);
        if (current is null || current.DocStatus != DocStatus.Draft) return null; // only draft/master documents can be updated
        return await docs.UpdateAsync(User, docType, name, current.Version, patch, ct);
    }

    public Task<Document?> TouchAsync(string docType, string name, CancellationToken ct) =>
        UpdateAsync(docType, name, new Dictionary<string, object?>(), ct);

    public Task<Document> InsertAsync(string docType, IDictionary<string, object?> payload, string audit, CancellationToken ct) =>
        docs.InsertAsync(User, docType, payload, audit, ct);

    public async Task<Document?> ActionAsync(string docType, string name, string action, string? comment, CancellationToken ct)
    {
        var current = await TryGetAsync(docType, name, ct);
        return current is null ? null : await docs.RunActionAsync(User, docType, name, action, current.Version, comment, ct);
    }
}

internal static class Notify
{
    /// <summary>Inbox notification to the user linked to an employee (employee attribute). Deterministic ID = idempotent.</summary>
    public static async Task ToEmployeesAsync(IUserDirectory users, INotificationStore inbox, string tenant, IEnumerable<string?> employees,
        string subject, string body, string? docType, string? docName, string key, CancellationToken ct) =>
        await EmployeesAsync(users, inbox, tenant, employees, subject, body, docType, docName, key, ct);

    public static async Task ToRoleAsync(IUserDirectory users, INotificationStore inbox, string tenant, string role,
        string subject, string body, string? docType, string? docName, string key, CancellationToken ct) =>
        await RoleAsync(users, inbox, tenant, role, subject, body, docType, docName, key, ct);

    /// <summary>Like <see cref="ToEmployeesAsync"/>, but returns the written notifications (for push).</summary>
    public static async Task<IReadOnlyList<Notification>> EmployeesAsync(IUserDirectory users, INotificationStore inbox, string tenant, IEnumerable<string?> employees,
        string subject, string body, string? docType, string? docName, string key, CancellationToken ct)
    {
        var targets = employees.OfType<string>().ToHashSet(StringComparer.Ordinal);
        var written = new List<Notification>();
        if (targets.Count == 0) return written;
        foreach (var u in (await users.ListAsync(tenant, ct)).Where(u => u.Attr("employee") is { } e && targets.Contains(e)))
        {
            var n = new Notification(DeterministicId($"{tenant}|{key}|{u.Id}"), tenant, u.Id, subject, body, docType, docName, DateTimeOffset.UtcNow);
            inbox.Add(n);
            written.Add(n);
        }
        return written;
    }

    /// <summary>Like <see cref="ToRoleAsync"/>, but returns the written notifications (for push).</summary>
    public static async Task<IReadOnlyList<Notification>> RoleAsync(IUserDirectory users, INotificationStore inbox, string tenant, string role,
        string subject, string body, string? docType, string? docName, string key, CancellationToken ct)
    {
        var written = new List<Notification>();
        foreach (var u in (await users.ListAsync(tenant, ct)).Where(u => u.Roles.Contains(role)))
        {
            var n = new Notification(DeterministicId($"{tenant}|{key}|{u.Id}"), tenant, u.Id, subject, body, docType, docName, DateTimeOffset.UtcNow);
            inbox.Add(n);
            written.Add(n);
        }
        return written;
    }

    /// <summary>Inbox notification to one user account. The same key is only delivered once.</summary>
    public static void User(INotificationStore inbox, string tenant, string userId, string subject, string body, string? docType, string? docName, string key) =>
        inbox.Add(new Notification(DeterministicId($"{tenant}|{key}|{userId}"), tenant, userId, subject, body, docType, docName, DateTimeOffset.UtcNow));

    private static Guid DeterministicId(string key) => new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
}

internal static class Accounts
{
    /// <summary>Valid general ledger account for posting: exists, non-group, active; frozen accounts are restricted to System Manager.</summary>
    public static async Task<Document> RequirePostableAsync(Masters m, UserContext user, string? account, string path, CancellationToken ct)
    {
        var acc = await m.RequireAsync("Account", account, path, "Account", ct);
        if (acc.Data.Bool("is_group")) throw Errors.One(path, $"Account {acc.Name} is a group account");
        if (acc.Data.TryGetValue("is_active", out var active) && active is false) throw Errors.One(path, $"Account {acc.Name} is inactive");
        if (acc.Data.Bool("is_frozen") && !user.IsAdmin) throw Errors.One(path, $"Account {acc.Name} is frozen");
        return acc;
    }
}
