using System.Globalization;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Persistence;
using Framework.Printing;
using Framework.Security;

namespace Apps.Erp.Printing;

/// <summary>
/// Enriches custom HTML print formats on <c>Payslip</c> with linked Employee, Position, OrganizationUnit,
/// Grade, Company, and combined Pendapatan / Potongan / Benefit tables, plus ready-to-use 2-column presets.
/// </summary>
public sealed class PayslipPrintEnricher(IDocumentStore store) : IPrintContextEnricher
{
    private static readonly string[] EnMonths =
    [
        "", "January", "February", "March", "April", "May", "June",
        "July", "August", "September", "October", "November", "December"
    ];

    public string DocType => "Payslip";

    public IReadOnlyList<PrintVariableDoc> Variables { get; } =
    [
        new("company.name", "Company display name (falls back to letterhead company name)"),
        new("company.address", "Company/branch address (falls back to letterhead address)"),
        new("company.tax_id", "Company NPWP"),
        new("emp.nik", "Employee number (NIK / employee ID)"),
        new("emp.full_name", "Employee full name"),
        new("emp.job_title", "Position title or Job Profile title"),
        new("emp.unit_code", "Organization unit code"),
        new("emp.unit_name", "Organization unit name"),
        new("emp.grade_code", "Grade code"),
        new("emp.grade_name", "Grade name"),
        new("emp.npwp", "Employee NPWP"),
        new("emp.ptkp_status", "Tax / PTKP status (e.g. TK/0, K/3)"),
        new("emp.bank_account", "Default bank account number"),
        new("emp.bank_name", "Default bank code/name"),
        new("slip.period", "Raw payroll period (YYYY-MM)"),
        new("slip.period_label", "Formatted period in English (e.g. December 2026)"),
        new("slip.earnings", "List of payslip earning rows ({ name, amount })"),
        new("slip.earnings_all", "All active Earning components merged with payslip values (includes 0 rows)"),
        new("slip.deductions_combined", "Deduction rows + BPJS TK + BPJS Kesehatan + PPh 21 ({ name, amount })"),
        new("slip.deductions_all", "All active Deduction components + statutory deductions (includes 0 rows)"),
        new("slip.benefits_combined", "Employer BPJS Kesehatan + Employer BPJS Naker + Benefit rows ({ name, amount })"),
        new("slip.benefits_all", "Employer BPJS + all active Benefit components (includes 0 rows)"),
        new("slip.total_earnings", "Gross earnings total"),
        new("slip.total_deductions", "Employee BPJS + PPh 21 withheld + other deductions"),
        new("slip.total_benefits", "Employer BPJS + total benefit components"),
        new("slip.net_pay", "Take-home pay (Net pay)"),
        new("slip.net_pay_words", "Net pay in Indonesian words (Terbilang Rupiah)"),
        new("slip.document_id", "Payslip document ID (e.g. PAY-2026-11-000123)"),
        new("slip.issued_date", "Formatted issued date in English (e.g. 30 November 2026)"),
        new("slip.working_days", "Working days in period"),
        new("slip.absent_days", "Absent days"),
        new("slip.unpaid_leave_days", "Unpaid leave days"),
        new("slip.payable_days", "Payable days"),
        new("slip.attendance_from_date", "Attendance cut-off start date (ISO yyyy-MM-dd)"),
        new("slip.attendance_to_date", "Attendance cut-off end date (ISO yyyy-MM-dd)"),
        new("slip.att_on_time_days", "On time (ONT) days"),
        new("slip.att_late_days", "Late in (LI) days"),
        new("slip.att_late_minutes", "Late minutes"),
        new("slip.att_early_out_days", "Early out (EO) days"),
        new("slip.att_early_out_minutes", "Early-out minutes"),
        new("slip.att_no_clock_in_days", "No clock-in (NCIN) days"),
        new("slip.att_no_clock_out_days", "No clock-out (NCOUT) days"),
        new("slip.att_absent_days", "Absent (ABS) days"),
        new("slip.att_invalid_days", "Invalid (INV) days"),
        new("slip.att_time_off_paid_days", "Time off, no deduction (TO-ND) days"),
        new("slip.att_time_off_deduction_days", "Time off, deducted (TO-D) days"),
        new("slip.att_day_off_days", "Day off (DO) days"),
        new("slip.att_unclassified_days", "Days without a final code"),
        new("slip.att_present_days", "Days present"),
    ];

