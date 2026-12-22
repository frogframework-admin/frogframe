using Framework.Documents;
using Framework.Hooks;
using Framework.Persistence;

namespace Apps.Erp.Hooks;

public sealed class SalesQuota { }

/// <summary>
/// SalesQuota validation: date range integrity, positive quota amount, default company currency,
/// and no overlapping submitted quotas for the same (company, sales_rep, territory) scope.
/// </summary>
public sealed class SalesQuotaHook(IDocumentStore store) : IBeforeValidate<SalesQuota>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var m = new Masters(store, c.Doc.TenantId);
        var d = c.Doc.Data;
        var errors = new Errors();

        var company = await m.GetAsync("Company", d.Str("company"), ct);
        if (string.IsNullOrWhiteSpace(d.Str("currency")) && company?.Data.Str("base_currency") is { } baseCur)
            d["currency"] = baseCur;

        var fy = await m.GetAsync("FiscalYear", d.Str("fiscal_year"), ct);
        var fyStart = fy?.Data.Date("start_date");
        var fyEnd = fy?.Data.Date("end_date");

        var start = d.Date("start_date");
        var end = d.Date("end_date");
        if (d.Str("period_type") == "Annual" && start is null && end is null && fyStart is not null && fyEnd is not null)
        {
            d["start_date"] = D.Iso(fyStart.Value);
            d["end_date"] = D.Iso(fyEnd.Value);
            start = fyStart;
            end = fyEnd;
        }

        if (start is not null && end is not null)
        {
            if (end < start)
                errors.Add("end_date", "End date cannot be earlier than start date");
            if (fyStart is not null && fyEnd is not null && (start < fyStart || end > fyEnd))
                errors.Add("start_date", $"Quota period must fall within fiscal year {fy!.Name} ({D.Iso(fyStart.Value)} to {D.Iso(fyEnd.Value)})");
        }

        var quota = d.Dec("quota_amount");
        if (quota <= 0m)
            errors.Add("quota_amount", "Quota amount must be greater than 0");

        var stretch = d.Dec("stretch_amount");
        if (stretch > 0m && stretch < quota)
            errors.Add("stretch_amount", "Stretch target cannot be less than quota amount");

        if (start is not null && end is not null && !string.IsNullOrWhiteSpace(d.Str("company")))
        {
            var rep = d.Str("sales_rep");
            var terr = d.Str("territory");
            var existing = await m.QueryAsync("SalesQuota",
                [new FilterClause("company", "=", d.Str("company")!)], ct, take: 500);

            var overlap = existing.FirstOrDefault(q =>
                q.Name != c.Doc.Name &&
                q.Name != d.Str("amended_from") &&
                q.DocStatus == DocStatus.Submitted &&
                q.Data.Str("sales_rep") == rep &&
                q.Data.Str("territory") == terr &&
                q.Data.Date("start_date") is { } qs &&
                q.Data.Date("end_date") is { } qe &&
                qs <= end && qe >= start);

            if (overlap is not null)
                errors.Add("start_date", $"Overlaps with active quota {overlap.Name} for the same scope; amend it instead");
        }

        errors.ThrowIfAny();
    }
}
