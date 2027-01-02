using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Framework.Expressions;
using Framework.Files;
using Framework.Hooks;
using Framework.Imports;
using Framework.Jobs;
using Framework.Metadata;
using Framework.Observability;
using Framework.Persistence;
using Framework.Reports;
using Framework.Security;
using Framework.Validation;

namespace Framework.Documents;

public sealed record ActionView(string Action, string ToState, bool RequireComment, string Tone);

public sealed record BulkActionFailure(string Name, string Error);

public sealed record BulkActionResult(IReadOnlyList<string> Succeeded, IReadOnlyList<BulkActionFailure> Failed);

public sealed record ListRequest(
    IReadOnlyList<FilterClause>? Filters = null,
    string? Search = null,
    string? SortField = null,
    string? SortDirection = null,
    int Page = 1,
    int PageSize = 0);

public sealed record ListResponse(IReadOnlyList<Dictionary<string, object?>> Items, int Total, int Page, int PageSize, IReadOnlyList<string> Columns, bool TotalCapped = false);

/// <summary>Result of <see cref="DocumentService.ValidateUpdateAsync"/>: the merged document (redacted for the caller), the field changes, and non-fatal warnings.</summary>
public sealed record UpdateValidation(Document Merged, IReadOnlyList<FieldChange> Changes, IReadOnlyList<string> Messages);

public sealed record LinkOption(string Name, string? Title, string? Subtitle = null);

/// <summary>An approver person or role expected to act on the document's active workflow state.</summary>
public sealed record PendingApproverTarget(string DisplayName, string? Detail, string Kind);

/// <summary>One milestone in a document's workflow progression bar.</summary>
public sealed record WorkflowStepView(string State, string Tone, bool IsCurrent, bool IsCompleted, bool IsNegative, int DocStatus);

/// <summary>Resolved workflow progress and pending approver information for a document.</summary>
public sealed record PendingApprovalInfo(
    bool HasWorkflow,
    bool IsFinalized,
    string? CurrentState,
    IReadOnlyList<PendingApproverTarget> WaitingOn,
    IReadOnlyList<WorkflowStepView> Steps);

public sealed class WorkflowEngine(DocumentEvaluator evaluator)
{
    public static string? CurrentState(CompiledDocType meta, Document doc) =>
        doc.WorkflowState ?? (meta.Workflow is not null && doc.DocStatus == DocStatus.Draft ? meta.Workflow.Def.InitialState : null);

    public IReadOnlyList<CompiledTransition> Available(CompiledDocType meta, Document doc, UserContext user)
    {
        if (meta.Workflow is null) return [];
        // Draft documents created before a workflow was configured have no state yet, so they are treated as being in the initial state.
        var state = CurrentState(meta, doc);
        if (state is null) return [];
        var scope = DocumentService.ScopeData(doc);
        return meta.Workflow.Transitions
            .Where(t => t.Def.From == state)
            .Where(t => t.Def.AllowedRoles.Any(user.HasRole))
            .Where(t => evaluator.Bool(t.Condition, true, scope, user))
            .ToList();
    }
}

