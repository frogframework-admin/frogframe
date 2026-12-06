using Framework.Documents;
using Framework.Metadata;
using Framework.Reports;
using Framework.Security;

namespace Framework.Imports;

internal sealed record PreparedImportRow(int RowNumber, string? Key, Dictionary<string, object?>? Payload, List<string> Errors);

internal sealed class ImportRowPreparer(
    DocumentService docs, IMetadataProvider metadata, ImportMetadata importMetadata, ImportSessionParser sessionParser)
{
    public async Task<(List<PreparedImportRow> Rows, List<string> Warnings)> PrepareAsync(UserContext user, ImportSession session, CancellationToken ct)
    {
        var meta = importMetadata.Get(user, session.DocType);
        var converter = new ImportValueConverter(docs, metadata, user);
        var missing = sessionParser.MissingRequired(user, session);
        if (missing.Count > 0) throw new TemplateException("Required columns not mapped: " + string.Join(", ", missing));
        var warnings = new List<string>();

        async Task<(Dictionary<string, object?> Values, List<string> Errors)> PrepareRowAsync(
            ImportSheet sheet, CompiledDocType sheetMeta, object?[] row, string prefix)
        {
            var values = new Dictionary<string, object?>();
            var errors = new List<string>();
            foreach (var column in sheet.Columns.Where(column => column.Field is not null))
            {
                var field = sheetMeta.ByName[column.Field!];
                var (value, error) = await converter.ConvertAsync(field, column.Index < row.Length ? row[column.Index] : null, ct);
                if (error is not null) errors.Add($"{prefix}{column.Header.TrimEnd(' ', '*')}: {error}");
                else if (value is not null) values[field.Name] = value;
            }
            return (values, errors);
        }

        // Group child-table rows by their import key.
        var childRows = new Dictionary<string, Dictionary<string, List<(int Row, object?[] Data)>>>();
        foreach (var (table, sheet) in session.Children)
        {
            var groups = new Dictionary<string, List<(int, object?[])>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (index, row) in sheet.DataRows())
            {
                var key = KeyOf(sheet, row);
                if (key is null)
                {
                    warnings.Add($"Sheet \"{sheet.Data.Name}\", row {sheet.RowNumber(index)}: the \"{DataImportService.KeyHeader}\" column is empty; the row was ignored.");
                    continue;
                }
                (groups.TryGetValue(key, out var existing) ? existing : groups[key] = []).Add((sheet.RowNumber(index), row));
            }
            childRows[table] = groups;
        }

        var result = new List<PreparedImportRow>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (index, row) in session.Main.DataRows())
        {
            var key = KeyOf(session.Main, row);
            var (values, errors) = await PrepareRowAsync(session.Main, meta, row, "");
            if (key is not null && !seenKeys.Add(key)) errors.Add($"The {DataImportService.KeyHeader} value '{key}' is used by more than one row.");
            foreach (var (table, child) in importMetadata.Tables(user, meta))
            {
                if (key is null || !childRows.TryGetValue(table.Name, out var groups) || !groups.TryGetValue(key, out var lines)) continue;
                var childValues = new List<Dictionary<string, object?>>();
                foreach (var (rowNumber, childData) in lines)
                {
                    var (childRowValues, childErrors) = await PrepareRowAsync(session.Children[table.Name], child, childData, $"{table.Label}, row {rowNumber} › ");
                    errors.AddRange(childErrors);
                    childValues.Add(childRowValues);
                }
                values[table.Name] = childValues;
            }
            result.Add(new PreparedImportRow(session.Main.RowNumber(index), key, errors.Count == 0 ? values : null, errors));
        }
        foreach (var (table, groups) in childRows)
            foreach (var key in groups.Keys.Where(key => !seenKeys.Contains(key)))
                warnings.Add($"Sheet \"{session.Children[table].Data.Name}\": the {DataImportService.KeyHeader} value '{key}' does not exist in the main sheet; {groups[key].Count} rows were ignored.");
        return (result, warnings);
    }

    internal static string? KeyOf(ImportSheet sheet, object?[] row) =>
        sheet.KeyColumn >= 0 && sheet.KeyColumn < row.Length && row[sheet.KeyColumn] is { } key
            ? ImportValueConverter.Display(key).Trim() is { Length: > 0 } value ? value : null
            : null;
}
