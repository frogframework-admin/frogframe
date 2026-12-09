using System.Text.Json;
using Framework.Metadata;
using Framework.Security;

namespace Framework.Web.AI;

/// <summary>One allowlisted business-logic method captured at build time.</summary>
public sealed record AiLogicMethod(string Name, string? Event, string? Summary, string Code);

/// <summary>
/// One business class (hook, report, process, or shared helper) from <c>Apps.Erp</c> captured by <c>tools/generate_ai_knowledge.py</c>.
/// </summary>
/// <param name="DocTypes">DocTypes the class serves. For <c>match = "all"</c> they were only inferred from code literals.</param>
/// <param name="RestrictedFields">DocType → fields with <c>permLevel &gt; 0</c> referenced by the code (caller must be able to read them).</param>
public sealed record AiLogicEntry(
    string ClassName,
    string Kind,
    string File,
    IReadOnlyList<string> DocTypes,
    string Match,
    string? Summary,
    IReadOnlyList<string> RestrictAdmin,
    IReadOnlyDictionary<string, IReadOnlyList<string>> RestrictedFields,
    int MinPermLevel,
    IReadOnlyList<AiLogicMethod> Methods);

/// <summary>Result of <see cref="AiLogicVault.Find"/> for one caller.</summary>
public sealed record AiLogicLookup(
    IReadOnlyList<AiLogicEntry> Entries,
    int HiddenByPermissions);

/// <summary>
/// Build-time, role-gated Business Logic Vault (<c>KnowledgeBase/rules/logic-vault.json</c>, or <c>docs/rules/</c> from source).
/// Answers "why did the deployed code behave like this" without a runtime <c>.dll</c>/IL decompiler (plan Rule 4.11):
/// only sanitized <c>Apps.Erp</c> business code that was allowlisted at build time is ever returned, and only when the
/// caller may read the DocTypes involved (<c>restrictAdmin</c> included) and every <c>permLevel &gt; 0</c> field the code touches.
/// Entries whose DocTypes could not be determined are visible to administrators only.
/// </summary>
public sealed class AiLogicVault
{
    private readonly List<AiLogicEntry> entries = [];

    public int Count => entries.Count;

