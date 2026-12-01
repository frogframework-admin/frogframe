using System.Globalization;
using System.Text.Json;
using Framework.Documents;
using Framework.Hooks;
using Framework.Metadata;
using Framework.Security;

namespace Apps.Erp.Hooks;

public sealed class ProcessModel { }

/// <summary>
/// Process models (BPMN): the diagram JSON must parse; the model summary (lanes, steps, errors, warnings) is computed
/// on every save; while a model is In Review only a process owner may change it; a model with modeling errors cannot
/// go to review or be published; publishing stamps who and when; amending a retired model starts the next revision.
/// The checks include the tenant's modeling conventions and process dictionary (<see cref="ProcessConventionsService"/>),
/// and the dictionary entries the diagram uses are kept in <c>dictionary_refs</c> for where-used lookups.
/// </summary>
public sealed class ProcessModelHook(TimeProvider clock, ProcessConventionsService conventions)
    : IBeforeValidate<ProcessModel>, IBeforeTransition<ProcessModel>, IOnAmend<ProcessModel>
{
    public const string StateDraft = "Draft";
    public const string StateInReview = "In Review";
    public const string StatePublished = "Published";

    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        var prev = c.Previous;
        var diagramChanged = prev is not null && !Equals(prev.Data.GetValueOrDefault("diagram"), d.GetValueOrDefault("diagram"));
        if (diagramChanged && prev!.WorkflowState == StateInReview && !IsOwner(c.User))
            throw Errors.One("diagram", "This process model is in review. Ask the process owner to return it to you before changing the diagram");

        var model = ParseOrThrow(d.Str("diagram"));
        if (d.Str("diagram") is null) d["diagram"] = ProcessGraph.Serialize(model); // new documents start from the template
        Summarize(d, model, await conventions.LoadAsync(c.Doc.TenantId, ct));
        if (d.GetValueOrDefault("revision") is null) d["revision"] = 1L;
    }

    public async Task BeforeTransitionAsync(HookContext c, CancellationToken ct)
    {
        if (c.ToState is StateInReview or StatePublished)
        {
            var model = ParseOrThrow(c.Doc.Data.Str("diagram"));
            var rules = await conventions.LoadAsync(c.Doc.TenantId, ct);
            var errors = ProcessGraph.Check(model, rules).Where(i => i.Severity == ProcessGraph.Severity.Error).ToList();
            if (errors.Count > 0)
                throw new ValidationFailedException(errors.Take(10).Select(e => new FieldError("diagram", e.Message)).ToList());
            Summarize(c.Doc.Data, model, rules);
        }
        if (c.ToState == StatePublished)
        {
            c.Doc.Data["published_on"] = clock.GetUtcNow().ToUniversalTime().ToString(DatetimeFieldType.Format, CultureInfo.InvariantCulture);
            c.Doc.Data["published_by"] = string.IsNullOrWhiteSpace(c.User.FullName) ? c.User.Id : c.User.FullName;
        }
    }

    public Task OnAmendAsync(HookContext c, Document amendedDraft, CancellationToken ct)
    {
        var d = amendedDraft.Data;
        d["revision"] = (long)Math.Max(1m, c.Doc.Data.Dec("revision")) + 1;
        d["published_on"] = null;
        d["published_by"] = null;
        return Task.CompletedTask;
    }

    public static bool IsOwner(UserContext user) =>
        user.Roles.Contains(ErpRoles.BpmProcessOwner) || user.Roles.Contains(UserContext.SystemManager);

    private static ProcessDef ParseOrThrow(string? json)
    {
        try { return ProcessGraph.Parse(json); }
        catch (JsonException ex) { throw Errors.One("diagram", $"The diagram could not be read: {ex.Message}"); }
    }

    private static void Summarize(IDictionary<string, object?> d, ProcessDef model, ProcessConventions rules)
    {
        var issues = ProcessGraph.Check(model, rules);
        var refs = ProcessGraph.PackReferences(model);
        d["dictionary_refs"] = refs.Length == 0 ? null : refs;
        var search = ProcessGraph.SearchText(model, rules.Dictionary);
        d["search_text"] = search.Length == 0 ? null : search;
        d["lane_count"] = (long)model.Lanes.Count;
        d["step_count"] = (long)model.Nodes.Count(n => !ProcessKinds.IsEvent(n.Kind));
        d["error_count"] = (long)issues.Count(i => i.Severity == ProcessGraph.Severity.Error);
        d["warning_count"] = (long)issues.Count(i => i.Severity == ProcessGraph.Severity.Warning);
    }
}
