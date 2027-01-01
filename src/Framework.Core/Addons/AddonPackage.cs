using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Framework.Metadata;
using Framework.Notifications;
using Framework.Printing;
using Framework.Reports;
using Framework.Scripting.Abstractions;

namespace Framework.Addons;

// An add-on is one JSON file (*.addon.json) with everything a module made in the administration pages consists of.
// The file holds definitions only: no documents, users, passwords or API keys. See docs/guides/add-ons.md.

/// <summary>Another add-on that must be installed (and active in the tenant) first.</summary>
public sealed record AddonDependency(string Id, string MinVersion);

public sealed record AddonRole(string Name, string? Description);

public sealed record AddonApplication(string Code, string Name, string? Description, string Icon, int SortOrder, IReadOnlyList<string> AllowedRoles);

/// <param name="Application">Code of the application the module belongs to; null = none.</param>
public sealed record AddonModule(string Code, string? Application, string Name, string? Description, string Icon, int SortOrder, IReadOnlyList<string> AllowedRoles);

public sealed record AddonMenuGroup(string Module, string Name, string Icon, int SortOrder);

public sealed record AddonMenu(string Key, string Module, string Group, string Title, string Href, string Icon, int SortOrder, IReadOnlyList<string> AllowedRoles);

/// <summary>Server or Client Script. The "run as" user is never part of a package.</summary>
public sealed record AddonScript(string Key, string Name, ServerScriptType Type, string? DocType, DocEventStage? DocEvent, string? ApiMethod,
    string? CronExpr, IReadOnlyList<string> AllowedRoles, FormScriptEvent? FormEvent, string? FormField, string Code);

public sealed record AddonReport(string Key, string Name, string? Description, IReadOnlyList<string> SharedWithRoles, AdHocReportDef Definition);

public sealed record AddonReportTemplate(string Key, string Name, string? Description, ReportTemplateConfig Config, string FileName, string FileBase64);

public sealed record AddonPrintFormat(string Key, PrintFormatDesign Design);

public sealed record AddonNotificationRule(string Key, string Name, string DocType, NotificationTrigger Trigger, string? TriggerField, int? DaysOffset,
    string? Condition, NotificationChannel Channel, NotificationReceiverType ReceiverType, string? ReceiverValue, string SubjectTemplate, string MessageTemplate);

public sealed record AddonPackage
{
    public const string FormatName = "frogframe-addon";
    public const int CurrentFormatVersion = 1;
    public const string FileExtension = ".addon.json";
    public const int MaxFileBytes = 20 * 1024 * 1024;

    public string Format { get; init; } = FormatName;
    public int FormatVersion { get; init; } = CurrentFormatVersion;
    /// <summary>Permanent identifier, for example <c>asset-loan</c>.</summary>
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>major.minor.patch</summary>
    public string Version { get; init; } = "1.0.0";
    public string? Publisher { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<AddonDependency> Dependencies { get; init; } = [];
    /// <summary>DocTypes outside the package that its fields link to. Checked first, for a clear message.</summary>
    public IReadOnlyList<string> RequiresDocTypes { get; init; } = [];

    public IReadOnlyList<DocTypeDef> DocTypes { get; init; } = [];
    public IReadOnlyList<WorkflowDef> Workflows { get; init; } = [];
    public IReadOnlyList<AddonRole> Roles { get; init; } = [];
    public IReadOnlyList<AddonApplication> Applications { get; init; } = [];
    public IReadOnlyList<AddonModule> Modules { get; init; } = [];
    public IReadOnlyList<AddonMenuGroup> MenuGroups { get; init; } = [];
    public IReadOnlyList<AddonMenu> Menus { get; init; } = [];
    public IReadOnlyList<AddonScript> Scripts { get; init; } = [];
    public IReadOnlyList<AddonReport> Reports { get; init; } = [];
    public IReadOnlyList<AddonReportTemplate> ReportTemplates { get; init; } = [];
    public IReadOnlyList<AddonPrintFormat> PrintFormats { get; init; } = [];
    public IReadOnlyList<AddonNotificationRule> NotificationRules { get; init; } = [];

    /// <summary>Every role the package refers to (permissions, workflow steps, menus, scripts, reports, notifications).</summary>
    public IReadOnlySet<string> ReferencedRoles() =>
        DocTypes.SelectMany(d => d.Permissions.Select(p => p.Role))
            .Concat(Workflows.SelectMany(w => w.Transitions.SelectMany(t => t.AllowedRoles)))
            .Concat(Applications.SelectMany(a => a.AllowedRoles)).Concat(Modules.SelectMany(m => m.AllowedRoles)).Concat(Menus.SelectMany(m => m.AllowedRoles))
            .Concat(Scripts.SelectMany(s => s.AllowedRoles)).Concat(Reports.SelectMany(r => r.SharedWithRoles)).Concat(ReportTemplates.SelectMany(t => t.Config.Roles))
            .Concat(NotificationRules.Where(r => r.ReceiverType == NotificationReceiverType.Role).Select(r => r.ReceiverValue ?? ""))
            .Where(r => !string.IsNullOrWhiteSpace(r)).ToHashSet(StringComparer.Ordinal);
}

/// <summary>The file is not a usable add-on package, or the operation is refused. The message is shown to the administrator.</summary>
public sealed class AddonException(string message) : InvalidOperationException(message);

public static partial class AddonJson
{
    public static readonly JsonSerializerOptions Options = new(MetadataJson.Options)
    {
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // readable scripts and names; never written into HTML
    };

