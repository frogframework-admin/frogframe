using Apps.Erp;
using Apps.Erp.Hooks;
using Framework.Actions;
using Framework.Documents;
using Framework.Expressions;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Payroll formulas (docs/guides/payroll-formulas.md): components calculated from other components, rate tables (grade, level,
/// length of service), attendance, eligibility conditions, calculation order, and the tax allowance gross-up.
/// </summary>
sealed partial class Tests
{
    private static readonly DateOnly PayrollNov2026 = new(2026, 11, 30);

    private static Dictionary<string, RateTable> SampleRateTables() => new(StringComparer.Ordinal)
    {
        ["GAPOK_GRADE"] = new("GAPOK_GRADE", null, [new("G3", null, null, null, 6_000_000m), new("G4", null, null, null, 8_000_000m)]),
        ["BENSIN"] = new("BENSIN", null, [new("STAFF", null, null, null, 20_000m), new("MANAGER", null, null, null, 40_000m)]),
        ["MASA_KERJA"] = new("MASA_KERJA", null,
            [new(null, null, 0m, 3m, 0m), new(null, null, 3m, 5m, 150_000m), new(null, null, 5m, null, 300_000m)]),
    };

    private static List<FormulaComponent> SampleFormulaComponents() =>
    [
        // Listed before GAPOK on purpose: the order comes from the references, not from the list.
        new("Tunjangan Istri", "TUNJ_ISTRI", "Earning", "GAPOK * 10 / 100", "emp.marital_status == 'Married'"),
        new("Gaji Pokok", "GAPOK", "Earning", "lookup('GAPOK_GRADE', emp.grade)", null),
        new("Tunjangan Bensin", "BENSIN", "Earning", "att.present_days * lookup('BENSIN', emp.job_level)", null),
        new("Tunjangan Pulsa", "PULSA", "Earning", "150000", "emp.job_profile in ['SALES', 'SALES-SPV']"),
        new("Tunjangan Masa Kerja", "TMK", "Earning", "lookup_range('MASA_KERJA', emp.years_of_service)", null),
        new("Potongan Absen", "POT_ABSEN", "Deduction", "GAPOK / 21 * att.absent_days", null),
        new("Uang Makan", "MAKAN", "Earning", "div(GAPOK, att.working_days) * 0 + att.present_days * 25000", null),
    ];

    private static Dictionary<string, decimal> RunSampleFormulas(Dictionary<string, object?> emp, Dictionary<string, object?> att)
    {
        var tables = SampleRateTables();
        var results = PayrollFormulas.Evaluate(PayrollFormulas.Order(SampleFormulaComponents()), new FormulaInputs
        {
            Components = new Dictionary<string, decimal>(StringComparer.Ordinal),
            Emp = emp,
            Att = att,
            PeriodEnd = PayrollNov2026,
            Tables = code => tables.GetValueOrDefault(code),
        });
        Assert.True(results.All(r => r.Note.Contains(" = ")), "every row records its formula and inputs");
        return results.ToDictionary(r => r.Component, r => r.Amount, StringComparer.Ordinal);
    }

    [Test]
    public Task Payroll_formulas_grade_percentage_attendance_eligibility_service_and_absence()
    {
        var order = PayrollFormulas.Order(SampleFormulaComponents()).Select(c => c.Variable).ToList();
        Assert.True(order.IndexOf("GAPOK") < order.IndexOf("TUNJ_ISTRI") && order.IndexOf("GAPOK") < order.IndexOf("POT_ABSEN"),
            "components that use GAPOK are calculated after it");

        // Married staff in grade G3, 4 years of service, 18 days present, 2 days absent, not in sales.
        var staff = RunSampleFormulas(
            new() { ["grade"] = "G3", ["job_level"] = "STAFF", ["marital_status"] = "Married", ["job_profile"] = "ADMIN", ["years_of_service"] = 4m },
            new() { ["present_days"] = 18m, ["absent_days"] = 2m, ["working_days"] = 21m });
        Assert.Equal(6_000_000m, staff["Gaji Pokok"], "basic salary from the grade table");
        Assert.Equal(600_000m, staff["Tunjangan Istri"], "10% of basic salary when married");
        Assert.Equal(360_000m, staff["Tunjangan Bensin"], "18 days × staff rate 20,000");
        Assert.True(!staff.ContainsKey("Tunjangan Pulsa"), "phone allowance only for sales job profiles");
        Assert.Equal(150_000m, staff["Tunjangan Masa Kerja"], "3 ≤ 4 years < 5");
        Assert.Equal(571_429m, staff["Potongan Absen"], "6,000,000 / 21 × 2, rounded to whole rupiah");
        Assert.Equal(450_000m, staff["Uang Makan"], "18 days × 25,000");

        // Single sales manager in grade G4, new (0 years), 20 days present, no working days recorded (div by zero guarded).
        var sales = RunSampleFormulas(
            new() { ["grade"] = "G4", ["job_level"] = "MANAGER", ["marital_status"] = "Single", ["job_profile"] = "SALES", ["years_of_service"] = 0m },
            new() { ["present_days"] = 20m, ["absent_days"] = 0m, ["working_days"] = 0m });
        Assert.Equal(8_000_000m, sales["Gaji Pokok"], "grade G4");
        Assert.True(!sales.ContainsKey("Tunjangan Istri") && !sales.ContainsKey("Potongan Absen") && !sales.ContainsKey("Tunjangan Masa Kerja"),
            "no row when the condition is false or the result is 0");
        Assert.Equal(800_000m, sales["Tunjangan Bensin"], "20 days × manager rate 40,000");
        Assert.Equal(150_000m, sales["Tunjangan Pulsa"], "sales job profile");
        return Task.CompletedTask;
    }

    [Test]
    public Task Payroll_formulas_reject_loops_unknown_names_and_bad_tables()
    {
        Assert.Throws<ExpressionException>(() => PayrollFormulas.Order(
            [new("A", "A", "Earning", "B + 1", null), new("B", "B", "Earning", "A * 2", null)]), "loop between two formulas");
        Assert.Throws<ExpressionException>(() => PayrollFormulas.Order([new("A", "A", "Earning", "A + 1", null)]), "formula that uses itself");
        Assert.Throws<ExpressionException>(() => PayrollFormulas.Parse("GAPOK * (10 / 100"), "syntax error");
        Assert.Throws<ExpressionException>(() => PayrollFormulas.Parse("System.IO.File.Delete('x')"), "functions outside the allowlist");

        var unknown = PayrollFormulas.UnknownNames(PayrollFormulas.Parse("GAPOK + TUNJANGAN + emp.grade + emp.nonexistent + att.late_minutes + att.typo + period.month"),
            new HashSet<string> { "GAPOK" }, new HashSet<string> { "grade" });
        Assert.Equal("TUNJANGAN, att.typo, emp.nonexistent", string.Join(", ", unknown), "unknown names are reported, known ones are not");
        Assert.True(!PayrollFormulas.IsValidVariable("emp") && !PayrollFormulas.IsValidVariable("T.Makan") && !PayrollFormulas.IsValidVariable("1A")
                    && PayrollFormulas.IsValidVariable("TUNJ_ISTRI"), "variable name rules");

        var tables = SampleRateTables();
        FormulaInputs Inputs(string grade) => new()
        {
            Components = new Dictionary<string, decimal>(StringComparer.Ordinal),
            Emp = new Dictionary<string, object?> { ["grade"] = grade },
            PeriodEnd = PayrollNov2026,
            Tables = code => tables.GetValueOrDefault(code),
        };
        var basic = new FormulaComponent("Gaji Pokok", "GAPOK", "Earning", "lookup('GAPOK_GRADE', emp.grade)", null);
        var missing = Assert.Throws<ExpressionException>(() => PayrollFormulas.Evaluate([basic], Inputs("G9")), "no row for the key");
        Assert.True(missing.Message.Contains("Gaji Pokok") && missing.Message.Contains("G9"), "error names the component and the key");
        Assert.Throws<ExpressionException>(() => PayrollFormulas.Evaluate(
            [basic with { Formula = "lookup('NOPE', emp.grade)" }], Inputs("G3")), "unknown table");
        Assert.Throws<ExpressionException>(() => PayrollFormulas.Evaluate(
            [basic with { Formula = "emp.grade" }], Inputs("G3")), "formula must give a number");
        return Task.CompletedTask;
    }

    [Test]
    public Task Payroll_rate_tables_use_latest_version_most_specific_row_and_ranges()
    {
        var table = new RateTable("BENSIN", null,
        [
            new(null, null, null, null, 10_000m),                                     // default row for any level
            new("STAFF", null, null, null, 20_000m),
            new("STAFF", "JAKARTA", null, null, 25_000m),                              // more specific: level + location
            new("STAFF", null, null, null, 22_000m, new DateOnly(2026, 12, 1)),        // next version, not valid yet in November
        ]);
        Assert.Equal(20_000m, PayrollFormulas.Lookup(table, PayrollNov2026, null, "staff", null), "key match ignores case");
        Assert.Equal(25_000m, PayrollFormulas.Lookup(table, PayrollNov2026, null, "STAFF", "Jakarta"), "most specific row wins");
        Assert.Equal(20_000m, PayrollFormulas.Lookup(table, PayrollNov2026, null, "STAFF", "Bandung"), "row with empty key 2 matches any location");
        Assert.Equal(10_000m, PayrollFormulas.Lookup(table, PayrollNov2026, null, "INTERN", null), "default row");
        Assert.Equal(22_000m, PayrollFormulas.Lookup(table, new DateOnly(2026, 12, 31), null, "STAFF", null), "December uses the new version only");
        Assert.Throws<ExpressionException>(() => PayrollFormulas.Lookup(table, new DateOnly(2026, 12, 31), null, "INTERN", null),
            "a new version replaces the whole table, including the default row");
        Assert.Equal("3", PayrollFormulas.KeyText(3.0m), "numeric keys such as grade level are matched as text without decimals");

        var service = new RateTable("MASA_KERJA", null, [new(null, null, 0m, 3m, 0m), new(null, null, 3m, 5m, 150_000m), new(null, null, 5m, null, 300_000m)]);
        Assert.Equal("0,0,150000,150000,300000,300000",
            string.Join(",", new[] { 0m, 2.99m, 3m, 4m, 5m, 30m }.Select(y => PayrollFormulas.Lookup(service, PayrollNov2026, y, null, null))),
            "From ≤ value < Up to");

        Assert.Equal(35, PayrollFormulas.CompletedMonths(new DateOnly(2023, 12, 1), PayrollNov2026), "35 whole months");
        Assert.Equal(36, PayrollFormulas.CompletedMonths(new DateOnly(2023, 11, 30), PayrollNov2026), "3 years on the anniversary");
        Assert.Equal(1, PayrollFormulas.CompletedMonths(new DateOnly(2024, 1, 31), new DateOnly(2024, 2, 29)), "month end counts as complete");
        return Task.CompletedTask;
    }

    [Test]
    public Task Payroll_tax_allowance_gross_up_equals_the_tax_it_carries()
    {
        foreach (var (category, ter) in new[] { ("A", PayrollDefaults.TerA), ("B", PayrollDefaults.TerB), ("C", PayrollDefaults.TerC) })
            foreach (var gross in new[] { 4_000_000m, 5_400_001m, 9_999_999m, 15_000_000m, 25_000_000m, 150_000_000m, 1_500_000_000m })
            {
                decimal Tax(decimal t) => Math.Floor((gross + t) * PayrollCalc.TerRate(ter, gross + t) / 100m);
                var allowance = PayrollFormulas.SolveGrossUp(Tax);
                Assert.Equal(Tax(allowance), allowance, $"TER {category}, gross {gross:N0}: allowance = PPh 21 on gross + allowance");
            }

        // Last period (Article 17, annual): the allowance settles too.
        decimal Annual(decimal t)
        {
            var yearGross = 120_000_000m + t;
            var positionCost = Math.Min(yearGross * 0.05m, 6_000_000m);
            return PayrollCalc.Article17(PayrollDefaults.Article17, PayrollCalc.Pkp(yearGross - positionCost - 2_400_000m, 54_000_000m)) - 1_000_000m;
        }
        var december = PayrollFormulas.SolveGrossUp(Annual);
        Assert.Equal(Math.Max(0m, Annual(december)), december, "annual gross-up");
        Assert.Equal(0m, PayrollFormulas.SolveGrossUp(_ => -500_000m), "overpaid tax gives no allowance");
        return Task.CompletedTask;
    }

    [Test]
    public async Task AdditionalSalary_validates_and_flows_into_payslip()
    {
        await using var sp = BuildEssRequestProvider();
        var (docs, _, _) = await MatrixSetupAsync(sp);
        var sys = UserContext.System("acme");
        var hrPayroll = MatrixUser("HR-PAYROLL", ErpRoles.HrPayroll, "Employee");

        // Setup Employee PTKP, SalaryComponents, PayrollSettings, and SalaryAssignment.
        var staffA = await docs.GetAsync(sys, "Employee", "STAFF-A");
        await docs.UpdateAsync(sys, "Employee", "STAFF-A", staffA.Version, new Dictionary<string, object?> { ["ptkp_status"] = "TK/0" });

        await docs.InsertAsync(sys, "Account", new Dictionary<string, object?> { ["account_code"] = "5100", ["account_name"] = "Salary Expense", ["root_type"] = "Expense", ["report_type"] = "Profit and Loss", ["normal_balance"] = "Debit", ["is_group"] = false });
        await docs.InsertAsync(sys, "Account", new Dictionary<string, object?> { ["account_code"] = "2110", ["account_name"] = "Salary Payable", ["root_type"] = "Liability", ["report_type"] = "Balance Sheet", ["normal_balance"] = "Credit", ["is_group"] = false });
        await docs.InsertAsync(sys, "Account", new Dictionary<string, object?> { ["account_code"] = "2120", ["account_name"] = "Tax Payable", ["root_type"] = "Liability", ["report_type"] = "Balance Sheet", ["normal_balance"] = "Credit", ["is_group"] = false });

        await docs.InsertAsync(sys, "SalaryComponent", new Dictionary<string, object?>
        {
            ["component_name"] = "Gaji Pokok", ["component_type"] = "Earning", ["abbreviation"] = "GAPOK",
            ["is_active"] = true, ["is_taxable"] = true, ["is_regular"] = true, ["in_bpjs_base"] = true
        });
        await docs.InsertAsync(sys, "SalaryComponent", new Dictionary<string, object?>
        {
            ["component_name"] = "Tunjangan Formula", ["component_type"] = "Earning", ["abbreviation"] = "TUNJ_F",
            ["calculation_type"] = "Formula", ["formula"] = "GAPOK * 0.1", ["is_active"] = true
        });
        await docs.InsertAsync(sys, "SalaryComponent", new Dictionary<string, object?>
        {
            ["component_name"] = "Adjustment Positif", ["component_type"] = "Earning",
            ["is_active"] = true, ["is_taxable"] = true, ["is_regular"] = false, ["in_bpjs_base"] = false
        });
        await docs.InsertAsync(sys, "SalaryComponent", new Dictionary<string, object?>
        {
            ["component_name"] = "Adjustment Negatif", ["component_type"] = "Deduction",
            ["is_pay_cut"] = true, ["is_taxable"] = true, ["is_regular"] = false, ["in_bpjs_base"] = false, ["is_active"] = true
        });
        await docs.InsertAsync(sys, "SalaryComponent", new Dictionary<string, object?>
        {
            ["component_name"] = "BPJS Kes Perusahaan", ["component_type"] = "Benefit",
            ["is_taxable"] = true, ["account"] = "2110", ["is_active"] = true
        });

        await docs.SetSingleAsync(sys, "PayrollSettings", new Dictionary<string, object?>
        {
            ["base_salary_component"] = "Gaji Pokok",
            ["salary_expense_account"] = "5100",
            ["salary_payable_account"] = "2110",
            ["pph21_payable_account"] = "2120"
        });

        var sa = await docs.InsertAsync(sys, "SalaryAssignment", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A", ["company"] = "ACME", ["from_date"] = "2026-01-01", ["is_active"] = true,
            ["bpjs_employment"] = false, ["pension_member"] = false, ["bpjs_health"] = false,
            ["earnings"] = new List<Dictionary<string, object?>> { new() { ["salary_component"] = "Gaji Pokok", ["amount"] = 5_000_000m } },
            ["benefits"] = new List<Dictionary<string, object?>> { new() { ["salary_component"] = "BPJS Kes Perusahaan", ["amount"] = 200_000m } }
        });
        await docs.RunActionAsync(sys, "SalaryAssignment", sa.Name, DocActions.Submit, sa.Version, null);

        // Validation checks on AdditionalSalaryHook.
        await Assert.Throws<ValidationFailedException>(() =>
            docs.InsertAsync(hrPayroll, "AdditionalSalary", new Dictionary<string, object?>
            {
                ["employee"] = "STAFF-A", ["payroll_date"] = "2026-11-15",
                ["salary_component"] = "Tunjangan Formula", ["amount"] = 100_000m
            }), "formula component rejected in AdditionalSalary");

        await Assert.Throws<ValidationFailedException>(() =>
            docs.InsertAsync(hrPayroll, "AdditionalSalary", new Dictionary<string, object?>
            {
                ["employee"] = "STAFF-A", ["payroll_date"] = "2026-11-15",
                ["salary_component"] = "Adjustment Positif", ["amount"] = 0m
            }), "zero amount rejected in AdditionalSalary");

        // Create & submit positive and negative adjustments for 2026-11, plus a Draft one (must be ignored) and another month (must be ignored).
        var pos = await docs.InsertAsync(hrPayroll, "AdditionalSalary", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A", ["payroll_date"] = "2026-11-10",
            ["salary_component"] = "Adjustment Positif", ["amount"] = 750_000m, ["remarks"] = "Koreksi kurang bayar"
        });
        Assert.Equal("2026-11", pos.Data.Str("period"), "period derived from payroll_date");
        await docs.RunActionAsync(hrPayroll, "AdditionalSalary", pos.Name, DocActions.Submit, pos.Version, null);

        var neg = await docs.InsertAsync(hrPayroll, "AdditionalSalary", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A", ["payroll_date"] = "2026-11-20",
            ["salary_component"] = "Adjustment Negatif", ["amount"] = 250_000m, ["remarks"] = "Koreksi lebih bayar"
        });
        await docs.RunActionAsync(hrPayroll, "AdditionalSalary", neg.Name, DocActions.Submit, neg.Version, null);

        // Draft adjustment in 2026-11 and submitted adjustment in 2026-10 should NOT be pulled.
        await docs.InsertAsync(hrPayroll, "AdditionalSalary", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A", ["payroll_date"] = "2026-11-25",
            ["salary_component"] = "Adjustment Positif", ["amount"] = 999_000m
        });
        var oct = await docs.InsertAsync(hrPayroll, "AdditionalSalary", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A", ["payroll_date"] = "2026-10-15",
            ["salary_component"] = "Adjustment Positif", ["amount"] = 888_000m
        });
        await docs.RunActionAsync(hrPayroll, "AdditionalSalary", oct.Name, DocActions.Submit, oct.Version, null);

        // Create PayrollRun for 2026-11 and run Create payslips.
        var run = await docs.InsertAsync(hrPayroll, "PayrollRun", new Dictionary<string, object?>
        {
            ["company"] = "ACME", ["period"] = "2026-11", ["posting_date"] = "2026-11-30"
        });
        var store = sp.GetRequiredService<IDocumentStore>();
        var registry = sp.GetRequiredService<MetadataRegistry>();
        var createPayslips = new PayrollRunCreatePayslipsAction(store);
        var actionRes = await createPayslips.ExecuteAsync(new FormActionContext
        {
            User = hrPayroll, Meta = registry.Current.Get("PayrollRun"), Doc = run, Docs = docs, Services = sp
        }, default);
        Assert.True(actionRes.Success, actionRes.Message ?? "create payslips failed");

        var payslips = await new Masters(store, "acme").QueryAsync("Payslip", [new FilterClause("payroll_run", "=", run.Name)], default);
        var slip = payslips.Single(s => s.Data.Str("employee") == "STAFF-A");
        var earnings = slip.Data.Rows("earnings");
        var deductions = slip.Data.Rows("deductions");
        var benefits = slip.Data.Rows("benefits");

        Assert.Equal(750_000m, earnings.Single(r => r.Str("salary_component") == "Adjustment Positif").Dec("amount"), "submitted positive adjustment pulled");
        Assert.Equal(250_000m, deductions.Single(r => r.Str("salary_component") == "Adjustment Negatif").Dec("amount"), "submitted negative adjustment pulled");
        Assert.Equal(200_000m, benefits.Single(r => r.Str("salary_component") == "BPJS Kes Perusahaan").Dec("amount"), "benefit copied from assignment");
        Assert.Equal(200_000m, slip.Data.Dec("total_benefits"), "total_benefits recorded");
        Assert.Equal(6_250_000m, slip.Data.Dec("gross_earnings"), "benefit does not inflate gross_earnings (5,000,000 + 500,000 formula + 750,000 adjustment)");
        Assert.Equal(6_200_000m, slip.Data.Dec("taxable_gross"), "taxable_gross = 6,250,000 - 250,000 + 200,000");
        Assert.True(!earnings.Any(r => r.Dec("amount") == 999_000m || r.Dec("amount") == 888_000m), "draft and other-period adjustments ignored");
    }
}
