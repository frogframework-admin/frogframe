using Framework.Documents;
using Framework.Metadata;

namespace Framework.Mining;

/// <summary>
/// Reads the audit trail of one DocType for process mining. Implemented by the document stores; one query for many
/// documents instead of one per document.
/// </summary>
public interface IAuditLogReader
{
    /// <summary>
    /// Audit entries of <paramref name="docType"/> for the given documents, at or after <paramref name="from"/>,
    /// oldest first, at most <paramref name="limit"/> entries.
    /// </summary>
    Task<IReadOnlyList<AuditEntry>> ReadAuditAsync(string tenantId, string docType, IReadOnlyCollection<string> names,
        DateTimeOffset? from, int limit, CancellationToken ct = default);
}

/// <summary>How audit entries become activities (see <see cref="AuditEventLog.FromAudit"/>).</summary>
/// <param name="StatusField">Optional Select field whose changes are activities too, for DocTypes that track progress in a status field instead of a workflow.</param>
/// <param name="IncludeCreated">Creation is an activity ("Created").</param>
/// <param name="IncludeAmended">Amending (the first event of the new revision) is an activity ("Amended").</param>
public sealed record EventLogOptions(string? StatusField = null, bool IncludeCreated = true, bool IncludeAmended = true);

/// <summary>Turns the audit trail of documents into an event log (case = document, activity = what happened).</summary>
public static class AuditEventLog
{
    public const string Created = "Created";
    public const string Submitted = "Submitted";
    public const string Cancelled = "Cancelled";
    public const string Amended = "Amended";

    /// <summary>Audit action of a new document ("Dibuat", "Dibuat lewat impor …", or "Created through import …").</summary>
    private const string InsertActionPrefix = "Dibuat";
    private const string CreatedActionPrefix = "Created";
    private const string UpdateAction = "Diubah";

    private static bool IsInsertAction(string action) =>
        action.StartsWith(InsertActionPrefix, StringComparison.Ordinal)
        || action.StartsWith(CreatedActionPrefix, StringComparison.Ordinal);

    /// <summary>
    /// One event per meaningful audit entry: creation → "Created"; a workflow transition → the state reached
    /// (e.g. "Approved"); submit / cancel without a workflow → "Submitted" / "Cancelled"; amend → "Amended"; a change
    /// of <see cref="EventLogOptions.StatusField"/> → its new value. Edits, comments, prints and deletions are left out.
    /// </summary>
    public static IEnumerable<MiningEvent> FromAudit(IEnumerable<AuditEntry> audit, EventLogOptions? options = null)
    {
        var o = options ?? new EventLogOptions();
        foreach (var a in audit.OrderBy(a => a.At).ThenBy(a => a.Id))
        {
            string? activity = null;
            if (!string.IsNullOrWhiteSpace(a.ToState)) activity = a.ToState;
            else if (IsInsertAction(a.Action)) activity = o.IncludeCreated ? Created : null;
            else if (string.Equals(a.Action, DocActions.Submit, StringComparison.OrdinalIgnoreCase)) activity = Submitted;
            else if (string.Equals(a.Action, DocActions.Cancel, StringComparison.OrdinalIgnoreCase)) activity = Cancelled;
            else if (string.Equals(a.Action, "Amend", StringComparison.OrdinalIgnoreCase)) activity = o.IncludeAmended ? Amended : null;

            if (activity is not null) yield return new MiningEvent(a.DocName, activity, a.At, a.Actor);

            // Status field changes (updates, and the initial value on creation).
            if (o.StatusField is { Length: > 0 } sf && (a.Action == UpdateAction || IsInsertAction(a.Action)))
                foreach (var c in a.Changes.Where(c => c.Field == sf && !string.IsNullOrWhiteSpace(c.New) && c.New != c.Old))
                    yield return new MiningEvent(a.DocName, c.New!, a.At, a.Actor);
        }
    }

    /// <summary>Activities a DocType can produce: Created, its workflow states (or Submitted/Cancelled), Amended, status options.</summary>
    public static IReadOnlyList<string> PossibleActivities(DocTypeDef def, WorkflowDef? workflow, string? statusField = null)
    {
        var list = new List<string> { Created };
        if (workflow is not null) list.AddRange(workflow.States.Select(s => s.Name));
        else
        {
            if (def.Document.AllowSubmit) list.Add(Submitted);
            if (def.Document.AllowCancel) list.Add(Cancelled);
        }
        if (def.Document.AllowAmend) list.Add(Amended);
        if (statusField is not null && def.Fields.FirstOrDefault(f => f.Name == statusField)?.Options is { } opts) list.AddRange(opts);
        return list.Distinct(StringComparer.Ordinal).ToList();
    }
}
