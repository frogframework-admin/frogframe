using Framework.Assignments;
using Framework.Documents;
using Framework.Files;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Framework.Web.Home;

namespace Framework.Web.Inbox;

/// <summary>Number of items per Inbox folder, and of the related pages that stay separate (tasks, mentions).</summary>
public sealed record InboxCounts(int Approvals, int UnreadNotifications, int OpenTasks, int UnreadMentions, int Delegated = 0);

/// <summary>The approval queue of a colleague who is out of office and delegated it to the user.</summary>
public sealed record InboxDelegatedQueue(InboxDelegator Delegator, IReadOnlyList<HomeApprovalItem> Items);

/// <summary>How a notification category is shown in the Inbox: translation key of its label, and a Lucide icon.</summary>
public sealed record InboxCategoryInfo(string Key, string Label, string Icon);

/// <summary>
/// Labels and icons of notification categories (<see cref="NotificationCategories"/>). Applications that write
/// notifications with their own category register it at startup, e.g.
/// <c>InboxCategories.Register("leave", "Leave", "plane")</c>; unregistered keys show with a generic icon.
/// </summary>
public static class InboxCategories
{
    private static readonly object Gate = new();
    private static List<InboxCategoryInfo> _registered = [];

    private static readonly InboxCategoryInfo[] Builtin =
    [
        new(NotificationCategories.Document, "Documents", "file-text"),
        new(NotificationCategories.Assignment, "Assignments", "list-checks"),
        new(NotificationCategories.Share, "Shared with me", "share-2"),
        new(NotificationCategories.Following, "Following", "eye"),
        new(NotificationCategories.Alert, "Alerts", "bell-ring"),
        new(NotificationCategories.System, "System", "settings"),
    ];

    /// <summary>Adds (or replaces) an application's category.</summary>
    public static void Register(string key, string label, string icon = "tag")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (Gate)
        {
            var next = _registered.Where(c => !string.Equals(c.Key, key, StringComparison.Ordinal)).ToList();
            next.Add(new InboxCategoryInfo(key, string.IsNullOrWhiteSpace(label) ? key : label, string.IsNullOrWhiteSpace(icon) ? "tag" : icon));
            _registered = next;
        }
    }

    /// <summary>Removes the application registrations (tests).</summary>
    public static void ResetRegistrations()
    {
        lock (Gate) _registered = [];
    }

    /// <summary>Built-in categories first, then the registered ones, in registration order.</summary>
    public static IReadOnlyList<InboxCategoryInfo> All
    {
        get
        {
            var registered = _registered;
            return Builtin.Where(b => registered.All(r => r.Key != b.Key)).Concat(registered).ToList();
        }
    }

    public static InboxCategoryInfo Describe(string key)
    {
        var registered = _registered;
        return registered.FirstOrDefault(c => c.Key == key)
            ?? Builtin.FirstOrDefault(c => c.Key == key)
            ?? new InboxCategoryInfo(key, key.Length == 0 ? "Other" : char.ToUpperInvariant(key[0]) + key[1..], "tag");
    }
}

/// <summary>One field of the document summary in the reading pane.</summary>
public sealed record InboxField(string Label, string Value);

/// <summary>A comment from the document's timeline, newest first.</summary>
public sealed record InboxComment(string Author, string Text, DateTimeOffset At);

/// <summary>A workflow transition or user comment from the document's audit trail, newest first.</summary>
public sealed record InboxTimelineItem(
    string Actor,
    string Action,
    string? FromState,
    string? ToState,
    string? Text,
    DateTimeOffset At,
    bool IsWorkflowStep);

/// <summary>An open task assignment on the document shown in the Inbox reading pane.</summary>
public sealed record InboxAssignmentItem(
    string Assignee,
    string AssignedBy,
    DateOnly? DueDate,
    AssignmentPriority Priority,
    string? Description,
    bool IsOverdue,
    bool IsDueToday);

