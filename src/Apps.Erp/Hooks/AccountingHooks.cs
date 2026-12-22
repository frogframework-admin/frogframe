using System.Globalization;
using Framework.Accounting;
using Framework.Documents;
using Framework.Hooks;
using Framework.Persistence;

namespace Apps.Erp.Hooks;

/// <summary>
/// Account: root type must match parent; code cannot be changed; accounts already used in the ledger have locked
/// properties and cannot be deleted; group accounts with children cannot be converted to posting accounts.
/// </summary>
public sealed class AccountRulesHook(ILedgerReader ledger, IDocumentStore store)
    : IBeforeInsert<Account>, IBeforeUpdate<Account>, IBeforeDelete<Account>
{
    private static readonly string[] LockedWhenUsed = ["root_type", "report_type", "normal_balance", "is_group"];

    private async Task CheckParentAsync(HookContext c, Masters m, CancellationToken ct)
    {
        var parent = c.Doc.Data.Str("parent_account");
        if (parent is null) return;
        var root = await m.StrAsync("Account", parent, "root_type", ct);
        if (root is not null && root != c.Doc.Data.Str("root_type"))
            throw Errors.One("root_type", $"The root type must match the parent account ({root})");
    }

    private async Task<bool> HasChildrenAsync(Masters m, string name, CancellationToken ct) =>
        (await m.QueryAsync("Account", [new FilterClause("parent_account", "=", name)], ct, take: 1)).Count > 0;

    public Task BeforeInsertAsync(HookContext c, CancellationToken ct) => CheckParentAsync(c, new Masters(store, c.Doc.TenantId), ct);

    public async Task BeforeUpdateAsync(HookContext c, IReadOnlyList<FieldChange> changes, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        await CheckParentAsync(c, m, ct);
        if (c.Previous is null) return;
        if (c.Previous.Data.Str("account_code") != c.Doc.Data.Str("account_code"))
            throw Errors.One("account_code", "The account number cannot be changed after creation (number = document name)");
        if (c.Previous.Data.Bool("is_group") && !c.Doc.Data.Bool("is_group") && await HasChildrenAsync(m, c.Doc.Name, ct))
            throw Errors.One("is_group", "This account still has child accounts; move them first");
        if (await ledger.AccountUsedAsync(c.Doc.TenantId, c.Doc.Name, ct))
            foreach (var f in LockedWhenUsed)
                if (!Equals(c.Previous.Data.GetValueOrDefault(f), c.Doc.Data.GetValueOrDefault(f)))
                    throw Errors.One(f, "The account is already used in the ledger; root type, report type, normal balance, and group status cannot be changed");
    }

    public async Task BeforeDeleteAsync(HookContext c, CancellationToken ct)
    {
        if (await ledger.AccountUsedAsync(c.Doc.TenantId, c.Doc.Name, ct))
            throw Errors.One("name", $"Account {c.Doc.Name} is already used in the ledger and cannot be deleted. Deactivate it instead.");
        if (await HasChildrenAsync(new Masters(store, c.Doc.TenantId), c.Doc.Name, ct))
            throw Errors.One("name", $"Account {c.Doc.Name} still has child accounts");
    }
}

/// <summary>Fiscal years must not overlap.</summary>
public sealed class FiscalYearRulesHook(IDocumentStore store) : IBeforeInsert<FiscalYear>, IBeforeUpdate<FiscalYear>
{
    private async Task CheckAsync(HookContext c, CancellationToken ct)
    {
        var start = c.Doc.Data.Date("start_date"); var end = c.Doc.Data.Date("end_date");
        if (start is null || end is null) return; // required check is handled by metadata
        foreach (var y in await new Masters(store, c.Doc.TenantId).QueryAsync("FiscalYear", [], ct))
        {
            if (y.Name == c.Doc.Name) continue;
            if (start <= y.Data.Date("end_date") && y.Data.Date("start_date") <= end)
                throw Errors.One("start_date", $"Overlaps with fiscal year {y.Name}");
        }
    }
    public Task BeforeInsertAsync(HookContext c, CancellationToken ct) => CheckAsync(c, ct);
    public Task BeforeUpdateAsync(HookContext c, IReadOnlyList<FieldChange> changes, CancellationToken ct) => CheckAsync(c, ct);
}

