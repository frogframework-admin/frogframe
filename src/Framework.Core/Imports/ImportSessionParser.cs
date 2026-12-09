using System.Globalization;
using System.Text.RegularExpressions;
using Framework.Metadata;
using Framework.Reports;
using Framework.Security;

namespace Framework.Imports;

internal sealed class ImportSessionParser(ImportMetadata metadata, ImportLimits limits)
{
    public ImportSession Open(UserContext user, string docType, string fileName, byte[] file, ImportMode mode = ImportMode.Insert)
    {
        var meta = metadata.Get(user, docType, mode);
        var sheets = SpreadsheetReader.Read(file, fileName, limits.MaxFileBytes)
            .Where(sheet => !Norm(sheet.Name).Equals("instructions") && !Norm(sheet.Name).Equals("petunjuk") && !sheet.Name.StartsWith('_') && sheet.Rows.Count > 0)
            .ToList();
        if (sheets.Count == 0) throw new TemplateException("The file contains no data.");

        var tables = metadata.Tables(user, meta);
        var childSheets = new Dictionary<string, SheetData>();
        foreach (var (table, _) in tables)
            if (sheets.FirstOrDefault(sheet => Norm(sheet.Name) == Norm(table.Label) || Norm(sheet.Name) == Norm(table.Name)
                                               || Norm(sheet.Name) == Norm(ImportTemplateBuilder.SheetName(table.Label))) is { } childSheet)
                childSheets[table.Name] = childSheet;
        var main = sheets.FirstOrDefault(sheet => Norm(sheet.Name) == Norm(ImportTemplateBuilder.SheetName(meta.Title)) || Norm(sheet.Name) == Norm(meta.Name))
                   ?? sheets.First(sheet => !childSheets.Values.Contains(sheet));

        var session = new ImportSession { DocType = docType, FileName = fileName, Main = MapSheet(main, metadata.Fields(user, meta)), Mode = mode };
        foreach (var (table, child) in tables)
            if (childSheets.TryGetValue(table.Name, out var childSheet))
                session.Children[table.Name] = MapSheet(childSheet, metadata.Fields(user, child, child: true));
        if (session.RowCount == 0) throw new TemplateException($"Sheet \"{main.Name}\" contains no data rows.");
        if (session.RowCount > limits.MaxRows)
            throw new TemplateException($"The import limit is {limits.MaxRows:N0} rows per file (this file contains {session.RowCount:N0}). Split it into multiple files.");
        if (session.Children.Count > 0 && session.Main.KeyColumn < 0)
            session.Warnings.Add($"Table sheets were found, but the main sheet has no \"{DataImportService.KeyHeader}\" column. Table rows cannot be linked and will be ignored.");
        var formulas = sheets.Sum(sheet => sheet.FormulaCells);
        if (formulas > 0) session.Warnings.Add($"{formulas:N0} cells contain formulas; the stored calculated values are used.");
        foreach (var sheet in sheets.Where(sheet => sheet != main && !childSheets.Values.Contains(sheet)))
            session.Warnings.Add($"Sheet \"{sheet.Name}\" is not recognized and will be ignored.");
        return session;
    }

    /// <summary>Session over in-memory rows (see <see cref="DataImportService.OpenRows"/>): same column matching and limits as a file.</summary>
    public ImportSession FromRows(UserContext user, string docType, string fileName, IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<object?>> rows, ImportMode mode)
    {
        var meta = metadata.Get(user, docType, mode);
        if (rows.Count == 0) throw new TemplateException("There are no rows to import.");
        if (rows.Count > limits.MaxRows)
            throw new TemplateException($"The import limit is {limits.MaxRows:N0} rows per file (received {rows.Count:N0}).");
        var data = new List<object?[]> { headers.Cast<object?>().ToArray() };
        data.AddRange(rows.Select(row => row.ToArray()));
        var session = new ImportSession
        {
            DocType = docType, FileName = fileName, Mode = mode,
            Main = MapSheet(new SheetData(ImportTemplateBuilder.SheetName(meta.Title), data), metadata.Fields(user, meta)),
        };
        foreach (var column in session.Main.Columns.Where(column => column.Field is null))
            session.Warnings.Add($"Column \"{column.Header}\" does not match a field you can import into and was ignored.");
        return session;
    }

    public IReadOnlyList<string> MissingRequired(UserContext user, ImportSession session)
    {
        var meta = metadata.Get(user, session.DocType);
        var mapped = session.Main.Columns.Where(column => column.Field is not null).Select(column => column.Field!).ToHashSet();
        var missing = metadata.Fields(user, meta)
            .Where(field => ImportMetadata.IsRequired(field) && field.StaticDefault is null && field.DynamicDefault is null && !mapped.Contains(field.Name))
            .Select(field => field.Label).ToList();
        foreach (var (table, child) in metadata.Tables(user, meta))
            if (session.Children.TryGetValue(table.Name, out var childSheet))
            {
                var childMapped = childSheet.Columns.Where(column => column.Field is not null).Select(column => column.Field!).ToHashSet();
                missing.AddRange(metadata.Fields(user, child, child: true)
                    .Where(field => ImportMetadata.IsRequired(field) && field.StaticDefault is null && field.DynamicDefault is null && !childMapped.Contains(field.Name))
                    .Select(field => $"{table.Label} › {field.Label}"));
            }
        return missing;
    }

    private static ImportSheet MapSheet(SheetData data, IReadOnlyList<CompiledField> fields)
    {
        var header = data.Rows[0];
        var columns = new List<ImportColumn>();
        var keyColumn = -1;
        var idColumn = -1;
        for (var index = 0; index < header.Length; index++)
        {
            var value = Convert.ToString(header[index], CultureInfo.InvariantCulture) ?? "";
            if (Norm(value) == Norm(DataImportService.KeyHeader) || Norm(value) == Norm(DataImportService.LegacyKeyHeader))
            {
                keyColumn = index;
                continue;
            }
            if (value.Trim().Length == 0) continue;
            if (idColumn < 0 && IdHeaders.Contains(Norm(value)) && !fields.Any(field => Norm(field.Label) == Norm(value) || Norm(field.Name) == Norm(value)))
            {
                idColumn = index;
                continue;
            }
            var match = fields.FirstOrDefault(field => Norm(field.Label) == Norm(value)) ?? fields.FirstOrDefault(field => Norm(field.Name) == Norm(value));
            columns.Add(new ImportColumn
            {
                Index = index,
                Header = value.Trim(),
                Field = match?.Name,
                Samples = data.Rows.Skip(1).Select(row => index < row.Length ? row[index] : null).Where(item => item is not null)
                    .Take(3).Select(DataImportService.Display).ToList(),
            });
        }
        // A field can be mapped only once; later columns mapped to the same field are ignored.
        foreach (var duplicate in columns.Where(column => column.Field is not null).GroupBy(column => column.Field).SelectMany(group => group.Skip(1)))
            duplicate.Field = null;
        return new ImportSheet { Data = data, Columns = columns, KeyColumn = keyColumn, IdColumn = idColumn };
    }

    /// <summary>Header names recognised as the existing document's ID by Update/Upsert imports.</summary>
    internal static readonly HashSet<string> IdHeaders = new(["document id", "doc id", "id", "name", "document name"], StringComparer.Ordinal);
    internal const string IdHeader = "Document ID";

    private static string Norm(string? value) => Regex.Replace((value ?? "").Replace("*", ""), @"\s+", " ").Trim().ToLowerInvariant();
}
