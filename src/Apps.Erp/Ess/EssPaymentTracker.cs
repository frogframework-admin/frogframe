using Apps.Erp.Hooks;
using Framework.Accounting;
using Framework.Documents;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Ess;

/// <summary>One posted (non-cancelled) PaymentEntry allocated against an employee's ExpenseClaim or EmployeeAdvance.</summary>
public sealed record EssPaymentRecord(
    string PaymentEntry,
    string PaymentType,
    string PostingDate,
    decimal Amount,
    string? ModeOfPayment,
    string? ReferenceNo,
    string? ReferenceDate,
    string? Remarks);

/// <summary>One milestone in the ESS payment timeline (Submitted → Approved → Paid / Settled).</summary>
public sealed record EssPaymentTimelineStep(
    string Key,
    string Label,
    bool Completed,
    string? Date,
    string? Detail);

/// <summary>Payment and settlement tracking summary for an ExpenseClaim or EmployeeAdvance.</summary>
public sealed record EssPaymentTracking(
    string DocType,
    string DocName,
    string PaymentStatus,
    decimal TotalAmount,
    decimal PaidAmount,
    decimal SettledAmount,
    decimal ReturnedAmount,
    decimal RemainingAmount,
    IReadOnlyList<EssPaymentRecord> Payments,
    IReadOnlyList<EssPaymentTimelineStep> Timeline);

/// <summary>
/// Reads posted PaymentEntry allocations and GL open-item balances for ExpenseClaim and EmployeeAdvance
/// so ESS mobile users can track disbursement status, bank transfer references, and settlement progress.
/// </summary>
public sealed class EssPaymentTrackerService(ILedgerReader ledger, IDocumentStore store)
{
    public async Task<EssPaymentTracking> TrackClaimAsync(UserContext user, Document claim, CancellationToken ct)
    {
        var employee = claim.Data.Str("employee") ?? "";
        var totalClaimed = claim.Data.Dec("total_claimed");
        var advanceSettled = claim.Data.Dec("advance_settled");
        var netPayable = claim.Data.TryGetValue("net_payable", out var np) && np is not null
            ? claim.Data.Dec("net_payable")
            : Math.Max(0m, totalClaimed - advanceSettled);

        var payments = new List<EssPaymentRecord>();
        decimal paid = 0m;
        string status;

        if (claim.WorkflowState == Approval.Approved)
        {
            var m = new Masters(store, user.TenantId);
            var rows = (await ledger.GetAgainstAsync(user.TenantId, "ExpenseClaim", claim.Name, ct))
                .Where(e => e.Party == employee)
                .ToList();
            payments = await BuildPaymentRecordsAsync(m, rows, isAdvance: false, advanceAccount: null, ct);
            paid = payments.Where(p => p.PaymentType == "Pay").Sum(p => p.Amount);
            status = netPayable <= 0m || paid >= netPayable ? "Paid"
                : paid > 0m ? "Partly Paid" : "Unpaid";
        }
        else
        {
            status = claim.WorkflowState ?? "Draft";
        }

        var remaining = Math.Max(0m, netPayable - paid);
        var timeline = BuildClaimTimeline(claim, netPayable, advanceSettled, paid, payments);

        return new EssPaymentTracking(
            "ExpenseClaim",
            claim.Name,
            status,
            netPayable,
            paid,
            advanceSettled,
            0m,
            remaining,
            payments,
            timeline);
    }

    public async Task<EssPaymentTracking> TrackAdvanceAsync(UserContext user, Document advance, CancellationToken ct)
    {
        var employee = advance.Data.Str("employee") ?? "";
        var amount = advance.Data.Dec("advance_amount");
        var advanceAcc = advance.Data.Str("advance_account");

        var payments = new List<EssPaymentRecord>();
        decimal paid = 0m, settled = 0m, returned = 0m;
        string status;

        if (advance.WorkflowState == Approval.Approved)
        {
            var m = new Masters(store, user.TenantId);
            var rows = (await ledger.GetAgainstAsync(user.TenantId, "EmployeeAdvance", advance.Name, ct))
                .Where(e => e.Party == employee)
                .ToList();

            var own = rows.Where(e => e.VoucherType == "EmployeeAdvance" && e.VoucherName == advance.Name).ToList();
            var payableAcc = own.FirstOrDefault(e => e.Account != advanceAcc)?.Account;

            paid = rows.Where(e => e.Account == payableAcc && e.VoucherType == "PaymentEntry").Sum(e => e.Debit - e.Credit);
            settled = rows.Where(e => e.Account == advanceAcc && e.VoucherType == "ExpenseClaim").Sum(e => e.Credit - e.Debit);
            returned = rows.Where(e => e.Account == advanceAcc && e.VoucherType == "PaymentEntry").Sum(e => e.Credit - e.Debit);

            payments = await BuildPaymentRecordsAsync(m, rows, isAdvance: true, advanceAccount: advanceAcc, ct);
            status = paid <= 0m ? "Unpaid"
                : settled + returned >= amount ? "Completed"
                : settled > 0m ? "Partly Settled" : "Paid";
        }
        else
        {
            status = advance.WorkflowState ?? "Draft";
        }

        var remainingToSettle = Math.Max(0m, paid - settled - returned);
        var timeline = BuildAdvanceTimeline(advance, amount, paid, settled, returned, payments);

        return new EssPaymentTracking(
            "EmployeeAdvance",
            advance.Name,
            status,
            amount,
            paid,
            settled,
            returned,
            remainingToSettle,
            payments,
            timeline);
    }