/// <summary>
/// Accounting Period: must not overlap, must fall within its fiscal year, closing audit trail is recorded,
/// and reopening a closed period is restricted to System Manager.
/// </summary>
public sealed class AccountingPeriodRulesHook(IDocumentStore store, TimeProvider clock)
    : IBeforeInsert<AccountingPeriod>, IBeforeUpdate<AccountingPeriod>
{
    private async Task CheckAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        var start = d.Date("start_date"); var end = d.Date("end_date");
        if (start is null || end is null) return;
        var m = new Masters(store, c.Doc.TenantId);

        if (await m.GetAsync("FiscalYear", d.Str("fiscal_year"), ct) is { } fy
            && (start < fy.Data.Date("start_date") || end > fy.Data.Date("end_date")))
            throw Errors.One("start_date", $"The period must fall within fiscal year {fy.Name}");

        foreach (var p in await m.QueryAsync(Ledger.PeriodDocType, [], ct))
        {
            if (p.Name == c.Doc.Name) continue;
            if (start <= p.Data.Date("end_date") && p.Data.Date("start_date") <= end)
                throw Errors.One("start_date", $"The period overlaps with {p.Name}");
        }

        var was = c.Previous?.Data.Str("status") ?? "Open";
        var now = d.Str("status");
        if (was != "Closed" && now == "Closed")
        {
            d["closed_on"] = clock.GetUtcNow().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            d["closed_by"] = c.User.FullName;
        }
        else if (was == "Closed" && now != "Closed")
        {
            if (!c.User.IsAdmin) throw Errors.One("status", "Only a System Manager can reopen a closed period");
            d["closed_on"] = null; d["closed_by"] = null;
        }
    }
    public Task BeforeInsertAsync(HookContext c, CancellationToken ct) => CheckAsync(c, ct);
    public Task BeforeUpdateAsync(HookContext c, IReadOnlyList<FieldChange> changes, CancellationToken ct) => CheckAsync(c, ct);
}

