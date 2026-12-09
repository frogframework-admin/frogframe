using System.Text.Json;
using Framework.Metadata;
using Framework.Security;

namespace Framework.Web.AI;

/// <summary>
/// Access policy of one knowledge chunk (guide, generated rule, or compiled-code summary).
/// Policies are produced at build time by <c>tools/generate_ai_knowledge.py</c> (<c>rules/knowledge-manifest.json</c>);
/// anything the manifest does not know falls back to conservative defaults in <see cref="AiKnowledgeManifest"/>.
/// </summary>
/// <param name="Policy">One of <see cref="PublicAuthenticated"/>, <see cref="DocTypeAny"/>, <see cref="RolesAny"/>, <see cref="Excluded"/>.</param>
/// <param name="DocTypes">DocTypes the caller must be able to Read (see <paramref name="RequireAll"/>).</param>
/// <param name="Roles">Roles of which the caller must hold at least one (policy <see cref="RolesAny"/>).</param>
/// <param name="RequireAll">When true the caller needs Read on every known DocType in <paramref name="DocTypes"/>, not just one.</param>
public sealed record AiKnowledgeAcl(
    string Policy,
    IReadOnlyList<string> DocTypes,
    IReadOnlyList<string> Roles,
    bool RequireAll = false)
{
    public const string PublicAuthenticated = "public_authenticated";
    public const string DocTypeAny = "doctype_any";
    public const string RolesAny = "roles_any";
    public const string Excluded = "excluded";

    public static AiKnowledgeAcl Public { get; } = new(PublicAuthenticated, [], []);
    public static AiKnowledgeAcl Blocked { get; } = new(Excluded, [], []);

    public static AiKnowledgeAcl AdminOnly(IReadOnlyList<string> roles) => new(RolesAny, [], roles);

    public static AiKnowledgeAcl ForDocTypes(IEnumerable<string> docTypes, bool requireAll = false) =>
        new(DocTypeAny, docTypes.ToList(), [], requireAll);
}

/// <summary>
/// Evaluates an <see cref="AiKnowledgeAcl"/> for a caller. Fails closed: a missing ACL, an unknown policy,
/// or an empty DocType/role list denies access. DocType checks go through <see cref="IPermissionService"/>,
/// so <c>restrictAdmin</c> DocTypes (for example Payslip) stay hidden from plain administrators.
/// </summary>
public static class AiKnowledgeAccess
{
    public static bool Allows(AiKnowledgeAcl? acl, UserContext user, IMetadataProvider metadata, IPermissionService permissions)
    {
        if (acl is null) return false;
        switch (acl.Policy)
        {
            case AiKnowledgeAcl.PublicAuthenticated:
                return true;

            case AiKnowledgeAcl.RolesAny:
                return acl.Roles.Count > 0 && acl.Roles.Any(user.Roles.Contains);

            case AiKnowledgeAcl.DocTypeAny:
            {
                var known = 0;
                var readable = 0;
                foreach (var name in acl.DocTypes)
                {
                    if (!metadata.Current.TryGet(name, out var meta)) continue;
                    known++;
                    if (permissions.Can(user, meta, DocActions.Read)) readable++;
                }
                if (known == 0) return false;
                return acl.RequireAll ? readable == known : readable > 0;
            }

            default:
                return false;
        }
    }
}

/// <summary>
/// Build-time knowledge manifest (<c>KnowledgeBase/rules/knowledge-manifest.json</c>, or <c>docs/rules/</c> when running from source)
/// plus conservative fallbacks, mapping every knowledge source to an <see cref="AiKnowledgeAcl"/>.
/// A missing or unreadable manifest never opens access: the fallbacks apply instead.
/// </summary>
public sealed class AiKnowledgeManifest
{
    private static readonly string[] DefaultAdminRoles = [UserContext.SystemManager, UserContext.Administrator];

    /// <summary>Operational/security guides used when the manifest does not list a file.</summary>
    private static readonly HashSet<string> DefaultAdminDocs = new(StringComparer.OrdinalIgnoreCase)
    {
        "database-roles.md", "secrets.md", "backup-disaster-recovery.md", "production-readiness.md", "two-factor-and-sso.md",
        "security-baseline.md", "production-deployment.md", "deployment-checks.md", "multi-node.md", "database-migrations.md",
        "release.md", "observability.md", "observability-alerting.md", "operational-troubleshooting.md", "rate-limiting.md",
        "service-level-objectives.md", "tenants.md",
    };

    private static readonly string[] DefaultExcludedTypes = ["SecretProtector", "PasswordHasher", "WebhookSsrfValidator", "AppRoleProvisioner"];
    private static readonly string[] DefaultExcludedNamespaceParts = [".Security", ".Auth", ".Crypto"];

    private readonly Dictionary<string, AiKnowledgeAcl> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AiKnowledgeAcl> classes = new(StringComparer.Ordinal);
    private IReadOnlyList<string> adminRoles = DefaultAdminRoles;
    private HashSet<string> excludedTypes = new(DefaultExcludedTypes, StringComparer.Ordinal);
    private string[] excludedNamespaceParts = DefaultExcludedNamespaceParts;

    /// <summary>True when <c>knowledge-manifest.json</c> was found and parsed.</summary>
    public bool Loaded { get; private set; }

    public int FileCount => files.Count;
    public int ClassCount => classes.Count;