/// <summary>
/// The reading pane of a document: what it is, where it stands in its workflow, who it waits on, its attachments,
/// active assignments, approval/comment timeline, and the workflow actions the user may take now.
/// </summary>
public sealed record InboxDocumentDetail(
    CompiledDocType Meta,
    Document Doc,
    string? Party,
    string? Summary,
    string? Amount,
    IReadOnlyList<InboxField> Fields,
    PendingApprovalInfo? Approval,
    IReadOnlyList<InboxComment> Comments,
    IReadOnlyList<ActionView> Actions,
    IReadOnlyList<AttachmentRecord>? Attachments = null,
    IReadOnlyList<InboxTimelineItem>? Timeline = null,
    IReadOnlyList<InboxAssignmentItem>? OpenAssignments = null);

/// <summary>
/// Data of the Inbox page (/inbox): decisions waiting for the user (approval queue), notifications (mentions excluded:
/// they have their own page), counts of the related pages, and a document's reading pane. Workflow actions go through
/// <see cref="DocumentService.RunActionAsync"/>, with the same permission and version checks as the document form.
/// </summary>
public sealed class InboxService(
    HomeFeed feed,
    DocumentService docs,
    IMetadataProvider metadata,
    AssignmentService assignments,
    INotificationStore notifications,
    TimeProvider clock,
    InboxPreferences preferences,
    IUserAccountRepository? users = null,
    AttachmentService? attachments = null,
    IInboxSenderResolver? senderResolver = null)
{
    /// <summary>Fields shown in the summary list besides the party, title and amount.</summary>
    public const int MaxSummaryFields = 6;

    /// <summary>Comments shown in the compact summary.</summary>
    public const int MaxComments = 3;

    /// <summary>Maximum workflow decisions and comments shown in the reading pane timeline.</summary>
    public const int MaxTimelineItems = 12;

    public Task<IReadOnlyList<HomeApprovalItem>> ApprovalsAsync(UserContext user, CancellationToken ct = default) =>
        feed.ApprovalQueueAsync(user, ct);

    public Task<IReadOnlyDictionary<Guid, InboxSender>> ResolveNotificationSendersAsync(
        UserContext user, IReadOnlyList<Notification> items, CancellationToken ct = default) =>
        senderResolver is not null && items.Count > 0
            ? senderResolver.ResolveNotificationsAsync(user, items, ct)
            : Task.FromResult<IReadOnlyDictionary<Guid, InboxSender>>(new Dictionary<Guid, InboxSender>());

    public Task<IReadOnlyDictionary<(string DocType, string DocName), InboxSender>> ResolveApprovalSendersAsync(
        UserContext user, IEnumerable<HomeApprovalItem> items, CancellationToken ct = default)
    {
        var docsList = items.Select(i => i.Doc).DistinctBy(d => (d.DocType, d.Name)).ToList();
        return senderResolver is not null && docsList.Count > 0
            ? senderResolver.ResolveDocumentsAsync(user, docsList, ct)
            : Task.FromResult<IReadOnlyDictionary<(string DocType, string DocName), InboxSender>>(
                new Dictionary<(string DocType, string DocName), InboxSender>());
    }

    /// <summary>True when the notification store keeps "mark as unread" and the archive (the Inbox hides them otherwise).</summary>
    public bool SupportsArchive => notifications.SupportsArchive;

    /// <summary>The user's notifications in the Inbox, newest first: not archived, without mentions (those are on /mentions).</summary>
    public IReadOnlyList<Notification> Notifications(UserContext user) =>
        All(user).Where(n => !n.IsArchived).ToList();

    /// <summary>The user's archived notifications, newest first (mentions excluded).</summary>
    public IReadOnlyList<Notification> Archived(UserContext user) =>
        All(user).Where(n => n.IsArchived).ToList();

    private IEnumerable<Notification> All(UserContext user) =>
        notifications.ForUser(user.TenantId, user.Id)
            .Where(n => !DocumentComments.IsMentionNotification(n))
            .OrderByDescending(n => n.At);

    public InboxPreferences Preferences => preferences;

    public async Task<InboxCounts> CountsAsync(UserContext user, int approvals, CancellationToken ct = default, int delegated = 0)
    {
        var settings = await preferences.GetAsync(user, ct);
        var (unread, unreadMentions) = Unread(user, settings);
        int openTasks;
        try { openTasks = (await assignments.CountMyTasksAsync(user, ct)).Open; }
        catch (Exception ex) when (ex is not OperationCanceledException) { openTasks = 0; }
        return new InboxCounts(approvals, unread, openTasks, unreadMentions, delegated);
    }

    /// <summary>
    /// Unread counts for the sidebar badges: notifications in the Inbox (not archived, not muted) and mentions. Uses the
    /// settings cached on this server, so it can be called on every render.
    /// </summary>
    public (int Notifications, int Mentions) UnreadBadges(UserContext user) => Unread(user, preferences.Cached(user));

    private (int Notifications, int Mentions) Unread(UserContext user, InboxSettings settings)
    {
        var all = notifications.ForUser(user.TenantId, user.Id);
        var mentions = all.Count(n => !n.Read && DocumentComments.IsMentionNotification(n));
        var unread = all.Count(n => !n.Read && !n.IsArchived && !DocumentComments.IsMentionNotification(n)
            && !settings.IsMuted(NotificationCategories.Of(n)));
        return (unread, mentions);
    }

    /// <summary>
    /// Approval queues of colleagues who are out of office today and delegated them to the user (see
    /// <see cref="InboxPreferences"/>). Documents also in the user's own queue are left out.
    /// </summary>
    public async Task<IReadOnlyList<InboxDelegatedQueue>> DelegatedAsync(UserContext user, IReadOnlyList<HomeApprovalItem> own, CancellationToken ct = default)
    {
        var mine = own.Select(i => (i.Meta.Name, i.Doc.Name)).ToHashSet();
        var result = new List<InboxDelegatedQueue>();
        foreach (var d in await preferences.DelegatorsAsync(user, ct))
        {
            IReadOnlyList<HomeApprovalItem> items;
            try { items = await feed.ApprovalQueueAsync(d.User, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { items = []; }
            var rest = items.Where(i => !mine.Contains((i.Meta.Name, i.Doc.Name))).ToList();
            result.Add(new InboxDelegatedQueue(d, rest));
        }
        return result;
    }

    public void MarkRead(UserContext user, Notification n)
    {
        if (!n.Read) notifications.MarkRead(user.TenantId, user.Id, n.Id);
    }

    /// <summary>
    /// Marks notifications read or unread; returns how many changed. Ids of other users' notifications are ignored by the
    /// store. Marking unread needs <see cref="SupportsArchive"/>.
    /// </summary>
    public int SetRead(UserContext user, IEnumerable<Notification> items, bool read)
    {
        var changed = 0;
        foreach (var n in items.Where(n => n.Read != read))
        {
            if (read) notifications.MarkRead(user.TenantId, user.Id, n.Id);
            else notifications.MarkUnread(user.TenantId, user.Id, n.Id);
            changed++;
        }
        return changed;
    }

    /// <summary>Archives notifications (they are also marked read) or brings them back to the Inbox; returns how many changed.</summary>
    public int SetArchived(UserContext user, IEnumerable<Notification> items, bool archived)
    {
        var at = archived ? clock.GetUtcNow() : (DateTimeOffset?)null;
        var changed = 0;
        foreach (var n in items.Where(n => n.IsArchived != archived))
        {
            notifications.SetArchived(user.TenantId, user.Id, n.Id, at);
            changed++;
        }
        return changed;
    }

    /// <summary>Marks every unread notification of the Inbox as read (mentions keep their own state).</summary>
    public int MarkAllRead(UserContext user)
    {
        var unread = Notifications(user).Where(n => !n.Read).ToList();
        foreach (var n in unread) notifications.MarkRead(user.TenantId, user.Id, n.Id);
        return unread.Count;
    }

    /// <summary>
    /// The reading pane of a document, or null when it (or its DocType) no longer exists. Throws when the user may not read it
    /// (the page shows the reason).
    /// </summary>
    public async Task<InboxDocumentDetail?> DetailAsync(UserContext user, string docType, string docName, CancellationToken ct = default)
    {
        Document doc;
        try { doc = await docs.GetAsync(user, docType, docName, ct); }
        catch (DocumentNotFoundException) { return null; }

        var meta = metadata.Current.Get(docType);
        var (party, summary, amount) = HomeFeed.Describe(meta, doc);

        var skip = new HashSet<string>(StringComparer.Ordinal);
        if (meta.Def.ListView.TitleField is { } tf) skip.Add(tf);
        var fields = meta.Fields
            .Where(f => f.Def.InListView && !skip.Contains(f.Name) && f.Def.Type is not ("Table" or "Table MultiSelect" or "Attach" or "Attach Image" or "Signature"))
            .Select(f => (Field: f, Value: doc.Get(f.Name)))
            .Where(x => x.Value is not null && x.Value.ToString() is { Length: > 0 })
            .Select(x => new InboxField(x.Field.Label, Fmt.Value(x.Field, x.Value, doc.Data)))
            .Where(x => x.Value != "—" && x.Value != party && x.Value != amount)
            .Take(MaxSummaryFields)
            .ToList();

        PendingApprovalInfo? approval = null;
        if (meta.Workflow is not null)
        {
            try { approval = await docs.GetPendingApprovalAsync(user, doc, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { approval = null; }
        }

        Dictionary<string, string>? names = null;
        async Task<Dictionary<string, string>> UserNamesAsync() =>
            names ??= users is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : (await users.ListAsync(user.TenantId, ct)).ToDictionary(u => u.Id, u => u.FullName, StringComparer.Ordinal);
        string DisplayUser(Dictionary<string, string> map, string id) =>
            map.GetValueOrDefault(id) is { Length: > 0 } n ? n : id;

        IReadOnlyList<InboxComment> comments = [];
        IReadOnlyList<InboxTimelineItem> timeline = [];
        try
        {
            var audit = await docs.GetAuditAsync(user, docType, docName, ct);
            var latestComments = audit.Where(a => a.Action == AuditActions.Comment && !string.IsNullOrWhiteSpace(a.Comment))
                .OrderByDescending(a => a.At).Take(MaxComments).ToList();
            var timelineEntries = audit
                .Where(a => (a.Action == AuditActions.Comment && !string.IsNullOrWhiteSpace(a.Comment))
                    || (a.FromState is not null && a.ToState is not null))
                .OrderByDescending(a => a.At)
                .Take(MaxTimelineItems)
                .ToList();
            if (latestComments.Count > 0 || timelineEntries.Count > 0)
            {
                var map = await UserNamesAsync();
                comments = latestComments.Select(a => new InboxComment(DisplayUser(map, a.Actor), a.Comment!, a.At)).ToList();
                timeline = timelineEntries.Select(a => new InboxTimelineItem(
                    DisplayUser(map, a.Actor),
                    a.Action,
                    a.FromState,
                    a.ToState,
                    string.IsNullOrWhiteSpace(a.Comment) ? null : a.Comment,
                    a.At,
                    a.FromState is not null && a.ToState is not null)).ToList();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            comments = [];
            timeline = [];
        }

        IReadOnlyList<AttachmentRecord> docAttachments = [];
        if (attachments is not null && !meta.Def.IsSingle)
        {
            try { docAttachments = await attachments.ListAsync(user, docType, docName, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { docAttachments = []; }
        }

        IReadOnlyList<InboxAssignmentItem> openAssignments = [];
        if (!meta.Def.IsSingle)
        {
            try
            {
                var allAssignments = await assignments.ListForDocumentAsync(user, docType, docName, ct);
                var open = allAssignments.Where(a => a.Status == AssignmentStatus.Open).ToList();
                if (open.Count > 0)
                {
                    var map = await UserNamesAsync();
                    var today = assignments.Today;
                    openAssignments = open.Select(a => new InboxAssignmentItem(
                        DisplayUser(map, a.AssignedTo),
                        DisplayUser(map, a.AssignedBy),
                        a.DueDate,
                        a.Priority,
                        a.Description,
                        a.IsOverdue(today),
                        a.IsDueToday(today))).ToList();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { openAssignments = []; }
        }

        IReadOnlyList<ActionView> actions = [];
        try { actions = await docs.AvailableActionsAsync(user, doc, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { actions = []; }

        return new InboxDocumentDetail(meta, doc, party, summary, amount, fields, approval, comments, actions,
            docAttachments, timeline, openAssignments);
    }

    /// <summary>Runs a workflow action on the version the user is looking at (a newer version fails with a conflict).</summary>
    public Task<Document> RunAsync(UserContext user, Document doc, string docType, string action, string? comment, CancellationToken ct = default) =>
        docs.RunActionAsync(user, docType, doc.Name, action, doc.Version, string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(), ct);
}
