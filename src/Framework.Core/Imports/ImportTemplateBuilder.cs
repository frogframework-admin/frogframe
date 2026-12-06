using System.Text.RegularExpressions;
using Framework.Metadata;
using Framework.Reports;
using Framework.Security;

namespace Framework.Imports;

internal sealed class ImportTemplateBuilder(ImportMetadata metadata)
{
    public byte[] Build(UserContext user, string docType)
    {
        var meta = metadata.Get(user, docType);
        var fields = metadata.Fields(user, meta);
        var tables = metadata.Tables(user, meta);
        var withKey = tables.Count > 0;
        XlsxSheet SheetFor(string name, IReadOnlyList<CompiledField> sheetFields, bool key) => new()
        {
            Name = name,
            Headers = [.. key ? [DataImportService.KeyHeader] : Array.Empty<string>(), .. sheetFields.Select(field => field.Label + (ImportMetadata.IsRequired(field) ? " *" : ""))],
            RequiredColumns = sheetFields.Select((field, index) => (field, index)).Where(x => ImportMetadata.IsRequired(x.field)).Select(x => x.index + (key ? 1 : 0)).ToHashSet(),
            Lists = sheetFields.Select((field, index) => (field, index)).Where(x => x.field.Def.Type is "Select" or "Check")
                .ToDictionary(x => x.index + (key ? 1 : 0), x => (IReadOnlyList<string>)(x.field.Def.Type == "Check" ? ["Yes", "No"] : x.field.Def.Options ?? [])),
        };

        var sheets = new List<XlsxSheet> { SheetFor(SheetName(meta.Title), fields, withKey) };
        foreach (var (table, child) in tables)
            sheets.Add(SheetFor(SheetName(table.Label), metadata.Fields(user, child, child: true), true));

        var instructions = new List<object?[]>
        {
            new object?[] { $"Import {meta.Title}", "", "", "" },
            new object?[] { $"Enter one row per document in the \"{SheetName(meta.Title)}\" sheet. Columns marked * are required. Blank rows are ignored.", "", "", "" },
            new object?[] { withKey ? $"Enter table rows (e.g. {string.Join(", ", tables.Select(table => table.Table.Label))}) in their respective sheets; the \"{DataImportService.KeyHeader}\" column links them to document rows (any values are accepted, e.g. 1, 2, 3, …)." : "", "", "", "" },
            new object?[] { "Imported documents are created as drafts at the initial approval workflow step.", "", "", "" },
            new object?[] { null, null, null, null },
            new object?[] { "Column", "Field name", "Required", "Accepted values" },
        };
        foreach (var field in fields) instructions.Add([field.Label, field.Name, ImportMetadata.IsRequired(field) ? "Yes" : "", ImportMetadata.Hint(field)]);
        foreach (var (table, child) in tables)
            foreach (var field in metadata.Fields(user, child, child: true))
                instructions.Add([$"{table.Label} › {field.Label}", $"{table.Name}.{field.Name}", ImportMetadata.IsRequired(field) ? "Yes" : "", ImportMetadata.Hint(field)]);
        sheets.Add(new XlsxSheet { Name = "Instructions", Headers = ["Instructions", "", "", ""], Rows = instructions, WrapText = true, Widths = new() { [0] = 48, [1] = 24, [2] = 8, [3] = 60 } });
        return XlsxWriter.Build(sheets);
    }

    internal static string SheetName(string name) => Regex.Replace(name, @"[\[\]\*\?/\\:]", " ").Trim() is var normalized && normalized.Length > 31 ? normalized[..31] : normalized;
}