    /// <summary>Hydrates <c>payment_status</c> on list-queried ExpenseClaim documents (where OnLoad hooks do not run).</summary>
    public static async Task HydrateClaimsAsync(ILedgerReader? ledger, string tenantId, IReadOnlyList<Document> claims, CancellationToken ct)
    {
        if (ledger is null) return;
        foreach (var c in claims)
        {
            if (c.WorkflowState != Approval.Approved) continue;
            var emp = c.Data.Str("employee") ?? "";
            var open = await OpenItems.GetForDirectionAsync(ledger, tenantId, "ExpenseClaim", c.Name, "Employee", emp, false, ct);
            var due = c.Data.Dec("net_payable");
            var outstanding = open is null ? 0m : Math.Abs(open.NetBase);
            c.Data["payment_status"] = due <= 0m || outstanding == 0m ? "Paid"
                : outstanding >= due ? "Unpaid" : "Partly Paid";
        }
    }

    /// <summary>Hydrates <c>paid_amount</c>, <c>settled_amount</c>, <c>returned_amount</c>, and <c>advance_status</c> on list-queried EmployeeAdvance documents.</summary>
    public static async Task HydrateAdvancesAsync(ILedgerReader? ledger, string tenantId, IReadOnlyList<Document> advances, CancellationToken ct)
    {
        if (ledger is null) return;
        foreach (var a in advances)
        {
            if (a.WorkflowState != Approval.Approved) continue;
            var emp = a.Data.Str("employee") ?? "";
            var rows = (await ledger.GetAgainstAsync(tenantId, "EmployeeAdvance", a.Name, ct))
                .Where(e => e.Party == emp)
                .ToList();
            var advAcc = a.Data.Str("advance_account");
            var own = rows.Where(e => e.VoucherType == "EmployeeAdvance" && e.VoucherName == a.Name).ToList();
            var payableAcc = own.FirstOrDefault(e => e.Account != advAcc)?.Account;
            var paid = rows.Where(e => e.Account == payableAcc && e.VoucherType == "PaymentEntry").Sum(e => e.Debit - e.Credit);
            var settled = rows.Where(e => e.Account == advAcc && e.VoucherType == "ExpenseClaim").Sum(e => e.Credit - e.Debit);
            var returned = rows.Where(e => e.Account == advAcc && e.VoucherType == "PaymentEntry").Sum(e => e.Credit - e.Debit);

            a.Data["paid_amount"] = paid;
            a.Data["settled_amount"] = settled;
            a.Data["returned_amount"] = returned;
            a.Data["advance_status"] = paid <= 0m ? "Unpaid"
                : settled + returned >= a.Data.Dec("advance_amount") ? "Completed"
                : settled > 0m ? "Partly Settled" : "Paid";
        }
    }

    private static async Task<List<EssPaymentRecord>> BuildPaymentRecordsAsync(
        Masters m,
        List<LedgerEntry> rows,
        bool isAdvance,
        string? advanceAccount,
        CancellationToken ct)
    {
        var result = new List<EssPaymentRecord>();
        var paymentGroups = rows
            .Where(e => e.VoucherType == "PaymentEntry")
            .GroupBy(e => e.VoucherName, StringComparer.Ordinal);

        foreach (var g in paymentGroups)
        {
            // Net out reversals/cancellations: if Debit - Credit sums to 0, this payment entry was cancelled.
            var netDebit = g.Sum(e => e.Debit - e.Credit);
            if (netDebit == 0m) continue;

            var pe = await m.GetAsync("PaymentEntry", g.Key, ct);
            if (pe is not null && pe.DocStatus == DocStatus.Cancelled) continue;

            var isReturn = isAdvance && advanceAccount is not null && g.All(e => e.Account == advanceAccount) && netDebit < 0m;
            var paymentType = pe?.Data.Str("payment_type") ?? (isReturn ? "Receive" : "Pay");
            var amount = Math.Abs(netDebit);
            var postingDate = pe?.Data.Str("posting_date") ?? D.Iso(g.Min(e => e.PostingDate));

            result.Add(new EssPaymentRecord(
                g.Key,
                paymentType,
                postingDate,
                amount,
                pe?.Data.Str("mode_of_payment"),
                pe?.Data.Str("reference_no"),
                pe?.Data.Str("reference_date"),
                pe?.Data.Str("remarks")));
        }

        return result.OrderBy(p => p.PostingDate, StringComparer.Ordinal)
            .ThenBy(p => p.PaymentEntry, StringComparer.Ordinal)
            .ToList();
    }

