namespace Framework.Jobs;

/// <summary>
/// Central catalog of document lifecycle and workflow event type names dispatched to the transactional outbox.
/// </summary>
public static class EventTypes
{
    public const string DocumentInserted = "document.inserted";
    public const string DocumentUpdated = "document.updated";
    /// <summary>A document was moved to the Trash (soft delete). It can still be restored.</summary>
    public const string DocumentDeleted = "document.deleted";
    /// <summary>A document was restored from the Trash.</summary>
    public const string DocumentRestored = "document.restored";
    /// <summary>A document was permanently deleted from the Trash. Cleanup handlers listen to this event.</summary>
    public const string DocumentPurged = "document.purged";
    /// <summary>
    /// A document was renamed. The payload carries both names, so a subscriber holding the old one can follow it.
    /// Anything already sent out under the old name (webhooks, exports, printed documents) keeps it.
    /// </summary>
    public const string DocumentRenamed = "document.renamed";
    public const string DocumentAmended = "document.amended";
    public const string WorkflowTransitioned = "workflow.transitioned";

    public const string DocumentSubmit = "document.submit";
    public const string DocumentCancel = "document.cancel";
    public const string CommentAdded = "document.comment";
    public const string AssignmentChanged = "document.assignment";

    /// <summary>
    /// Generates a standardized lowercase event name for document actions, e.g. "document.submit", "document.cancel".
    /// </summary>
    public static string DocumentAction(string action) => $"document.{action.Trim().ToLowerInvariant()}";

    /// <summary>
    /// All standard lifecycle events recognized by the core platform.
    /// </summary>
    public static readonly IReadOnlyList<string> All =
    [
        DocumentInserted,
        DocumentUpdated,
        DocumentDeleted,
        DocumentRestored,
        DocumentPurged,
        DocumentAmended,
        WorkflowTransitioned,
        DocumentSubmit,
        DocumentCancel,
        CommentAdded,
        AssignmentChanged
    ];
}

