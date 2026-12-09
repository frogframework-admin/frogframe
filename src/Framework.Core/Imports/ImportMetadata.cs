using Framework.Documents;
using Framework.Metadata;
using Framework.Reports;
using Framework.Security;

namespace Framework.Imports;

internal sealed class ImportMetadata(IMetadataProvider metadata, IPermissionService permissions)
{
    public bool CanImport(UserContext user, string docType, ImportMode mode = ImportMode.Insert) =>
        metadata.Current.DocTypes.TryGetValue(docType, out var meta) && !meta.Def.IsChild && meta.Def.Import.Enabled && Allowed(user, meta, mode);

    private bool Allowed(UserContext user, CompiledDocType meta, ImportMode mode) => mode switch
    {
        ImportMode.Update => permissions.Can(user, meta, DocActions.Write),
        ImportMode.Upsert => permissions.Can(user, meta, DocActions.Create) && permissions.Can(user, meta, DocActions.Write),
        _ => permissions.Can(user, meta, DocActions.Create),
    };

    public CompiledDocType Get(UserContext user, string docType, ImportMode mode = ImportMode.Insert)
    {
        if (!metadata.Current.DocTypes.TryGetValue(docType, out var meta) || meta.Def.IsChild)
            throw new TemplateException($"DocType {docType} not found.");
        if (!meta.Def.Import.Enabled) throw new TemplateException($"Import is disabled for {meta.Title}.");
        if (!Allowed(user, meta, mode))
            throw new PermissionDeniedException(mode == ImportMode.Insert
                ? $"You are not allowed to create {meta.Title}."
                : $"You are not allowed to {(mode == ImportMode.Update ? "modify" : "create and modify")} {meta.Title}.");
        return meta;
    }

    /// <summary>The field that supplies the document ID when the DocType is named by a field ("field:xyz"), otherwise null.</summary>
    public static CompiledField? NamingField(CompiledDocType meta) =>
        meta.Def.Naming.Pattern.StartsWith("field:") && meta.ByName.TryGetValue(meta.Def.Naming.Pattern["field:".Length..], out var field) ? field : null;

    public IReadOnlyList<CompiledField> Fields(UserContext user, CompiledDocType meta, bool child = false) => meta.Fields.Where(field =>
        !StandardFields.All.Contains(field.Name) && FieldKinds.IsImportable(field.Def.Type) && !field.IsDerived
        && !Always(field.Def.ReadOnlyWhen, "true") && !Always(field.Def.VisibleWhen, "false")
        && (child || permissions.CanWriteField(user, meta, field))).ToList();

    public IReadOnlyList<(CompiledField Table, CompiledDocType Child)> Tables(UserContext user, CompiledDocType meta) =>
        meta.Fields.Where(field => field.Def.Type == "Table" && !field.IsDerived && permissions.CanWriteField(user, meta, field) && field.Def.ChildDocType is not null
                                   && metadata.Current.DocTypes.ContainsKey(field.Def.ChildDocType))
            .Select(field => (field, metadata.Current.DocTypes[field.Def.ChildDocType!])).ToList();

    public static bool IsRequired(CompiledField field) => Always(field.Def.RequiredWhen, "true");

    public static string Hint(CompiledField field) => field.Def.Type switch
    {
        "Date" => "Date: an Excel date cell, 2026-10-30, or 10/30/2026",
        "Int" => "Whole number",
        "Float" or "Currency" => "Number: a numeric cell or text such as 1,500,000.50",
        "Check" => "Yes / No",
        "Select" => "One of: " + string.Join(", ", field.Def.Options ?? []),
        "Link" => $"Existing {field.Def.LinkTo} ID or name",
        "Email" => "Email address",
        "Datetime" => "Date and time: an Excel date-time cell or 2026-10-30 14:30 (WIB)",
        "Time" => "Time: 14:30 or 14:30:00",
        "Duration" => "Duration: seconds, 01:30:00, or 1h 30m",
        "Percent" => "Percentage: 12.5",
        "Phone" => "Phone number: 081234567890 or +6281234567890",
        "Rating" => $"Rating from 0 to {field.Def.Max ?? 5}",
        "Color" => "Hex color, e.g. #1f6feb",
        "TableMultiSelect" => $"Multiple {field.Def.LinkTo} values separated by commas",
        "DynamicLink" => $"Document name for the type in column {field.Def.LinkToField}",
        "Geolocation" => "Latitude,longitude: -6.2,106.816666",
        _ => field.Def.MaxLength is { } length ? $"Text (maximum {length} characters)" : "Text",
    };

    private static bool Always(string? expression, string value) => string.Equals(expression?.Trim(), value, StringComparison.OrdinalIgnoreCase);
}