    public IReadOnlyList<PrintPreset> Presets { get; } =
    [
        new(
            Id: "payslip-2col-rahasia",
            DocType: "Payslip",
            Name: "2-Column Payslip (Confidential)",
            Description: "Two-column corporate payslip with CONFIDENTIAL stamp, employee metadata header, Earnings on the left, Deductions + Benefits on the right (including 0-amount master rows), plus attendance summary and electronic document notice.",
            Html: PresetHtmlAllComponents,
            Css: PresetCss,
            Paper: "A4",
            Landscape: false,
            ShowLetterhead: false),
        new(
            Id: "payslip-2col-compact",
            DocType: "Payslip",
            Name: "2-Column Payslip (Compact)",
            Description: "Same two-column CONFIDENTIAL payslip showing only active non-zero components on the employee's payslip, plus attendance summary and electronic document notice.",
            Html: PresetHtmlNonZeroOnly,
            Css: PresetCss,
            Paper: "A4",
            Landscape: false,
            ShowLetterhead: false),
    ];

    public async Task<IReadOnlyDictionary<string, object?>> EnrichAsync(UserContext user, Document doc, CancellationToken ct = default)
    {
        var m = new Masters(store, doc.TenantId);
        var d = doc.Data;

        var empId = d.Str("employee");
        var emp = await m.GetAsync("Employee", empId, ct);
        var companyCode = d.Str("company") ?? emp?.Data.Str("company");
        var company = await m.GetAsync("Company", companyCode, ct);

        var pos = emp is null ? null : await m.GetAsync("Position", emp.Data.Str("position"), ct);
        var job = emp is null ? null : await m.GetAsync("JobProfile", emp.Data.Str("job_profile"), ct);
        var unitCode = emp?.Data.Str("organization_unit");
        var unit = await m.GetAsync("OrganizationUnit", unitCode, ct);
        var gradeCode = emp?.Data.Str("grade");
        var grade = await m.GetAsync("Grade", gradeCode, ct);
        var loc = emp is null ? null : await m.GetAsync("Location", emp.Data.Str("location"), ct);

        // Resolve company address from Address DocType or employee Location address if available
        string? companyAddress = loc?.Data.Str("address");
        if (string.IsNullOrWhiteSpace(companyAddress) && !string.IsNullOrWhiteSpace(companyCode))
        {
            var addr = (await m.QueryAsync("Address", [new FilterClause("link_doctype", "=", "Company"), new FilterClause("link_name", "=", companyCode)], ct, take: 1)).FirstOrDefault();
            if (addr is not null)
                companyAddress = string.Join(", ", new[] { addr.Data.Str("address_line1"), addr.Data.Str("city") }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }

        // Default bank account on Employee
        string? bankAccount = null, bankName = null;
        if (emp is not null)
        {
            var banks = emp.Data.Rows("bank_accounts");
            var defBank = banks.FirstOrDefault(b => b.Bool("is_default")) ?? banks.FirstOrDefault();
            if (defBank is not null)
            {
                bankAccount = defBank.Str("account_no");
                bankName = defBank.Str("bank");
            }
        }

        var allComponents = (await m.QueryAsync("SalaryComponent", [], ct, take: 2000))
            .Where(c => c.Data.Bool("is_active") && (c.Data.Str("company") is not { } co || co == companyCode))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var settings = await m.SingleAsync("PayrollSettings", ct);
        var taxAllowanceComp = settings.Str("tax_allowance_component");

        var earningRows = d.Rows("earnings")
            .Select(r => Row(r.Str("salary_component") ?? "", r.Dec("amount")))
            .ToList();
        var earningMap = d.Rows("earnings")
            .GroupBy(r => r.Str("salary_component") ?? "", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Dec("amount")), StringComparer.OrdinalIgnoreCase);

        var earningsAll = new List<Dictionary<string, object?>>(earningRows);
        foreach (var comp in allComponents.Where(c => c.Data.Str("component_type") == "Earning"))
        {
            if (comp.Name == taxAllowanceComp && !earningMap.ContainsKey(comp.Name)) continue;
            if (!earningMap.ContainsKey(comp.Name))
                earningsAll.Add(Row(comp.Data.Str("component_name") ?? comp.Name, 0m));
        }

        // Deductions: other deductions + BPJS TK + BPJS Kesehatan + PPh 21
        var rawDeductions = d.Rows("deductions");
        var dedMap = rawDeductions
            .GroupBy(r => r.Str("salary_component") ?? "", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Dec("amount")), StringComparer.OrdinalIgnoreCase);

        var bpjsTkEe = d.Dec("jht_employee") + d.Dec("jp_employee");
        var bpjsKesEe = d.Dec("kes_employee");
        var pph21Withheld = d.Dec("pph21_withheld");

        var deductionsCombined = rawDeductions
            .Select(r => Row(r.Str("salary_component") ?? "", r.Dec("amount")))
            .ToList();
        if (bpjsTkEe > 0m) deductionsCombined.Add(Row("BPJS TK", bpjsTkEe));
        if (bpjsKesEe > 0m) deductionsCombined.Add(Row("BPJS Kesehatan", bpjsKesEe));
        deductionsCombined.Add(Row("PPh 21", pph21Withheld));

