using Framework.Documents;
using Framework.Metadata;
using Framework.Mining;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Processes;

/// <summary>What to mine: the documents of one DocType created in a period, optionally compared with a process model.</summary>
/// <param name="DocType">The DocType whose documents are the cases.</param>
/// <param name="From">Cases that started (first event) on or after. Null = all.</param>
/// <param name="To">Cases that started before. Null = up to now.</param>
/// <param name="StatusField">Optional Select field whose changes are activities too.</param>
/// <param name="ModelCode">Process code of a published process model to check conformance against.</param>
public sealed record MiningRequest(string DocType, DateTimeOffset? From = null, DateTimeOffset? To = null, string? StatusField = null, string? ModelCode = null);

/// <summary>Outcome of a mining run.</summary>
public sealed record MiningRun(
    MiningRequest Request, CompiledDocType Meta, MiningResult Result, IReadOnlyList<string> EndActivities,
    bool Truncated, HubProcessView? Model, ConformanceResult? Conformance, string? Note);

/// <summary>
/// Process mining for FrogFrame documents: the cases are the documents of a DocType that the user can read (row
/// permissions apply), the events come from their audit trail (<see cref="AuditEventLog"/>), and the result can be
/// compared with a published process model whose steps name an activity.
/// </summary>
public sealed class ProcessMiningService(DocumentService docs, IDocumentStore store, IMetadataProvider metadata,
    IPermissionService perms, ProcessHubService hub)
{
    public const int MaxCases = 5000;
    public const int MaxEvents = 200_000;
    private const int PageSize = 1000;

    /// <summary>Process mining is for process owners and modelers, and system managers.</summary>
    public static bool MayMine(UserContext user) =>
        user.Roles.Contains(ErpRoles.BpmProcessOwner) || user.Roles.Contains(ErpRoles.BpmProcessModeler) || user.Roles.Contains(UserContext.SystemManager);

    /// <summary>DocTypes the user may mine: documents with an audit trail and report permission.</summary>
    public IReadOnlyList<CompiledDocType> MinableDocTypes(UserContext user) => !MayMine(user) ? [] :
        metadata.Current.DocTypes.Values
            .Where(d => !d.Def.IsChild && !d.Def.IsSingle && d.Def.Document.TrackChanges && perms.Can(user, d, DocActions.Report))
            .OrderBy(d => d.Title, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Activities a DocType can produce, for the designer's "activity" choice and the mining filters.</summary>
    public IReadOnlyList<string> PossibleActivities(string docType, string? statusField = null) =>
        metadata.Current.TryGet(docType, out var m) ? AuditEventLog.PossibleActivities(m.Def, m.Workflow?.Def, statusField) : [];

    /// <summary>Select fields of a DocType that can serve as a status field.</summary>
    public IReadOnlyList<CompiledField> StatusFields(string docType) =>
        metadata.Current.TryGet(docType, out var m) ? m.Fields.Where(f => f.Def.Type == "Select" && f.Def.Options is { Count: > 0 }).ToList() : [];

    public async Task<MiningRun> AnalyzeAsync(UserContext user, MiningRequest request, CancellationToken ct = default)
    {
        if (!MayMine(user)) throw new PermissionDeniedException("Process mining is for process owners, process modelers and system managers.");
        if (!metadata.Current.TryGet(request.DocType, out var meta) || meta.Def.IsChild || meta.Def.IsSingle)
            throw new InvalidPayloadException($"'{request.DocType}' cannot be mined.", ["docType"]);
        if (!perms.Can(user, meta, DocActions.Report))
            throw new PermissionDeniedException($"You may not report on {meta.Title}.");
        if (request.StatusField is { Length: > 0 } sf && StatusFields(request.DocType).All(f => f.Name != sf))
            throw new InvalidPayloadException($"'{sf}' is not a Select field of {meta.Title}.", ["statusField"]);

        // Cases: the documents the user can read (row permissions), most recently changed first.
        var names = new List<string>();
        var truncated = false;
        for (var page = 1; ; page++)
        {
            var res = await docs.ListAsync(user, meta.Name, new ListRequest(null, null, StandardFields.Modified, "desc", page, PageSize), ct);
            names.AddRange(res.Items.Select(i => i.GetValueOrDefault(StandardFields.Name) as string).OfType<string>());
            if (res.Items.Count < PageSize) break;
            if (names.Count >= MaxCases) { truncated = true; break; }
        }
        if (names.Count > MaxCases) { names = names.Take(MaxCases).ToList(); truncated = true; }

        IReadOnlyList<AuditEntry> audit;
        if (store is IAuditLogReader reader)
            audit = await reader.ReadAuditAsync(user.TenantId, meta.Name, names.ToHashSet(StringComparer.Ordinal), null, MaxEvents, ct);
        else
        {
            var all = new List<AuditEntry>();
            foreach (var n in names) all.AddRange(await store.GetAuditAsync(user.TenantId, meta.Name, n, ct));
            audit = all;
        }
        if (audit.Count >= MaxEvents) truncated = true;

        // The period applies to when a case started (its first event), so every case keeps its whole history.
        var events = AuditEventLog.FromAudit(audit, new EventLogOptions(StatusField: request.StatusField)).ToList();
        var starts = events.GroupBy(e => e.CaseId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Min(e => e.At), StringComparer.Ordinal);
        events = events.Where(e => starts[e.CaseId] is var st && (request.From is null || st >= request.From) && (request.To is null || st < request.To)).ToList();
        var ends = EndActivities(meta, request.StatusField);
        var result = ProcessMining.Analyze(events, ends);

        HubProcessView? model = null;
        ConformanceResult? conformance = null;
        string? note = null;
        if (request.ModelCode is { Length: > 0 } code)
        {
            model = await hub.GetAsync(user, code, ct);
            if (model is null) note = $"Process '{code}' is not published; conformance was not checked.";
            else if (ProcessMining.MappedSteps(model.Model, meta.Name).Count == 0)
                note = $"No step of process '{code}' names an activity of {meta.Title}. In the designer, set the step's FrogFrame document and activity.";
            else conformance = ProcessMining.Conformance(result, model.Model, meta.Name);
        }
        if (result.CaseCount == 0 && note is null)
            note = names.Count == 0 ? $"You can read no {meta.Title} documents." : "No case started in this period, or the documents have no recorded activity.";
        return new MiningRun(request, meta, result, ends, truncated, model, conformance, note);
    }

    /// <summary>
    /// Activities that close a case: workflow states that lock or cancel the document (document status 1 or 2), or
    /// Submitted / Cancelled without a workflow. Empty = every case counts as completed.
    /// </summary>
    public static IReadOnlyList<string> EndActivities(CompiledDocType meta, string? statusField = null)
    {
        if (meta.Workflow is { } wf) return wf.Def.States.Where(s => s.DocStatus > 0).Select(s => s.Name).ToList();
        var list = new List<string>();
        if (meta.Def.Document.AllowSubmit) list.Add(AuditEventLog.Submitted);
        if (meta.Def.Document.AllowCancel) list.Add(AuditEventLog.Cancelled);
        return list;
    }
}
