using System.Globalization;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Processes;

/// <summary>A published process as the hub lists it.</summary>
public sealed record HubProcess(
    string Name, string Code, string Title, string? Level, string? Category, string? Owner, string? OwnerName,
    string? Description, long Revision, string? PublishedOn, string? ParentName, string? ParentCode, string? DictionaryRefs)
{
    /// <summary>Hub URL of the current published revision (by process code, so links survive new revisions).</summary>
    public string Url => ProcessHubService.ProcessUrl(Code);
}

public sealed record HubNode(HubProcess Process, IReadOnlyList<HubNode> Children);

/// <summary>A published process opened in the hub: the document, its diagram, and how it sits in the hierarchy.</summary>
public sealed record HubProcessView(
    Document Doc, HubProcess Process, ProcessDef Model, ProcessConventions Conventions,
    HubProcess? Parent, IReadOnlyList<HubProcess> Children, IReadOnlyDictionary<string, HubProcess> Linked);

/// <summary>
/// Process hub (read-only portal of published process models for every employee): list and search, hierarchy, one
/// process by code with its parent, children and linked sub-processes, and the glossary (process dictionary).
/// Reads through <see cref="DocumentService"/> with the reader's permissions.
/// </summary>
public sealed class ProcessHubService(DocumentService docs, ProcessConventionsService conventions)
{
    public const string DocType = "ProcessModel";
    public const string Published = ProcessModelHook.StatePublished;
    public const int MaxProcesses = 1000;

    public static string ProcessUrl(string code) => $"/processes/{Uri.EscapeDataString(code)}";

    /// <summary>Published process models, sorted by code. <paramref name="search"/> also matches step names, lanes and systems.</summary>
    public async Task<IReadOnlyList<HubProcess>> ListPublishedAsync(UserContext user, string? search = null, CancellationToken ct = default)
    {
        var rows = await ListAsync(user, [new FilterClause(StandardFields.WorkflowState, "=", Published)], search, ct);
        var codes = rows.ToDictionary(r => r.Name, r => r.Code, StringComparer.Ordinal);
        // Parents linked to an older (retired) revision: resolve their process code once.
        foreach (var parent in rows.Select(r => r.ParentName).OfType<string>().Distinct().Where(p => !codes.ContainsKey(p)).ToList())
        {
            try { codes[parent] = (await docs.GetAsync(user, DocType, parent, ct)).Data.GetValueOrDefault("process_code") as string ?? parent; }
            catch (Exception ex) when (ex is DocumentNotFoundException or PermissionDeniedException) { }
        }
        return rows.Select(r => r with { ParentCode = r.ParentName is { } pn && codes.TryGetValue(pn, out var c) ? c : null }).ToList();
    }

    /// <summary>The current published revision of a process code, or null.</summary>
    public async Task<HubProcessView?> GetAsync(UserContext user, string code, CancellationToken ct = default)
    {
        var all = await ListPublishedAsync(user, null, ct);
        var process = all.FirstOrDefault(p => string.Equals(p.Code, code, StringComparison.OrdinalIgnoreCase));
        if (process is null) return null;
        var doc = await docs.GetAsync(user, DocType, process.Name, ct);
        var model = ProcessGraph.Parse(doc.Data.GetValueOrDefault("diagram") as string);
        var rules = await conventions.LoadAsync(user.TenantId, ct);
        var byCode = ByCode(all);
        var linked = ProcessGraph.LinkedProcesses(model).Where(byCode.ContainsKey).ToDictionary(c => c, c => byCode[c], StringComparer.Ordinal);
        return new HubProcessView(doc, process, model, rules,
            process.ParentCode is { } pc ? byCode.GetValueOrDefault(pc) : null,
            all.Where(p => p.ParentCode == process.Code && p.Code != process.Code).ToList(),
            linked);
    }

