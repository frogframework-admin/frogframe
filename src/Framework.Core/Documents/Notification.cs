namespace Framework.Documents;

/// <summary>
/// An in-app notification of one user. <paramref name="ArchivedAt"/> is set when the user archived it in the Inbox;
/// <paramref name="Category"/> is one of <see cref="NotificationCategories"/> (or an application's own key), null for
/// notifications written before categories existed (see <see cref="NotificationCategories.Of"/>).
/// </summary>
public sealed record Notification(Guid Id, string TenantId, string UserId, string Subject, string Body,
    string? DocType, string? DocName, DateTimeOffset At, bool Read = false,
    DateTimeOffset? ArchivedAt = null, string? Category = null)
{
    public bool IsArchived => ArchivedAt is not null;
}

/// <summary>Categories of notifications written by the framework. Applications may use their own keys.</summary>
public static class NotificationCategories
{
    /// <summary>A document involving the user changed (workflow, application notifications).</summary>
    public const string Document = "document";
    /// <summary>A task was assigned, is due or overdue.</summary>
    public const string Assignment = "assignment";
    /// <summary>The user (or @everyone) was mentioned in a comment. Shown on /mentions, not in the Inbox.</summary>
    public const string Mention = "mention";
    /// <summary>A document was shared with the user.</summary>
    public const string Share = "share";
    /// <summary>A followed document changed.</summary>
    public const string Following = "following";
    /// <summary>A notification rule configured by an administrator fired.</summary>
    public const string Alert = "alert";
    /// <summary>Background tasks, administration summaries and other messages without a document.</summary>
    public const string System = "system";

    /// <summary>
    /// The category of a notification: the stored one, otherwise inferred for older rows (mention by its subject,
    /// <see cref="System"/> without a document, <see cref="Document"/> otherwise).
    /// </summary>
    public static string Of(Notification n)
    {
        if (!string.IsNullOrWhiteSpace(n.Category)) return n.Category;
        if (n.Subject.Contains(" mentioned you in ", StringComparison.Ordinal) ||
            n.Subject.Contains(" mentioned @everyone in ", StringComparison.Ordinal))
            return Mention;
        return string.IsNullOrEmpty(n.DocType) ? System : Document;
    }
}