    [GeneratedRegex("^[a-z][a-z0-9-]{1,39}$")] private static partial Regex IdRx();
    [GeneratedRegex(@"^\d{1,5}\.\d{1,5}\.\d{1,5}$")] private static partial Regex VersionRx();

    public static bool IsValidId(string? id) => id is not null && IdRx().IsMatch(id);
    public static bool IsValidVersion(string? v) => v is not null && VersionRx().IsMatch(v);
    public static Version ParseVersion(string v) => IsValidVersion(v) ? System.Version.Parse(v) : throw new AddonException($"'{v}' is not a version number (major.minor.patch, for example 1.2.0).");

    public static byte[] Write(AddonPackage package) => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(package, Options));

    public static AddonPackage Read(byte[] content)
    {
        if (content.Length > AddonPackage.MaxFileBytes) throw new AddonException($"The file is larger than {AddonPackage.MaxFileBytes / 1024 / 1024} MB.");
        AddonPackage? p;
        try
        {
            var span = content.AsSpan();
            if (span.StartsWith(Encoding.UTF8.Preamble)) span = span[Encoding.UTF8.Preamble.Length..];
            // Look at the header first: a newer format may not fit the classes of this version.
            using (var doc = JsonDocument.Parse(span.ToArray(), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }))
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var f) || f.ValueKind != JsonValueKind.String || f.GetString() != AddonPackage.FormatName)
                    throw new AddonException("This is not a FrogFrame add-on file.");
                if (!root.TryGetProperty("formatVersion", out var fv) || !fv.TryGetInt32(out var version) || version != AddonPackage.CurrentFormatVersion)
                    throw new AddonException("The add-on was made for another version of FrogFrame.");
            }
            p = JsonSerializer.Deserialize<AddonPackage>(span, Options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException and not AddonException)
        {
            throw new AddonException("The add-on file cannot be read: " + ex.Message);
        }
        if (p is null || HasNulls(p)) throw new AddonException("The add-on file is incomplete.");
        return p;
    }

    // JSON null in a list or an object would otherwise surface later as a NullReferenceException.
    private static bool HasNulls(AddonPackage p)
    {
        static bool Bad<T>(IReadOnlyList<T>? list, Func<T, object?[]> required) where T : class => list is null || list.Any(x => x is null || required(x).Any(v => v is null));
        return p.Id is null || p.Name is null || p.Version is null
            || Bad(p.Dependencies, d => [d.Id, d.MinVersion]) || Bad(p.RequiresDocTypes, _ => [])
            || Bad(p.DocTypes, d => [d.Name, d.Fields, d.Permissions, d.Hooks, d.Rules, d.Naming, d.ListView, d.Document, d.Api, d.Import, d.Storage]) || p.DocTypes.Any(d => d.Fields.Any(f => f?.Name is null) || d.Permissions.Any(x => x?.Role is null))
            || Bad(p.Workflows, w => [w.Name, w.States, w.Transitions]) || p.Workflows.Any(w => w.States.Any(s => s?.Name is null) || w.Transitions.Any(t => t?.AllowedRoles is null))
            || Bad(p.Roles, r => [r.Name]) || Bad(p.Applications, a => [a.Code, a.Name, a.Icon, a.AllowedRoles]) || Bad(p.Modules, m => [m.Code, m.Name, m.Icon, m.AllowedRoles])
            || Bad(p.MenuGroups, g => [g.Module, g.Name, g.Icon]) || Bad(p.Menus, m => [m.Key, m.Module, m.Group, m.Title, m.Href, m.Icon, m.AllowedRoles])
            || Bad(p.Scripts, s => [s.Key, s.Name, s.Code, s.AllowedRoles]) || Bad(p.Reports, r => [r.Key, r.Name, r.SharedWithRoles, r.Definition, r.Definition?.DocType])
            || Bad(p.ReportTemplates, t => [t.Key, t.Name, t.Config, t.Config?.Sql, t.Config?.Roles, t.FileName, t.FileBase64]) || Bad(p.PrintFormats, f => [f.Key, f.Design, f.Design?.DocType, f.Design?.Name, f.Design?.Format])
            || Bad(p.NotificationRules, r => [r.Key, r.Name, r.DocType, r.SubjectTemplate, r.MessageTemplate]);
    }

    /// <summary>Fingerprint of a definition: equal content gives an equal value on every installation.</summary>
    public static string Hash<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(MetadataJson.Canonical(value, Options))));
}