/// <summary>
/// Application service — the single path for reading and changing documents (both the UI and API use this service).
/// Save order (RFC §6): active metadata → authorize → load and check concurrency → normalize → permitted fields →
/// hooks → fetch/compute → validate → persist + audit + outbox in one commit.
/// </summary>
public sealed class DocumentService(
    IMetadataProvider metadata,
    IDocumentStore store,
    IPermissionService permissions,
    DocumentEvaluator evaluator,
    ValidationEngine validation,
    WorkflowEngine workflow,
    IDocumentHandlerRegistry handlers,
    TimeProvider clock,
    IFileStore files,
    HookRunner hooks,
    OutboxWakeSignal? outboxWake = null,
    Framework.Sharing.IDocShareStore? shares = null,
    Framework.Social.IDocSocialStore? social = null,
    IEnumerable<IDocumentRenameGuard>? renameGuards = null,
    IUserAccountRepository? users = null,
    DocumentApprovalService? approvalService = null,
    IEnumerable<ILinkSubtitleProvider>? linkSubtitles = null,
    IPersonDirectory? persons = null)
{
    private readonly DocumentApprovalService _approvalService = approvalService ?? new(metadata, store, evaluator, users, persons);
    private readonly ILinkSubtitleProvider[] _linkSubtitles = linkSubtitles?.ToArray() ?? [];

    private sealed class TenantLookup(IDocumentStore store, string tenantId) : IDocumentLookup
    {
        public Task<Document?> GetAsync(string docType, string name, CancellationToken ct = default) =>
            store.GetAsync(tenantId, docType, name, ct);
    }

    private sealed class HookDocumentReader(DocumentService service, UserContext user) : IDocumentService
    {
        public Task<Document> GetAsync(string docType, string name, CancellationToken ct = default) => service.GetAsync(user, docType, name, ct);
        public Task<object?> GetFieldAsync(string docType, string name, string fieldName, CancellationToken ct = default) => service.GetFieldAsync(user, docType, name, fieldName, ct);
    }

    private sealed class HookLookup(IDocumentService docs) : IDocumentLookup
    {
        public async Task<Document?> GetAsync(string docType, string name, CancellationToken ct = default)
        {
            try { return await docs.GetAsync(docType, name, ct); }
            catch (DocumentNotFoundException) { return null; }
        }
    }

    private MetadataSnapshot Meta => metadata.Current;
    private CompiledDocType Resolve(string docType) => Meta.Get(docType);

    private CompiledDocType TopLevel(string docType)
    {
        if (!Meta.TryGet(docType, out var m) || m.Def.IsChild) throw new DocumentNotFoundException("DocType", docType);
        return m;
    }

    public static Dictionary<string, object?> ScopeData(Document doc)
    {
        var d = new Dictionary<string, object?>(doc.Data);
        foreach (var f in StandardFields.All) if (f is not ("idx" or "tenant_id")) d[f] = doc.Get(f);
        return d;
    }

    // ---------------- Read ----------------

    public async Task<Document> NewAsync(UserContext user, string docType, CancellationToken ct = default)
    {
        var doc = New(user, docType);
        var meta = TopLevel(docType);
        using var hookScope = hooks.EnterDocument(docType, "");
        var hookContext = CreateHookContext(meta, user, doc, null, []);
        await hooks.RunAsync(DocHookStage.OnNew, hookContext, ct);
        return doc;
    }

    public async Task ApplyFieldChangeAsync(UserContext user, string docType, Dictionary<string, object?> data, string fieldName, CancellationToken ct = default, string? docName = null)
    {
        var meta = TopLevel(docType);
        if (!permissions.Can(user, meta, DocActions.Read) && (docName is null || !await HasElevatedWriteAsync(user, meta, docName, ct)))
            permissions.Demand(user, meta, DocActions.Read);
        var doc = new Document
        {
            DocType = docType, Name = "", TenantId = user.TenantId, Owner = user.Id, Version = 0,
            SchemaVersion = meta.Version, WorkflowState = meta.Workflow?.Def.InitialState, Data = data
        };
        using var hookScope = hooks.EnterDocument(docType, "");
        var hookContext = CreateHookContext(meta, user, doc, null, []);
        await hooks.RunAsync(DocHookStage.OnFieldChange, hookContext, ct, changes: [new FieldChange(fieldName, null, null)]);
    }

    public Document New(UserContext user, string docType)
    {
        var meta = TopLevel(docType);
        if (meta.Def.IsSingle)
            permissions.Demand(user, meta, DocActions.Read);
        else
            permissions.Demand(user, meta, DocActions.Create);
        var data = new Dictionary<string, object?>();
        evaluator.ApplyDefaults(meta, data, user);
        evaluator.ApplyCompute(meta, data, user, Resolve);
        return new Document
        {
            DocType = docType, Name = meta.Def.IsSingle ? meta.Name : "", TenantId = user.TenantId, Owner = user.Id, Version = 0,
            SchemaVersion = meta.Version, WorkflowState = meta.Workflow?.Def.InitialState, Data = data
        };
    }

    public async Task<Document> GetAsync(UserContext user, string docType, string name, CancellationToken ct = default)
    {
        using var hookScope = hooks.EnterDocument(docType, name);
        var meta = TopLevel(docType);
        await DemandReadOrElevatedAsync(user, meta, name, ct);
        var doc = await LoadInScopeAsync(user, meta, name, ct);
        return await ComputeOnLoadViewAsync(user, meta, doc, ct);
    }

    private async Task<Document> ComputeOnLoadViewAsync(UserContext user, CompiledDocType meta, Document doc, CancellationToken ct)
    {
        var view = RedactForRead(user, meta, doc);
        var hookContext = CreateHookContext(meta, user, view, null, []);
        RunVisualHooks(meta, "OnLoad", hookContext, null);
        await hooks.RunAsync(DocHookStage.OnLoad, hookContext, ct);
        return RedactForRead(user, meta, view);
    }

    public async Task<object?> GetFieldAsync(UserContext user, string docType, string name, string fieldName, CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        await DemandReadOrElevatedAsync(user, meta, name, ct);
        var doc = await LoadInScopeAsync(user, meta, name, ct);
        if (meta.ByName.TryGetValue(fieldName, out var field))
        {
            if (!permissions.CanReadField(user, meta, field))
                return null;
            if (field.HiddenWhen is not null || field.Def.Type == "Table") doc = WithoutHidden(user, meta, doc);
            return doc.Data.TryGetValue(fieldName, out var v) ? v : null;
        }
        return doc.Get(fieldName);
    }

    /// <summary>
    /// Gets a Single document (one per tenant). If it has never been saved,
    /// returns an initialized instance with defaults from the metadata.
    /// </summary>
    public Task<Document> GetSingleAsync(UserContext user, string docType, CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        if (!meta.Def.IsSingle)
            throw new InvalidOperationException($"DocType '{docType}' is not a Single DocType.");
        return GetAsync(user, docType, meta.Name, ct);
    }

    /// <summary>
    /// Saves or updates a Single document (upserts the tenant's singleton).
    /// </summary>
    public async Task<Document> SetSingleAsync(UserContext user, string docType, IDictionary<string, object?> data, CancellationToken ct = default)
    {
        using var readScope = DocumentReadScope.Begin(); // one read per master document during this save
        var meta = TopLevel(docType);
        if (!meta.Def.IsSingle)
            throw new InvalidOperationException($"DocType '{docType}' is not a Single DocType.");
        var existing = await store.GetAsync(user.TenantId, meta.Name, meta.Name, ct);
        if (existing is null)
            return await InsertAsync(user, docType, data, ct: ct);
        return await UpdateAsync(user, docType, meta.Name, existing.Version, data, ct: ct);
    }

    /// <summary>Loads a document within the user's tenant. Documents outside the user's scope are reported as "not found" to avoid disclosing their existence (anti-IDOR).</summary>
    private async Task<Document> LoadInScopeAsync(UserContext user, CompiledDocType meta, string name, CancellationToken ct)
    {
        var doc = await store.GetAsync(user.TenantId, meta.Name, name, ct);
        if (doc is null)
        {
            if (meta.Def.IsSingle && (string.Equals(name, meta.Name, StringComparison.OrdinalIgnoreCase) || name is "(single)" or "new"))
            {
                var initial = New(user, meta.Name);
                return CloneWithName(initial, meta.Name);
            }
            throw new DocumentNotFoundException(meta.Title, name);
        }
        if (!await InScopeAsync(user, meta, DocActions.Read, doc, ct))
            throw new DocumentNotFoundException(meta.Title, name);
        return doc;
    }

    private Task<bool> HasElevatedWriteAsync(UserContext user, CompiledDocType meta, string name, CancellationToken ct) =>
        Framework.Sharing.RowAccess.HasElevatedWriteAsync(shares, user, meta, name, ct, clock);

    private async Task DemandReadOrElevatedAsync(UserContext user, CompiledDocType meta, string name, CancellationToken ct)
    {
        if (permissions.Can(user, meta, DocActions.Read)) return;
        if (await HasElevatedWriteAsync(user, meta, name, ct)) return;
        permissions.Demand(user, meta, DocActions.Read);
    }

    /// <summary>
    /// Row scope of a query, widened by the documents shared with the user (row sharing). Normal shares only apply
    /// when a role gives the DocType permission for that action; elevated write shares apply to that single document.
    /// </summary>
    private async Task<RowScope> ScopeAsync(UserContext user, CompiledDocType meta, string action, CancellationToken ct)
    {
        var scope = permissions.ScopeFor(user, meta, action);
        if (shares is null || scope is RowScope.AllRows || action is not (DocActions.Read or DocActions.Write))
            return scope;
        var hasRole = permissions.Can(user, meta, action);
        var names = await shares.SharedNamesAsync(user.TenantId, meta.Name, user.Id, action == DocActions.Write,
            Framework.Sharing.DocShareLimits.MaxSharedNamesPerQuery, ct, elevatedWriteOnly: !hasRole);
        if (names.Count == 0) return scope;
        return scope is RowScope.AnyOf any ? any with { SharedNames = names } : new RowScope.AnyOf([]) { SharedNames = names };
    }

    /// <summary>Role row scope, or an active share of this document with the user.</summary>
    private Task<bool> InScopeAsync(UserContext user, CompiledDocType meta, string action, Document doc, CancellationToken ct) =>
        Framework.Sharing.RowAccess.InScopeAsync(permissions, shares, user, meta, action, doc, ct, clock);

    /// <summary>The active share of a document with the user, if any (for the form: edit button, share drawer).</summary>
    public async Task<Framework.Sharing.DocShare?> ShareForAsync(UserContext user, string docType, string name, CancellationToken ct = default)
    {
        if (shares is null) return null;
        var share = await shares.FindAsync(user.TenantId, docType, name, user.Id, ct);
        return share is not null && share.IsActive(clock.GetUtcNow()) ? share : null;
    }

    /// <summary>True when the user holds at least one active elevated write share on <paramref name="docType"/>.</summary>
    public async Task<bool> HasAnyElevatedShareAsync(UserContext user, string docType, CancellationToken ct = default)
    {
        if (shares is null || !Meta.DocTypes.TryGetValue(docType, out var meta) || meta.Def.IsSingle || meta.Def.IsChild)
            return false;
        var names = await shares.SharedNamesAsync(user.TenantId, meta.Name, user.Id, writeOnly: true, max: 1, ct, elevatedWriteOnly: true);
        return names.Count > 0;
    }

    private Document RedactForRead(UserContext user, CompiledDocType meta, Document doc)
    {
        var copy = doc.Clone();
        foreach (var f in meta.Fields.Where(f => !permissions.CanReadField(user, meta, f) || f.IsLayout))
            copy.Data.Remove(f.Name);
        // Password fields: never sent to clients. A set value is shown as the mask so forms know one is stored.
        foreach (var f in meta.Fields.Where(f => f.Def.Type == "Password" && copy.Data.ContainsKey(f.Name)))
            copy.Data[f.Name] = Values.IsEmpty(copy.Data[f.Name]) ? null : PasswordFieldType.Mask;
        // Fields no longer present in the active metadata are not sent to the client.
        foreach (var key in copy.Data.Keys.Where(k => !meta.ByName.ContainsKey(k)).ToList())
            copy.Data.Remove(key);
        return WithoutHidden(user, meta, copy);
    }

    // ---------------- hiddenWhen: values kept from a reader depending on the document ----------------

    /// <summary>True when the reader may not see the value. An expression that cannot be evaluated hides it.</summary>
    private bool IsHidden(CompiledField f, IReadOnlyDictionary<string, object?> data, UserContext user, IReadOnlyDictionary<string, object?>? parent = null) =>
        f.HiddenWhen is not null && evaluator.Bool(f.HiddenWhen, true, data, user, parent);

    private bool HasHiddenRules(CompiledDocType meta) => meta.Fields.Any(f => f.HiddenWhen is not null)
        || meta.TableFields.Any(t => Meta.TryGet(t.Def.ChildDocType!, out var child) && child.Fields.Any(f => f.HiddenWhen is not null));

    /// <summary>The document without the values this reader may not see now; the same instance when there are none.</summary>
    private Document WithoutHidden(UserContext user, CompiledDocType meta, Document doc)
    {
        if (!HasHiddenRules(meta)) return doc;
        var copy = doc.Clone();
        var scope = ScopeData(doc);
        foreach (var f in meta.Fields.Where(f => IsHidden(f, scope, user))) copy.Data.Remove(f.Name);
        foreach (var t in meta.TableFields)
        {
            if (!Meta.TryGet(t.Def.ChildDocType!, out var child)) continue;
            foreach (var row in ChildRows(copy, t.Name))
                foreach (var name in child.Fields.Where(f => IsHidden(f, row, user, scope)).Select(f => f.Name).ToList())
                    row.Remove(name);
        }
        return copy;
    }

    /// <summary>
    /// Rows sent by a writer who does not see every column: those columns keep what is stored. Rows are matched by the first
    /// column the writer does see (the goal, the item …), in order when it occurs more than once; a new row gets no value.
    /// </summary>
    private void KeepHiddenColumns(UserContext user, CompiledField table, List<Dictionary<string, object?>> rows, List<Dictionary<string, object?>> stored, IReadOnlyDictionary<string, object?> scope)
    {
        var child = Resolve(table.Def.ChildDocType!);
        if (child.Fields.All(f => f.HiddenWhen is null)) return;
        var key = child.Fields.FirstOrDefault(f => f.HiddenWhen is null && !f.IsDerived && !f.IsLayout)?.Name;
        var left = stored.ToList();
        foreach (var row in rows)
        {
            var match = key is null ? null : left.FirstOrDefault(s => SameValue(s.GetValueOrDefault(key), row.GetValueOrDefault(key)));
            if (match is not null) left.Remove(match);
            foreach (var f in child.Fields.Where(f => IsHidden(f, match ?? row, user, scope))) row[f.Name] = match?.GetValueOrDefault(f.Name);
        }
    }

    /// <summary>
    /// Documents that match a filter on a value the reader may not see are left out: being in the result would tell the value.
    /// </summary>
    private List<Document> WithoutGuesses(UserContext user, CompiledDocType meta, IEnumerable<Document> found, IReadOnlyList<FilterClause> filters)
    {
        var asked = filters.Select(f => meta.ByName.GetValueOrDefault(f.Field)).Where(f => f?.HiddenWhen is not null).ToList();
        return asked.Count == 0 ? found.ToList() : found.Where(d => ScopeData(d) is var scope && !asked.Any(f => IsHidden(f!, scope, user))).ToList();
    }

    public async Task<ListResponse> ListAsync(UserContext user, string docType, ListRequest req, CancellationToken ct = default, bool allowAllReadableFields = false)
    {
        var meta = TopLevel(docType);
        var scope = await ScopeAsync(user, meta, DocActions.Read, ct);
        if (!permissions.Can(user, meta, DocActions.Read) && scope is not RowScope.AnyOf { SharedNames.Count: > 0 })
            permissions.Demand(user, meta, DocActions.Read);
        var lv = meta.Def.ListView;

        bool Readable(string field) => StandardFields.Queryable.Contains(field) ||
            (meta.ByName.TryGetValue(field, out var f) && permissions.CanReadField(user, meta, f));
        var filterable = allowAllReadableFields
            ? new HashSet<string>(meta.Fields.Where(f => meta.IsQueryable(f.Name) && Readable(f.Name)).Select(f => f.Name).Concat(StandardFields.Queryable))
            : new HashSet<string>(lv.Filters.Concat(meta.ListColumns).Concat(StandardFields.Queryable));

        var filters = new List<FilterClause>();
        foreach (var f in req.Filters ?? [])
        {
            if (f.Field == Framework.Social.DocTags.FilterField)
            {
                // Tag filter: the documents carrying the tag (several tag filters = all of the tags).
                if (social is null) throw new InvalidPayloadException("Tags are not available", [f.Field]);
                if (f.Op != "=") throw new InvalidPayloadException("Tags can only be filtered with '='", [f.Field]);
                var tag = Convert.ToString(f.Value, System.Globalization.CultureInfo.InvariantCulture)?.Trim() ?? "";
                var names = tag.Length == 0 ? [] : await social.NamesWithTagAsync(user.TenantId, docType, tag,
                    Framework.Social.DocSocialLimits.MaxNamesPerTagFilter, ct);
                filters.Add(new FilterClause(StandardFields.Name, "in", names.Cast<object?>().ToList()));
                continue;
            }
            if (!filterable.Contains(f.Field) || !meta.IsQueryable(f.Field) || !Readable(f.Field))
                throw new InvalidPayloadException($"Filter on field '{f.Field}' is not allowed", [f.Field]);
            if (!FilterOps.All.Contains(f.Op))
                throw new InvalidPayloadException($"Filter operator '{f.Op}' is not allowed", [f.Field]);
            var value = f.Value;
            if (meta.ByName.TryGetValue(f.Field, out var cf) && f.Op is not ("like" or "startswith" or "in"))
            {
                var n = cf.Type.Normalize(value);
                if (!n.Ok) throw new InvalidPayloadException($"Filter value for {cf.Label} is invalid: {n.Error}", [f.Field]);
                value = n.Value;
            }
            else if (f.Field == StandardFields.DocStatus) value = Values.ToDecimal(value);
            filters.Add(f with { Value = value });
        }

        var sort = new List<SortDef>();
        if (req.SortField is not null)
        {
            if (!filterable.Contains(req.SortField) || !meta.IsQueryable(req.SortField) || !Readable(req.SortField))
                throw new InvalidPayloadException($"Sort on field '{req.SortField}' is not allowed", [req.SortField]);
            sort.Add(new SortDef { Field = req.SortField, Direction = req.SortDirection == "asc" ? "asc" : "desc" });
        }
        sort.AddRange(lv.DefaultSort);

        var pageSize = Math.Clamp(req.PageSize <= 0 ? lv.PageSize : req.PageSize, 1, QueryLimits.CountCap);
        var page = Math.Max(1, req.Page);
        // A filter or sort on a value that is hidden in some documents (hiddenWhen): the page is cut here, after leaving those out.
        bool Conditional(string field) => meta.ByName.TryGetValue(field, out var hf) && hf.HiddenWhen is not null;
        var cutHere = scope is not RowScope.AllRows && (filters.Any(f => Conditional(f.Field)) || sort.Any(s => Conditional(s.Field)));
        var result = await store.QueryAsync(new StoreQuery(user.TenantId, docType, scope, filters,
            string.IsNullOrWhiteSpace(req.Search) ? null : req.Search.Trim(),
            lv.SearchFields.Where(f => Readable(f) && !Conditional(f)).ToList(), sort, cutHere ? 0 : (page - 1) * pageSize, cutHere ? 10_000 : pageSize), ct);
        var found = WithoutGuesses(user, meta, result.Items, filters).Select(d => WithoutHidden(user, meta, d)).ToList();
        var total = result.Total;
        if (cutHere)
        {
            if (sort.FirstOrDefault() is { } by && Conditional(by.Field))
                found = (by.Direction == "asc" ? found.OrderBy(d => d.Get(by.Field), Comparer<object?>.Create(Values.Compare))
                    : found.OrderByDescending(d => d.Get(by.Field), Comparer<object?>.Create(Values.Compare))).ToList();
            total = found.Count;
            found = found.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        }

        var defaultColumns = meta.ListColumns.Where(Readable).ToList();
        var allReadableFields = meta.Fields
            .Where(f => f.Def.Type != "Table" && f.Def.Type != "Password" && !FieldKinds.IsLayout(f.Def.Type) && Readable(f.Name))
            .Select(f => f.Name)
            .ToList();

        var fetchFields = allowAllReadableFields
            ? defaultColumns.Union(allReadableFields, StringComparer.OrdinalIgnoreCase).ToList()
            : defaultColumns;

        var columns = allowAllReadableFields
            ? fetchFields
            : defaultColumns;

        var items = found.Select(d =>
        {
            var row = new Dictionary<string, object?>
            {
                [StandardFields.Name] = d.Name, [StandardFields.DocStatus] = d.DocStatus,
                [StandardFields.WorkflowState] = d.WorkflowState, [StandardFields.Modified] = d.Modified,
                [StandardFields.Owner] = d.Owner, ["version"] = d.Version,
            };
            foreach (var c in fetchFields) row[c] = d.Get(c);
            // The currency code belongs to the amounts, also when it is not a column itself.
            foreach (var c in fetchFields)
                if (meta.ByName.TryGetValue(c, out var af) && af.Def.CurrencyField is { Length: > 0 } code && Readable(code)) row.TryAdd(code, d.Get(code));
            foreach (var gf in meta.Fields.Where(f => f.Def.RowGrouping && Readable(f.Name))) row[gf.Name] = d.Get(gf.Name);
            if (lv.BoardField is { Length: > 0 } bf && Readable(bf)) row[bf] = d.Get(bf);
            if (lv.TitleField is { } tf && Readable(tf)) row["_title"] = d.Get(tf);
            return row;
        }).ToList();
        if (social is not null && items.Count > 0)
        {
            // Tags of the documents on this page, in one query.
            var tagsByName = await social.TagsForAsync(user.TenantId, docType, found.Select(d => d.Name).ToList(), ct);
            foreach (var row in items)
                if (tagsByName.TryGetValue((string)row[StandardFields.Name]!, out var t)) row[Framework.Social.DocTags.ListKey] = t;
        }
        return new ListResponse(items, total, page, pageSize, columns, result.TotalCapped);
    }

    /// <summary>Query for reports/exports: applies the same tenant scope, row-level scope, and field redaction as the list view, without UI paging.</summary>
    public async Task<IReadOnlyList<Document>> QueryForReportAsync(UserContext user, string docType,
        IReadOnlyList<FilterClause> filters, string action = DocActions.Report, CancellationToken ct = default) =>
        await QueryForReportAsync(user, docType, filters, action, 10_000, ct);

    /// <summary>Above this many documents <see cref="QueryAllForReportAsync"/> refuses.</summary>
    public const int MaxReportRows = 50_000;

    /// <summary>
    /// Like <see cref="QueryForReportAsync(UserContext, string, IReadOnlyList{FilterClause}, string, CancellationToken)"/>, for reports with totals:
    /// never a part of the documents without saying so. More than <see cref="MaxReportRows"/> is an error. Put the period in the filters.
    /// </summary>
    public async Task<IReadOnlyList<Document>> QueryAllForReportAsync(UserContext user, string docType, IReadOnlyList<FilterClause> filters, CancellationToken ct = default)
    {
        var rows = await QueryForReportAsync(user, docType, filters, DocActions.Report, MaxReportRows + 1, ct);
        return rows.Count <= MaxReportRows ? rows
            : throw new InvalidPayloadException($"The report needs more than {MaxReportRows:N0} {docType} documents. Choose a shorter period; nothing is shown, because the totals would be incomplete");
    }

    private async Task<IReadOnlyList<Document>> QueryForReportAsync(UserContext user, string docType,
        IReadOnlyList<FilterClause> filters, string action, int take, CancellationToken ct)
    {
        var meta = TopLevel(docType);
        permissions.Demand(user, meta, action);
        foreach (var f in filters)
            if (!meta.IsQueryable(f.Field) || !FilterOps.All.Contains(f.Op))
                throw new InvalidPayloadException($"Filter '{f.Field} {f.Op}' is not allowed", [f.Field]);
        var scope = await ScopeAsync(user, meta, DocActions.Read, ct);
        var res = await store.QueryAsync(new StoreQuery(user.TenantId, docType, scope, filters, null, [], meta.Def.ListView.DefaultSort, 0, take) { CountTotal = false }, ct);
        return WithoutGuesses(user, meta, res.Items, filters).Select(d => RedactForRead(user, meta, d)).ToList();
    }

    /// <summary>
    /// Exports tabular list data to Excel (.xlsx) or CSV (.csv), enforcing read + export permissions,
    /// row-level scope, field-level redaction, active search/filter clauses, and CSV formula-injection guards.
    /// </summary>
    public async Task<ReportOutput> ExportListAsync(
        UserContext user,
        string docType,
        string format,
        ListRequest? req = null,
        IReadOnlyList<string>? selectedNames = null,
        IReadOnlyList<string>? visibleColumns = null,
        CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        permissions.Demand(user, meta, DocActions.Read);
        permissions.Demand(user, meta, DocActions.Export);

        var normFormat = (format ?? "").Trim().TrimStart('.').ToLowerInvariant();
        if (normFormat is not ("xlsx" or "csv"))
            throw new InvalidPayloadException($"Export format '{format}' is not supported. Use 'xlsx' or 'csv'.", ["format"]);

        var lv = meta.Def.ListView;
        bool Readable(string field) => StandardFields.Queryable.Contains(field) ||
            (meta.ByName.TryGetValue(field, out var f) && !f.IsLayout && f.Def.Type != "Password" && permissions.CanReadField(user, meta, f));

        bool Conditional(string field) => meta.ByName.TryGetValue(field, out var hf) && hf.HiddenWhen is not null;
        var filterable = new HashSet<string>(meta.Fields.Where(f => meta.IsQueryable(f.Name) && Readable(f.Name)).Select(f => f.Name).Concat(StandardFields.Queryable));
        var filters = new List<FilterClause>();
        foreach (var f in req?.Filters ?? [])
        {
            if (!filterable.Contains(f.Field) || !meta.IsQueryable(f.Field) || !Readable(f.Field))
                throw new InvalidPayloadException($"Filter on field '{f.Field}' is not allowed", [f.Field]);
            if (!FilterOps.All.Contains(f.Op))
                throw new InvalidPayloadException($"Filter operator '{f.Op}' is not allowed", [f.Field]);
            var value = f.Value;
            if (meta.ByName.TryGetValue(f.Field, out var cf) && f.Op is not ("like" or "startswith" or "in"))
            {
                var n = cf.Type.Normalize(value);
                if (!n.Ok) throw new InvalidPayloadException($"Filter value for {cf.Label} is invalid: {n.Error}", [f.Field]);
                value = n.Value;
            }
            else if (f.Field == StandardFields.DocStatus) value = Values.ToDecimal(value);
            filters.Add(f with { Value = value });
        }

        if (selectedNames is { Count: > 0 })
        {
            var distinctNames = selectedNames.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).Cast<object?>().ToList();
            if (distinctNames.Count > 0)
                filters.Add(new FilterClause(StandardFields.Name, "in", distinctNames));
        }

        var sort = new List<SortDef>();
        if (req?.SortField is not null)
        {
            if (!filterable.Contains(req.SortField) || !meta.IsQueryable(req.SortField) || !Readable(req.SortField))
                throw new InvalidPayloadException($"Sort on field '{req.SortField}' is not allowed", [req.SortField]);
            sort.Add(new SortDef { Field = req.SortField, Direction = req.SortDirection == "asc" ? "asc" : "desc" });
        }
        sort.AddRange(lv.DefaultSort);

        var scope = await ScopeAsync(user, meta, DocActions.Read, ct);
        var result = await store.QueryAsync(new StoreQuery(
            user.TenantId,
            docType,
            scope,
            filters,
            string.IsNullOrWhiteSpace(req?.Search) ? null : req.Search.Trim(),
            lv.SearchFields.Where(f => Readable(f) && !Conditional(f)).ToList(),
            sort,
            0,
            10_000), ct);
        var found = WithoutGuesses(user, meta, result.Items, filters).Select(d => RedactForRead(user, meta, d)).ToList();
        if (scope is not RowScope.AllRows && sort.FirstOrDefault() is { } by && Conditional(by.Field))
            found = (by.Direction == "asc" ? found.OrderBy(d => d.Get(by.Field), Comparer<object?>.Create(Values.Compare))
                : found.OrderByDescending(d => d.Get(by.Field), Comparer<object?>.Create(Values.Compare))).ToList();

        var dataCols = visibleColumns is { Count: > 0 }
            ? visibleColumns.Where(c => meta.ByName.ContainsKey(c) && Readable(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : meta.ListColumns.Where(Readable).ToList();

        var includeStatus = meta.Workflow is not null || meta.Def.Document.AllowSubmit;
        var headers = new List<string> { "Number" };
        headers.AddRange(dataCols.Select(c => meta.ByName.TryGetValue(c, out var cf) ? cf.Label : c));
        if (includeStatus) headers.Add("Status");
        headers.Add("Modified");

        var dateStamp = clock.GetUtcNow().ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        if (normFormat == "xlsx")
        {
            var sheetRows = new List<object?[]>(found.Count);
            foreach (var redacted in found)
            {
                var row = new List<object?>(headers.Count) { redacted.Name };
                foreach (var col in dataCols)
                {
                    var cf = meta.ByName[col];
                    row.Add(FormatXlsxCell(cf, redacted.Get(col)));
                }
                if (includeStatus)
                    row.Add(redacted.WorkflowState ?? DocStatus.Label(redacted.DocStatus));
                row.Add(redacted.Modified.UtcDateTime);
                sheetRows.Add([.. row]);
            }

            var sheetName = Regex.Replace(meta.Title, @"[\[\]\*\?/\\:]", " ").Trim();
            if (sheetName.Length > 31) sheetName = sheetName[..31];
            if (sheetName.Length == 0) sheetName = docType;

            var bytes = XlsxWriter.Build([
                new XlsxSheet
                {
                    Name = sheetName,
                    Headers = headers,
                    Rows = sheetRows
                }
            ]);
            return new ReportOutput(bytes, $"{docType}-{dateStamp}.xlsx", ReportFormats.ContentType(ReportFormats.Xlsx), sheetRows.Count);
        }
        else
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(",", headers.Select(EscapeCsvCell)));
            foreach (var redacted in found)
            {
                var row = new List<string>(headers.Count) { EscapeCsvCell(redacted.Name) };
                foreach (var col in dataCols)
                {
                    var cf = meta.ByName[col];
                    row.Add(EscapeCsvCell(FormatCsvCell(cf, redacted.Get(col))));
                }
                if (includeStatus)
                    row.Add(EscapeCsvCell(redacted.WorkflowState ?? DocStatus.Label(redacted.DocStatus)));
                row.Add(EscapeCsvCell(redacted.Modified.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
                sb.AppendLine(string.Join(",", row));
            }

            var csvBytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            return new ReportOutput(csvBytes, $"{docType}-{dateStamp}.csv", "text/csv; charset=utf-8", found.Count);
        }
    }

    private static object? FormatXlsxCell(CompiledField cf, object? val)
    {
        if (val is null || (val is string empty && empty.Length == 0)) return null;
        return cf.Def.Type switch
        {
            "Int" => Values.ToDecimal(val) is { } i ? (long)i : val,
            "Float" or "Currency" or "Percent" or "Rating" => Values.ToDecimal(val) is { } d ? d : val,
            "Date" when val is string ds && DateTime.TryParseExact(ds, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) => dt,
            "Datetime" when DatetimeFieldType.ToZone(val) is { } dto => dto.DateTime,
            "Check" => val is true ? "Yes" : "No",
            "TableMultiSelect" => string.Join(", ", TableMultiSelectFieldType.Items(val)),
            _ => SanitizeSpreadsheetText(Convert.ToString(val, CultureInfo.InvariantCulture) ?? "")
        };
    }

    private static object? FormatCsvCell(CompiledField cf, object? val)
    {
        if (val is null || (val is string empty && empty.Length == 0)) return "";
        return cf.Def.Type switch
        {
            "Int" => Values.ToDecimal(val) is { } i ? ((long)i).ToString(CultureInfo.InvariantCulture) : val,
            "Float" or "Currency" or "Percent" or "Rating" => Values.ToDecimal(val) is { } d ? d.ToString("0.######", CultureInfo.InvariantCulture) : val,
            "Check" => val is true ? "true" : "false",
            "TableMultiSelect" => string.Join(", ", TableMultiSelectFieldType.Items(val)),
            _ => Convert.ToString(val, CultureInfo.InvariantCulture) ?? ""
        };
    }

    private static string SanitizeSpreadsheetText(string s) =>
        s.Length > 0 && "=+-@".Contains(s[0]) ? "'" + s : s;

    private static string EscapeCsvCell(object? v)
    {
        var s = v switch
        {
            null => "",
            decimal d => d.ToString("0.######", CultureInfo.InvariantCulture),
            bool b => b ? "true" : "false",
            _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""
        };
        if (s.Length > 0 && v is string && "=+-@".Contains(s[0]))
            s = "'" + s;
        return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    /// <summary>Documents awaiting workflow action from this user (for home/to-do).</summary>
    public async Task<IReadOnlyList<(CompiledDocType Meta, Document Doc, IReadOnlyList<string> Actions)>> PendingActionsAsync(
        UserContext user, CancellationToken ct = default)
    {
        var targets = Meta.DocTypes.Values
            .Where(m => m.Workflow is not null && permissions.Can(user, m, DocActions.Read))
            .ToList();
        var result = new List<(CompiledDocType, Document, IReadOnlyList<string>)>();
        var statusFilter = new List<FilterClause> { new(StandardFields.DocStatus, "in", new List<object?> { 0m, 1m }) };

        await Parallel.ForEachAsync(
            targets,
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
            async (meta, token) =>
            {
                var scope = await ScopeAsync(user, meta, DocActions.Read, token);
                var open = await store.QueryAsync(new StoreQuery(user.TenantId, meta.Name, scope,
                    statusFilter, null, [], meta.Def.ListView.DefaultSort, 0, 200), token);
                var matched = new List<(CompiledDocType, Document, IReadOnlyList<string>)>();
                foreach (var d in open.Items)
                {
                    var actions = workflow.Available(meta, d, user).Select(t => t.Def.Action).ToList();
                    if (actions.Count > 0) matched.Add((meta, RedactForRead(user, meta, d), actions));
                }
                if (matched.Count > 0)
                {
                    lock (result) result.AddRange(matched);
                }
            });

        return result;
    }

    /// <summary>How many DocTypes the home page queries at the same time (each query uses one pooled connection).</summary>
    private const int HomeQueryParallelism = 6;

    /// <summary>
    /// Documents that wait for a decision by this user: in a non-initial workflow state that has a transition the user's
    /// roles allow and that does not cancel the document (a requester's "Withdraw" is not a decision). Only those states
    /// are queried, without a total count, and DocTypes where the user can decide nothing are not queried at all.
    /// Conditions and row scope are applied as in <see cref="PendingActionsAsync"/>.
    /// </summary>
    public async Task<IReadOnlyList<(CompiledDocType Meta, Document Doc, IReadOnlyList<string> Actions)>> DecisionQueueAsync(
        UserContext user, int takePerDocType = 100, CancellationToken ct = default, IReadOnlyCollection<string>? docTypes = null)
    {
        var targets = new List<(CompiledDocType Meta, List<object?> States)>();
        foreach (var meta in Meta.DocTypes.Values.Where(m => m.Workflow is not null && (docTypes is null || docTypes.Contains(m.Name)) && permissions.Can(user, m, DocActions.Read)))
        {
            var wf = meta.Workflow!;
            var states = wf.Transitions
                .Where(t => t.Def.From != wf.Def.InitialState && t.Def.AllowedRoles.Any(user.HasRole)
                            && !(wf.States.TryGetValue(t.Def.To, out var to) && to.DocStatus == DocStatus.Cancelled))
                .Select(t => (object?)t.Def.From).Distinct().ToList();
            if (states.Count > 0) targets.Add((meta, states));
        }

        var found = new System.Collections.Concurrent.ConcurrentBag<(CompiledDocType, Document, IReadOnlyList<string>)>();
        await Parallel.ForEachAsync(targets, new ParallelOptions { MaxDegreeOfParallelism = HomeQueryParallelism, CancellationToken = ct }, async (t, token) =>
        {
            var scope = await ScopeAsync(user, t.Meta, DocActions.Read, token);
            var open = await store.QueryAsync(new StoreQuery(user.TenantId, t.Meta.Name, scope,
                [new FilterClause(StandardFields.DocStatus, "in", new List<object?> { 0m, 1m }), new FilterClause(StandardFields.WorkflowState, "in", t.States)],
                null, [], [new SortDef { Field = StandardFields.Modified, Direction = "asc" }], 0, takePerDocType) { CountTotal = false }, token);
            foreach (var d in open.Items)
            {
                var available = workflow.Available(t.Meta, d, user);
                var decides = available.Any(x => !(t.Meta.Workflow!.States.TryGetValue(x.Def.To, out var to) && to.DocStatus == DocStatus.Cancelled));
                if (decides) found.Add((t.Meta, RedactForRead(user, t.Meta, d), available.Select(x => x.Def.Action).ToList()));
            }
        });
        return found.OrderBy(x => x.Item2.Modified).ToList();
    }

    /// <summary>
    /// Documents already decided by someone holding one of the user's roles: documents that sit in a state which one of the
    /// user's role-restricted actions leads to (not a withdraw/cancel), within the user's read scope, newest first.
    /// This is "what my role has decided recently", not an audit of what this person personally did.
    /// </summary>
    public async Task<IReadOnlyList<(CompiledDocType Meta, Document Doc)>> DecisionHistoryAsync(
        UserContext user, IReadOnlyCollection<string> docTypes, int takePerDocType = 30, CancellationToken ct = default)
    {
        var targets = new List<(CompiledDocType Meta, List<object?> States)>();
        foreach (var meta in Meta.DocTypes.Values.Where(m => m.Workflow is not null && docTypes.Contains(m.Name) && permissions.Can(user, m, DocActions.Read)))
        {
            var states = meta.Workflow!.Transitions
                .Where(t => t.Def.AllowedRoles.Any(user.HasRole) && t.Def.Action is not ("Withdraw" or "Cancel" or "Revoke"))
                .Select(t => (object?)t.Def.To).Distinct().ToList();
            if (states.Count > 0) targets.Add((meta, states));
        }

        var found = new System.Collections.Concurrent.ConcurrentBag<(CompiledDocType, Document)>();
        await Parallel.ForEachAsync(targets, new ParallelOptions { MaxDegreeOfParallelism = HomeQueryParallelism, CancellationToken = ct }, async (t, token) =>
        {
            var scope = await ScopeAsync(user, t.Meta, DocActions.Read, token);
            var res = await store.QueryAsync(new StoreQuery(user.TenantId, t.Meta.Name, scope,
                [new FilterClause(StandardFields.WorkflowState, "in", t.States)],
                null, [], [new SortDef { Field = StandardFields.Modified, Direction = "desc" }], 0, takePerDocType) { CountTotal = false }, token);
            foreach (var d in res.Items) found.Add((t.Meta, RedactForRead(user, t.Meta, d)));
        });
        return found.OrderByDescending(x => x.Item2.Modified).ToList();
    }

    /// <summary>
    /// Recent documents visible to the user (workflow/submittable DocTypes first) with their available workflow actions.
    /// DocTypes are queried a few at a time without a total count; actions are evaluated only for the documents returned.
    /// </summary>
    public async Task<IReadOnlyList<(CompiledDocType Meta, Document Doc, IReadOnlyList<string> Actions)>> RecentDocumentsAsync(
        UserContext user, int limit = 8, CancellationToken ct = default)
    {
        var docTypes = Meta.DocTypes.Values
            .Where(m => !m.Def.IsChild && permissions.Can(user, m, DocActions.Read))
            .OrderByDescending(m => m.Workflow is not null || m.Def.Document.AllowSubmit)
            .ThenBy(m => m.Name)
            .ToList();

        var transactional = docTypes.Where(m => m.Workflow is not null || m.Def.Document.AllowSubmit).ToList();
        var targets = transactional.Count > 0 ? transactional : docTypes;
        var sort = new List<SortDef> { new() { Field = StandardFields.Modified, Direction = "desc" } };

        var candidates = new System.Collections.Concurrent.ConcurrentBag<(CompiledDocType Meta, Document Doc)>();
        await Parallel.ForEachAsync(
            targets,
            new ParallelOptions { MaxDegreeOfParallelism = HomeQueryParallelism, CancellationToken = ct },
            async (meta, token) =>
            {
                var scope = await ScopeAsync(user, meta, DocActions.Read, token);
                var res = await store.QueryAsync(new StoreQuery(user.TenantId, meta.Name, scope, [], null, [], sort, 0, limit) { CountTotal = false }, token);
                foreach (var d in res.Items) candidates.Add((meta, d));
            });

        return candidates
            .OrderByDescending(x => x.Doc.Modified)
            .ThenByDescending(x => x.Doc.Name, StringComparer.Ordinal)
            .Take(limit)
            .Select(x => (x.Meta, RedactForRead(user, x.Meta, x.Doc),
                (IReadOnlyList<string>)(x.Meta.Workflow is not null ? workflow.Available(x.Meta, x.Doc, user).Select(t => t.Def.Action).ToList() : [])))
            .ToList();
    }

    public async Task<IReadOnlyList<LinkOption>> SearchLinkAsync(UserContext user, string target, string? q, CancellationToken ct = default,
        string? sourceDocType = null, string? sourceField = null, IReadOnlyList<FilterClause>? filters = null)
    {
        var meta = TopLevel(target);
        permissions.Demand(user, meta, DocActions.Read);
        // Filters only narrow the results; the server still checks field filters when the document is saved.
        var all = (LinkFiltersFor(target, sourceDocType, sourceField) ?? []).Concat(filters ?? []).ToList();
        var res = await ListAsync(user, target, new ListRequest(Filters: all.Count > 0 ? all : null, Search: q, PageSize: 10, SortField: null), ct, allowAllReadableFields: true);
        IReadOnlyDictionary<string, string?>? subtitles = null;
        // Application-provided second line (e.g. the ERP shows an employee's position title).
        if (res.Items.Count > 0 && _linkSubtitles.FirstOrDefault(p => p.AppliesTo(target)) is { } subtitleProvider)
            subtitles = await subtitleProvider.GetSubtitlesAsync(user.TenantId, res.Items, ct);
        return res.Items.Select(i =>
        {
            var name = (string)i[StandardFields.Name]!;
            return new LinkOption(name, i.GetValueOrDefault("_title")?.ToString(), subtitles?.GetValueOrDefault(name));
        }).ToList();
    }

    /// <summary>Static Link filters from the source field, if provided and if it targets this DocType.</summary>
    public IReadOnlyList<FilterClause>? LinkFiltersFor(string target, string? sourceDocType, string? sourceField)
    {
        if (sourceDocType is null || sourceField is null || !Meta.DocTypes.TryGetValue(sourceDocType, out var src)) return null;
        return src.ByName.TryGetValue(sourceField, out var f) && f.Def.LinkTo == target && f.Def.LinkFilters.Count > 0
            ? LinkFilters.ToClauses(f.Def.LinkFilters) : null;
    }

    public async Task<IReadOnlyList<AuditEntry>> GetAuditAsync(UserContext user, string docType, string name, CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        await DemandReadOrElevatedAsync(user, meta, name, ct);
        var doc = await LoadInScopeAsync(user, meta, name, ct);
        var hiddenLevels = meta.Fields.Where(f => !permissions.CanReadField(user, meta, f)).Select(f => f.Def.PermLevel).ToHashSet();
        var entries = await store.GetAuditAsync(user.TenantId, docType, name, ct);
        var scope = ScopeData(doc);
        var hiddenNow = meta.Fields.Where(f => IsHidden(f, scope, user)).Select(f => f.Label).ToHashSet(StringComparer.Ordinal); // changes are kept by label
        return entries.Select(e => e with { Changes = e.Changes.Where(c => !hiddenLevels.Contains(c.PermLevel) && !hiddenNow.Contains(c.Field)).ToList() }).ToList();
    }

    public Task<IReadOnlyList<ActionView>> AvailableActionsAsync(UserContext user, Document doc, CancellationToken ct = default) =>
        AvailableActionsAsync(user, doc.DocType, doc.Name, ct);

    /// <summary>
    /// Workflow transitions (or submit / cancel / amend) the user can run on the stored document now: role, condition
    /// and row scope are checked against the stored version. Used by the form toolbar and the list board view.
    /// </summary>
    public async Task<IReadOnlyList<ActionView>> AvailableActionsAsync(UserContext user, string docType, string name, CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        if (string.IsNullOrEmpty(name)) return [];
        var stored = await LoadInScopeAsync(user, meta, name, ct);
        var actions = new List<ActionView>();
        if (meta.Workflow is not null)
        {
            actions.AddRange(workflow.Available(meta, stored, user).Select(t =>
                new ActionView(t.Def.Action, t.Def.To, t.Def.RequireComment, meta.Workflow.States[t.Def.To].Tone)));
        }
        else
        {
            if (meta.Def.Document.AllowSubmit && stored.DocStatus == DocStatus.Draft && permissions.Can(user, meta, DocActions.Submit))
                actions.Add(new ActionView(DocActions.Submit, "Submitted", false, "positive"));
            if (meta.Def.Document.AllowCancel && stored.DocStatus == DocStatus.Submitted && permissions.Can(user, meta, DocActions.Cancel))
                actions.Add(new ActionView(DocActions.Cancel, "Cancelled", true, "negative"));
        }
        if (meta.Def.Document.AllowAmend && stored.DocStatus == DocStatus.Cancelled && permissions.Can(user, meta, DocActions.Create))
            actions.Add(new ActionView(DocActions.Amend, "Draft", false, "neutral"));
        return actions;
    }

    /// <summary>
    /// Resolves who is currently expected to act on a document (specific person fields or fallback roles) along with
    /// an ordered workflow progress stepper. Safe to call on any readable document; non-workflow submitted documents
    /// report <see cref="PendingApprovalInfo.IsFinalized"/> = true with no pending approvers.
    /// </summary>
    public Task<PendingApprovalInfo> GetPendingApprovalAsync(UserContext user, Document doc, CancellationToken ct = default) =>
        _approvalService.GetPendingApprovalAsync(doc, ct);

    public static string? FormatWaitingOnSummary(PendingApprovalInfo info) =>
        DocumentApprovalService.FormatWaitingOnSummary(info);

    /// <summary>Records document printing in the audit history (who printed it, when, and in which format).</summary>
    public async Task LogPrintAsync(UserContext user, string docType, string name, string format, CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        permissions.Demand(user, meta, DocActions.Read);
        var doc = await LoadInScopeAsync(user, meta, name, ct);
        var uow = new UnitOfWork();
        uow.Audits.Add(Audit(doc, user, "Dicetak", []) with { Comment = $"Format {format}" });
        await store.CommitAsync(uow, ct);
    }

    /// <summary>
    /// Adds an internal comment to a document's timeline and enqueues an outbox event for <c>@mention</c> notifications.
    /// Any user who can read the document within their access scope may comment (including approvers without write access).
    /// </summary>
    public async Task<AuditEntry> AddCommentAsync(UserContext user, string docType, string name, string comment, CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        await DemandReadOrElevatedAsync(user, meta, name, ct);
        var doc = await LoadInScopeAsync(user, meta, name, ct);

        var trimmed = comment?.Trim() ?? "";
        if (trimmed.Length == 0)
            throw new ValidationFailedException([new FieldError("_comment", "Comment cannot be empty.")]);
        if (trimmed.Length > DocumentComments.MaxLength)
            throw new ValidationFailedException([new FieldError("_comment", $"Comment cannot exceed {DocumentComments.MaxLength} characters.")]);

        var now = clock.GetUtcNow();
        var entry = Audit(doc, user, AuditActions.Comment, []) with { At = now, Comment = trimmed };
        var mentions = DocumentComments.ParseMentions(trimmed);
        var commentId = Guid.NewGuid().ToString("N");

        var uow = new UnitOfWork();
        uow.Audits.Add(entry);
        uow.Outbox.Add(CommentEvents.Create(doc, user, commentId, trimmed, mentions, now));
        await store.CommitAsync(uow, ct);
        outboxWake?.Wake();
        return entry;
    }

    // ---------------- Write ----------------

    public Task<Document> InsertAsync(UserContext user, string docType, IDictionary<string, object?> payload, CancellationToken ct = default) =>
        InsertAsync(user, docType, payload, "Dibuat", ct);

    /// <param name="auditAction">Teks aksi di audit, mis. "Dibuat lewat impor #imp_x".</param>
    public async Task<Document> InsertAsync(UserContext user, string docType, IDictionary<string, object?> payload, string auditAction, CancellationToken ct = default)
    {
        using var readScope = DocumentReadScope.Begin(); // one read per master document during this save
        using var activity = FrogFrameTelemetry.ActivitySource.StartActivity("frogframe.document.insert");
        activity?.SetTag("frogframe.doctype", docType);
        activity?.SetTag("frogframe.tenant", user.TenantId);
        activity?.SetTag("frogframe.user", user.Id);

        using var hookScope = hooks.EnterDocument(docType, $"(insert:{Guid.NewGuid():N})");
        var p = await PrepareInsertAsync(user, docType, payload, allocateName: true, ct);
        activity?.SetTag("frogframe.name", p.Doc.Name);
        hookScope.Dispose();
        using var finalNameScope = hooks.EnterDocument(docType, p.Doc.Name);
        var uow = new UnitOfWork();
        uow.Upserts.Add((p.Doc, null));
        p.Ctx.Events.Add(Event(p.Doc, EventTypes.DocumentInserted, user));
        await FinishAsync(p.Ctx, p.Doc, uow, Audit(p.Doc, user, auditAction, Diff(p.Meta, null, p.Doc)), ct);
        return RedactForRead(user, p.Meta, p.Doc);
    }

    private sealed record PreparedInsert(CompiledDocType Meta, Document Doc, DocumentContext Ctx);

    /// <summary>Shared insert preparation for forms, APIs, simulations, and imports: payload → validation and hook pipeline →
    /// row scope → document name. When <paramref name="allocateName"/> is false, no sequence number is consumed (simulation).</summary>
    private async Task<PreparedInsert> PrepareInsertAsync(UserContext user, string docType, IDictionary<string, object?> payload, bool allocateName, CancellationToken ct)
    {
        var meta = TopLevel(docType);
        if (meta.Def.IsSingle)
        {
            if (!permissions.Can(user, meta, DocActions.Write) && !permissions.Can(user, meta, DocActions.Create))
                throw new PermissionDeniedException($"You do not have 'write' permission for {meta.Title}.");
        }
        else
        {
            permissions.Demand(user, meta, DocActions.Create);
        }
        var lookup = new TenantLookup(store, user.TenantId);
        var now = clock.GetUtcNow();

        var data = new Dictionary<string, object?>();
        evaluator.ApplyDefaults(meta, data, user);
        var draft = new Document
        {
            DocType = docType, Name = "(baru)", TenantId = user.TenantId, Owner = user.Id, Created = now, Modified = now,
            ModifiedBy = user.Id, Version = 1, SchemaVersion = meta.Version, DocStatus = DocStatus.Draft,
            WorkflowState = meta.Workflow?.Def.InitialState, WorkflowVersion = meta.Workflow?.Def.Version, Data = data
        };
        await ApplyPayloadAsync(user, meta, draft, payload, isNew: true, current: null, ct);

        var ctx = new DocumentContext { Meta = meta, Doc = draft, User = user, Operation = DocumentOperation.Insert, Lookup = lookup };
        RunVisualHooks(meta, "BeforeValidate", CreateHookContext(ctx), null);
        await hooks.RunAsync(DocHookStage.BeforeValidate, CreateHookContext(ctx), ct);
        await RunPipelineAsync(ctx, ct);
        RunVisualHooks(meta, "BeforeInsert", CreateHookContext(ctx), null);
        await hooks.RunAsync(DocHookStage.BeforeInsert, CreateHookContext(ctx), ct);

        if (!permissions.InScope(user, meta, meta.Def.IsSingle ? DocActions.Write : DocActions.Create, draft.Owner, draft.Data))
            throw new PermissionDeniedException(meta.Def.IsSingle
                ? $"Document is outside the scope of data you are allowed to modify."
                : "Document is outside the scope of data you are allowed to create.");

        if (meta.Def.IsSingle && await store.GetAsync(user.TenantId, docType, meta.Name, ct) is not null)
            throw new ValidationFailedException([new FieldError(StandardFields.Name, $"{meta.Title} hanya boleh satu per tenant dan sudah ada. Buka dan ubah dokumen yang ada.")]);
        var newName = meta.Def.IsSingle ? meta.Name
            : NamingField(meta) is { } nf
            ? await NameFromFieldAsync(user, meta, nf, draft, ct)
            : allocateName ? await store.NextNameAsync(user.TenantId, docType, meta.Def.Naming.Pattern, now, ct) : "(baru)";
        var doc = CloneWithName(draft, newName);
        return new PreparedInsert(meta, doc, ctx);
    }

    /// <summary>Simulates an insert (import dry run): all rules are applied, nothing is saved, and no sequence number is consumed.</summary>
    public async Task<Document> ValidateInsertAsync(UserContext user, string docType, IDictionary<string, object?> payload, CancellationToken ct = default)
    {
        using var readScope = DocumentReadScope.Begin(); // one read per master document during this save
        using var hookScope = hooks.EnterDocument(docType, $"(simulation:{Guid.NewGuid():N})");
        var p = await PrepareInsertAsync(user, docType, payload, allocateName: false, ct);
        return RedactForRead(user, p.Meta, p.Doc);
    }

    /// <summary>
    /// Inserts multiple documents in ONE commit (all or nothing). If row i fails, throws
    /// <see cref="BatchRowException"/> with the row index; nothing is saved.
    /// </summary>
    public async Task<IReadOnlyList<Document>> InsertBatchAsync(UserContext user, string docType, IReadOnlyList<IDictionary<string, object?>> payloads,
        string auditAction, CancellationToken ct = default)
    {
        using var readScope = DocumentReadScope.Begin(); // one read per master document during this save
        var uow = new UnitOfWork();
        var prepared = new List<PreparedInsert>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < payloads.Count; i++)
        {
            try
            {
                using var hookScope = hooks.EnterDocument(docType, $"(batch-row:{i}:{Guid.NewGuid():N})");
                var p = await PrepareInsertAsync(user, docType, payloads[i], allocateName: true, ct);
                if (!names.Add(p.Doc.Name))
                    throw new ValidationFailedException([new FieldError(NamingField(p.Meta)?.Name ?? StandardFields.Name, $"Identifier '{p.Doc.Name}' appears more than once in this import")]);
                hookScope.Dispose();
                using var finalNameScope = hooks.EnterDocument(docType, p.Doc.Name);
                foreach (var h in handlers.For<IAfterSave>(p.Meta.Name)) await h.AfterSaveAsync(p.Ctx, ct);
                RunVisualHooks(p.Meta, "AfterSave", CreateHookContext(p.Ctx), p.Ctx.Previous);
                await hooks.RunAsync(DocHookStage.AfterSave,
                    CreateHookContext(p.Meta, user, p.Doc, p.Ctx.Previous, p.Ctx.Events, messages: p.Ctx.Messages, extensions: p.Ctx.Extensions), ct);
                ThrowIfErrors(p.Ctx);
                uow.Upserts.Add((p.Doc, null));
                if (p.Meta.Def.Document.TrackChanges) uow.Audits.Add(Audit(p.Doc, user, auditAction, Diff(p.Meta, null, p.Doc)));
                p.Ctx.Events.Add(Event(p.Doc, EventTypes.DocumentInserted, user));
                uow.Outbox.AddRange(p.Ctx.Events);
                uow.Extensions.AddRange(p.Ctx.Extensions.Select(e => new UnitOfWorkExtension(p.Doc, e)));
                prepared.Add(p);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new BatchRowException(i, ex);
            }
        }
        await store.CommitAsync(uow, ct);
        foreach (var p in prepared) p.Doc.TransientMessages.AddRange(p.Ctx.Messages);
        return prepared.Select(p => RedactForRead(user, p.Meta, p.Doc)).ToList();
    }

    public async Task<Document> UpdateAsync(UserContext user, string docType, string name, int expectedVersion,
        IDictionary<string, object?> patch, CancellationToken ct = default)
    {
        using var readScope = DocumentReadScope.Begin(); // one read per master document during this save
        using var activity = FrogFrameTelemetry.ActivitySource.StartActivity("frogframe.document.update");
        activity?.SetTag("frogframe.doctype", docType);
        activity?.SetTag("frogframe.name", name);
        activity?.SetTag("frogframe.tenant", user.TenantId);
        activity?.SetTag("frogframe.user", user.Id);

        using var hookScope = hooks.EnterDocument(docType, name);
        var p = await PrepareUpdateAsync(user, docType, name, expectedVersion, patch, ct);
        var (meta, current, doc, ctx) = (p.Meta, p.Current, p.Doc, p.Ctx);

        var changes = Diff(meta, current, doc);
        var uow = new UnitOfWork();
        uow.Upserts.Add((doc, expectedVersion));
        if (changes.Count > 0) ctx.Events.Add(Event(doc, EventTypes.DocumentUpdated, user));
        await FinishAsync(ctx, doc, uow, changes.Count > 0 ? Audit(doc, user, "Diubah", changes) : null, ct);
        return RedactForRead(user, meta, doc);
    }

    private sealed record PreparedUpdate(CompiledDocType Meta, Document Current, Document Doc, DocumentContext Ctx);

    /// <summary>Shared update preparation for saves and dry runs: permission, row scope, version and status checks →
    /// patch applied to a copy → validation and hook pipeline → scope re-check. Nothing is persisted here.</summary>
    private async Task<PreparedUpdate> PrepareUpdateAsync(UserContext user, string docType, string name, int expectedVersion,
        IDictionary<string, object?> patch, CancellationToken ct)
    {
        var meta = TopLevel(docType);
        if (!permissions.Can(user, meta, DocActions.Write) && !await HasElevatedWriteAsync(user, meta, name, ct))
            permissions.Demand(user, meta, DocActions.Write);
        var current = await LoadInScopeAsync(user, meta, name, ct);
        if (!await InScopeAsync(user, meta, DocActions.Write, current, ct))
            throw new PermissionDeniedException($"You are not allowed to modify {meta.Title} {name}.");
        if (current.Version != expectedVersion) throw new ConcurrencyException(name, expectedVersion, current.Version);
        if (current.DocStatus != DocStatus.Draft)
            throw new InvalidStateException($"{meta.Title} {name} is in status {current.WorkflowState ?? DocStatus.Label(current.DocStatus)} and cannot be modified.");

        var doc = current.Clone();
        await ApplyPayloadAsync(user, meta, doc, patch, isNew: false, current, ct);
        doc.Modified = clock.GetUtcNow(); doc.ModifiedBy = user.Id; doc.Version = current.Version + 1;
        doc.SchemaVersion = meta.Version;

        var ctx = new DocumentContext { Meta = meta, Doc = doc, Previous = current, User = user, Operation = DocumentOperation.Update, Lookup = new TenantLookup(store, user.TenantId) };
        RunVisualHooks(meta, "BeforeValidate", CreateHookContext(ctx), null);
        await hooks.RunAsync(DocHookStage.BeforeValidate, CreateHookContext(ctx), ct);
        await RunPipelineAsync(ctx, ct);
        RunVisualHooks(meta, "BeforeUpdate", CreateHookContext(ctx), current);
        await hooks.RunAsync(DocHookStage.BeforeUpdate, CreateHookContext(ctx), ct, Diff(meta, current, doc));
        if (!await InScopeAsync(user, meta, DocActions.Write, doc, ct))
            throw new PermissionDeniedException("This modification moves the document outside your data scope.");
        return new PreparedUpdate(meta, current, doc, ctx);
    }

    /// <summary>
    /// Dry run of <see cref="UpdateAsync"/> (used by the AI assistant's update proposals): runs the same permission, row-scope,
    /// version, field-write and hook/validation pipeline against the merged state, persists nothing, and reports what would change.
    /// Throws the same exceptions as <see cref="UpdateAsync"/> (<see cref="ConcurrencyException"/>, <see cref="ValidationFailedException"/>, ...).
    /// </summary>
    public async Task<UpdateValidation> ValidateUpdateAsync(UserContext user, string docType, string name, int expectedVersion,
        IDictionary<string, object?> patch, CancellationToken ct = default)
    {
        using var readScope = DocumentReadScope.Begin();
        using var hookScope = hooks.EnterDocument(docType, name);
        var p = await PrepareUpdateAsync(user, docType, name, expectedVersion, patch, ct);
        ThrowIfErrors(p.Ctx);
        return new UpdateValidation(RedactForRead(user, p.Meta, p.Doc), Diff(p.Meta, p.Current, p.Doc), p.Ctx.Messages.ToList());
    }

    public async Task DeleteAsync(UserContext user, string docType, string name, int expectedVersion, CancellationToken ct = default)
    {
        using var readScope = DocumentReadScope.Begin(); // one read per master document during this save
        if (Meta.DocTypes.TryGetValue(docType, out var singleMeta) && singleMeta.Def.IsSingle)
            throw new InvalidStateException($"{singleMeta.Title} adalah dokumen tunggal dan tidak bisa dihapus.");
        using var activity = FrogFrameTelemetry.ActivitySource.StartActivity("frogframe.document.delete");
        activity?.SetTag("frogframe.doctype", docType);
        activity?.SetTag("frogframe.name", name);
        activity?.SetTag("frogframe.tenant", user.TenantId);
        activity?.SetTag("frogframe.user", user.Id);

        using var hookScope = hooks.EnterDocument(docType, name);
        var meta = TopLevel(docType);
        permissions.Demand(user, meta, DocActions.Delete);
        var current = await LoadInScopeAsync(user, meta, name, ct);
        if (!permissions.InScope(user, meta, DocActions.Delete, current.Owner, current.Data))
            throw new PermissionDeniedException($"You are not allowed to delete {name}.");
        if (!meta.Def.Document.AllowDelete || current.DocStatus != DocStatus.Draft)
            throw new InvalidStateException("Only draft documents can be deleted.");

        if (Meta.IncomingLinks.TryGetValue(docType, out var linkDefs) && linkDefs.Count > 0)
        {
            var link = await store.FindFirstLinkAsync(user.TenantId, docType, name, linkDefs, ct);
            if (link is not null)
                throw new LinkedDocumentException("delete", meta.Title, name, link.LinkingDocType, link.LinkingDocName, link.FieldLabel);
        }

        var deleteEvents = new List<OutboxMessage>();
        var deleteContext = CreateHookContext(meta, user, current, null, deleteEvents);
        await hooks.RunAsync(DocHookStage.BeforeDelete, deleteContext, ct);

        var uow = new UnitOfWork();
        uow.SoftDeletes.Add((user.TenantId, docType, name, expectedVersion, clock.GetUtcNow(), user.Id));
        uow.Audits.Add(Audit(current, user, "Moved to Trash", []));
        uow.Outbox.Add(Event(current, EventTypes.DocumentDeleted, user));
        uow.Outbox.AddRange(deleteEvents);
        await store.CommitAsync(uow, ct);
        FrogFrameTelemetry.DocumentOperations.Add(1, new KeyValuePair<string, object?>("doctype", docType), new KeyValuePair<string, object?>("operation", "Delete"));

        await hooks.RunAsync(DocHookStage.AfterDelete, deleteContext, ct);
    }

    /// <summary>
    /// Renames a document and rewrites every reference to it: Link fields in parent and child tables,
    /// amendment chains, and the supporting tables keyed by document name. All of it in one transaction.
    /// </summary>
    /// <remarks>
    /// Deliberately narrow. A rename is not reversible in any useful sense — once the new name has left the
    /// system in a webhook, an export or a printed document, renaming back does not un-send it — so the
    /// preconditions are strict rather than convenient:
    /// <list type="bullet">
    /// <item>the DocType opts in with <c>document.allowRename</c>;</item>
    /// <item>the document is a draft, because submitting is what writes the name into places this cannot
    /// reach, starting with the accounting ledger;</item>
    /// <item>any registered <see cref="IDocumentRenameGuard"/> agrees.</item>
    /// </list>
    /// References held by systems outside this database are not rewritten and cannot be: the event emitted
    /// here carries both names so that subscribers can follow the change themselves.
    /// </remarks>
    public async Task<Document> RenameAsync(UserContext user, string docType, string oldName, string newName,
        int expectedVersion, CancellationToken ct = default)
    {
        using var activity = FrogFrameTelemetry.ActivitySource.StartActivity("frogframe.document.rename");
        activity?.SetTag("frogframe.doctype", docType);
        activity?.SetTag("frogframe.name", oldName);
        activity?.SetTag("frogframe.tenant", user.TenantId);
        activity?.SetTag("frogframe.user", user.Id);

        newName = (newName ?? "").Trim();
        var meta = TopLevel(docType);

        if (meta.Def.IsSingle)
            throw new InvalidStateException($"{meta.Title} is a single DocType and has no name to change.");
        if (!meta.Def.Document.AllowRename)
            throw new InvalidStateException($"{meta.Title} cannot be renamed. Set document.allowRename on the DocType to allow it.");
        if (!SafeName.IsMatch(newName))
            throw new ValidationFailedException([new FieldError(StandardFields.Name,
                "A name may only contain letters, numbers, spaces, dots, underscores, or hyphens (max 64).")]);
        if (string.Equals(oldName, newName, StringComparison.Ordinal))
            throw new ValidationFailedException([new FieldError(StandardFields.Name, "The new name is the same as the current one.")]);

        using var readScope = DocumentReadScope.Begin();
        using var hookScope = hooks.EnterDocument(docType, oldName);

        // Renaming rewrites references across the tenant, so it asks for more than Write alone: whoever does
        // it must also be trusted with the destructive operation on this DocType.
        permissions.Demand(user, meta, DocActions.Write);
        permissions.Demand(user, meta, DocActions.Delete);
        var current = await LoadInScopeAsync(user, meta, oldName, ct);
        if (!permissions.InScope(user, meta, DocActions.Write, current.Owner, current.Data))
            throw new PermissionDeniedException($"You are not allowed to rename {oldName}.");
        if (current.DocStatus != DocStatus.Draft)
            throw new InvalidStateException("Only draft documents can be renamed.");

        if (await store.GetAsync(user.TenantId, docType, newName, ct) is not null)
            throw new ValidationFailedException([new FieldError(StandardFields.Name, $"{meta.Title} '{newName}' already exists.")]);
        if (await store.GetDeletedAsync(user.TenantId, docType, newName, ct) is not null)
            throw new ValidationFailedException([new FieldError(StandardFields.Name,
                $"'{newName}' belongs to a document in the Trash. Restore it, or delete it permanently, first.")]);

        foreach (var guard in renameGuards ?? [])
            if (await guard.VetoAsync(user.TenantId, docType, oldName, ct) is { } reason)
                throw new InvalidStateException(reason);

        var renamed = current.Clone();
        var afterRename = new Document
        {
            DocType = renamed.DocType, Name = newName, TenantId = renamed.TenantId, Owner = renamed.Owner,
            DocStatus = renamed.DocStatus, WorkflowState = renamed.WorkflowState, Created = renamed.Created,
            Modified = clock.GetUtcNow(), ModifiedBy = user.Id, Version = renamed.Version + 1,
            SchemaVersion = renamed.SchemaVersion, WorkflowVersion = renamed.WorkflowVersion,
            AmendedFrom = renamed.AmendedFrom, Data = renamed.Data
        };
        var namingField = NamingField(meta)?.Name;
        if (namingField is not null) afterRename.Data[namingField] = newName;

        var events = new List<OutboxMessage>();
        var hookCtx = CreateHookContext(meta, user, afterRename, current, events, action: "Rename");
        await hooks.RunAsync(DocHookStage.BeforeRename, hookCtx, ct);

        var changes = new List<FieldChange> { new(StandardFields.Name, oldName, newName) };
        if (namingField is not null) changes.Add(new FieldChange(namingField, oldName, newName));

        // The audit row is written against the NEW name, because the supporting-table rewrite moves this
        // document's whole history with it; the name change itself is recorded in the entry's changes.
        // Subscribers that only ever saw the old name need it to recognise what moved, so it rides along
        // beside the standard payload.
        var renamedEvent = Event(afterRename, EventTypes.DocumentRenamed, user);
        renamedEvent.Payload["previousName"] = oldName;

        // The rename event first, then anything a BeforeRename hook queued; all committed with the rename.
        var allEvents = new List<OutboxMessage> { renamedEvent };
        allEvents.AddRange(events);

        IReadOnlyList<DocTypeLinkDef> linkDefs =
            Meta.IncomingLinks.TryGetValue(docType, out var defs) ? defs : Array.Empty<DocTypeLinkDef>();

        var outcome = await store.RenameAsync(new RenameCommand(
            user.TenantId, docType, oldName, newName, expectedVersion, linkDefs,
            namingField, user.Id, afterRename.Modified,
            Audit(afterRename, user, "Renamed", changes),
            allEvents), ct);

        FrogFrameTelemetry.DocumentOperations.Add(1,
            new KeyValuePair<string, object?>("doctype", docType), new KeyValuePair<string, object?>("operation", "Rename"));
        activity?.SetTag("frogframe.rename.linked_documents", outcome.LinkedDocumentsUpdated);

        await hooks.RunAsync(DocHookStage.AfterRename, hookCtx, ct);
        return await LoadInScopeAsync(user, meta, newName, ct);
    }

    /// <summary>Restores a soft-deleted document from the Trash.</summary>
    public async Task<Document> RestoreAsync(UserContext user, string docType, string name, int expectedVersion, CancellationToken ct = default)
    {
        if (Meta.DocTypes.TryGetValue(docType, out var singleMeta) && singleMeta.Def.IsSingle)
            throw new InvalidStateException($"{singleMeta.Title} is a single DocType and cannot be restored.");
        using var activity = FrogFrameTelemetry.ActivitySource.StartActivity("frogframe.document.restore");
        activity?.SetTag("frogframe.doctype", docType);
        activity?.SetTag("frogframe.name", name);
        activity?.SetTag("frogframe.tenant", user.TenantId);
        activity?.SetTag("frogframe.user", user.Id);

        var meta = TopLevel(docType);
        permissions.Demand(user, meta, DocActions.Delete);
        var current = await store.GetDeletedAsync(user.TenantId, docType, name, ct)
            ?? throw new DocumentNotFoundException(docType, name);
        if (!permissions.InScope(user, meta, DocActions.Delete, current.Owner, current.Data))
            throw new PermissionDeniedException($"You are not allowed to restore {name}.");

        var missing = await MissingLinksAsync(user.TenantId, meta, current, ct);
        if (missing.Count > 0) throw new ValidationFailedException(missing);

        var uow = new UnitOfWork();
        uow.Restores.Add((user.TenantId, docType, name, expectedVersion));
        uow.Audits.Add(Audit(current, user, "Restored", []));
        uow.Outbox.Add(Event(current, EventTypes.DocumentRestored, user));
        await store.CommitAsync(uow, ct);
        FrogFrameTelemetry.DocumentOperations.Add(1, new KeyValuePair<string, object?>("doctype", docType), new KeyValuePair<string, object?>("operation", "Restore"));

        return await LoadInScopeAsync(user, meta, name, ct);
    }

    /// <summary>Permanently deletes a soft-deleted document from the Trash.</summary>
    public async Task PurgeAsync(UserContext user, string docType, string name, int expectedVersion, CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        permissions.Demand(user, meta, DocActions.Delete);
        var current = await store.GetDeletedAsync(user.TenantId, docType, name, ct)
            ?? throw new DocumentNotFoundException(docType, name);
        if (!permissions.InScope(user, meta, DocActions.Delete, current.Owner, current.Data))
            throw new PermissionDeniedException($"You are not allowed to permanently delete {name}.");

        var uow = new UnitOfWork();
        uow.Deletes.Add((user.TenantId, docType, name, expectedVersion));
        uow.Audits.Add(Audit(current, user, "Permanently Deleted", []));
        // Cleanup handlers (shares, followers, bookmarks) listen to this event, not to the move to the Trash.
        uow.Outbox.Add(Event(current, EventTypes.DocumentPurged, user));
        await store.CommitAsync(uow, ct);
        FrogFrameTelemetry.DocumentOperations.Add(1, new KeyValuePair<string, object?>("doctype", docType), new KeyValuePair<string, object?>("operation", "Purge"));
    }

    /// <summary>
    /// Permanently deletes Trash entries moved there before <paramref name="deletedBefore"/> (retention job).
    /// Runs as the system user without permission checks. Returns the number of purged documents.
    /// </summary>
    public async Task<int> PurgeExpiredTrashAsync(string tenantId, DateTimeOffset deletedBefore, int max = 500, CancellationToken ct = default)
    {
        var system = UserContext.System(tenantId);
        var expired = await store.QueryDeletedAsync(tenantId, null, null, 0, max, ct, deletedBefore);
        var purged = 0;
        foreach (var doc in expired.Items)
        {
            var uow = new UnitOfWork();
            uow.Deletes.Add((tenantId, doc.DocType, doc.Name, doc.Version));
            uow.Audits.Add(Audit(doc, system, "Permanently Deleted", []) with { Comment = "Trash retention period expired" });
            uow.Outbox.Add(Event(doc, EventTypes.DocumentPurged, system));
            try
            {
                await store.CommitAsync(uow, ct);
                purged++;
            }
            catch (ConcurrencyException)
            {
                // Restored or purged by someone else in the meantime.
            }
        }
        return purged;
    }

    /// <summary>Lists soft-deleted documents in the Trash that the user is permitted to delete/restore.</summary>
    public async Task<QueryResult> ListDeletedAsync(UserContext user, string? docType = null, string? search = null, int skip = 0, int take = 50, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(docType))
        {
            var meta = TopLevel(docType);
            permissions.Demand(user, meta, DocActions.Delete);
        }

        var raw = await store.QueryDeletedAsync(user.TenantId, string.IsNullOrWhiteSpace(docType) ? null : docType, search, 0, TrashScanLimit, ct);
        // Filter by permission first, then page, so the total and the pages match what the user may see.
        var visible = raw.Items
            .Where(d => Meta.DocTypes.TryGetValue(d.DocType, out var m)
                        && !m.Def.IsChild
                        && permissions.Can(user, m, DocActions.Delete)
                        && permissions.InScope(user, m, DocActions.Delete, d.Owner, d.Data))
            .ToList();
        var page = visible.Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 200)).ToList();
        return new QueryResult(page, visible.Count, raw.Total > TrashScanLimit);
    }

    /// <summary>Most recent Trash entries scanned per request (newest first); older ones need a search or DocType filter.</summary>
    public const int TrashScanLimit = 1000;

    /// <summary>
    /// Link fields (also in child tables) that point to a document that no longer exists or is in the Trash.
    /// Used before a restore so a restored document never has dangling links.
    /// </summary>
    private async Task<List<FieldError>> MissingLinksAsync(string tenantId, CompiledDocType meta, Document doc, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        foreach (var f in meta.Def.Fields)
        {
            if (f.Type == "Link" && !string.IsNullOrEmpty(f.LinkTo) && !f.IgnoreLinks)
            {
                if (doc.Data.GetValueOrDefault(f.Name) is string value && value.Length > 0)
                    await CheckLinkAsync(f.Name, string.IsNullOrEmpty(f.Label) ? f.Name : f.Label, f.LinkTo, value);
            }
            else if (f.Type == "Table" && !string.IsNullOrEmpty(f.ChildDocType)
                     && Meta.DocTypes.TryGetValue(f.ChildDocType, out var child)
                     && doc.Data.GetValueOrDefault(f.Name) is IEnumerable<Dictionary<string, object?>> rows)
            {
                var index = 0;
                foreach (var row in rows)
                {
                    foreach (var cf in child.Def.Fields.Where(cf => cf.Type == "Link" && !string.IsNullOrEmpty(cf.LinkTo) && !cf.IgnoreLinks))
                        if (row.GetValueOrDefault(cf.Name) is string value && value.Length > 0)
                            await CheckLinkAsync($"{f.Name}[{index}].{cf.Name}", string.IsNullOrEmpty(cf.Label) ? cf.Name : cf.Label, cf.LinkTo!, value);
                    index++;
                }
            }
        }
        return errors;

        async Task CheckLinkAsync(string path, string label, string target, string value)
        {
            if (await store.GetAsync(tenantId, target, value, ct) is not null) return;
            errors.Add(new FieldError(path, await store.GetDeletedAsync(tenantId, target, value, ct) is not null
                ? $"{label} '{value}' is in the Trash. Restore it first."
                : $"{label} '{value}' no longer exists."));
        }
    }

    /// <summary>Runs a workflow action, or submit/cancel/amend for a DocType without a workflow.</summary>
    public async Task<Document> RunActionAsync(UserContext user, string docType, string name, string action, int expectedVersion,
        string? comment, CancellationToken ct = default)
    {
        using var readScope = DocumentReadScope.Begin(); // one read per master document during this save
        using var activity = FrogFrameTelemetry.ActivitySource.StartActivity("frogframe.document.action");
        activity?.SetTag("frogframe.doctype", docType);
        activity?.SetTag("frogframe.name", name);
        activity?.SetTag("frogframe.action", action);
        activity?.SetTag("frogframe.tenant", user.TenantId);
        activity?.SetTag("frogframe.user", user.Id);

        using var hookScope = hooks.EnterDocument(docType, name);
        var meta = TopLevel(docType);
        permissions.Demand(user, meta, DocActions.Read);
        var current = await LoadInScopeAsync(user, meta, name, ct);
        if (current.Version != expectedVersion) throw new ConcurrencyException(name, expectedVersion, current.Version);

        if (action == DocActions.Amend) return await AmendAsync(user, meta, current, ct);

        var doc = current.Clone();
        doc.Modified = clock.GetUtcNow(); doc.ModifiedBy = user.Id; doc.Version = current.Version + 1;
        doc.SchemaVersion = meta.Version;
        string? fromState = WorkflowEngine.CurrentState(meta, current), toState;
        DocumentOperation op;
        var transitionEvents = new List<OutboxMessage>();

        if (meta.Workflow is not null)
        {
            var transition = workflow.Available(meta, current, user).FirstOrDefault(t => t.Def.Action == action)
                ?? throw new PermissionDeniedException($"Action '{action}' is not available for you in state '{current.WorkflowState}'.");
            if (transition.Def.RequireComment && string.IsNullOrWhiteSpace(comment))
                throw new ValidationFailedException([new FieldError("_comment", $"Action '{action}' requires a comment.")]);
            toState = transition.Def.To;
            var transitionContext = CreateHookContext(meta, user, doc, current, transitionEvents, action, fromState, toState);
            await hooks.RunAsync(DocHookStage.BeforeTransition, transitionContext, ct);
            doc.WorkflowState = toState;
            doc.DocStatus = meta.Workflow.States[toState].DocStatus;
            doc.WorkflowVersion = meta.Workflow.Def.Version;
            op = DocumentOperation.Transition;
        }
        else if (action == DocActions.Submit && meta.Def.Document.AllowSubmit)
        {
            permissions.Demand(user, meta, DocActions.Submit);
            if (current.DocStatus != DocStatus.Draft) throw new InvalidStateException("Only draft documents can be submitted.");
            doc.DocStatus = DocStatus.Submitted; toState = "Submitted"; op = DocumentOperation.Submit;
        }
        else if (action == DocActions.Cancel && meta.Def.Document.AllowCancel)
        {
            permissions.Demand(user, meta, DocActions.Cancel);
            if (current.DocStatus != DocStatus.Submitted) throw new InvalidStateException("Only submitted documents can be cancelled.");
            doc.DocStatus = DocStatus.Cancelled; toState = "Cancelled"; op = DocumentOperation.Cancel;
        }
        else throw new InvalidPayloadException($"Action '{action}' is not recognized for {meta.Title}.");

        var ctx = new DocumentContext { Meta = meta, Doc = doc, Previous = current, User = user, Operation = op, Lookup = new TenantLookup(store, user.TenantId), Comment = comment };
        ctx.Events.AddRange(transitionEvents);

        // Transitioning to Submitted requires full document validation and runs the submit hooks.
        if (current.DocStatus == DocStatus.Draft && doc.DocStatus == DocStatus.Submitted)
        {
            await hooks.RunAsync(DocHookStage.BeforeValidate, CreateHookContext(ctx), ct);
            await RunPipelineAsync(ctx, ct);
            foreach (var h in handlers.For<IBeforeSubmit>(docType)) await h.BeforeSubmitAsync(ctx, ct);
        }
        if (doc.DocStatus == DocStatus.Cancelled && current.DocStatus != DocStatus.Cancelled)
        {
            if (Meta.IncomingLinks.TryGetValue(docType, out var linkDefs) && linkDefs.Count > 0)
            {
                var link = await store.FindFirstLinkAsync(user.TenantId, docType, name, linkDefs, ct);
                if (link is not null)
                    throw new LinkedDocumentException("cancel", meta.Title, name, link.LinkingDocType, link.LinkingDocName, link.FieldLabel);
            }
            foreach (var h in handlers.For<IBeforeCancel>(docType)) await h.BeforeCancelAsync(ctx, ct);
            var cancelContext = CreateHookContext(meta, user, doc, current, ctx.Events, action, fromState, toState, ctx.Messages, ctx.Extensions);
            await hooks.RunAsync(DocHookStage.OnCancel, cancelContext, ct);
        }
        ThrowIfErrors(ctx);

        var uow = new UnitOfWork();
        uow.Upserts.Add((doc, expectedVersion));
        var evt = Event(doc, meta.Workflow is not null ? EventTypes.WorkflowTransitioned : EventTypes.DocumentAction(action), user);
        evt.Payload["from"] = fromState; evt.Payload["to"] = toState; evt.Payload["action"] = action; evt.Payload["comment"] = comment;
        ctx.Events.Add(evt);
        var audit = Audit(doc, user, action, Diff(meta, current, doc)) with
        {
            Comment = comment, FromState = fromState ?? DocStatus.Label(current.DocStatus), ToState = toState, WorkflowVersion = doc.WorkflowVersion
        };
        await FinishAsync(ctx, doc, uow, audit, ct);
        return RedactForRead(user, meta, doc);
    }

    // ---------------- Bulk Actions ----------------

    /// <summary>Checks whether the user can perform Bulk Submit on this DocType (either via standard submit or workflow transition).</summary>
    public bool CanBulkSubmit(UserContext user, CompiledDocType meta)
    {
        if (meta.Def.IsSingle || meta.Def.IsChild) return false;
        if (meta.Workflow is null)
            return meta.Def.Document.AllowSubmit && permissions.Can(user, meta, DocActions.Submit);
        return permissions.Can(user, meta, DocActions.Read) &&
               meta.Workflow.Transitions.Any(t =>
                   t.Def.AllowedRoles.Any(user.HasRole) &&
                   meta.Workflow.States.TryGetValue(t.Def.From, out var fromState) && fromState.DocStatus == DocStatus.Draft &&
                   meta.Workflow.States.TryGetValue(t.Def.To, out var toState) &&
                   (toState.DocStatus == DocStatus.Submitted || toState.Tone != "negative"));
    }

    /// <summary>Checks whether the user can perform Bulk Cancel on this DocType (either via standard cancel or workflow transition).</summary>
    public bool CanBulkCancel(UserContext user, CompiledDocType meta)
    {
        if (meta.Def.IsSingle || meta.Def.IsChild) return false;
        if (meta.Workflow is null)
            return meta.Def.Document.AllowCancel && permissions.Can(user, meta, DocActions.Cancel);
        return permissions.Can(user, meta, DocActions.Read) &&
               meta.Workflow.Transitions.Any(t =>
                   t.Def.AllowedRoles.Any(user.HasRole) &&
                   IsCancelTransition(meta.Workflow, t));
    }

    private static bool IsCancelTransition(CompiledWorkflow wf, CompiledTransition t) =>
        string.Equals(t.Def.Action, "Cancel", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(t.Def.Action, "Withdraw", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(t.Def.Action, "Batalkan", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(t.Def.To, "Cancelled", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(t.Def.To, "Dibatalkan", StringComparison.OrdinalIgnoreCase) ||
        (wf.States.TryGetValue(t.Def.To, out var s) &&
         s.DocStatus == DocStatus.Cancelled &&
         !string.Equals(t.Def.Action, "Reject", StringComparison.OrdinalIgnoreCase) &&
         !string.Equals(t.Def.Action, "Tolak", StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns the top-level fields on <paramref name="meta"/> that <paramref name="user"/> is allowed to modify via Bulk Edit.</summary>
    public IReadOnlyList<CompiledField> BulkEditableFields(UserContext user, CompiledDocType meta)
    {
        if (meta.Def.IsSingle || meta.Def.IsChild || !permissions.Can(user, meta, DocActions.Write))
            return [];
        var namingField = NamingField(meta)?.Name;
        return meta.Fields
            .Where(f => !StandardFields.All.Contains(f.Name)
                        && !f.IsLayout
                        && !f.IsDerived
                        && f.Name != namingField
                        && f.Def.Type is not ("Table" or "Password" or "Signature" or "Attach" or "Image")
                        && !string.Equals(f.Def.ReadOnlyWhen?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
                        && permissions.CanWriteField(user, meta, f))
            .ToList();
    }

    /// <summary>Submits multiple draft documents, executing validation, workflow rules, hooks, audit, and outbox per document.</summary>
    public async Task<BulkActionResult> BulkSubmitAsync(
        UserContext user,
        string docType,
        IReadOnlyList<string> names,
        string? comment = null,
        CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        if (!CanBulkSubmit(user, meta))
            throw new PermissionDeniedException($"You do not have permission to submit {meta.Title}.");

        var succeeded = new List<string>();
        var failed = new List<BulkActionFailure>();
        foreach (var name in names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal))
        {
            try
            {
                var current = await LoadInScopeAsync(user, meta, name, ct);
                if (meta.Workflow is null)
                {
                    await RunActionAsync(user, docType, name, DocActions.Submit, current.Version, comment, ct);
                }
                else
                {
                    if (current.DocStatus != DocStatus.Draft)
                        throw new InvalidStateException("Only draft documents can be submitted.");
                    var available = workflow.Available(meta, current, user);
                    var transition = available.FirstOrDefault(t =>
                                         meta.Workflow.States.TryGetValue(t.Def.To, out var s) && s.DocStatus == DocStatus.Submitted)
                                     ?? available.FirstOrDefault(t =>
                                         meta.Workflow.States.TryGetValue(t.Def.To, out var s) && s.Tone != "negative")
                                     ?? throw new InvalidStateException($"Action 'Submit' is not available for {name} in status '{current.WorkflowState ?? DocStatus.Label(current.DocStatus)}'.");
                    await RunActionAsync(user, docType, name, transition.Def.Action, current.Version, comment, ct);
                }
                succeeded.Add(name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed.Add(new BulkActionFailure(name, FormatBulkError(ex)));
            }
        }
        return new BulkActionResult(succeeded, failed);
    }

    /// <summary>Cancels multiple submitted documents, checking incoming document links, hooks, workflow transitions, and audit logs.</summary>
    public async Task<BulkActionResult> BulkCancelAsync(
        UserContext user,
        string docType,
        IReadOnlyList<string> names,
        string? comment = null,
        CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        if (!CanBulkCancel(user, meta))
            throw new PermissionDeniedException($"You do not have permission to cancel {meta.Title}.");

        var succeeded = new List<string>();
        var failed = new List<BulkActionFailure>();
        foreach (var name in names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal))
        {
            try
            {
                var current = await LoadInScopeAsync(user, meta, name, ct);
                if (meta.Workflow is null)
                {
                    await RunActionAsync(user, docType, name, DocActions.Cancel, current.Version, comment, ct);
                }
                else
                {
                    if (current.DocStatus != DocStatus.Submitted)
                        throw new InvalidStateException("Only submitted documents can be cancelled.");
                    var available = workflow.Available(meta, current, user);
                    var transition = available.FirstOrDefault(t => IsCancelTransition(meta.Workflow, t))
                                     ?? throw new InvalidStateException($"Action 'Cancel' is not available for {name} in status '{current.WorkflowState ?? DocStatus.Label(current.DocStatus)}'.");
                    await RunActionAsync(user, docType, name, transition.Def.Action, current.Version, comment, ct);
                }
                succeeded.Add(name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed.Add(new BulkActionFailure(name, FormatBulkError(ex)));
            }
        }
        return new BulkActionResult(succeeded, failed);
    }

    /// <summary>Updates a single permitted field across multiple draft documents, enforcing full validation and hooks per document.</summary>
    public async Task<BulkActionResult> BulkEditAsync(
        UserContext user,
        string docType,
        IReadOnlyList<string> names,
        string fieldName,
        object? value,
        CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        permissions.Demand(user, meta, DocActions.Write);
        var editable = BulkEditableFields(user, meta).FirstOrDefault(f => string.Equals(f.Name, fieldName, StringComparison.Ordinal))
            ?? throw new InvalidPayloadException($"Field '{fieldName}' cannot be bulk-edited on {meta.Title}.", [fieldName]);

        var succeeded = new List<string>();
        var failed = new List<BulkActionFailure>();
        var patch = new Dictionary<string, object?> { [editable.Name] = value };
        foreach (var name in names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal))
        {
            try
            {
                var current = await LoadInScopeAsync(user, meta, name, ct);
                await UpdateAsync(user, docType, name, current.Version, patch, ct);
                succeeded.Add(name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed.Add(new BulkActionFailure(name, FormatBulkError(ex)));
            }
        }
        return new BulkActionResult(succeeded, failed);
    }

    /// <summary>Deletes multiple draft documents, enforcing delete permissions, row scope, and link integrity per document.</summary>
    public async Task<BulkActionResult> BulkDeleteAsync(
        UserContext user,
        string docType,
        IReadOnlyList<string> names,
        CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        permissions.Demand(user, meta, DocActions.Delete);

        var succeeded = new List<string>();
        var failed = new List<BulkActionFailure>();
        foreach (var name in names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal))
        {
            try
            {
                var current = await LoadInScopeAsync(user, meta, name, ct);
                await DeleteAsync(user, docType, name, current.Version, ct);
                succeeded.Add(name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed.Add(new BulkActionFailure(name, FormatBulkError(ex)));
            }
        }
        return new BulkActionResult(succeeded, failed);
    }

    private static string FormatBulkError(Exception ex) => ex switch
    {
        ValidationFailedException v => string.Join(", ", v.Errors.Select(e => e.Message)),
        _ => ex.Message
    };

    private async Task<Document> AmendAsync(UserContext user, CompiledDocType meta, Document source, CancellationToken ct)
    {
        if (!meta.Def.Document.AllowAmend) throw new InvalidStateException($"{meta.Title} does not support amend.");
        if (source.DocStatus != DocStatus.Cancelled) throw new InvalidStateException("Only cancelled documents can be amended.");
        permissions.Demand(user, meta, DocActions.Create);

        var baseName = source.AmendedFrom is null ? source.Name : source.Name[..source.Name.LastIndexOf('-')];
        var n = 1;
        // Names held by documents in the Trash are still taken (same primary key), so skip them too.
        while (await NameTakenAsync(user.TenantId, meta.Name, $"{baseName}-{n}", ct)) n++;
        var now = clock.GetUtcNow();
        var doc = new Document
        {
            DocType = meta.Name, Name = $"{baseName}-{n}", TenantId = user.TenantId, Owner = user.Id, Created = now, Modified = now,
            ModifiedBy = user.Id, Version = 1, SchemaVersion = meta.Version, DocStatus = DocStatus.Draft,
            WorkflowState = meta.Workflow?.Def.InitialState, WorkflowVersion = meta.Workflow?.Def.Version,
            AmendedFrom = source.Name, Data = Document.DeepCopy(source.Data)
        };
        var ctx = new DocumentContext { Meta = meta, Doc = doc, Previous = source, User = user, Operation = DocumentOperation.Amend, Lookup = new TenantLookup(store, user.TenantId) };
        var amendContext = CreateHookContext(meta, user, source, null, ctx.Events, messages: ctx.Messages, extensions: ctx.Extensions);
        await hooks.RunAsync(DocHookStage.OnAmend, amendContext, ct, amendedDraft: doc);
        var uow = new UnitOfWork();
        uow.Upserts.Add((doc, null));
        ctx.Events.Add(Event(doc, EventTypes.DocumentAmended, user));
        await FinishAsync(ctx, doc, uow, Audit(doc, user, "Amend", []) with { Comment = $"Amend dari {source.Name}" }, ct);
        return RedactForRead(user, meta, doc);
    }

    // ---------------- Pipeline ----------------

    private async Task ApplyPayloadAsync(UserContext user, CompiledDocType meta, Document doc, IDictionary<string, object?> payload, bool isNew, Document? current, CancellationToken ct)
    {
        var unknown = new List<string>();
        var forbidden = new List<string>();
        var errors = new List<FieldError>();
        var scope = ScopeData(doc);
        Document? onLoadView = null;

        foreach (var (key, raw) in payload)
        {
            if (StandardFields.All.Contains(key)) { forbidden.Add(key); continue; }
            if (!meta.ByName.TryGetValue(key, out var f)) { unknown.Add(key); continue; }
            if (f.IsDerived) continue; // Recomputed by the server; client values are not trusted
            if (f.IsLayout) continue;  // HTML, Button, and Heading fields do not store values
            if (f.Def.InteractiveWhenReadOnly) continue; // Transient UI filter selector, never stored
            // Password: an empty value or mask preserves the stored value (the UI never receives the original).
            if (f.Def.Type == "Password" && KeepsSecret(raw)) continue;

            var n = f.Def.Type == "Table" ? NormalizeTable(user, f, raw, errors) : f.Type.Normalize(raw);
            if (!n.Ok) { if (n.Error is not null) errors.Add(new(key, $"{f.Label} {n.Error}")); continue; }

            // Not shown to this user now: a form sends it back empty, and that is no change.
            if (current is not null && IsHidden(f, scope, user))
            {
                if (!Values.IsEmpty(n.Value)) forbidden.Add(key);
                continue;
            }
            if (current is not null && f.Def.Type == "Table" && n.Value is List<Dictionary<string, object?>> sent)
                KeepHiddenColumns(user, f, sent, ChildRows(current, key), scope); // a new document: below, once all values are known

            var changed = !SameValue(doc.Data.GetValueOrDefault(key), n.Value);
            if (!changed) continue;
            if (!isNew && NamingField(meta)?.Name == key)
            { errors.Add(new(key, $"{f.Label} dipakai sebagai nomor dokumen dan tidak bisa diubah setelah disimpan")); continue; }
            if (!permissions.CanWriteField(user, meta, f))
            { forbidden.Add(key); continue; }
            if (!isNew && evaluator.StateOf(f, scope, user).ReadOnly)
            {
                if (current is not null)
                {
                    onLoadView ??= await ComputeOnLoadViewAsync(user, meta, current, ct);
                    var loadedRaw = onLoadView.Data.GetValueOrDefault(key);
                    var loadedNorm = f.Def.Type == "Table" ? NormalizeTable(user, f, loadedRaw, []) : f.Type.Normalize(loadedRaw);
                    if (loadedNorm.Ok && SameValue(loadedNorm.Value, n.Value)) continue;
                }
                forbidden.Add(key);
                continue;
            }
            if (f.Def.Type == "Link" && n.Value is not null && !permissions.Can(user, Resolve(f.Def.LinkTo!), DocActions.Read))
            { forbidden.Add(key); continue; }
            if (f.Def.Type == "TableMultiSelect" && n.Value is List<string> { Count: > 0 } && !permissions.Can(user, Resolve(f.Def.LinkTo!), DocActions.Read))
            { forbidden.Add(key); continue; }
            doc.Data[key] = n.Value;
        }

        if (isNew && HasHiddenRules(meta))
        {
            var sentScope = ScopeData(doc);
            foreach (var f in meta.Fields.Where(f => IsHidden(f, sentScope, user) && !Values.IsEmpty(doc.Data.GetValueOrDefault(f.Name)) && payload.ContainsKey(f.Name) && !f.IsDerived)) forbidden.Add(f.Name);
            foreach (var table in meta.TableFields) KeepHiddenColumns(user, table, ChildRows(doc, table.Name), [], sentScope);
        }

        // DynamicLink: the target DocType comes from another field, possibly set in the same payload.
        foreach (var f in meta.Fields.Where(f => f.Def.Type == "DynamicLink" && f.Def.LinkToField is not null
                     && (payload.ContainsKey(f.Name) || payload.ContainsKey(f.Def.LinkToField!))))
        {
            if (doc.Data.GetValueOrDefault(f.Name) is not string || doc.Data.GetValueOrDefault(f.Def.LinkToField!) is not string target) continue;
            if (Meta.TryGet(target, out var targetMeta) && !targetMeta.Def.IsChild && !permissions.Can(user, targetMeta, DocActions.Read))
                forbidden.Add(f.Name);
        }

        // Reject mass assignment explicitly rather than silently ignoring it.
        if (unknown.Count > 0) throw new InvalidPayloadException($"Unknown field(s): {string.Join(", ", unknown)}", unknown);
        if (forbidden.Count > 0) throw new PermissionDeniedException($"You are not allowed to modify field(s): {string.Join(", ", forbidden)}");
        if (errors.Count > 0) throw new ValidationFailedException(errors);
    }

    /// <summary>A Password value that means "keep what is stored": empty, null, or the read mask.</summary>
    private static bool KeepsSecret(object? raw) => raw switch
    {
        null => true,
        string s => s.Length == 0 || s == PasswordFieldType.Mask,
        JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => true,
        JsonElement { ValueKind: JsonValueKind.String } e => e.GetString() is null or "" or PasswordFieldType.Mask,
        _ => false,
    };

    private NormalizeResult NormalizeTable(UserContext user, CompiledField table, object? raw, List<FieldError> errors)
    {
        var res = table.Type.Normalize(raw);
        if (!res.Ok) return res;
        var childMeta = Resolve(table.Def.ChildDocType!);
        var rows = new List<Dictionary<string, object?>>();
        var i = 0;
        foreach (var inRow in (List<Dictionary<string, object?>>)res.Value!)
        {
            var row = new Dictionary<string, object?> { ["idx"] = (long)(i + 1) };
            foreach (var (key, val) in inRow)
            {
                if (key is "idx" or "name") continue;
                if (!childMeta.ByName.TryGetValue(key, out var cf)) throw new InvalidPayloadException($"Unknown field: {table.Name}[{i}].{key}", [key]);
                if (cf.IsDerived) continue;
                var n = cf.Type.Normalize(val);
                if (!n.Ok) errors.Add(new($"{table.Name}[{i}].{key}", $"{cf.Label} {n.Error}"));
                else row[key] = n.Value;
            }
            foreach (var cf in childMeta.Fields.Where(cf => !row.ContainsKey(cf.Name)))
                row[cf.Name] = evaluator.DefaultFor(cf, user);
            rows.Add(row); i++;
        }
        return errors.Count > 0 ? NormalizeResult.Fail(null!) : NormalizeResult.Success(rows);
    }

    private async Task RunPipelineAsync(DocumentContext ctx, CancellationToken ct)
    {
        var dt = ctx.Meta.Name;
        foreach (var h in handlers.For<IBeforeValidate>(dt)) await h.BeforeValidateAsync(ctx, ct);
        await ApplyFetchFromAsync(ctx, ct);
        ctx.Errors.AddRange(evaluator.ApplyCompute(ctx.Meta, ctx.Doc.Data, ctx.User, Resolve));
        ctx.Errors.AddRange(await validation.ValidateAsync(ctx.Meta, ctx.Doc.Data, ctx.User, Resolve, ctx.Lookup, ct));
        await CheckSelfLinkCyclesAsync(ctx, ct);
        await ValidateImagesAsync(ctx, ct);
        foreach (var h in handlers.For<IValidateDocument>(dt)) await h.ValidateAsync(ctx, ct);
        ThrowIfErrors(ctx);
        foreach (var h in handlers.For<IBeforeSave>(dt)) await h.BeforeSaveAsync(ctx, ct);
        ThrowIfErrors(ctx);
    }

    // ---------------- Field-based naming, link cycles, and images ----------------

    private static CompiledField? NamingField(CompiledDocType meta) =>
        meta.Def.Naming.Pattern.StartsWith("field:") && meta.ByName.TryGetValue(meta.Def.Naming.Pattern["field:".Length..], out var f) ? f : null;

    private static readonly System.Text.RegularExpressions.Regex SafeName = new("^[A-Za-z0-9][A-Za-z0-9 ._-]{0,63}$");

    private async Task<string> NameFromFieldAsync(UserContext user, CompiledDocType meta, CompiledField f, Document draft, CancellationToken ct)
    {
        var value = (draft.Data.GetValueOrDefault(f.Name) as string)?.Trim() ?? "";
        if (!SafeName.IsMatch(value))
            throw new ValidationFailedException([new FieldError(f.Name, $"{f.Label} may only contain letters, numbers, spaces, dots, underscores, or hyphens (max 64).")]);
        if (await store.GetAsync(user.TenantId, meta.Name, value, ct) is not null)
            throw new ValidationFailedException([new FieldError(f.Name, $"{f.Label} '{value}' is already in use.")]);
        if (await store.GetDeletedAsync(user.TenantId, meta.Name, value, ct) is not null)
            throw new ValidationFailedException([new FieldError(f.Name,
                $"{f.Label} '{value}' belongs to a document in the Trash. Restore it, or delete it permanently from the Trash first.")]);
        return value;
    }

    private async Task<bool> NameTakenAsync(string tenantId, string docType, string name, CancellationToken ct) =>
        await store.GetAsync(tenantId, docType, name, ct) is not null
        || await store.GetDeletedAsync(tenantId, docType, name, ct) is not null;

    /// <summary>Links to the same DocType (e.g. department parent or manager trees) must not point to the document itself or create a cycle.</summary>
    private static async Task CheckSelfLinkCyclesAsync(DocumentContext ctx, CancellationToken ct)
    {
        foreach (var f in ctx.Meta.Fields.Where(f => f.Def.Type == "Link" && f.Def.LinkTo == ctx.Meta.Name))
        {
            if (ctx.Doc.Data.GetValueOrDefault(f.Name) is not string start) continue;
            if (start == ctx.Doc.Name) { ctx.AddError(f.Name, $"{f.Label} tidak boleh menunjuk dokumen ini sendiri"); continue; }
            var chain = new List<string> { ctx.Doc.Name, start };
            var current = start;
            for (var depth = 0; depth < 100; depth++)
            {
                var parent = await ctx.Lookup.GetAsync(ctx.Meta.Name, current, ct);
                if (parent?.Data.GetValueOrDefault(f.Name) is not string next) break;
                chain.Add(next);
                if (next == ctx.Doc.Name) { ctx.AddError(f.Name, $"{f.Label} membentuk siklus: {string.Join(" → ", chain)}"); break; }
                if (chain.Count(c => c == next) > 1) break; // An existing cycle above this document; it does not involve this document
                current = next;
            }
        }
    }

    /// <summary>An image/file ID must belong to this tenant and have been uploaded by the user, or already belong to this document (including a child-table row).</summary>
    private async Task ValidateImagesAsync(DocumentContext ctx, CancellationToken ct)
    {
        foreach (var f in ctx.Meta.Fields.Where(f => FieldKinds.IsFileField(f.Def.Type)))
        {
            if (ctx.Doc.Data.GetValueOrDefault(f.Name) is not string id || Equals(ctx.Previous?.Data.GetValueOrDefault(f.Name), id)) continue;
            if (!await IsAllowedFileReferenceAsync(ctx, id, ct))
                ctx.AddError(f.Name, $"{f.Label}: {(f.Def.Type == "Image" ? "gambar" : "file")} tidak ditemukan atau bukan milik Anda. Unggah ulang.");
        }

        foreach (var tf in ctx.Meta.Fields.Where(f => f.Def.Type == "Table" && f.Def.ChildDocType is not null))
        {
            if (!Meta.TryGet(tf.Def.ChildDocType!, out var childMeta)) continue;
            var fileFields = childMeta.Fields.Where(cf => FieldKinds.IsFileField(cf.Def.Type)).ToList();
            if (fileFields.Count == 0) continue;

            var rows = ChildRows(ctx.Doc, tf.Name);
            var prevRows = ctx.Previous is null ? [] : ChildRows(ctx.Previous, tf.Name);
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                foreach (var cf in fileFields)
                {
                    if (row.GetValueOrDefault(cf.Name) is not string id || string.IsNullOrWhiteSpace(id)) continue;
                    if (prevRows.Any(pr => Equals(pr.GetValueOrDefault(cf.Name), id))) continue;
                    if (!await IsAllowedFileReferenceAsync(ctx, id, ct))
                        ctx.AddError($"{tf.Name}[{i}].{cf.Name}", $"{cf.Label}: {(cf.Def.Type == "Image" ? "gambar" : "file")} tidak ditemukan atau bukan milik Anda. Unggah ulang.");
                }
            }
        }
    }

    private async Task<bool> IsAllowedFileReferenceAsync(DocumentContext ctx, string id, CancellationToken ct)
    {
        var info = await files.GetInfoAsync(ctx.User.TenantId, id, ct);
        return info is not null && (
            (info.DocName is null && (info.UploadedBy == ctx.User.Id || ctx.User.Id == "system")) ||
            (info.DocType == ctx.Meta.Name && (info.DocName == ctx.Doc.Name || info.DocName == ctx.Doc.AmendedFrom)));
    }

    private static List<Dictionary<string, object?>> ChildRows(Document doc, string tableField) =>
        doc.Data.GetValueOrDefault(tableField) as List<Dictionary<string, object?>> ?? [];

    /// <summary>Checks whether <paramref name="fileId"/> is currently referenced in the given top-level or child-table field path.</summary>
    public static bool HasFieldFile(Document doc, string fieldPath, string fileId)
    {
        var dot = fieldPath.IndexOf('.');
        if (dot < 0) return string.Equals(doc.Data.GetValueOrDefault(fieldPath) as string, fileId, StringComparison.Ordinal);
        var tableField = fieldPath[..dot];
        var childField = fieldPath[(dot + 1)..];
        return ChildRows(doc, tableField).Any(r => string.Equals(r.GetValueOrDefault(childField) as string, fileId, StringComparison.Ordinal));
    }

    private static void ThrowIfErrors(DocumentContext ctx)
    {
        if (ctx.Errors.Count > 0) throw new ValidationFailedException(ctx.Errors.DistinctBy(e => (e.Path, e.Message)).ToList());
    }

    private async Task ApplyFetchFromAsync(DocumentContext ctx, CancellationToken ct)
    {
        foreach (var f in ctx.Meta.Fields.Where(f => f.FetchFrom is not null))
        {
            var (linkField, target) = f.FetchFrom!.Value;
            var linkValue = ctx.Doc.Data.GetValueOrDefault(linkField) as string;
            var linkMeta = ctx.Meta.ByName[linkField];
            var linked = linkValue is null ? null : await ctx.Lookup.GetAsync(linkMeta.Def.LinkTo!, linkValue, ct);
            ctx.Doc.Data[f.Name] = linked?.Data.GetValueOrDefault(target);
        }
    }

    private async Task FinishAsync(DocumentContext ctx, Document doc, UnitOfWork uow, AuditEntry? audit, CancellationToken ct)
    {
        // Newly added or changed image/file references are attached to the document (whose final name is now known); from then on, view access follows document read access.
        if (ctx.Operation is DocumentOperation.Insert or DocumentOperation.Update)
        {
            foreach (var f in ctx.Meta.Fields.Where(f => FieldKinds.IsFileField(f.Def.Type)))
                if (doc.Data.GetValueOrDefault(f.Name) is string id && !Equals(ctx.Previous?.Data.GetValueOrDefault(f.Name), id))
                    await files.AttachAsync(doc.TenantId, id, doc.DocType, doc.Name, f.Name, ct);

            foreach (var tf in ctx.Meta.Fields.Where(f => f.Def.Type == "Table" && f.Def.ChildDocType is not null))
            {
                if (!Meta.TryGet(tf.Def.ChildDocType!, out var childMeta)) continue;
                var fileFields = childMeta.Fields.Where(cf => FieldKinds.IsFileField(cf.Def.Type)).ToList();
                if (fileFields.Count == 0) continue;

                var prevRows = ctx.Previous is null ? [] : ChildRows(ctx.Previous, tf.Name);
                foreach (var row in ChildRows(doc, tf.Name))
                {
                    foreach (var cf in fileFields)
                    {
                        if (row.GetValueOrDefault(cf.Name) is string id && !string.IsNullOrWhiteSpace(id)
                            && !prevRows.Any(pr => Equals(pr.GetValueOrDefault(cf.Name), id)))
                            await files.AttachAsync(doc.TenantId, id, doc.DocType, doc.Name, $"{tf.Name}.{cf.Name}", ct);
                    }
                }
            }
        }
        foreach (var h in handlers.For<IAfterSave>(ctx.Meta.Name)) await h.AfterSaveAsync(ctx, ct);
        RunVisualHooks(ctx.Meta, "AfterSave", CreateHookContext(ctx), ctx.Previous);
        await hooks.RunAsync(DocHookStage.AfterSave,
            CreateHookContext(ctx.Meta, ctx.User, doc, ctx.Previous, ctx.Events, messages: ctx.Messages, extensions: ctx.Extensions), ct);
        ThrowIfErrors(ctx);
        if (audit is not null && ctx.Meta.Def.Document.TrackChanges) uow.Audits.Add(audit);
        uow.Outbox.AddRange(ctx.Events);
        uow.Extensions.AddRange(ctx.Extensions.Select(e => new UnitOfWorkExtension(doc, e)));
        try { await store.CommitAsync(uow, ct); } // External events are processed only after commit through the outbox.
        catch (UnitOfWorkValidationException ex) { throw new ValidationFailedException(ex.Errors); }
        if (uow.Outbox.Count > 0) outboxWake?.Wake();
        doc.TransientMessages.AddRange(ctx.Messages);
        FrogFrameTelemetry.DocumentOperations.Add(1, new KeyValuePair<string, object?>("doctype", doc.DocType), new KeyValuePair<string, object?>("operation", ctx.Operation.ToString()));
    }

    private HookContext CreateHookContext(DocumentContext ctx) =>
        CreateHookContext(ctx.Meta, ctx.User, ctx.Doc, ctx.Previous, ctx.Events, messages: ctx.Messages, extensions: ctx.Extensions);

    private HookContext CreateHookContext(CompiledDocType meta, UserContext user, Document doc, Document? previous,
        List<OutboxMessage> events, string? action = null, string? fromState = null, string? toState = null, List<string>? messages = null,
        List<IUnitOfWorkExtension>? extensions = null)
    {
        IDocumentService docs = new HookDocumentReader(this, user);
        return new HookContext
        {
            User = user, Meta = meta, Doc = doc, Previous = previous,
            Lookup = new HookLookup(docs), Docs = docs, Events = events,
            Messages = messages ?? [],
            Extensions = extensions ?? [],
            Action = action, FromState = fromState, ToState = toState,
        };
    }

    // ---------------- Helpers ----------------

    private static Document CloneWithName(Document d, string name)
    {
        var c = d.Clone();
        return new Document
        {
            DocType = c.DocType, Name = name, TenantId = c.TenantId, Owner = c.Owner, DocStatus = c.DocStatus,
            WorkflowState = c.WorkflowState, Created = c.Created, Modified = c.Modified, ModifiedBy = c.ModifiedBy,
            Version = c.Version, SchemaVersion = c.SchemaVersion, WorkflowVersion = c.WorkflowVersion, Data = c.Data
        };
    }

    /// <summary>Event payload schema version (increment when keys change incompatibly).</summary>
    public const string EventPayloadVersion = "2";

    /// <summary>
    /// Outbox event, written in the same transaction as the document. In addition to identity, it includes the version, status, and
    /// a SNAPSHOT OF THE DATA AT THE TIME OF THE EVENT (the JSON "data" key), so analytical projections (World 2) do not need to reread a document
    /// that may have changed again; the recorded history therefore matches the state at that version.
    /// </summary>
    private OutboxMessage Event(Document doc, string type, UserContext user)
    {
        var now = clock.GetUtcNow();
        return new OutboxMessage
        {
            TenantId = doc.TenantId, Type = type, CreatedAt = now,
            IdempotencyKey = $"{doc.TenantId}:{doc.DocType}:{doc.Name}:v{doc.Version}:{type}",
            Payload = new()
            {
                ["payloadVersion"] = EventPayloadVersion,
                ["docType"] = doc.DocType, ["name"] = doc.Name, ["owner"] = doc.Owner,
                ["actor"] = user.Id, ["actorName"] = user.FullName,
                ["occurredAt"] = now.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["version"] = doc.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["schemaVersion"] = doc.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["docStatus"] = ((int)doc.DocStatus).ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["workflowState"] = doc.WorkflowState,
                ["workflowVersion"] = doc.WorkflowVersion?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["amendedFrom"] = doc.AmendedFrom,
                ["data"] = SerializeEventData(doc),
            }
        };
    }

    /// <summary>Document data for events and webhooks: Password fields are masked, never sent (even encrypted).</summary>
    private string SerializeEventData(Document doc)
    {
        if (!Meta.TryGet(doc.DocType, out var meta) || meta.Fields.All(f => f.Def.Type != "Password"))
            return System.Text.Json.JsonSerializer.Serialize(doc.Data);
        var copy = new Dictionary<string, object?>(doc.Data);
        foreach (var f in meta.Fields.Where(f => f.Def.Type == "Password" && copy.ContainsKey(f.Name)))
            copy[f.Name] = Values.IsEmpty(copy[f.Name]) ? null : PasswordFieldType.Mask;
        return System.Text.Json.JsonSerializer.Serialize(copy);
    }

    private AuditEntry Audit(Document doc, UserContext user, string action, IReadOnlyList<FieldChange> changes) => new()
    {
        TenantId = doc.TenantId, DocType = doc.DocType, DocName = doc.Name, Action = action, Actor = user.FullName,
        At = clock.GetUtcNow(), Changes = changes, SchemaVersion = doc.SchemaVersion
    };

    private static List<FieldChange> Diff(CompiledDocType meta, Document? before, Document after)
    {
        var list = new List<FieldChange>();
        foreach (var f in meta.Fields)
        {
            var o = before?.Data.GetValueOrDefault(f.Name);
            var n = after.Data.GetValueOrDefault(f.Name);
            if (SameValue(o, n)) continue;
            if (f.IsLayout) continue;
            if (f.Def.Type == "Password")
            {
                // The audit trail records that a secret changed, never its (encrypted) value.
                list.Add(new FieldChange(f.Label, Values.IsEmpty(o) ? null : PasswordFieldType.Mask, Values.IsEmpty(n) ? null : PasswordFieldType.Mask, f.Def.PermLevel));
                continue;
            }
            list.Add(new FieldChange(f.Label, Display(o), Display(n), f.Def.PermLevel));
        }
        return list;
    }

    private static string? Display(object? v) => v switch
    {
        null => null,
        List<Dictionary<string, object?>> rows => $"{rows.Count} baris",
        bool b => b ? "Ya" : "Tidak",
        decimal d => d.ToString("#,0.##", CultureInfo.GetCultureInfo("id-ID")),
        _ => Convert.ToString(v, CultureInfo.InvariantCulture)
    };

    private static bool SameValue(object? a, object? b)
    {
        if (a is List<Dictionary<string, object?>> ra && b is List<Dictionary<string, object?>> rb)
            return ra.Count == rb.Count && ra.Zip(rb).All(p =>
                p.First.Keys.Union(p.Second.Keys).Where(k => k != "idx").All(k => SameValue(p.First.GetValueOrDefault(k), p.Second.GetValueOrDefault(k))));
        if (a is null || b is null) return Values.IsEmpty(a) && Values.IsEmpty(b);
        if (a is List<string> la && b is List<string> lb) return la.SequenceEqual(lb, StringComparer.Ordinal);
        return Values.AreEqual(a, b);
    }

    private void RunVisualHooks(CompiledDocType meta, string stage, Framework.Hooks.HookContext context, Document? previous)
    {
        foreach (var hook in meta.Hooks.Where(h => h.Def.Enabled && h.Def.Event == stage))
        {
            if (hook.Def.When is { } condition)
            {
                var current = context.Doc.Data.GetValueOrDefault(condition.Field);
                var matches = condition.Operator switch
                {
                    "Equals" => SameValue(current, hook.ConditionValue),
                    "NotEquals" => !SameValue(current, hook.ConditionValue),
                    "ChangedTo" => previous is not null &&
                        !SameValue(previous.Data.GetValueOrDefault(condition.Field), current) &&
                        SameValue(current, hook.ConditionValue),
                    _ => false
                };
                if (!matches) continue;
            }

            foreach (var action in hook.Def.Actions)
            {
                if (action.Type == "Reject")
                    throw new ValidationFailedException([new FieldError(action.Field ?? "", action.Message!)]);
                if (action.Type == "EmitEvent")
                {
                    var now = clock.GetUtcNow();
                    context.Events.Add(new OutboxMessage
                    {
                        TenantId = context.Doc.TenantId,
                        Type = action.EventType!,
                        IdempotencyKey = $"{context.Doc.TenantId}:{context.Doc.DocType}:{context.Doc.Name}:v{context.Doc.Version}:{hook.Def.Name}:{action.EventType}",
                        Payload = new()
                        {
                            ["docType"] = context.Doc.DocType,
                            ["name"] = context.Doc.Name,
                            ["version"] = context.Doc.Version.ToString(CultureInfo.InvariantCulture),
                            ["actor"] = context.User.Id,
                            ["data"] = SerializeEventData(context.Doc)
                        },
                        CreatedAt = now
                    });
                }
            }
        }
    }
}
