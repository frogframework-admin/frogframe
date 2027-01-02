using System.Globalization;
using System.Text.RegularExpressions;
using Framework.Documents;
using Framework.Imports;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Reports;
using Framework.Security;

namespace Apps.Erp.Hooks;

/// <summary>One currency of a rate file. <paramref name="Rate"/> = rupiah for 1 unit; <paramref name="Shown"/> = the number(s) in the file.</summary>
public sealed record RateFileRow(string Currency, decimal Rate, int Unit, string Shown);

/// <summary>Content of a rate file. <see cref="Start"/> is null when the file has no date (Bank Indonesia).</summary>
public sealed record RateFile(string RateType, string Reference, DateOnly? Start, DateOnly? End, IReadOnlyList<RateFileRow> Rows)
{
    public bool IsTaxRate => RateType == Rates.TaxType;
}

/// <summary>Reads the Excel files as downloaded: "Kurs Pajak" (Ministry of Finance) and "Kurs Transaksi" (Bank Indonesia).</summary>
public static partial class RateFileReader
{
    public const string BiType = "BI Middle Rate";
    public const string BiReference = "Kurs Transaksi BI";
    private const long MaxBytes = 2 * 1024 * 1024;

    /// <summary>The tax rate of the yen is per 100 yen, which the file does not say. One yen has never been worth this much rupiah.</summary>
    private const decimal YenPer100From = 1000m;

    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "mei", "jun", "jul", "ag", "sep", "okt", "nov", "des"];

    [GeneratedRegex(@"(\d{1,2})\s+(\p{L}+)\s+(\d{4})")] private static partial Regex DatePattern();
    [GeneratedRegex("^[A-Z]{3}$")] private static partial Regex CodePattern();

    public static RateFile Read(byte[] file, string fileName)
    {
        foreach (var sheet in SpreadsheetReader.Read(file, fileName, MaxBytes))
            for (var i = 0; i < Math.Min(sheet.Rows.Count, 30); i++)
            {
                var head = sheet.Rows[i].Select(v => Text(v).ToLowerInvariant()).ToList();
                int Col(string name) => head.IndexOf(name);
                if (Col("mata uang") >= 0 && Col("nilai") >= 0 && Col("kurs jual") >= 0 && Col("kurs beli") >= 0)
                    return Bank(sheet, i, Col("mata uang"), Col("nilai"), Col("kurs jual"), Col("kurs beli"));
                if (Col("kode") >= 0 && Col("nilai") >= 0) return Tax(sheet, i, Col("kode"), Col("nilai"));
            }
        throw new TemplateException("This is not a rate file of the Ministry of Finance (Kurs Pajak) or Bank Indonesia (Kurs Transaksi). Upload the Excel file as downloaded");
    }

    private static RateFile Tax(SheetData sheet, int header, int code, int value)
    {
        var above = sheet.Rows.Take(header).SelectMany(r => r).Select(Text).Where(t => t.Length > 0).ToList();
        var dates = above.Where(t => t.Contains("berlaku", StringComparison.OrdinalIgnoreCase)).SelectMany(t => DatePattern().Matches(t)).Select(Date).ToList();
        if (dates.Count != 2 || dates[0] is not { } start || dates[1] is not { } end || end < start)
            throw new TemplateException("The period ('Periode berlaku: … - …') was not found in the file");
        var rows = Rows(sheet, header, code, r =>
        {
            var amount = Number(r[value]);
            var unit = Text(r[code]) == "JPY" && amount >= YenPer100From ? 100 : 1;
            return (amount / unit, unit, Show(amount));
        });
        return new(Rates.TaxType, above.FirstOrDefault(t => t.StartsWith("KMK", StringComparison.OrdinalIgnoreCase)) ?? "Kurs Pajak", start, end, rows);
    }

    private static RateFile Bank(SheetData sheet, int header, int code, int unit, int sell, int buy)
    {
        var rows = Rows(sheet, header, code, r =>
        {
            decimal u = Number(r[unit]), s = Number(r[sell]), b = Number(r[buy]);
            if (u <= 0 || u != decimal.Truncate(u) || u > 1_000_000 || s <= 0 || b <= 0) return (0m, 1, "");
            return ((s + b) / 2 / u, (int)u, $"{Show(s)} / {Show(b)}");
        });
        return new(BiType, BiReference, null, null, rows);
    }

    private static List<RateFileRow> Rows(SheetData sheet, int header, int code, Func<object?[], (decimal Rate, int Unit, string Shown)> read)
    {
        var result = new List<RateFileRow>();
        for (var i = header + 1; i < sheet.Rows.Count; i++)
        {
            var currency = Text(sheet.Rows[i][code]);
            if (!CodePattern().IsMatch(currency)) continue; // empty lines and notes under the table
            var (rate, unit, shown) = read(sheet.Rows[i]);
            if (rate <= 0) throw new TemplateException($"Row {sheet.FirstRowNumber + i}: the rate of {currency} cannot be read");
            if (result.Any(r => r.Currency == currency)) throw new TemplateException($"Row {sheet.FirstRowNumber + i}: {currency} is in the file twice");
            result.Add(new(currency, Math.Round(rate, 6, MidpointRounding.AwayFromZero), unit, shown));
        }
        return result.Count > 0 ? result : throw new TemplateException("There are no rates in the file");
    }

    private static DateOnly? Date(Match m)
    {
        var month = Array.FindIndex(Months, x => m.Groups[2].Value.StartsWith(x, StringComparison.OrdinalIgnoreCase)) + 1;
        return DateOnly.TryParseExact($"{m.Groups[3].Value}-{month}-{m.Groups[1].Value}", "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    private static string Text(object? v) => (Convert.ToString(v, CultureInfo.InvariantCulture) ?? "").Trim();

    /// <summary>Number cell, or Indonesian text: "18.579,44". 0 = not a number.</summary>
    private static decimal Number(object? v) => v switch
    {
        decimal d => d,
        string s when decimal.TryParse(s.Trim().Replace(".", "").Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) => d,
        _ => 0m,
    };

    private static readonly CultureInfo Id = CultureInfo.GetCultureInfo("id-ID");
    private static string Show(decimal d) => d.ToString("#,0.00####", Id);
}

public enum RateImportStatus { New, Changed, Same, NoCurrency }

/// <param name="Existing">Rate now stored for the same day.</param>
/// <param name="Warning">Something the user should look at before saving.</param>
public sealed record RateImportLine(RateFileRow Row, RateImportStatus Status, decimal? Existing, string? Warning);

public sealed record RateImportPlan(RateFile File, DateOnly Start, IReadOnlyList<RateImportLine> Lines)
{
    public int ToSave => Lines.Count(l => l.Status is RateImportStatus.New or RateImportStatus.Changed);
}

public sealed record RateImportResult(int Created, int Updated, IReadOnlyList<string> Errors);

/// <summary>Import of downloaded rate files into Currency Exchange Rate. Importing the same file twice changes nothing.</summary>
public sealed class ExchangeRateImport(DocumentService docs, IDocumentStore store, IPermissionService permissions, IMetadataProvider metadata, TimeProvider clock)
{
    private const string DocType = "CurrencyExchangeRate";
    /// <summary>A larger change than this since the last rate is pointed out.</summary>
    private const decimal LargeChange = 0.10m;

    /// <summary>Compares the file with the stored rates; saves nothing. <paramref name="date"/> is needed when the file has no date.</summary>
    public async Task<RateImportPlan> PlanAsync(UserContext user, RateFile file, DateOnly? date, CancellationToken ct = default)
    {
        permissions.Demand(user, metadata.Current.Get(DocType), DocActions.Create);
        var start = file.Start ?? date ?? throw Errors.One("rate_date", "Enter the 'Update Terakhir' date of the Bank Indonesia website; it is not in the file");
        // Today in Jakarta, whatever the time zone of the server.
        if (file.Start is null && start > DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime.AddHours(7))) throw Errors.One("rate_date", "The date of the rates is in the future");

        var m = new Masters(store, user.TenantId);
        var lines = new List<RateImportLine>();
        foreach (var row in file.Rows.Where(r => r.Currency != TaxRate.Rupiah))
        {
            if (await m.GetAsync("Currency", row.Currency, ct) is not { } currency || currency.Data.TryGetValue("is_active", out var active) && active is false)
            {
                lines.Add(new(row, RateImportStatus.NoCurrency, null, null));
                continue;
            }
            var now = await StoredAsync(m, file, row.Currency, start, ct);
            var same = now is not null && now.Data.Dec("exchange_rate") == row.Rate && (!file.IsTaxRate || now.Data.Date("valid_until") == file.End);

            string? warning = null;
            var last = (await m.QueryAsync(DocType, [.. Pair(file, row.Currency), new FilterClause("rate_date", "<", D.Iso(start))], ct, "rate_date", "desc", 1)).FirstOrDefault()?.Data.Dec("exchange_rate") ?? 0m;
            if (last > 0 && Math.Abs(row.Rate - last) / last > LargeChange) warning = $"Very different from the previous rate ({last.ToString("#,0.######", CultureInfo.GetCultureInfo("id-ID"))})";
            // Within the period a rate that starts later is used instead of this one.
            if (file.IsTaxRate && (await m.QueryAsync(DocType, [.. Pair(file, row.Currency), new FilterClause("rate_date", ">", D.Iso(start)), new FilterClause("rate_date", "<=", D.Iso(file.End!.Value))], ct, "rate_date", "asc", 1)).FirstOrDefault() is { } later
                && later.Data.Dec("exchange_rate") != row.Rate)
                warning = $"Another tax rate starts on {later.Data.Str("rate_date")} ({later.Name}) and is used from that day; delete or correct it";
            lines.Add(new(row, now is null ? RateImportStatus.New : same ? RateImportStatus.Same : RateImportStatus.Changed, now?.Data.Dec("exchange_rate"), warning));
        }
        return new(file, start, lines);
    }

    public async Task<RateImportResult> SaveAsync(UserContext user, RateImportPlan plan, CancellationToken ct = default)
    {
        int created = 0, updated = 0; var errors = new List<string>();
        foreach (var line in plan.Lines.Where(l => l.Status is RateImportStatus.New or RateImportStatus.Changed))
        {
            var values = new Dictionary<string, object?>
            {
                ["exchange_rate"] = line.Row.Rate, ["valid_until"] = plan.File.IsTaxRate ? D.Iso(plan.File.End!.Value) : null,
                ["reference"] = plan.File.IsTaxRate ? plan.File.Reference : $"{plan.File.Reference}: {line.Row.Shown}{(line.Row.Unit > 1 ? $" per {line.Row.Unit}" : "")}",
            };
            try
            {
                if (await StoredAsync(new Masters(store, user.TenantId), plan.File, line.Row.Currency, plan.Start, ct) is { } now)
                {
                    await docs.UpdateAsync(user, DocType, now.Name, now.Version, values, ct);
                    updated++;
                    continue;
                }
                values["rate_date"] = D.Iso(plan.Start); values["rate_type"] = plan.File.RateType;
                values["from_currency"] = line.Row.Currency; values["to_currency"] = TaxRate.Rupiah;
                await docs.InsertAsync(user, DocType, values, "Imported from a rate file", ct);
                created++;
            }
            catch (ValidationFailedException ex) { errors.Add($"{line.Row.Currency}: {string.Join("; ", ex.Errors.Select(e => e.Message))}"); }
            catch (PermissionDeniedException ex) { errors.Add($"{line.Row.Currency}: {ex.Message}"); }
            catch (ConcurrencyException) { errors.Add($"{line.Row.Currency}: changed by someone else, import the file again"); }
        }
        return new(created, updated, errors);
    }

    private static FilterClause[] Pair(RateFile file, string currency) =>
        [new("rate_type", "=", file.RateType), new("from_currency", "=", currency), new("to_currency", "=", TaxRate.Rupiah)];

    private static async Task<Document?> StoredAsync(Masters m, RateFile file, string currency, DateOnly start, CancellationToken ct) =>
        (await m.QueryAsync("CurrencyExchangeRate", [.. Pair(file, currency), new FilterClause("rate_date", "=", D.Iso(start))], ct, take: 1)).FirstOrDefault();
}