    private static List<EssPaymentTimelineStep> BuildClaimTimeline(
        Document claim,
        decimal netPayable,
        decimal advanceSettled,
        decimal paid,
        List<EssPaymentRecord> payments)
    {
        var state = claim.WorkflowState ?? "Draft";
        var isSubmitted = state != "Draft";
        var isApproved = state == Approval.Approved;
        var isPaid = isApproved && (netPayable <= 0m || paid >= netPayable);
        var lastPay = payments.LastOrDefault(p => p.PaymentType == "Pay");

        var steps = new List<EssPaymentTimelineStep>
        {
            new("submitted", "Submitted", isSubmitted, claim.Data.Str("posting_date") ?? D.Iso(DateOnly.FromDateTime(claim.Created.Date)),
                isSubmitted ? $"State: {state}" : "Saved as draft"),
            new("approved", "Approved by Finance", isApproved, isApproved ? D.Iso(DateOnly.FromDateTime(claim.Modified.Date)) : null,
                isApproved
                    ? (advanceSettled > 0m ? $"Advance settled: {advanceSettled:N0}; net payable: {netPayable:N0}" : $"Net payable: {netPayable:N0}")
                    : (state is "Rejected" or "Cancelled" ? state : "Pending approval")),
        };

        var payDetail = netPayable <= 0m && isApproved
            ? "Fully covered by employee advance"
            : isPaid && lastPay is not null
                ? $"Paid {paid:N0}" + (string.IsNullOrEmpty(lastPay.ReferenceNo) ? "" : $" (Ref: {lastPay.ReferenceNo})")
                : paid > 0m
                    ? $"Partly paid {paid:N0} of {netPayable:N0}"
                    : "Awaiting disbursement";

        steps.Add(new("paid", "Disbursed", isPaid, lastPay?.PostingDate, payDetail));
        return steps;
    }

    private static List<EssPaymentTimelineStep> BuildAdvanceTimeline(
        Document advance,
        decimal amount,
        decimal paid,
        decimal settled,
        decimal returned,
        List<EssPaymentRecord> payments)
    {
        var state = advance.WorkflowState ?? "Draft";
        var isSubmitted = state != "Draft";
        var isApproved = state == Approval.Approved;
        var isPaid = isApproved && paid > 0m;
        var isCompleted = isPaid && (settled + returned >= amount);
        var firstPay = payments.FirstOrDefault(p => p.PaymentType == "Pay");
        var lastReturn = payments.LastOrDefault(p => p.PaymentType == "Receive");

        var payDetail = isPaid && firstPay is not null
            ? $"Disbursed {paid:N0}" + (string.IsNullOrEmpty(firstPay.ReferenceNo) ? "" : $" (Ref: {firstPay.ReferenceNo})")
            : "Awaiting disbursement";

        var settleDetail = isCompleted
            ? $"Settled {settled:N0}" + (returned > 0m ? $", returned {returned:N0}" : "")
            : settled > 0m || returned > 0m
                ? $"Settled {settled:N0}, returned {returned:N0}; remaining {Math.Max(0m, paid - settled - returned):N0}"
                : isPaid ? $"Outstanding {paid:N0} to settle" : "Not yet disbursed";

        return
        [
            new("submitted", "Submitted", isSubmitted, advance.Data.Str("posting_date"), isSubmitted ? $"State: {state}" : "Saved as draft"),
            new("approved", "Approved by Finance", isApproved, isApproved ? D.Iso(DateOnly.FromDateTime(advance.Modified.Date)) : null,
                isApproved ? $"Approved amount: {amount:N0}" : (state is "Rejected" or "Cancelled" ? state : "Pending approval")),
            new("paid", "Disbursed", isPaid, firstPay?.PostingDate, payDetail),
            new("settled", "Settled / Completed", isCompleted, lastReturn?.PostingDate, settleDetail),
        ];
    }
}
