using Framework.Metadata;
using Framework.Security;

namespace Framework.Web.AI;

/// <summary>A DocType related to another one through a Link field (outbound prerequisite or inbound reference).</summary>
public sealed record AiDocTypeRelation(string DocType, string Title, string Field, string Label, string? ViaTable = null);

/// <summary>A child table of a DocType (rows entered inside the parent form or an import sheet).</summary>
public sealed record AiChildTable(string Field, string Label, string ChildDocType);

/// <summary>One DocType as seen by a specific caller: purpose, lifecycle, relationship graph, and the caller's own capabilities.</summary>
public sealed record AiDocTypeCard(
    string Name,
    string Title,
    string? Module,
    string? Description,
    string Lifecycle,
    string Url,
    IReadOnlyList<AiDocTypeRelation> Prerequisites,
    IReadOnlyList<AiChildTable> ChildTables,
    IReadOnlyList<AiDocTypeRelation> ReferencedBy,
    IReadOnlyList<string> AllowedActions,
    string RowAccess,
    double Score);

/// <summary>
/// Tier 1 of the role-scoped knowledge model (plan §6 Step 2.0a): a live, semantic catalog of every DocType, built from
/// <see cref="MetadataRegistry.Current"/> so tenant customizations are included, and filtered per caller on every query.
/// <para>
/// The graph is cached per <see cref="MetadataSnapshot"/> instance (a metadata change produces a new snapshot and rebuilds it);
/// the per-user part (readable DocTypes, allowed actions, row scope) is always evaluated fresh with <see cref="IPermissionService"/>.
/// DocTypes the caller cannot Read are never returned and never appear in relationship lists, so a restricted schema is not leaked.
/// </para>
/// Framework code stays app-agnostic: no DocType name is hardcoded here.
/// </summary>
public sealed class AiDocTypeCatalog(MetadataRegistry registry, IPermissionService permissions, AiKnowledgeIndex? knowledge = null)
{
    private static readonly string[] Actions =
    [
        DocActions.Read, DocActions.Create, DocActions.Write, DocActions.Submit, DocActions.Cancel,
        DocActions.Amend, DocActions.Delete, DocActions.Report, DocActions.Export,
    ];

    private sealed record Node(
        CompiledDocType Meta,
        string Lifecycle,
        IReadOnlyList<(string Field, string Label, string Target)> Outbound,
        IReadOnlyList<AiChildTable> Children,
        string SearchText);

    private sealed record Graph(
        MetadataSnapshot Snapshot,
        Dictionary<string, Node> Nodes,
        Dictionary<string, List<AiDocTypeRelation>> Inbound);

    private Graph? cached;
    private readonly object gate = new();

    /// <summary>Number of DocTypes (including child tables) in the current metadata snapshot.</summary>
    public int Count => Build().Nodes.Count;

