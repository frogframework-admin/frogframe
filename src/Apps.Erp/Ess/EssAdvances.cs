using System.Globalization;
using Apps.Erp.Hooks;
using Framework.Accounting;
using Framework.Documents;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Ess;

/// <param name="Amount">Requested advance, greater than zero.</param>
/// <param name="SettleByDate">Optional yyyy-MM-dd by which the employee settles the advance with an expense claim.</param>
/// <param name="Submit">False keeps the request as a draft (default: submit at once).</param>
public sealed record EssAdvanceRequest(string? Purpose, decimal? Amount, string? SettleByDate, bool? Submit);

/// <summary>What the employee still has to settle: advances paid out minus what was settled by claims or returned.</summary>
public sealed record EssAdvanceSummary(decimal Outstanding, int OpenAdvances, decimal Pending);

/// <summary>
/// Employee advances (cash advances) of the ESS app. Created and submitted as the employee, so the EmployeeAdvance hook
/// (line approver, advance account), the EmployeeAdvanceApproval workflow (line manager → Finance) and row permissions apply
/// exactly as on the desk. Settlement can be attached directly from ESS expense claims; payment posting stays on the web desk.
/// </summary>
public sealed class EssAdvanceService(DocumentService docs, IDocumentStore store, TimeProvider? clock = null, ILedgerReader? ledger = null)
{
    public const int MaxPurposeLength = 140;

    public async Task<Document> CreateAsync(UserContext user, string employee, EssAdvanceRequest req, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        var purpose = req.Purpose?.Trim();
        if (string.IsNullOrEmpty(purpose)) errors.Add(new FieldError("purpose", "Purpose is required"));
        else if (purpose.Length > MaxPurposeLength) errors.Add(new FieldError("purpose", $"At most {MaxPurposeLength} characters"));
        if (req.Amount is not > 0) errors.Add(new FieldError("amount", "Amount must be greater than zero"));

        var today = DateOnly.FromDateTime((clock ?? TimeProvider.System).GetLocalNow().Date);
        DateOnly? settleBy = null;
        if (!string.IsNullOrWhiteSpace(req.SettleByDate))
        {
            if (!DateOnly.TryParseExact(req.SettleByDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var s))
                errors.Add(new FieldError("settleByDate", "Date format must be yyyy-MM-dd"));
            else if (s < today) errors.Add(new FieldError("settleByDate", "Settle-by date cannot be in the past"));
            else settleBy = s;
        }
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        var payload = new Dictionary<string, object?>
        {
            ["employee"] = employee, ["purpose"] = purpose, ["advance_amount"] = req.Amount, ["posting_date"] = D.Iso(today),
        };
        if (settleBy is { } sb) payload["settle_by_date"] = D.Iso(sb);

        var doc = await docs.InsertAsync(user, "EmployeeAdvance", payload, "Created via ESS Mobile", ct);
        if (req.Submit == false) return doc;
        return await docs.RunActionAsync(user, "EmployeeAdvance", doc.Name, "Submit for approval", doc.Version, null, ct);
    }

    /// <summary>The employee's advances, newest first, with live paid/settled/returned balances hydrated from the ledger.</summary>
    public async Task<IReadOnlyList<Document>> MineAsync(UserContext user, string employee, int take, CancellationToken ct)
    {
        var list = await new Masters(store, user.TenantId).QueryAsync("EmployeeAdvance", [new("employee", "=", employee)], ct, StandardFields.Modified, "desc", take);
        await EssPaymentTrackerService.HydrateAdvancesAsync(ledger, user.TenantId, list, ct);
        return list;
    }

    /// <summary>One advance of the employee; someone else's is reported as not found.</summary>
    public async Task<Document> GetOwnAsync(UserContext user, string employee, string name, CancellationToken ct)
    {
        var doc = await docs.GetAsync(user, "EmployeeAdvance", name, ct);
        return doc.Data.Str("employee") == employee ? doc : throw new DocumentNotFoundException("EmployeeAdvance", name);
    }

    /// <summary>Outstanding (paid, not yet settled or returned) and pending (awaiting approval) amounts over <paramref name="advances"/>.</summary>
    public static EssAdvanceSummary Summarise(IEnumerable<Document> advances)
    {
        decimal outstanding = 0, pending = 0;
        var open = 0;
        foreach (var a in advances)
        {
            if (a.WorkflowState is "Pending Manager" or "Pending Finance") pending += a.Data.Dec("advance_amount");
            if (a.WorkflowState != "Approved") continue;
            var left = Outstanding(a);
            if (left <= 0) continue;
            outstanding += left;
            open++;
        }
        return new EssAdvanceSummary(outstanding, open, pending);
    }

    public static decimal Outstanding(Document a) =>
        Math.Max(0, a.Data.Dec("paid_amount") - a.Data.Dec("settled_amount") - a.Data.Dec("returned_amount"));
}