    /// <summary>Loads the manifest from <c>{knowledgeRoot}/rules/knowledge-manifest.json</c>. Returns a fallback-only instance on any problem.</summary>
    public static AiKnowledgeManifest Load(string? knowledgeRoot)
    {
        var manifest = new AiKnowledgeManifest();
        if (string.IsNullOrEmpty(knowledgeRoot)) return manifest;
        try
        {
            var path = Path.Combine(knowledgeRoot, "rules", "knowledge-manifest.json");
            if (!File.Exists(path)) return manifest;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;

            if (root.TryGetProperty("adminRoles", out var roles) && roles.ValueKind == JsonValueKind.Array)
            {
                var list = Strings(roles);
                if (list.Count > 0) manifest.adminRoles = list;
            }
            if (root.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Object)
                foreach (var f in files.EnumerateObject())
                    manifest.files[f.Name] = ParseAcl(f.Value, manifest.adminRoles, requireAll: false);

            if (root.TryGetProperty("classes", out var classes) && classes.ValueKind == JsonValueKind.Object)
                foreach (var c in classes.EnumerateObject())
                {
                    var dts = c.Value.TryGetProperty("docTypes", out var d) ? Strings(d) : [];
                    var all = c.Value.TryGetProperty("match", out var m) && m.GetString() == "all";
                    // No DocType could be determined: only administrators may see it.
                    manifest.classes[c.Name] = dts.Count == 0
                        ? AiKnowledgeAcl.AdminOnly(manifest.adminRoles)
                        : AiKnowledgeAcl.ForDocTypes(dts, all);
                }

            if (root.TryGetProperty("xml", out var xml) && xml.ValueKind == JsonValueKind.Object)
            {
                if (xml.TryGetProperty("excludedTypes", out var et))
                    manifest.excludedTypes = new HashSet<string>(Strings(et), StringComparer.Ordinal);
                if (xml.TryGetProperty("excludedNamespaceParts", out var en))
                    manifest.excludedNamespaceParts = Strings(en).ToArray();
            }
            manifest.Loaded = true;
        }
        catch
        {
            // A broken manifest must never prevent startup or widen access: the conservative defaults stay in effect.
            return new AiKnowledgeManifest();
        }
        return manifest;
    }

    /// <summary>ACL of a bundled Markdown file given its path relative to the KnowledgeBase root (for example <c>rules/Payslip.md</c>).</summary>
    public AiKnowledgeAcl ForMarkdown(string relativePath)
    {
        var rel = relativePath.Replace('\\', '/');
        if (files.TryGetValue(rel, out var acl)) return acl;

        var name = Path.GetFileName(rel);
        if (rel.StartsWith("rules/", StringComparison.OrdinalIgnoreCase))
        {
            // Unknown shared rule file: administrators only. Unknown per-DocType file: needs Read on that DocType.
            if (name.StartsWith("_shared-", StringComparison.OrdinalIgnoreCase))
                return AiKnowledgeAcl.AdminOnly(adminRoles);
            return AiKnowledgeAcl.ForDocTypes([Path.GetFileNameWithoutExtension(name)]);
        }
        return DefaultAdminDocs.Contains(name) ? AiKnowledgeAcl.AdminOnly(adminRoles) : AiKnowledgeAcl.Public;
    }

    /// <summary>ACL of a compiled-code XML summary chunk (<paramref name="source"/> is the XML file, for example <c>Apps.Erp.xml</c>).</summary>
    public AiKnowledgeAcl ForCodeSummary(string source, string fullTypeName)
    {
        var shortName = fullTypeName.Contains('.') ? fullTypeName[(fullTypeName.LastIndexOf('.') + 1)..] : fullTypeName;
        var tick = shortName.IndexOf('`');
        if (tick >= 0) shortName = shortName[..tick];

        if (source.StartsWith("Framework.", StringComparison.OrdinalIgnoreCase))
        {
            if (excludedTypes.Contains(shortName) ||
                excludedNamespaceParts.Any(p => fullTypeName.Contains(p, StringComparison.OrdinalIgnoreCase)))
                return AiKnowledgeAcl.Blocked;
            return AiKnowledgeAcl.AdminOnly(adminRoles);
        }

        // Application code: governed by the DocTypes the class serves; anything unmapped is administrator-only.
        return classes.TryGetValue(shortName, out var acl) ? acl : AiKnowledgeAcl.AdminOnly(adminRoles);
    }

    private static AiKnowledgeAcl ParseAcl(JsonElement e, IReadOnlyList<string> adminRoles, bool requireAll)
    {
        var policy = e.TryGetProperty("policy", out var p) ? p.GetString() : null;
        return policy switch
        {
            AiKnowledgeAcl.PublicAuthenticated => AiKnowledgeAcl.Public,
            AiKnowledgeAcl.DocTypeAny => e.TryGetProperty("docTypes", out var d) && Strings(d) is { Count: > 0 } dts
                ? AiKnowledgeAcl.ForDocTypes(dts, requireAll)
                : AiKnowledgeAcl.AdminOnly(adminRoles),
            AiKnowledgeAcl.RolesAny => e.TryGetProperty("roles", out var r) && Strings(r) is { Count: > 0 } roles
                ? AiKnowledgeAcl.AdminOnly(roles)
                : AiKnowledgeAcl.AdminOnly(adminRoles),
            _ => AiKnowledgeAcl.Blocked,
        };
    }

    private static List<string> Strings(JsonElement array) =>
        array.ValueKind != JsonValueKind.Array
            ? []
            : array.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
}