    /// <summary>
    /// Finds readable DocTypes by business intent. <paramref name="query"/> may be Indonesian or English (glossary terms are expanded);
    /// <paramref name="module"/> narrows to one module. Without a query the readable DocTypes are listed alphabetically.
    /// </summary>
    public IReadOnlyList<AiDocTypeCard> Discover(UserContext user, string? query, string? module = null, int maxResults = 8)
    {
        var graph = Build();
        var limit = Math.Clamp(maxResults, 1, 20);
        var q = query?.Trim() ?? "";
        var expanded = knowledge is null ? q : knowledge.ExpandQuery(q);
        var tokens = AiKnowledgeIndex.Tokenize(expanded).Distinct(StringComparer.Ordinal).ToList();
        var lowerQuery = q.ToLowerInvariant();

        var scored = new List<(Node Node, double Score)>();
        foreach (var node in graph.Nodes.Values)
        {
            var meta = node.Meta;
            if (meta.Def.IsChild) continue;
            if (!string.IsNullOrWhiteSpace(module) &&
                !string.Equals(meta.Def.Module, module.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (!permissions.Can(user, meta, DocActions.Read)) continue; // unreadable DocTypes are invisible

            double score = 0;
            if (tokens.Count > 0)
            {
                var name = meta.Name.ToLowerInvariant();
                var title = meta.Title.ToLowerInvariant();
                if (lowerQuery.Length >= 2 && (name == lowerQuery || title == lowerQuery)) score += 40;
                else if (lowerQuery.Length >= 3 && (name.Contains(lowerQuery, StringComparison.Ordinal) || title.Contains(lowerQuery, StringComparison.Ordinal))) score += 15;

                var nameTokens = AiKnowledgeIndex.Tokenize(meta.Name + " " + meta.Title).ToHashSet(StringComparer.Ordinal);
                foreach (var t in tokens)
                {
                    if (nameTokens.Contains(t)) score += 6;
                    if (!string.IsNullOrEmpty(meta.Def.Module) && meta.Def.Module.Contains(t, StringComparison.OrdinalIgnoreCase)) score += 2;
                    if (node.SearchText.Contains(t, StringComparison.Ordinal)) score += 1.5;
                }
                if (score <= 0) continue;
            }
            scored.Add((node, score));
        }

        return scored
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Node.Meta.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(limit)
            .Select(x => ToCard(user, graph, x.Node, x.Score))
            .ToList();
    }

    /// <summary>Card for one DocType, or null when it does not exist or <paramref name="user"/> cannot read it.</summary>
    public AiDocTypeCard? Describe(UserContext user, string nameOrTitle)
    {
        var graph = Build();
        var q = nameOrTitle.Trim();
        var node = graph.Nodes.GetValueOrDefault(q) ??
                   graph.Nodes.Values.FirstOrDefault(n =>
                       string.Equals(n.Meta.Name, q, StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(n.Meta.Title, q, StringComparison.OrdinalIgnoreCase));
        if (node is null || node.Meta.Def.IsChild || !permissions.Can(user, node.Meta, DocActions.Read)) return null;
        return ToCard(user, graph, node, 0);
    }

    public IReadOnlyList<string> Modules(UserContext user) =>
        Build().Nodes.Values
            .Where(n => !n.Meta.Def.IsChild && !string.IsNullOrWhiteSpace(n.Meta.Def.Module) && permissions.Can(user, n.Meta, DocActions.Read))
            .Select(n => n.Meta.Def.Module!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(m => m, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private AiDocTypeCard ToCard(UserContext user, Graph graph, Node node, double score)
    {
        var meta = node.Meta;
        bool Visible(string docType) =>
            graph.Nodes.TryGetValue(docType, out var n) && !n.Meta.Def.IsChild && permissions.Can(user, n.Meta, DocActions.Read);

        var prerequisites = node.Outbound
            .Where(o => Visible(o.Target))
            .Select(o => new AiDocTypeRelation(o.Target, graph.Nodes[o.Target].Meta.Title, o.Field, o.Label))
            .ToList();

        var referencedBy = graph.Inbound.GetValueOrDefault(meta.Name)?
            .Where(r => Visible(r.DocType))
            .Take(25)
            .ToList() ?? [];

        // A child table is only shown when its own DocType is a known child of this one; its internals are not exposed.
        var children = node.Children.ToList();

        return new AiDocTypeCard(
            meta.Name,
            meta.Title,
            meta.Def.Module,
            meta.Def.Description,
            node.Lifecycle,
            $"/app/{meta.Name}",
            prerequisites,
            children,
            referencedBy,
            Actions.Where(a => permissions.Can(user, meta, a)).ToList(),
            DescribeScope(permissions.ScopeFor(user, meta, DocActions.Read)),
            Math.Round(score, 2));
    }

    private static string DescribeScope(RowScope scope) => scope switch
    {
        RowScope.AllRows => "All records in the tenant.",
        RowScope.NoRows => "No records (read access is limited to documents shared with you).",
        RowScope.AnyOf any when any.Conditions.Count > 0 =>
            "Only records where " + string.Join(" or ", any.Conditions.Select(c => $"{c.Field} matches your {c.Value}")) +
            (any.SharedNames.Count > 0 ? ", plus documents shared with you." : "."),
        RowScope.AnyOf => "Only documents shared with you.",
        _ => "Restricted to a subset of records.",
    };

    private Graph Build()
    {
        var snapshot = registry.Current;
        lock (gate)
        {
            if (cached is not null && ReferenceEquals(cached.Snapshot, snapshot)) return cached;

            var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
            foreach (var meta in snapshot.DocTypes.Values)
            {
                var outbound = new List<(string, string, string)>();
                var children = new List<AiChildTable>();
                var text = new System.Text.StringBuilder();
                text.Append(' ').Append((meta.Def.Description ?? "").ToLowerInvariant());
                foreach (var f in meta.Fields)
                {
                    if (f.IsLayout) continue;
                    if (f.Def.Type == "Table" && !string.IsNullOrEmpty(f.Def.ChildDocType))
                        children.Add(new AiChildTable(f.Name, f.Label, f.Def.ChildDocType));
                    else if (!string.IsNullOrEmpty(f.Def.LinkTo) && f.Def.Type == "Link")
                        outbound.Add((f.Name, f.Label, f.Def.LinkTo));
                    // Field labels help intent search ("resign", "uang muka") but are never returned verbatim to callers who cannot read the field.
                    if (f.Def.PermLevel == 0) text.Append(' ').Append(f.Label.ToLowerInvariant());
                }

                var lifecycle = meta.Def.IsSingle ? "SingleSettings"
                    : meta.Workflow is not null ? "WorkflowTransaction"
                    : meta.Def.Document.AllowSubmit ? "SubmittableTransaction"
                    : "Master";
                nodes[meta.Name] = new Node(meta, lifecycle, outbound, children, text.ToString());
            }

            // Inbound references: for a link inside a child table, report the parent DocType that owns that table.
            var parentOf = new Dictionary<string, List<(string Parent, string TableField)>>(StringComparer.Ordinal);
            foreach (var n in nodes.Values)
                foreach (var c in n.Children)
                    (parentOf.TryGetValue(c.ChildDocType, out var l) ? l : parentOf[c.ChildDocType] = []).Add((n.Meta.Name, c.Field));

            var inbound = new Dictionary<string, List<AiDocTypeRelation>>(StringComparer.Ordinal);
            foreach (var n in nodes.Values)
            {
                foreach (var (field, label, target) in n.Outbound)
                {
                    if (!inbound.TryGetValue(target, out var list)) inbound[target] = list = [];
                    if (n.Meta.Def.IsChild && parentOf.TryGetValue(n.Meta.Name, out var parents))
                    {
                        foreach (var (parent, tableField) in parents)
                            if (nodes.TryGetValue(parent, out var pn))
                                list.Add(new AiDocTypeRelation(parent, pn.Meta.Title, field, label, tableField));
                    }
                    else if (!n.Meta.Def.IsChild)
                    {
                        list.Add(new AiDocTypeRelation(n.Meta.Name, n.Meta.Title, field, label));
                    }
                }
            }

            return cached = new Graph(snapshot, nodes, inbound);
        }
    }
}
