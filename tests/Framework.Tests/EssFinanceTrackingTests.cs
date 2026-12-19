using System.Globalization;
using Apps.Erp.Ess;
using Apps.Erp.Hooks;
using Framework.Accounting;
using Framework.Documents;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

/// <summary>ESS accounting integrations: advance settlement from expense claims and PaymentEntry tracking/timeline.</summary>
sealed partial class Tests
{
    [Test]
    public async Task Ess_claim_settles_employee_advance_and_tracks_payment_entries()
    {
        var directory = new FixedUserDirectory(() => [MatrixUser("STAFF-A"), MatrixUser("MGR-A"), MatrixUser("FIN-USER", "Finance-Payable", "Employee")]);
        await using var sp = BuildEssRequestProvider(s =>
        {
            s.Replace(ServiceDescriptor.Singleton<IUserDirectory>(directory));
            s.AddSingleton<EssClaimService>();
            s.AddSingleton<EssAdvanceService>();
            s.AddSingleton<EssPaymentTrackerService>();
        });

        var (docs, _, _) = await MatrixSetupAsync(sp);
        var claims = sp.GetRequiredService<EssClaimService>();
        var advances = sp.GetRequiredService<EssAdvanceService>();
        var tracker = sp.GetRequiredService<EssPaymentTrackerService>();
        var svc = sp.GetRequiredService<EssRequestService>();

        var sys = UserContext.System("acme");
        var staff = MatrixUser("STAFF-A");
        var manager = MatrixUser("MGR-A");
        var finance = MatrixUser("FIN-USER", "Finance-Payable", "Employee");
        var today = MatrixToday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var monthStart = new DateOnly(MatrixToday.Year, MatrixToday.Month, 1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var monthEnd = new DateOnly(MatrixToday.Year, MatrixToday.Month, DateTime.DaysInMonth(MatrixToday.Year, MatrixToday.Month)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        // Setup CoA, Bank, Period, ExpenseClaimType
        await docs.InsertAsync(sys, "Account", P(("account_code", "1110"), ("account_name", "Bank BCA"), ("root_type", "Asset"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Debit"), ("account_type", "Bank"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "1130"), ("account_name", "Employee Advances"), ("root_type", "Asset"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Debit"), ("account_type", "Advance"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "2120"), ("account_name", "Employee Payable"), ("root_type", "Liability"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Credit"), ("account_type", "Payable"), ("is_control_account", true), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "5100"), ("account_name", "Travel Expense"), ("root_type", "Expense"),
            ("report_type", "Profit and Loss"), ("normal_balance", "Debit"), ("is_group", false), ("is_active", true)));

        var company = await docs.GetAsync(sys, "Company", "ACME");
        company.Data["default_payable_account"] = "2120";
        await docs.UpdateAsync(sys, "Company", "ACME", company.Version, company.Data);

        await docs.InsertAsync(sys, "Bank", P(("bank_code", "BCA"), ("bank_name", "BCA")));
        await docs.InsertAsync(sys, "BankAccount", P(("bank_account_code", "BCA Ops"), ("account_name", "BCA Ops"), ("bank", "BCA"), ("account_no", "1234567890"),
            ("company", "ACME"), ("gl_account", "1110"), ("currency", "IDR"), ("is_active", true)));
        await docs.InsertAsync(sys, "FiscalYear", P(("fiscal_year_name", MatrixToday.Year.ToString(CultureInfo.InvariantCulture)),
            ("start_date", $"{MatrixToday.Year}-01-01"), ("end_date", $"{MatrixToday.Year}-12-31"), ("status", "Open")));
        await docs.InsertAsync(sys, "AccountingPeriod", P(("period_name", $"{MatrixToday.Year}-{MatrixToday.Month:00}"),
            ("fiscal_year", MatrixToday.Year.ToString(CultureInfo.InvariantCulture)), ("start_date", monthStart), ("end_date", monthEnd), ("status", "Open")));
        await docs.InsertAsync(sys, "ExpenseClaimType", P(("type_name", "Travel"), ("default_account", "5100"), ("requires_receipt", false), ("max_amount_per_item", 0m)));

        // 1. Staff requests advance 1,000,000 -> Manager & Finance approve
        var adv = await advances.CreateAsync(staff, "STAFF-A", new EssAdvanceRequest("Trip to Semarang", 1_000_000m, null, true), default);
        await svc.DecideAsync(manager, "EmployeeAdvance", adv.Name, "approve", null, null, default);
        await docs.RunActionAsync(finance, "EmployeeAdvance", adv.Name, "Approve", (await docs.GetAsync(sys, "EmployeeAdvance", adv.Name)).Version, null);

        // 2. Finance pays out advance via PaymentEntry (Pay)
        var payAdv = await docs.InsertAsync(sys, "PaymentEntry", P(
            ("payment_type", "Pay"), ("company", "ACME"), ("posting_date", today),
            ("mode_of_payment", "Bank transfer"), ("party_type", "Employee"), ("party", "STAFF-A"),
            ("bank_account", "BCA Ops"), ("party_account", "2120"), ("currency", "IDR"), ("exchange_rate", 1m),
            ("paid_amount", 1_000_000m), ("reference_no", "TRF-ADV-001"), ("reference_date", today),
            ("references", new List<Dictionary<string, object?>>
            {
                new() { ["reference_doctype"] = "EmployeeAdvance", ["reference_name"] = adv.Name, ["allocated_amount"] = 1_000_000m }
            })));
        await docs.RunActionAsync(sys, "PaymentEntry", payAdv.Name, DocActions.Submit, payAdv.Version, null);

        // Advance appears in SettleableAdvancesAsync and MineAsync hydrates live paid_amount
        var settleable = await claims.SettleableAdvancesAsync(staff, "STAFF-A", default);
        Assert.Equal(1, settleable.Count, "1 open settleable advance");
        Assert.Equal(1_000_000m, settleable[0].OpenBalance, "full 1,000,000 open balance");
        var myAdvances = await advances.MineAsync(staff, "STAFF-A", 10, default);
        Assert.Equal(1_000_000m, EssAdvanceService.Summarise(myAdvances).Outstanding, "MineAsync hydrates paid_amount for Summarise");

        // 3. Staff submits ExpenseClaim 1,250,000 settling the advance (auto-capped to 1,000,000; net payable = 250,000)
        var claim = await claims.CreateAsync(staff, "STAFF-A", new EssClaimRequest(
            "Semarang trip expenses", null,
            [new EssClaimItemRequest(today, "Travel", "Hotel & train", 1_250_000m, null)],
            Submit: true,
            EmployeeAdvance: adv.Name,
            AdvanceSettled: null), default);
        Assert.Equal(adv.Name, claim.Data.Str("employee_advance"), "advance linked on claim");
        Assert.Equal(1_000_000m, claim.Data.Dec("advance_settled"), "auto-settled full open advance balance");
        Assert.Equal(250_000m, claim.Data.Dec("net_payable"), "net payable = 1,250,000 - 1,000,000");

        // Approve claim
        await svc.DecideAsync(manager, "ExpenseClaim", claim.Name, "approve", null, null, default);
        await svc.DecideAsync(finance, "ExpenseClaim", claim.Name, "approve", null, null, default);

        // Advance is now fully settled -> no longer in SettleableAdvancesAsync
        Assert.Equal(0, (await claims.SettleableAdvancesAsync(staff, "STAFF-A", default)).Count, "settled advance no longer settleable");

        // 4. Finance pays remaining 250,000 on ExpenseClaim
        var payClaim = await docs.InsertAsync(sys, "PaymentEntry", P(
            ("payment_type", "Pay"), ("company", "ACME"), ("posting_date", today),
            ("mode_of_payment", "Bank transfer"), ("party_type", "Employee"), ("party", "STAFF-A"),
            ("bank_account", "BCA Ops"), ("party_account", "2120"), ("currency", "IDR"), ("exchange_rate", 1m),
            ("paid_amount", 250_000m), ("reference_no", "TRF-CLM-002"), ("reference_date", today),
            ("references", new List<Dictionary<string, object?>>
            {
                new() { ["reference_doctype"] = "ExpenseClaim", ["reference_name"] = claim.Name, ["allocated_amount"] = 250_000m }
            })));
        await docs.RunActionAsync(sys, "PaymentEntry", payClaim.Name, DocActions.Submit, payClaim.Version, null);

        // 5. Verify PaymentTracker for both Claim and Advance
        var claimDoc = await claims.GetOwnAsync(staff, "STAFF-A", claim.Name, default);
        var claimTrack = await tracker.TrackClaimAsync(staff, claimDoc, default);
        Assert.Equal("Paid", claimTrack.PaymentStatus, "claim tracking shows Paid");
        Assert.Equal(250_000m, claimTrack.PaidAmount, "claim paid amount = 250,000");
        Assert.Equal(0m, claimTrack.RemainingAmount, "claim remaining = 0");
        Assert.Equal("TRF-CLM-002", claimTrack.Payments.Single().ReferenceNo, "bank transfer ref captured");
        Assert.True(claimTrack.Timeline.All(t => t.Completed), "all claim timeline steps completed");

        var advDoc = await advances.GetOwnAsync(staff, "STAFF-A", adv.Name, default);
        var advTrack = await tracker.TrackAdvanceAsync(staff, advDoc, default);
        Assert.Equal("Completed", advTrack.PaymentStatus, "advance tracking shows Completed");
        Assert.Equal(1_000_000m, advTrack.PaidAmount, "advance paid = 1,000,000");
        Assert.Equal(1_000_000m, advTrack.SettledAmount, "advance settled = 1,000,000");
        Assert.Equal(0m, advTrack.RemainingAmount, "advance remaining = 0");
        Assert.Equal("TRF-ADV-001", advTrack.Payments.Single().ReferenceNo, "advance disbursement ref captured");
        Assert.True(advTrack.Timeline.All(t => t.Completed), "all advance timeline steps completed");
    }
}
