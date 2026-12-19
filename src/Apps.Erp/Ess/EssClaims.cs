using System.Globalization;
using Apps.Erp.Hooks;
using Framework.Accounting;
using Framework.Documents;
using Framework.Files;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Ess;

/// <param name="ExpenseDate">yyyy-MM-dd.</param>
/// <param name="ExpenseType">Name of an active ExpenseClaimType.</param>
/// <param name="ReceiptFileId">File id from <c>POST /expense-claims/receipts</c>.</param>
public sealed record EssClaimItemRequest(string? ExpenseDate, string? ExpenseType, string? Description, decimal? Amount, string? ReceiptFileId);

/// <param name="Submit">False keeps the claim as a draft (default: submit at once).</param>
/// <param name="EmployeeAdvance">Optional approved EmployeeAdvance name to settle against this claim.</param>
/// <param name="AdvanceSettled">Optional amount to deduct from <paramref name="EmployeeAdvance"/>. When omitted while <paramref name="EmployeeAdvance"/> is set, automatically uses <c>min(totalClaimed, openAdvanceBalance)</c>.</param>
public sealed record EssClaimRequest(
    string? Purpose,
    string? Project,
    IReadOnlyList<EssClaimItemRequest>? Items,
    bool? Submit,
    string? EmployeeAdvance = null,
    decimal? AdvanceSettled = null);

/// <param name="MaxAmountPerItem">Zero or less means no limit per item.</param>
/// <param name="ClaimedThisYear">What the employee claimed this year on this type (claims not rejected or cancelled).</param>
public sealed record EssClaimType(string Name, bool RequiresReceipt, decimal MaxAmountPerItem, decimal ClaimedThisYear);

/// <summary>An approved EmployeeAdvance with remaining open balance that the employee can settle via an ExpenseClaim.</summary>
public sealed record EssSettleableAdvance(
    string Name,
    string? Purpose,
    string? PostingDate,
    string? SettleByDate,
    decimal AdvanceAmount,
    decimal PaidAmount,
    decimal SettledAmount,
    decimal ReturnedAmount,
    decimal OpenBalance);

/// <summary>
/// Expense claims of the ESS app. Claims are created and submitted as the employee, so the workflow
/// (project approver → line manager → Finance), the ExpenseClaim hook validation and row permissions apply exactly as on the desk.
/// </summary>
public sealed class EssClaimService(DocumentService docs, IDocumentStore store, FileService fileService, ILedgerReader? ledger = null)
{
    /// <summary>Maximum number of expense rows the app may send in one claim.</summary>
    public const int MaxItems = 50;

