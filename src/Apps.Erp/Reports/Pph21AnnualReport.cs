using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Jobs;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Reports;

/// <summary>
/// Ringkasan PPh 21 tahunan per pegawai tetap, mengikuti baris bukti potong 1721-A1 (dasar pengisian e-Bupot 21). Diambil dari payslip
/// yang sudah submit pada tahun itu; baris 9–20 dari payslip masa terakhir (Desember / bulan keluar). Pegawai yang belum punya payslip
/// masa terakhir ditandai "In progress".
/// </summary>
public sealed class Pph21AnnualReport(IDocumentStore store, TimeProvider clock) : IReportProvider
{
    public string Name => "erp-pph21-annual";
    public string Title => "PPh 21 Annual Summary (1721-A1)";
    public string Description => "Per employee for the year of the chosen date: salary, other allowances and overtime, employer-paid insurance, bonus/THR, gross, position cost, pension contributions, PTKP, PKP, PPh 21 due and withheld — the lines of the 1721-A1 withholding slip.";
    public string DocType => "Payslip";
    public IReadOnlyList<ReportFilterDef> Filters { get; } = [new("year_of", "Any date in the year", "Date")];

    public async Task<ReportResult> RunAsync(UserContext user, IReadOnlyDictionary<string, string?> f, DocumentService documents, CancellationToken ct)
    {
        var year = (Rpt.DateOf(f, "year_of") ?? Rpt.Today(clock)).Year.ToString("0000");
        var m = new Masters(store, user.TenantId);
        var comps = (await m.QueryAsync("SalaryComponent", [], ct, take: 2000)).ToDictionary(x => x.Name, StringComparer.Ordinal);
        var taxAllowanceComponent = (await m.SingleAsync("PayrollSettings", ct)).Str("tax_allowance_component");
        var rows = new List<Dictionary<string, object?>>();
        foreach (var g in (await documents.QueryAllForReportAsync(user, DocType, [new("period", ">=", year + "-01"), new("period", "<=", year + "-12")], ct))
                 .Where(p => p.DocStatus == DocStatus.Submitted && p.Data.Str("period") is { } per && per.StartsWith(year, StringComparison.Ordinal))
                 .GroupBy(p => p.Data.Str("employee") ?? "").OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var y = AnnualTax.Of(g.ToList(), comps, taxAllowanceComponent);
            var row = Rpt.Row(("employee", g.Key), ("employee_name", g.First().Data.Str("employee_name")), ("ptkp_status", y.PtkpStatus),
                ("months", $"{y.FirstPeriod[5..]}–{y.LastPeriod[5..]}"), ("status", y.IsFinal ? "Final" : "In progress"),
                ("l1_salary", y.Salary), ("l2_tax_allowance", y.TaxAllowance), ("l3_allowances", y.Allowances), ("l5_insurance", y.Premiums), ("l7_bonus", y.Bonus), ("l8_gross", y.Gross),
                ("l20_withheld", y.Withheld), ("dtp", y.BorneByGovernment));
            if (y.Final is { } f9)
            {
                row["l9_position_cost"] = f9.PositionCost; row["l10_pension"] = f9.Pension; row["l14_net"] = f9.Net;
                row["l15_ptkp"] = f9.Ptkp; row["l16_pkp"] = f9.TaxableIncome; row["l17_tax_due"] = f9.TaxDue;
            }
            rows.Add(row);
        }
        return new ReportResult(
        [
            new("employee", "Employee"), new("employee_name", "Name"), new("ptkp_status", "PTKP"), new("months", "Months"), new("status", "Status"),
            new("l1_salary", "1 Salary", "Currency"), new("l2_tax_allowance", "2 PPh 21 allowance", "Currency"),
            new("l3_allowances", "3 Other allowances & overtime", "Currency"),
            new("l5_insurance", "5 Insurance paid by employer", "Currency"), new("l7_bonus", "7 Bonus/THR", "Currency"), new("l8_gross", "8 Gross", "Currency"),
            new("l9_position_cost", "9 Position cost", "Currency"), new("l10_pension", "10 Pension/JHT contributions", "Currency"),
            new("l14_net", "14 Net income", "Currency"), new("l15_ptkp", "15 PTKP", "Currency"), new("l16_pkp", "16 PKP", "Currency"),
            new("l17_tax_due", "17 PPh 21 due", "Currency"), new("l20_withheld", "20 PPh 21 withheld", "Currency"), new("dtp", "of which DTP", "Currency"),
        ], rows);
    }
}

