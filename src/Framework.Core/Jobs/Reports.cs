using Framework.Documents;
using Framework.Metadata;
using Framework.Security;

namespace Framework.Jobs;

// Reporting (RFC §13: registered C# providers, not arbitrary SQL from metadata).

public sealed record ReportColumn(string Key, string Label, string Type = "Data");
public sealed record ReportFilterDef(string Key, string Label, string Type, IReadOnlyList<string>? Options = null);
public sealed record ReportResult(IReadOnlyList<ReportColumn> Columns, IReadOnlyList<Dictionary<string, object?>> Rows);

public interface IReportProvider
{
    string Name { get; }
    string Title { get; }
    string Description { get; }
    /// <summary>Source DocType used for report/export permissions and row scoping.</summary>
    string DocType { get; }
    IReadOnlyList<ReportFilterDef> Filters { get; }
    Task<ReportResult> RunAsync(UserContext user, IReadOnlyDictionary<string, string?> filters, DocumentService documents, CancellationToken ct);
}

public sealed class ReportService(IEnumerable<IReportProvider> providers, DocumentService documents, IMetadataProvider metadata, IPermissionService permissions)
{
    public IEnumerable<IReportProvider> AvailableFor(UserContext user) =>
        providers.Where(provider => metadata.Current.TryGet(provider.DocType, out var meta) && permissions.Can(user, meta, DocActions.Report));

    public IReportProvider Get(string name) =>
        providers.FirstOrDefault(provider => provider.Name == name) ?? throw new DocumentNotFoundException("Report", name);

    public Task<ReportResult> RunAsync(UserContext user, string name, IReadOnlyDictionary<string, string?> filters, CancellationToken ct = default)
    {
        var provider = Get(name);
        permissions.Demand(user, metadata.Current.Get(provider.DocType), DocActions.Report);
        return provider.RunAsync(user, filters, documents, ct);
    }

    public async Task<string> ExportCsvAsync(UserContext user, string name, IReadOnlyDictionary<string, string?> filters, CancellationToken ct = default)
    {
        var provider = Get(name);
        permissions.Demand(user, metadata.Current.Get(provider.DocType), DocActions.Export);
        var result = await RunAsync(user, name, filters, ct);
        static string Escape(object? value)
        {
            var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
            if (text.Length > 0 && "=+-@".Contains(text[0])) text = "'" + text; // Prevent CSV/formula injection.
            return text.Contains(',') || text.Contains('"') || text.Contains('\n') ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
        }
        var builder = new System.Text.StringBuilder();
        builder.AppendLine(string.Join(',', result.Columns.Select(column => Escape(column.Label))));
        foreach (var row in result.Rows)
            builder.AppendLine(string.Join(',', result.Columns.Select(column => Escape(row.GetValueOrDefault(column.Key)))));
        return builder.ToString();
    }
}