    public AiLogicVault(string? baseDirectory = null)
    {
        try
        {
            var path = Resolve(baseDirectory ?? AppContext.BaseDirectory);
            if (path is null) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("entries", out var list) || list.ValueKind != JsonValueKind.Array) return;
            foreach (var e in list.EnumerateArray())
            {
                var restricted = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
                if (e.TryGetProperty("restrictedFields", out var rf) && rf.ValueKind == JsonValueKind.Object)
                    foreach (var dt in rf.EnumerateObject())
                        restricted[dt.Name] = dt.Value.ValueKind == JsonValueKind.Object
                            ? dt.Value.EnumerateObject().Select(f => f.Name).ToList()
                            : [];

                var methods = new List<AiLogicMethod>();
                if (e.TryGetProperty("methods", out var ms) && ms.ValueKind == JsonValueKind.Array)
                    foreach (var m in ms.EnumerateArray())
                        methods.Add(new AiLogicMethod(Str(m, "name") ?? "", Str(m, "event"), Str(m, "summary"), Str(m, "code") ?? ""));

                entries.Add(new AiLogicEntry(
                    Str(e, "className") ?? "",
                    Str(e, "kind") ?? "Service",
                    Str(e, "file") ?? "",
                    Arr(e, "docTypes"),
                    Str(e, "match") ?? "none",
                    Str(e, "summary"),
                    Arr(e, "restrictAdmin"),
                    restricted,
                    e.TryGetProperty("minPermLevel", out var lvl) && lvl.TryGetInt32(out var n) ? n : 0,
                    methods));
            }
        }
        catch
        {
            entries.Clear(); // A missing or broken vault only disables the tool; it never fails startup.
        }
    }

    /// <summary>
    /// Entries about <paramref name="docType"/> that <paramref name="user"/> may see, ranked by how well they match <paramref name="topic"/>.
    /// </summary>
    public AiLogicLookup Find(
        UserContext user, IMetadataProvider metadata, IPermissionService permissions,
        string docType, string? topic, int maxEntries = 3)
    {
        var tokens = AiKnowledgeIndex.Tokenize(topic ?? "").Distinct(StringComparer.Ordinal).ToList();
        var candidates = entries.Where(e => e.DocTypes.Contains(docType, StringComparer.OrdinalIgnoreCase)).ToList();

        var allowed = new List<(AiLogicEntry Entry, double Score)>();
        var hidden = 0;
        foreach (var entry in candidates)
        {
            if (!MayView(entry, user, metadata, permissions)) { hidden++; continue; }
            allowed.Add((entry, Score(entry, tokens)));
        }

        var ranked = allowed
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Entry.ClassName, StringComparer.Ordinal)
            .Take(Math.Clamp(maxEntries, 1, 5))
            .Select(x => x.Entry)
            .ToList();
        return new AiLogicLookup(ranked, hidden);
    }

    /// <summary>Whether <paramref name="user"/> may see <paramref name="entry"/>: DocType read, restrictAdmin, and field-level permLevel.</summary>
    public static bool MayView(AiLogicEntry entry, UserContext user, IMetadataProvider metadata, IPermissionService permissions)
    {
        // DocTypes not determined at build time → administrators only.
        if (entry.DocTypes.Count == 0 || entry.Match == "none")
            return user.IsAdmin;

        var known = 0;
        var readable = 0;
        foreach (var name in entry.DocTypes)
        {
            if (!metadata.Current.TryGet(name, out var meta)) continue;
            known++;
            if (permissions.Can(user, meta, DocActions.Read)) readable++;
        }
        if (known == 0) return false;
        if (entry.Match == "all" ? readable != known : readable == 0) return false;

        // Every restrictAdmin DocType involved needs an explicit permitted role: Can() already refuses plain administrators for them.
        foreach (var name in entry.RestrictAdmin)
            if (metadata.Current.TryGet(name, out var meta) && !permissions.Can(user, meta, DocActions.Read))
                return false;

        // Code that touches permLevel > 0 fields (salary, bank, ...) is only visible to callers who can read those fields.
        foreach (var (dt, fields) in entry.RestrictedFields)
        {
            if (!metadata.Current.TryGet(dt, out var meta)) continue;
            foreach (var f in fields)
                if (meta.ByName.TryGetValue(f, out var field) && !permissions.CanReadField(user, meta, field))
                    return false;
        }
        return true;
    }

    private static double Score(AiLogicEntry entry, IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 0) return 0;
        double score = 0;
        var name = entry.ClassName.ToLowerInvariant();
        var summary = (entry.Summary ?? "").ToLowerInvariant();
        foreach (var t in tokens)
        {
            if (name.Contains(t, StringComparison.Ordinal)) score += 6;
            if (summary.Contains(t, StringComparison.Ordinal)) score += 3;
            foreach (var m in entry.Methods)
            {
                if (m.Name.Contains(t, StringComparison.OrdinalIgnoreCase)) score += 4;
                if (m.Summary is not null && m.Summary.Contains(t, StringComparison.OrdinalIgnoreCase)) score += 2;
                if (m.Code.Contains(t, StringComparison.OrdinalIgnoreCase)) score += 1;
            }
        }
        return score;
    }

    private static string? Resolve(string baseDir)
    {
        var bundled = Path.Combine(baseDir, "KnowledgeBase", "rules", "logic-vault.json");
        if (File.Exists(bundled)) return bundled;
        var current = new DirectoryInfo(baseDir);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "docs", "rules", "logic-vault.json");
            if (File.Exists(candidate)) return candidate;
            current = current.Parent;
        }
        return null;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static IReadOnlyList<string> Arr(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : [];
}
