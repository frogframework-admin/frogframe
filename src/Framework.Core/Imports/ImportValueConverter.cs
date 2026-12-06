using System.Globalization;
using System.Text.RegularExpressions;
using Framework.Documents;
using Framework.Metadata;
using Framework.Security;

namespace Framework.Imports;

internal sealed class ImportValueConverter(DocumentService docs, IMetadataProvider metadata, UserContext user)
{
    private static readonly CultureInfo IndonesianCulture = CultureInfo.GetCultureInfo("id-ID");
    private static readonly string[] DateTimeFormats =
        ["yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "dd/MM/yyyy HH:mm", "d/M/yyyy HH:mm", "dd/MM/yyyy HH:mm:ss", "dd-MM-yyyy HH:mm", "d MMM yyyy HH:mm"];
    private static readonly string[] DateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "d-M-yyyy", "dd.MM.yyyy", "yyyy/MM/dd", "d MMMM yyyy", "dd MMMM yyyy", "d MMM yyyy", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss"];
    private readonly LinkCache _links = new(docs, metadata, user);

    public static string Display(object? value) => value switch
    {
        null => "",
        DateTime date => date.TimeOfDay == TimeSpan.Zero ? date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : date.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
        decimal number => number.ToString("#,0.##", IndonesianCulture),
        bool boolean => boolean ? "Yes" : "No",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };

    public static bool TryNumber(object? value, out decimal number)
    {
        number = 0;
        switch (value)
        {
            case decimal parsed:
                number = parsed;
                return true;
            case bool:
                return false;
            case string text:
                text = Regex.Replace(text, @"(?i)\s|rp\.?|idr", "");
                if (text.Length == 0) return false;
                var lastDot = text.LastIndexOf('.');
                var lastComma = text.LastIndexOf(',');
                if (lastDot >= 0 && lastComma >= 0)
                    text = lastComma > lastDot ? text.Replace(".", "").Replace(',', '.') : text.Replace(",", "");
                else if (lastComma >= 0)
                    text = Regex.IsMatch(text, @"^-?\d{1,3}(,\d{3})+$") ? text.Replace(",", "") : text.Replace(',', '.');
                else if (lastDot >= 0 && Regex.IsMatch(text, @"^-?\d{1,3}(\.\d{3})+$"))
                    text = text.Replace(".", "");
                return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
        }
        return false;
    }

    public async Task<(object? Value, string? Error)> ConvertAsync(CompiledField field, object? raw, CancellationToken ct)
    {
        if (raw is null || raw is string empty && empty.Trim().Length == 0) return (null, null);
        if (raw is string error && error.StartsWith("#ERROR ")) return (null, $"The Excel cell contains an error ({error[7..]}).");
        switch (field.Def.Type)
        {
            case "Int":
                return TryNumber(raw, out var integer) && integer == Math.Truncate(integer) ? ((long)integer, null) : (null, $"'{Display(raw)}' is not a whole number.");
            case "Float" or "Currency":
                return TryNumber(raw, out var numericValue) ? (numericValue, null) : (null, $"'{Display(raw)}' is not a valid number.");
            case "Check":
                return raw switch
                {
                    bool boolean => (boolean, null),
                    decimal checkNumber when checkNumber is 0 or 1 => (checkNumber == 1, null),
                    string yesValue when Regex.IsMatch(yesValue.Trim(), "^(?i)(yes|y|ya|true|1|✓|v)$") => (true, null),
                    string noValue when Regex.IsMatch(noValue.Trim(), "^(?i)(no|n|tidak|false|0|-)$") => (false, null),
                    _ => (null, $"'{Display(raw)}' must be Yes or No."),
                };
            case "Date":
                if (raw is DateTime dateValue) return (dateValue.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null);
                if (raw is decimal serial && serial is > 0 and < 2958466) return (DateTime.FromOADate((double)serial).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null);
                var dateText = Convert.ToString(raw, CultureInfo.InvariantCulture)!.Trim();
                if (DateTime.TryParseExact(dateText, DateFormats, IndonesianCulture, DateTimeStyles.None, out var parsed)
                    || DateTime.TryParseExact(dateText, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                    return (parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null);
                return (null, $"'{dateText}' is not a valid date (use 2026-10-30 or 10/30/2026).");
            case "Datetime":
                // Excel date-time cells and local text are interpreted in the default time zone (Asia/Jakarta).
                if (raw is DateTime localDateTime) return (localDateTime.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture), null);
                if (raw is decimal oaDate && oaDate is > 0 and < 2958466) return (DateTime.FromOADate((double)oaDate).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture), null);
                var dateTimeText = Convert.ToString(raw, CultureInfo.InvariantCulture)!.Trim();
                if (DateTime.TryParseExact(dateTimeText, DateTimeFormats, IndonesianCulture, DateTimeStyles.None, out var parsedDateTime)
                    || DateTime.TryParseExact(dateTimeText, DateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsedDateTime))
                    return (parsedDateTime.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture), null);
                var normalizedDateTime = field.Type.Normalize(dateTimeText);
                return normalizedDateTime.Ok ? (normalizedDateTime.Value, null) : (null, $"'{dateTimeText}' is not a valid date and time (use 2026-10-30 14:30).");
            case "Time":
                if (raw is DateTime time) return (time.ToString("HH:mm:ss", CultureInfo.InvariantCulture), null);
                if (raw is decimal fraction && fraction is >= 0 and < 1) return (TimeSpan.FromDays((double)fraction).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture), null);
                return (Display(raw).Trim(), null);
            case "Select":
                var selectedValue = Display(raw).Trim();
                var option = field.Def.Options?.FirstOrDefault(candidate => candidate.Equals(selectedValue, StringComparison.OrdinalIgnoreCase));
                return option is not null ? (option, null) : (null, $"'{selectedValue}' is not a valid option ({string.Join(", ", field.Def.Options ?? [])}).");
            case "Link":
                return await _links.ResolveAsync(field.Def.LinkTo!, Display(raw), ct);
            default:
                return (raw switch
                {
                    decimal fallbackNumber => fallbackNumber.ToString(CultureInfo.InvariantCulture),
                    DateTime fallbackDate => fallbackDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    bool boolean => boolean ? "Yes" : "No",
                    _ => Convert.ToString(raw, CultureInfo.InvariantCulture)!.Trim(),
                }, null);
        }
    }

    private sealed class LinkCache(DocumentService documentService, IMetadataProvider metadataProvider, UserContext context)
    {
        private readonly Dictionary<string, (Dictionary<string, string> ByName, Dictionary<string, List<string>> ByTitle)> _targets = new();

        public async Task<(string? Name, string? Error)> ResolveAsync(string target, string value, CancellationToken ct)
        {
            if (!_targets.TryGetValue(target, out var cached))
            {
                var targetMeta = metadataProvider.Current.DocTypes[target];
                var titleField = targetMeta.Def.ListView.TitleField;
                var rows = await documentService.QueryForReportAsync(context, target, [], DocActions.Read, ct);
                cached = (rows.GroupBy(document => document.Name.ToLowerInvariant()).ToDictionary(group => group.Key, group => group.First().Name),
                    titleField is null ? [] : rows.Where(document => document.Data.GetValueOrDefault(titleField) is string)
                        .GroupBy(document => ((string)document.Data[titleField]!).Trim().ToLowerInvariant())
                        .ToDictionary(group => group.Key, group => group.Select(document => document.Name).ToList()));
                _targets[target] = cached;
            }
            var key = value.Trim().ToLowerInvariant();
            if (cached.ByName.TryGetValue(key, out var name)) return (name, null);
            if (cached.ByTitle.TryGetValue(key, out var names))
                return names.Count == 1 ? (names[0], null) : (null, $"'{value}' matches {names.Count} {metadataProvider.Current.DocTypes[target].Title} records ({string.Join(", ", names.Take(3))}); use the record ID.");
            return (null, $"'{value}' was not found in {metadataProvider.Current.DocTypes[target].Title}.");
        }
    }
}