    /// <summary>Active expense types with their rules and the amount the employee already claimed in <paramref name="year"/>.</summary>
    public async Task<IReadOnlyList<EssClaimType>> TypesAsync(UserContext user, string employee, int year, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var types = await m.QueryAsync("ExpenseClaimType", [], ct, take: 500);
        var claimed = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var claim in await m.QueryAsync("ExpenseClaim", [new("employee", "=", employee)], ct, take: 1000))
        {
            if (claim.WorkflowState is "Rejected" or "Cancelled") continue;
            foreach (var row in claim.Data.Rows("items"))
            {
                if (D.ToDate(row.GetValueOrDefault("expense_date")) is not { } date || date.Year != year || row.Str("expense_type") is not { } type) continue;
                claimed[type] = claimed.GetValueOrDefault(type) + row.Dec("amount");
            }
        }
        return types
            .Where(t => !(t.Data.TryGetValue("is_active", out var active) && active is false))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Select(t => new EssClaimType(t.Name, t.Data.Bool("requires_receipt"), t.Data.Dec("max_amount_per_item"), claimed.GetValueOrDefault(t.Name)))
            .ToList();
    }

    /// <summary>Approved employee advances with an open balance that can be attached to a new expense claim for settlement.</summary>
    public async Task<IReadOnlyList<EssSettleableAdvance>> SettleableAdvancesAsync(UserContext user, string employee, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var advances = await m.QueryAsync("EmployeeAdvance", [new("employee", "=", employee)], ct, StandardFields.Modified, "desc", 200);
        await EssPaymentTrackerService.HydrateAdvancesAsync(ledger, user.TenantId, advances, ct);

        var result = new List<EssSettleableAdvance>();
        foreach (var adv in advances)
        {
            if (adv.WorkflowState != Approval.Approved) continue;
            decimal openBalance;
            if (ledger is not null)
            {
                var open = await OpenItems.GetForDirectionAsync(ledger, user.TenantId, "EmployeeAdvance", adv.Name, "Employee", employee, true, ct);
                openBalance = open is not null && open.NetBase > 0m ? open.NetBase : 0m;
            }
            else
            {
                openBalance = Math.Max(0m, adv.Data.Dec("advance_amount") - adv.Data.Dec("settled_amount") - adv.Data.Dec("returned_amount"));
            }

            if (openBalance <= 0m) continue;
            result.Add(new EssSettleableAdvance(
                adv.Name,
                adv.Data.Str("purpose"),
                adv.Data.Str("posting_date"),
                adv.Data.Str("settle_by_date"),
                adv.Data.Dec("advance_amount"),
                adv.Data.Dec("paid_amount"),
                adv.Data.Dec("settled_amount"),
                adv.Data.Dec("returned_amount"),
                openBalance));
        }

        return result;
    }

    /// <summary>Stores a receipt (image, PDF) for an expense row and returns the file id to put in <see cref="EssClaimItemRequest.ReceiptFileId"/>.</summary>
    public Task<string> UploadReceiptAsync(UserContext user, string fileName, Stream content, CancellationToken ct) =>
        fileService.UploadFieldFileAsync(user, "ExpenseClaimItem", "receipt", fileName, content, ct, parentDocType: "ExpenseClaim");

    public async Task<Document> CreateAsync(UserContext user, string employee, EssClaimRequest req, CancellationToken ct)
    {
        var items = req.Items ?? [];
        if (items.Count == 0)
            throw new ValidationFailedException([new FieldError("items", "Add at least one expense")]);
        if (items.Count > MaxItems)
            throw new ValidationFailedException([new FieldError("items", $"At most {MaxItems} expenses per claim")]);

        var rows = new List<Dictionary<string, object?>>();
        decimal totalClaimed = 0m;
        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (it.Amount is not > 0)
                throw new ValidationFailedException([new FieldError($"items[{i}].amount", "Amount must be greater than zero")]);
            if (!DateOnly.TryParseExact(it.ExpenseDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                throw new ValidationFailedException([new FieldError($"items[{i}].expenseDate", "Date format must be yyyy-MM-dd")]);
            totalClaimed += it.Amount.Value;
            rows.Add(new Dictionary<string, object?>
            {
                ["expense_date"] = D.Iso(date),
                ["expense_type"] = string.IsNullOrWhiteSpace(it.ExpenseType) ? null : it.ExpenseType.Trim(),
                ["description"] = string.IsNullOrWhiteSpace(it.Description) ? null : it.Description.Trim(),
                ["amount"] = it.Amount,
                ["receipt"] = string.IsNullOrWhiteSpace(it.ReceiptFileId) ? null : it.ReceiptFileId,
            });
        }

        var payload = new Dictionary<string, object?>
        {
            ["employee"] = employee, ["purpose"] = string.IsNullOrWhiteSpace(req.Purpose) ? null : req.Purpose.Trim(), ["items"] = rows,
        };
        if (!string.IsNullOrWhiteSpace(req.Project)) payload["project"] = req.Project.Trim();

        var advName = string.IsNullOrWhiteSpace(req.EmployeeAdvance) ? null : req.EmployeeAdvance.Trim();
        if (advName is null && req.AdvanceSettled is > 0m)
            throw new ValidationFailedException([new FieldError("employeeAdvance", "Select the employee advance to settle")]);
        if (req.AdvanceSettled is < 0m)
            throw new ValidationFailedException([new FieldError("advanceSettled", "Advance settled amount cannot be negative")]);

        if (advName is not null)
        {
            decimal settleAmount;
            if (req.AdvanceSettled is { } explicitSettle)
            {
                if (explicitSettle <= 0m)
                    throw new ValidationFailedException([new FieldError("advanceSettled", "Advance settled amount must be greater than zero")]);
                settleAmount = explicitSettle;
            }
            else if (ledger is not null)
            {
                var open = await OpenItems.GetForDirectionAsync(ledger, user.TenantId, "EmployeeAdvance", advName, "Employee", employee, true, ct);
                var openBalance = open is not null && open.NetBase > 0m ? open.NetBase : 0m;
                if (openBalance <= 0m)
                    throw new ValidationFailedException([new FieldError("employeeAdvance", $"Advance {advName} has no remaining open balance to settle")]);
                settleAmount = Math.Min(totalClaimed, openBalance);
            }
            else
            {
                settleAmount = totalClaimed;
            }

            payload["employee_advance"] = advName;
            payload["advance_settled"] = settleAmount;
        }

        var doc = await docs.InsertAsync(user, "ExpenseClaim", payload, "Created via ESS Mobile", ct);
        if (req.Submit == false) return doc;
        var action = doc.Data.Str("project_approver") is null ? "Submit for approval" : "Submit for project approval";
        return await docs.RunActionAsync(user, "ExpenseClaim", doc.Name, action, doc.Version, null, ct);
    }

    /// <summary>The employee's claims, newest first, with live payment status hydrated from the ledger.</summary>
    public async Task<IReadOnlyList<Document>> MineAsync(UserContext user, string employee, int take, CancellationToken ct)
    {
        var list = await new Masters(store, user.TenantId).QueryAsync("ExpenseClaim", [new("employee", "=", employee)], ct, StandardFields.Modified, "desc", take);
        await EssPaymentTrackerService.HydrateClaimsAsync(ledger, user.TenantId, list, ct);
        return list;
    }

    /// <summary>One claim of the employee; someone else's claim is reported as not found.</summary>
    public async Task<Document> GetOwnAsync(UserContext user, string employee, string name, CancellationToken ct)
    {
        var doc = await docs.GetAsync(user, "ExpenseClaim", name, ct);
        return doc.Data.Str("employee") == employee ? doc : throw new DocumentNotFoundException("ExpenseClaim", name);
    }
}