/// <summary>Lines 9–17 of the yearly slip; known once the last payslip of the year is made.</summary>
public sealed record AnnualTaxFinal(decimal PositionCost, decimal Pension, decimal Net, decimal Ptkp, decimal TaxableIncome, decimal TaxDue);

/// <summary>
/// One employee's PPh 21 of a year from their submitted payslips, by the lines of form 1721-A1 / BPA1. Used by the yearly report
/// and by the ESS app, so both show the same amounts.
/// </summary>
public sealed record AnnualTax(string FirstPeriod, string LastPeriod, string? PtkpStatus, decimal Salary, decimal TaxAllowance, decimal Allowances,
    decimal Premiums, decimal Bonus, decimal Withheld, decimal BorneByGovernment, AnnualTaxFinal? Final)
{
    public decimal Gross => Salary + TaxAllowance + Allowances + Premiums + Bonus;
    public bool IsFinal => Final is not null;

    internal static AnnualTax Of(IReadOnlyList<Document> slips, IReadOnlyDictionary<string, Document> comps, string? taxAllowanceComponent)
    {
        decimal salary = 0, taxAllowance = 0, allowances = 0, bonus = 0, premiums = 0;
        foreach (var p in slips)
        {
            premiums += p.Data.Dec("jkk") + p.Data.Dec("jkm") + p.Data.Dec("kes_employer");
            foreach (var e in p.Data.Rows("earnings"))
            {
                if (taxAllowanceComponent is not null && e.Str("salary_component") == taxAllowanceComponent) { taxAllowance += e.Dec("amount"); continue; }
                var c = comps.GetValueOrDefault(e.Str("salary_component") ?? "");
                if (c is null || !c.Data.Bool("is_taxable")) continue;
                if (!c.Data.Bool("is_regular")) bonus += e.Dec("amount");
                else if (c.Data.Bool("in_bpjs_base")) salary += e.Dec("amount");
                else allowances += e.Dec("amount");
            }
            // Pay cuts (e.g. absence deduction) lower the line they were cut from, as on the payslip's taxable gross.
            foreach (var x in p.Data.Rows("deductions"))
            {
                var c = comps.GetValueOrDefault(x.Str("salary_component") ?? "");
                if (c is null || !c.Data.Bool("is_pay_cut") || !c.Data.Bool("is_taxable")) continue;
                if (!c.Data.Bool("is_regular")) bonus -= x.Dec("amount");
                else if (c.Data.Bool("in_bpjs_base")) salary -= x.Dec("amount");
                else allowances -= x.Dec("amount");
            }
        }
        var last = slips.FirstOrDefault(p => p.Data.Bool("is_last_period"));
        var periods = slips.Select(p => p.Data.Str("period")!).OrderBy(x => x, StringComparer.Ordinal).ToList();
        return new AnnualTax(periods.First(), periods.Last(), (last ?? slips[^1]).Data.Str("ptkp_status"), salary, taxAllowance, allowances, premiums, bonus,
            slips.Sum(p => p.Data.Dec("pph21")), slips.Sum(p => p.Data.Dec("pph21_dtp")),
            last?.Data is not { } ld ? null : new AnnualTaxFinal(ld.Dec("position_cost"), ld.Dec("pension_contributions"),
                ld.Dec("ytd_taxable_gross") - ld.Dec("position_cost") - ld.Dec("pension_contributions"), ld.Dec("ptkp_amount"), ld.Dec("pkp"), ld.Dec("pph21_annual")));
    }
}