/// <summary>
/// Journal Entry. Save: populate exchange rate & account name, validate control/party/cost center rules.
/// Submit: post lines in functional currency (base_debit/base_credit computed by metadata).
/// Control accounts are only allowed for "Opening Balance" and become open items (against = this journal) so they can be settled by Payment Entry.
/// Cancel: rejected if its open item has already been settled; otherwise posts reversal lines.
/// </summary>
public sealed class JournalEntryHook(ILedgerReader ledger, IDocumentStore store, TimeProvider clock)
    : IBeforeValidate<JournalEntry>, IAfterSave<JournalEntry>, IOnCancel<JournalEntry>
{
    private const string OpeningType = "Opening Balance";

    private DateOnly Today => DateOnly.FromDateTime(clock.GetLocalNow().Date);

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var company = await CompanyInfo.LoadAsync(m, d.Str("company"), ct);
        var date = d.Date("posting_date") ?? Today;
        await Rates.ApplyAsync(m, d, company, date, ct);

        var settings = await m.SingleAsync("AccountingSettings", ct);
        var enforcePl = !settings.ContainsKey("enforce_cost_center_on_pl") || settings.Bool("enforce_cost_center_on_pl");
        var isOpening = d.Str("voucher_type") == OpeningType;
        var activeDims = (await m.QueryAsync("AccountingDimension", [], ct, take: 100))
            .Where(x => x.Data.Bool("is_active"))
            .ToList();
        var rows = d.Rows("accounts");
        var errors = new Errors();
        if (rows.Count < 2) errors.Add("accounts", "A journal needs at least 2 lines");

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i]; var p = $"accounts[{i}]";
            Document acc;
            try { acc = await Accounts.RequirePostableAsync(m, c.User, row.Str("account"), $"{p}.account", ct); }
            catch (ValidationFailedException ex) { foreach (var e in ex.Errors) errors.Add(e.Path, e.Message); continue; }
            row["account_name"] = acc.Data.Str("account_name");

            var type = acc.Data.Str("account_type");
            var isControl = acc.Data.Bool("is_control_account");
            if (isControl && !isOpening)
                errors.Add($"{p}.account", $"Account {acc.Name} is a control account; use invoices/payments, or an Opening Entry journal");
            if ((isControl || type is "Receivable" or "Payable") && row.Str("party") is null)
                errors.Add($"{p}.party", $"Account {acc.Name} requires a party");
            if (type == "Receivable" && row.Str("party_type") is "Vendor")
                errors.Add($"{p}.party_type", "A receivable account cannot be used for a supplier");
            if (type == "Payable" && row.Str("party_type") is "Customer")
                errors.Add($"{p}.party_type", "A payable account cannot be used for a customer");

            var reportType = acc.Data.Str("report_type");
            var needsCc = acc.Data.Bool("requires_cost_center") || (enforcePl && reportType == "Profit and Loss");
            if (needsCc && row.Str("cost_center") is null)
                errors.Add($"{p}.cost_center", $"Account {acc.Name} requires a cost center");

            foreach (var dim in activeDims)
            {
                var code = dim.Data.Str("dimension_code");
                if (string.IsNullOrWhiteSpace(code) || code == "cost_center") continue;
                var required = (reportType == "Profit and Loss" && dim.Data.Bool("mandatory_for_profit_loss"))
                               || (reportType == "Balance Sheet" && dim.Data.Bool("mandatory_for_balance_sheet"));
                if (required && string.IsNullOrWhiteSpace(row.Str(code) ?? d.Str(code)))
                    errors.Add($"{p}.{code}", $"Account {acc.Name} requires dimension {dim.Data.Str("label") ?? code}");
            }
        }
        errors.ThrowIfAny();
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        if (c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) return;
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var date = d.Date("posting_date") ?? throw Errors.One("posting_date", "The posting date is required");
        await Periods.CheckAsync(m, c.User, date, null, "posting_date", ct);
        await Periods.CheckFutureAsync(m, date, Today, "posting_date", ct);
        var company = await CompanyInfo.LoadAsync(m, d.Str("company"), ct);

        var activeDims = (await m.QueryAsync("AccountingDimension", [], ct, take: 100))
            .Where(x => x.Data.Bool("is_active"))
            .Select(x => x.Data.Str("dimension_code"))
            .Where(code => !string.IsNullOrWhiteSpace(code) && code != "cost_center")
            .Cast<string>()
            .ToList();

        var posting = new Posting(date, d.Str("remarks"));
        foreach (var row in d.Rows("accounts"))
        {
            var account = row.Str("account")!;
            var isControl = (await m.GetAsync("Account", account, ct))?.Data.Bool("is_control_account") == true;
            var partyType = row.Str("party_type"); var party = row.Str("party");
            string? againstType = null, againstName = null;
            if (isControl && party is not null) { againstType = c.Doc.DocType; againstName = c.Doc.Name; }

            var dimMap = new Dictionary<string, string>(StringComparer.Ordinal);
            void AddDim(string key, string? val) { if (!string.IsNullOrWhiteSpace(val)) dimMap[key] = val.Trim(); }
            AddDim("project", row.Str("project"));
            AddDim("location", row.Str("location"));
            AddDim("sales_channel", row.Str("sales_channel") ?? d.Str("sales_channel"));
            foreach (var code in activeDims)
                AddDim(code, row.Str(code) ?? d.Str(code));
            var dims = dimMap.Count > 0 ? dimMap : null;

            posting.Dr(account, row.Dec("base_debit"), partyType, party, againstType, againstName, row.Str("cost_center"), row.Str("description"), dims);
            posting.Cr(account, row.Dec("base_credit"), partyType, party, againstType, againstName, row.Str("cost_center"), row.Str("description"), dims);
        }
        posting.Balance(company.Default("round_off_account"), company.Default("round_off_cost_center"), 1m, "round-off");
        var lines = posting.Build();
        await BudgetControl.CheckAsync(c, m, ledger, lines, company.Name, ct);
        c.AddLedgers(lines);
    }

    public async Task OnCancelAsync(HookContext c, CancellationToken ct)
    {
        if (await OpenItems.HasSettlementAsync(ledger, c.Doc.TenantId, c.Doc.DocType, c.Doc.Name, ct))
            throw Errors.One("name", $"Opening balances in {c.Doc.Name} have been settled; cancel the payments first");
        await Reversal.ApplyAsync(c, ledger, new Masters(store, c.Doc.TenantId), clock, ct);
    }
}