    /// <summary>Glossary: active dictionary entries grouped by type, each with the published processes that use it.</summary>
    public async Task<IReadOnlyList<(ProcessDictionaryItem Entry, string? Description, IReadOnlyList<HubProcess> UsedIn)>> GlossaryAsync(
        UserContext user, CancellationToken ct = default)
    {
        var published = await ListPublishedAsync(user, null, ct);
        var entries = await docs.ListAsync(user, ProcessConventionsService.DictionaryDocType,
            new ListRequest(Filters: [new FilterClause("is_active", "=", true)], SortField: "entry_name", SortDirection: "asc", PageSize: ProcessConventionsService.MaxDictionaryEntries),
            ct, allowAllReadableFields: true);
        return entries.Items.Select(i =>
        {
            var name = i.GetValueOrDefault(StandardFields.Name) as string ?? "";
            var item = new ProcessDictionaryItem(name, i.GetValueOrDefault("entry_name") as string ?? name,
                i.GetValueOrDefault("entry_type") as string ?? ProcessDictionaryTypes.Role);
            var token = ProcessGraph.ReferenceToken(name);
            IReadOnlyList<HubProcess> used = published.Where(p => p.DictionaryRefs?.Contains(token, StringComparison.Ordinal) == true).ToList();
            return (item, i.GetValueOrDefault("description") as string, used);
        }).ToList();
    }

    /// <summary>
    /// Hierarchy of published processes by parent process (the parent's code, so it survives revisions). Processes
    /// whose parent is not published are roots. Cycles are cut.
    /// </summary>
    public static IReadOnlyList<HubNode> BuildTree(IReadOnlyList<HubProcess> processes)
    {
        var byCode = ByCode(processes);
        var children = processes.Where(p => p.ParentCode is { } pc && pc != p.Code && byCode.ContainsKey(pc))
            .GroupBy(p => p.ParentCode!).ToDictionary(g => g.Key, g => g.OrderBy(p => p.Code, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var placed = new HashSet<string>(StringComparer.Ordinal);
        HubNode Node(HubProcess p, HashSet<string> path)
        {
            placed.Add(p.Code);
            var kids = children.GetValueOrDefault(p.Code) ?? [];
            var next = new HashSet<string>(path, StringComparer.Ordinal) { p.Code };
            return new HubNode(p, kids.Where(k => !next.Contains(k.Code)).Select(k => Node(k, next)).ToList());
        }
        var roots = processes.Where(p => p.ParentCode is not { } pc || pc == p.Code || !byCode.ContainsKey(pc))
            .OrderBy(p => p.Code, StringComparer.Ordinal).Select(p => Node(p, [])).ToList();
        // Processes only reachable through a cycle: show them at the top level.
        roots.AddRange(processes.Where(p => !placed.Contains(p.Code)).OrderBy(p => p.Code, StringComparer.Ordinal)
            .Select(p => new HubNode(p, [])));
        return roots;
    }

    private static Dictionary<string, HubProcess> ByCode(IEnumerable<HubProcess> processes) =>
        processes.GroupBy(p => p.Code, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    private async Task<List<HubProcess>> ListAsync(UserContext user, IReadOnlyList<FilterClause> filters, string? search, CancellationToken ct)
    {
        var res = await docs.ListAsync(user, DocType, new ListRequest(filters, string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            "process_code", "asc", 1, MaxProcesses), ct, allowAllReadableFields: true);
        return res.Items.Select(Row).ToList();
    }

    private static HubProcess Row(Dictionary<string, object?> i)
    {
        string? S(string k) => i.GetValueOrDefault(k) is { } v ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;
        var name = S(StandardFields.Name) ?? "";
        return new HubProcess(name, S("process_code") ?? name, S("process_name") ?? name, S("process_level"), S("category"),
            S("process_owner"), S("process_owner_name"), S("description"),
            i.GetValueOrDefault("revision") is { } r ? Convert.ToInt64(r, CultureInfo.InvariantCulture) : 1,
            S("published_on"), S("parent_process"), null, S("dictionary_refs"));
    }
}