        var deductionsAll = rawDeductions
            .Select(r => Row(r.Str("salary_component") ?? "", r.Dec("amount")))
            .ToList();
        foreach (var comp in allComponents.Where(c => c.Data.Str("component_type") == "Deduction"))
        {
            if (!dedMap.ContainsKey(comp.Name))
                deductionsAll.Add(Row(comp.Data.Str("component_name") ?? comp.Name, 0m));
        }
        deductionsAll.Add(Row("BPJS TK", bpjsTkEe));
        deductionsAll.Add(Row("BPJS Kesehatan", bpjsKesEe));
        deductionsAll.Add(Row("PPh 21", pph21Withheld));

        // Benefits: Employer BPJS Kesehatan + Employer BPJS Naker + benefit rows
        var bpjsKesEr = d.Dec("kes_employer");
        var bpjsTkEr = d.Dec("jht_employer") + d.Dec("jp_employer") + d.Dec("jkk") + d.Dec("jkm");
        var rawBenefits = d.Rows("benefits");
        var benMap = rawBenefits
            .GroupBy(r => r.Str("salary_component") ?? "", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Dec("amount")), StringComparer.OrdinalIgnoreCase);

        var benefitsCombined = new List<Dictionary<string, object?>>();
        if (bpjsKesEr > 0m) benefitsCombined.Add(Row("BPJS Kesehatan (Employer)", bpjsKesEr));
        if (bpjsTkEr > 0m) benefitsCombined.Add(Row("BPJS Ketenagakerjaan (Employer)", bpjsTkEr));
        foreach (var r in rawBenefits)
            benefitsCombined.Add(Row(r.Str("salary_component") ?? "", r.Dec("amount")));

        var benefitsAll = new List<Dictionary<string, object?>>
        {
            Row("BPJS Kesehatan (Employer)", bpjsKesEr),
            Row("BPJS Ketenagakerjaan (Employer)", bpjsTkEr),
        };
        foreach (var r in rawBenefits)
            benefitsAll.Add(Row(r.Str("salary_component") ?? "", r.Dec("amount")));
        foreach (var comp in allComponents.Where(c => c.Data.Str("component_type") == "Benefit"))
        {
            if (!benMap.ContainsKey(comp.Name))
                benefitsAll.Add(Row(comp.Data.Str("component_name") ?? comp.Name, 0m));
        }

        var gross = d.Dec("gross_earnings");
        var totalDeductions = d.Dec("employee_contributions") + pph21Withheld + d.Dec("other_deductions");
        var totalBenefits = d.Dec("employer_contributions") + d.Dec("total_benefits");
        var netPay = d.Dec("net_pay");
        var period = d.Str("period") ?? "";
        var issuedAt = DateTime.TryParse(d.Str("posting_date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var pd)
            ? pd
            : doc.Modified.ToLocalTime().DateTime;

        return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["company"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["code"] = companyCode ?? "",
                ["name"] = company?.Data.Str("company_name") ?? company?.Data.Str("legal_name") ?? companyCode ?? "",
                ["legal_name"] = company?.Data.Str("legal_name") ?? company?.Data.Str("company_name") ?? "",
                ["address"] = companyAddress ?? "",
                ["tax_id"] = company?.Data.Str("tax_id") ?? "",
                ["phone"] = company?.Data.Str("phone") ?? "",
            },
            ["emp"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["id"] = empId ?? "",
                ["nik"] = emp?.Data.Str("employee_number") ?? empId ?? "",
                ["full_name"] = emp?.Data.Str("full_name") ?? d.Str("employee_name") ?? empId ?? "",
                ["job_title"] = pos?.Data.Str("position_title") ?? job?.Data.Str("job_title") ?? emp?.Data.Str("position") ?? "",
                ["unit_code"] = unitCode ?? "",
                ["unit_name"] = unit?.Data.Str("org_unit_name") ?? unitCode ?? "",
                ["grade_code"] = gradeCode ?? "",
                ["grade_name"] = grade?.Data.Str("grade_name") ?? gradeCode ?? "",
                ["npwp"] = emp?.Data.Str("npwp") ?? "",
                ["ptkp_status"] = d.Str("ptkp_status") ?? emp?.Data.Str("ptkp_status") ?? "",
                ["bank_account"] = bankAccount ?? "-",
                ["bank_name"] = bankName ?? "",
            },
            ["slip"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["period"] = period,
                ["period_label"] = FormatPeriodId(period),
                ["working_days"] = d.Dec("working_days"),
                ["absent_days"] = d.Dec("absent_days"),
                ["unpaid_leave_days"] = d.Dec("unpaid_leave_days"),
                ["payable_days"] = d.Dec("payable_days"),
                ["attendance_from_date"] = d.Str("attendance_from_date") ?? "",
                ["attendance_to_date"] = d.Str("attendance_to_date") ?? "",
                ["att_on_time_days"] = d.Dec("att_on_time_days"),
                ["att_late_days"] = d.Dec("att_late_days"),
                ["att_late_minutes"] = d.Dec("att_late_minutes"),
                ["att_early_out_days"] = d.Dec("att_early_out_days"),
                ["att_early_out_minutes"] = d.Dec("att_early_out_minutes"),
                ["att_no_clock_in_days"] = d.Dec("att_no_clock_in_days"),
                ["att_no_clock_out_days"] = d.Dec("att_no_clock_out_days"),
                ["att_absent_days"] = d.Dec("att_absent_days"),
                ["att_invalid_days"] = d.Dec("att_invalid_days"),
                ["att_time_off_paid_days"] = d.Dec("att_time_off_paid_days"),
                ["att_time_off_deduction_days"] = d.Dec("att_time_off_deduction_days"),
                ["att_day_off_days"] = d.Dec("att_day_off_days"),
                ["att_unclassified_days"] = d.Dec("att_unclassified_days"),
                ["att_present_days"] = d.Dec("att_present_days"),
                ["present_days"] = d.Dec("att_present_days"),
                ["earnings"] = earningRows,
                ["earnings_all"] = earningsAll,
                ["deductions_combined"] = deductionsCombined,
                ["deductions_all"] = deductionsAll,
                ["benefits_combined"] = benefitsCombined,
                ["benefits_all"] = benefitsAll,
                ["total_earnings"] = gross,
                ["total_deductions"] = totalDeductions,
                ["total_benefits"] = totalBenefits,
                ["net_pay"] = netPay,
                ["net_pay_words"] = Terbilang.Rupiah(Math.Max(0m, netPay)),
                ["document_id"] = doc.Name,
                ["issued_date"] = issuedAt.ToString("dd MMMM yyyy", CultureInfo.InvariantCulture),
            }
        };
    }

    public IReadOnlyDictionary<string, object?> SampleContext()
    {
        List<Dictionary<string, object?>> sampleEarnings =
        [
            Row("Gaji Pokok", 6_500_000m),
            Row("Tunjangan Jabatan", 1_500_000m),
            Row("Tunjangan Transport & Makan", 1_000_000m),
            Row("Uang Lembur", 0m),
        ];
        List<Dictionary<string, object?>> sampleDeductions =
        [
            Row("Potongan Pinjaman Karyawan", 500_000m),
            Row("BPJS TK", 195_000m),
            Row("BPJS Kesehatan", 65_000m),
            Row("PPh 21", 135_000m),
        ];
        List<Dictionary<string, object?>> sampleBenefits =
        [
            Row("BPJS Kesehatan (Employer)", 260_000m),
            Row("BPJS Ketenagakerjaan (Employer)", 405_600m),
            Row("Kantin", 1_000_000m),
        ];

        return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["company"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["code"] = "ACME",
                ["name"] = "PT Acme Nusantara Teknologi",
                ["legal_name"] = "PT Acme Nusantara Teknologi",
                ["address"] = "Jl. Jend. Sudirman Kav. 52-53, Jakarta Selatan",
                ["tax_id"] = "0123456789012000",
                ["phone"] = "+62 21 555 0100",
            },
            ["emp"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["id"] = "EMP-0001",
                ["nik"] = "EMP-0001",
                ["full_name"] = "Ahmad Fadilah (Sample Preview)",
                ["job_title"] = "IT Support Specialist",
                ["unit_code"] = "DEPT-IT",
                ["unit_name"] = "Information Technology",
                ["grade_code"] = "G2",
                ["grade_name"] = "Grade 2",
                ["npwp"] = "0912345670011000",
                ["ptkp_status"] = "TK/0",
                ["bank_account"] = "5270011001",
                ["bank_name"] = "BCA",
            },
            ["slip"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["period"] = "2026-11",
                ["period_label"] = "November 2026",
                ["working_days"] = 23m,
                ["absent_days"] = 0m,
                ["unpaid_leave_days"] = 0m,
                ["payable_days"] = 23m,
                ["att_on_time_days"] = 21m,
                ["att_late_days"] = 0m,
                ["att_late_minutes"] = 0m,
                ["att_early_out_days"] = 0m,
                ["att_early_out_minutes"] = 0m,
                ["att_no_clock_in_days"] = 0m,
                ["att_no_clock_out_days"] = 0m,
                ["att_absent_days"] = 0m,
                ["att_invalid_days"] = 0m,
                ["att_time_off_paid_days"] = 0m,
                ["att_time_off_deduction_days"] = 0m,
                ["att_day_off_days"] = 10m,
                ["att_unclassified_days"] = 0m,
                ["att_present_days"] = 21m,
                ["present_days"] = 21m,
                ["earnings"] = sampleEarnings.Where(r => (decimal)r["amount"]! > 0m).ToList(),
                ["earnings_all"] = sampleEarnings,
                ["deductions_combined"] = sampleDeductions,
                ["deductions_all"] = sampleDeductions,
                ["benefits_combined"] = sampleBenefits,
                ["benefits_all"] = sampleBenefits,
                ["total_earnings"] = 9_000_000m,
                ["total_deductions"] = 895_000m,
                ["total_benefits"] = 1_665_600m,
                ["net_pay"] = 8_105_000m,
                ["net_pay_words"] = Terbilang.Rupiah(8_105_000m),
                ["document_id"] = "PAY-2026-11-000123",
                ["issued_date"] = "30 November 2026",
            }
        };
    }

    private static Dictionary<string, object?> Row(string name, decimal amount) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = name,
        ["amount"] = amount
    };

    private static string FormatPeriodId(string period)
    {
        if (period.Length == 7 && int.TryParse(period[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            && int.TryParse(period[5..7], NumberStyles.None, CultureInfo.InvariantCulture, out var month)
            && month is >= 1 and <= 12)
        {
            return $"{EnMonths[month]} {year}";
        }
        return period;
    }

    public const string PresetCss = """
        .ps-wrap {
          font-family: 'Segoe UI', Arial, Helvetica, sans-serif;
          color: #111;
          font-size: 9.5pt;
          line-height: 1.35;
        }
        .ps-head {
          display: grid;
          grid-template-columns: 1.2fr 1fr auto;
          align-items: end;
          gap: 12px;
          padding-bottom: 8px;
          border-bottom: 1.5px solid #222;
        }
        .ps-co-name {
          font-size: 14pt;
          font-weight: 700;
          letter-spacing: 0.2px;
          text-transform: uppercase;
        }
        .ps-co-addr {
          font-size: 8.5pt;
          color: #222;
          margin-top: 2px;
        }
        .ps-title {
          text-align: center;
          font-size: 16pt;
          font-weight: 600;
          letter-spacing: 0.5px;
        }
        .ps-secret {
          border: 2px solid #111;
          padding: 6px 22px;
          font-size: 16pt;
          font-weight: 700;
          letter-spacing: 1px;
          text-align: center;
        }
        .ps-meta {
          display: grid;
          grid-template-columns: 1.25fr 1.15fr 0.7fr;
          gap: 12px;
          padding: 8px 0;
          border-bottom: 1.5px solid #222;
          margin-bottom: 12px;
        }
        .ps-meta-tbl {
          width: 100%;
          border-collapse: collapse;
        }
        .ps-meta-tbl td {
          padding: 1.5px 3px;
          vertical-align: top;
          font-size: 9pt;
        }
        .ps-meta-tbl td.lbl {
          width: 84px;
          white-space: nowrap;
        }
        .ps-meta-tbl td.sep {
          width: 10px;
          text-align: center;
        }
        .ps-cols {
          display: grid;
          grid-template-columns: 1fr 1fr;
          gap: 24px;
          align-items: start;
        }
        .ps-sec-label {
          font-weight: 700;
          font-size: 9.5pt;
          text-transform: uppercase;
          margin: 0 0 4px 0;
        }
        .ps-tbl {
          width: 100%;
          border-collapse: collapse;
          margin-bottom: 14px;
        }
        .ps-tbl th,
        .ps-tbl td {
          border: 1px solid #222;
          padding: 3px 6px;
          font-size: 9pt;
        }
        .ps-tbl th {
          background: #d9d9d9;
          font-weight: 700;
          text-align: left;
        }
        .ps-tbl th.num,
        .ps-tbl td.num {
          text-align: right;
          font-variant-numeric: tabular-nums;
          width: 34%;
        }
        .ps-summary {
          margin-top: 14px;
          width: 48%;
          border-collapse: collapse;
        }
        .ps-summary td {
          padding: 2px 4px;
          font-size: 9.5pt;
        }
        .ps-summary td.lbl {
          width: 130px;
        }
        .ps-summary td.sep {
          width: 12px;
        }
        .ps-summary td.num {
          text-align: right;
          font-variant-numeric: tabular-nums;
          font-weight: 600;
        }
        .ps-summary tr.net td {
          font-weight: 700;
          border-top: 1px solid #222;
          padding-top: 4px;
        }
        .ps-words {
          margin-top: 8px;
          font-size: 8.5pt;
          font-style: italic;
          color: #333;
        }
        .ps-notes {
          margin-top: 14px;
          padding-top: 8px;
          border-top: 1px solid #999;
        }
        .ps-notes-title {
          font-size: 8pt;
          font-weight: 700;
          text-transform: uppercase;
          letter-spacing: 0.3px;
          color: #333;
          margin: 6px 0 3px 0;
        }
        .ps-notes-grid {
          width: 100%;
          border-collapse: collapse;
          margin-bottom: 4px;
        }
        .ps-notes-grid td {
          font-size: 7.5pt;
          color: #333;
          padding: 1px 6px 1px 0;
          border-bottom: 1px dotted #ddd;
        }
        .ps-notes-grid td.k {
          width: 34%;
        }
        .ps-notes-grid td.v {
          width: 16%;
          text-align: right;
          font-variant-numeric: tabular-nums;
          font-weight: 600;
          padding-right: 16px;
        }
        .ps-elec {
          margin-top: 12px;
          padding-top: 8px;
          border-top: 1.5px solid #222;
          font-size: 7.5pt;
          color: #333;
        }
        .ps-elec-title {
          font-weight: 700;
          font-size: 8pt;
          color: #111;
          margin-bottom: 2px;
        }
        .ps-elec-desc {
          margin-bottom: 4px;
        }
        .ps-elec-meta {
          display: flex;
          justify-content: space-between;
          gap: 16px;
          font-size: 7.5pt;
          color: #222;
        }
        """;

    public const string PresetHtmlAllComponents = """
        <div class="ps-wrap">
          <div class="ps-head">
            <div>
              <div class="ps-co-name">{{ company.name | default:'PERUSAHAAN' }}</div>
              {{#if company.address}}
              <div class="ps-co-addr">{{ company.address }}</div>
              {{else}}
              {{#if letterhead.address}}
              <div class="ps-co-addr">{{ letterhead.address }}</div>
              {{/if}}
              {{/if}}
            </div>
            <div class="ps-title">PAYSLIP</div>
            <div class="ps-secret">CONFIDENTIAL</div>
          </div>

          <div class="ps-meta">
            <table class="ps-meta-tbl">
              <tr><td class="lbl">Employee ID</td><td class="sep">:</td><td>{{ emp.nik }}</td></tr>
              <tr><td class="lbl">Name</td><td class="sep">:</td><td>{{ emp.full_name }}</td></tr>
              <tr><td class="lbl">Position</td><td class="sep">:</td><td>{{ emp.job_title }}</td></tr>
              <tr><td class="lbl">Unit</td><td class="sep">:</td><td>{{ emp.unit_name }}</td></tr>
            </table>
            <table class="ps-meta-tbl">
              <tr><td class="lbl">Period</td><td class="sep">:</td><td>{{ slip.period_label }}</td></tr>
              <tr><td class="lbl">Grade</td><td class="sep">:</td><td>{{ emp.grade_name | default:'-' }}</td></tr>
              <tr><td class="lbl">Tax ID</td><td class="sep">:</td><td>{{ emp.npwp | default:'-' }}</td></tr>
              <tr><td class="lbl">Bank Account</td><td class="sep">:</td><td>{{ emp.bank_account | default:'-' }}</td></tr>
            </table>
            <table class="ps-meta-tbl">
              <tr><td class="lbl">&nbsp;</td><td class="sep"></td><td></td></tr>
              <tr><td class="lbl">Tax Status</td><td class="sep">:</td><td>{{ emp.ptkp_status }}</td></tr>
            </table>
          </div>

          <div class="ps-cols">
            <div>
              <div class="ps-sec-label">EARNINGS</div>
              <table class="ps-tbl">
                <thead>
                  <tr><th>Component</th><th class="num">Amount</th></tr>
                </thead>
                <tbody>
                  {{#each slip.earnings_all}}
                  <tr>
                    <td>{{ name }}</td>
                    <td class="num">{{ amount | number }}</td>
                  </tr>
                  {{/each}}
                </tbody>
              </table>
            </div>

            <div>
              <div class="ps-sec-label">DEDUCTIONS</div>
              <table class="ps-tbl">
                <thead>
                  <tr><th>Component</th><th class="num">Amount</th></tr>
                </thead>
                <tbody>
                  {{#each slip.deductions_all}}
                  <tr>
                    <td>{{ name }}</td>
                    <td class="num">{{ amount | number }}</td>
                  </tr>
                  {{/each}}
                </tbody>
              </table>

              <div class="ps-sec-label">BENEFITS</div>
              <table class="ps-tbl">
                <thead>
                  <tr><th>Component</th><th class="num">Amount</th></tr>
                </thead>
                <tbody>
                  {{#each slip.benefits_all}}
                  <tr>
                    <td>{{ name }}</td>
                    <td class="num">{{ amount | number }}</td>
                  </tr>
                  {{/each}}
                </tbody>
              </table>
            </div>
          </div>

          <table class="ps-summary">
            <tr>
              <td class="lbl">Total Earnings</td>
              <td class="sep">:</td>
              <td class="num">{{ slip.total_earnings | number }}</td>
            </tr>
            <tr>
              <td class="lbl">Total Deductions</td>
              <td class="sep">:</td>
              <td class="num">{{ slip.total_deductions | number }}</td>
            </tr>
            <tr class="net">
              <td class="lbl">Net Pay</td>
              <td class="sep">:</td>
              <td class="num">{{ slip.net_pay | number }}</td>
            </tr>
          </table>

          <div class="ps-notes">
            <div class="ps-notes-title">Days</div>
            <table class="ps-notes-grid">
              <tr>
                <td class="k">Working days in period</td><td class="v">{{ slip.working_days | number }}</td>
                <td class="k">Absent days</td><td class="v">{{ slip.absent_days | number }}</td>
              </tr>
              <tr>
                <td class="k">Unpaid leave days</td><td class="v">{{ slip.unpaid_leave_days | number }}</td>
                <td class="k">Payable days</td><td class="v">{{ slip.payable_days | number }}</td>
              </tr>
            </table>

            <div class="ps-notes-title">Attendance summary</div>
            <table class="ps-notes-grid">
              <tr>
                <td class="k">On time (ONT) days</td><td class="v">{{ slip.att_on_time_days | number }}</td>
                <td class="k">Late minutes</td><td class="v">{{ slip.att_late_minutes | number }}</td>
              </tr>
              <tr>
                <td class="k">Late in (LI) days</td><td class="v">{{ slip.att_late_days | number }}</td>
                <td class="k">Early-out minutes</td><td class="v">{{ slip.att_early_out_minutes | number }}</td>
              </tr>
              <tr>
                <td class="k">Early out (EO) days</td><td class="v">{{ slip.att_early_out_days | number }}</td>
                <td class="k">No clock-out (NCOUT) days</td><td class="v">{{ slip.att_no_clock_out_days | number }}</td>
              </tr>
              <tr>
                <td class="k">No clock-in (NCIN) days</td><td class="v">{{ slip.att_no_clock_in_days | number }}</td>
                <td class="k">Invalid (INV) days</td><td class="v">{{ slip.att_invalid_days | number }}</td>
              </tr>
              <tr>
                <td class="k">Absent (ABS) days</td><td class="v">{{ slip.att_absent_days | number }}</td>
                <td class="k">Time off, deducted (TO-D) days</td><td class="v">{{ slip.att_time_off_deduction_days | number }}</td>
              </tr>
              <tr>
                <td class="k">Time off, no deduction (TO-ND) days</td><td class="v">{{ slip.att_time_off_paid_days | number }}</td>
                <td class="k">Days without a final code</td><td class="v">{{ slip.att_unclassified_days | number }}</td>
              </tr>
              <tr>
                <td class="k">Day off (DO) days</td><td class="v">{{ slip.att_day_off_days | number }}</td>
                <td class="k">Days present</td><td class="v">{{ slip.att_present_days | number }}</td>
              </tr>
            </table>
          </div>

          <div class="ps-elec">
            <div class="ps-elec-title">Official Electronic Document</div>
            <div class="ps-elec-desc">This document is issued and recorded electronically through the company's payroll system. No wet signature is required.</div>
            <div class="ps-elec-meta">
              <span>Document ID: <strong>{{ slip.document_id }}</strong></span>
              <span>Issued: <strong>{{ slip.issued_date }}</strong></span>
            </div>
          </div>
        </div>
        """;

    public const string PresetHtmlNonZeroOnly = """
        <div class="ps-wrap">
          <div class="ps-head">
            <div>
              <div class="ps-co-name">{{ company.name | default:'PERUSAHAAN' }}</div>
              {{#if company.address}}
              <div class="ps-co-addr">{{ company.address }}</div>
              {{else}}
              {{#if letterhead.address}}
              <div class="ps-co-addr">{{ letterhead.address }}</div>
              {{/if}}
              {{/if}}
            </div>
            <div class="ps-title">PAYSLIP</div>
            <div class="ps-secret">CONFIDENTIAL</div>
          </div>

          <div class="ps-meta">
            <table class="ps-meta-tbl">
              <tr><td class="lbl">Employee ID</td><td class="sep">:</td><td>{{ emp.nik }}</td></tr>
              <tr><td class="lbl">Name</td><td class="sep">:</td><td>{{ emp.full_name }}</td></tr>
              <tr><td class="lbl">Position</td><td class="sep">:</td><td>{{ emp.job_title }}</td></tr>
              <tr><td class="lbl">Unit</td><td class="sep">:</td><td>{{ emp.unit_name }}</td></tr>
            </table>
            <table class="ps-meta-tbl">
              <tr><td class="lbl">Period</td><td class="sep">:</td><td>{{ slip.period_label }}</td></tr>
              <tr><td class="lbl">Grade</td><td class="sep">:</td><td>{{ emp.grade_name | default:'-' }}</td></tr>
              <tr><td class="lbl">Tax ID</td><td class="sep">:</td><td>{{ emp.npwp | default:'-' }}</td></tr>
              <tr><td class="lbl">Bank Account</td><td class="sep">:</td><td>{{ emp.bank_account | default:'-' }}</td></tr>
            </table>
            <table class="ps-meta-tbl">
              <tr><td class="lbl">&nbsp;</td><td class="sep"></td><td></td></tr>
              <tr><td class="lbl">Tax Status</td><td class="sep">:</td><td>{{ emp.ptkp_status }}</td></tr>
            </table>
          </div>

          <div class="ps-cols">
            <div>
              <div class="ps-sec-label">EARNINGS</div>
              <table class="ps-tbl">
                <thead>
                  <tr><th>Component</th><th class="num">Amount</th></tr>
                </thead>
                <tbody>
                  {{#each slip.earnings}}
                  <tr>
                    <td>{{ name }}</td>
                    <td class="num">{{ amount | number }}</td>
                  </tr>
                  {{/each}}
                </tbody>
              </table>
            </div>

            <div>
              <div class="ps-sec-label">DEDUCTIONS</div>
              <table class="ps-tbl">
                <thead>
                  <tr><th>Component</th><th class="num">Amount</th></tr>
                </thead>
                <tbody>
                  {{#each slip.deductions_combined}}
                  <tr>
                    <td>{{ name }}</td>
                    <td class="num">{{ amount | number }}</td>
                  </tr>
                  {{/each}}
                </tbody>
              </table>

              <div class="ps-sec-label">BENEFITS</div>
              <table class="ps-tbl">
                <thead>
                  <tr><th>Component</th><th class="num">Amount</th></tr>
                </thead>
                <tbody>
                  {{#each slip.benefits_combined}}
                  <tr>
                    <td>{{ name }}</td>
                    <td class="num">{{ amount | number }}</td>
                  </tr>
                  {{/each}}
                </tbody>
              </table>
            </div>
          </div>

          <table class="ps-summary">
            <tr>
              <td class="lbl">Total Earnings</td>
              <td class="sep">:</td>
              <td class="num">{{ slip.total_earnings | number }}</td>
            </tr>
            <tr>
              <td class="lbl">Total Deductions</td>
              <td class="sep">:</td>
              <td class="num">{{ slip.total_deductions | number }}</td>
            </tr>
            <tr class="net">
              <td class="lbl">Net Pay</td>
              <td class="sep">:</td>
              <td class="num">{{ slip.net_pay | number }}</td>
            </tr>
          </table>
          <div class="ps-words">Amount in Words: {{ slip.net_pay_words }}</div>

          <div class="ps-notes">
            <div class="ps-notes-title">Days</div>
            <table class="ps-notes-grid">
              <tr>
                <td class="k">Working days in period</td><td class="v">{{ slip.working_days | number }}</td>
                <td class="k">Absent days</td><td class="v">{{ slip.absent_days | number }}</td>
              </tr>
              <tr>
                <td class="k">Unpaid leave days</td><td class="v">{{ slip.unpaid_leave_days | number }}</td>
                <td class="k">Payable days</td><td class="v">{{ slip.payable_days | number }}</td>
              </tr>
            </table>

            <div class="ps-notes-title">Attendance summary</div>
            <table class="ps-notes-grid">
              <tr>
                <td class="k">On time (ONT) days</td><td class="v">{{ slip.att_on_time_days | number }}</td>
                <td class="k">Late minutes</td><td class="v">{{ slip.att_late_minutes | number }}</td>
              </tr>
              <tr>
                <td class="k">Late in (LI) days</td><td class="v">{{ slip.att_late_days | number }}</td>
                <td class="k">Early-out minutes</td><td class="v">{{ slip.att_early_out_minutes | number }}</td>
              </tr>
              <tr>
                <td class="k">Early out (EO) days</td><td class="v">{{ slip.att_early_out_days | number }}</td>
                <td class="k">No clock-out (NCOUT) days</td><td class="v">{{ slip.att_no_clock_out_days | number }}</td>
              </tr>
              <tr>
                <td class="k">No clock-in (NCIN) days</td><td class="v">{{ slip.att_no_clock_in_days | number }}</td>
                <td class="k">Invalid (INV) days</td><td class="v">{{ slip.att_invalid_days | number }}</td>
              </tr>
              <tr>
                <td class="k">Absent (ABS) days</td><td class="v">{{ slip.att_absent_days | number }}</td>
                <td class="k">Time off, deducted (TO-D) days</td><td class="v">{{ slip.att_time_off_deduction_days | number }}</td>
              </tr>
              <tr>
                <td class="k">Time off, no deduction (TO-ND) days</td><td class="v">{{ slip.att_time_off_paid_days | number }}</td>
                <td class="k">Days without a final code</td><td class="v">{{ slip.att_unclassified_days | number }}</td>
              </tr>
              <tr>
                <td class="k">Day off (DO) days</td><td class="v">{{ slip.att_day_off_days | number }}</td>
                <td class="k">Days present</td><td class="v">{{ slip.att_present_days | number }}</td>
              </tr>
            </table>
          </div>

          <div class="ps-elec">
            <div class="ps-elec-title">Official Electronic Document</div>
            <div class="ps-elec-desc">This document is issued and recorded electronically through the company's payroll system. No wet signature is required.</div>
            <div class="ps-elec-meta">
              <span>Document ID: <strong>{{ slip.document_id }}</strong></span>
              <span>Issued: <strong>{{ slip.issued_date }}</strong></span>
            </div>
          </div>
        </div>
        """;
}
