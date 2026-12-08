using Framework.Assignments;
using Framework.Documents;
using Framework.Jobs;
using Framework.Metadata;
using Framework.Notifications;
using Framework.Persistence;
using Framework.Security;

namespace Framework.Sharing;

/// <summary>What the acting user may do in the share drawer of one document.</summary>
public sealed record ShareRights(bool CanManage, bool CanGrantWrite, bool CanGrantShare, bool CanGrantElevatedWrite = false);

/// <summary>Optional display metadata for a user (such as employee number, name, and job title) resolved by the host application.</summary>
public sealed record ShareUserInfo(string? DisplayName = null, string? Title = null, string? Department = null, string? EmployeeNumber = null);

/// <summary>Resolves extra display details (such as employee full name and job title) for users shown in the share drawer.</summary>
public interface IShareUserEnricher
{
    Task<IReadOnlyDictionary<string, ShareUserInfo>> EnrichAsync(
        string tenantId,
        IReadOnlyList<UserContext> users,
        CancellationToken ct = default);
}

/// <summary>A share as shown in the drawer, with whether the user's roles let the share take effect.</summary>
public sealed record ShareView(DocShare Share, string UserName, bool HasRoleRead, bool HasRoleWrite, string? Title = null);

/// <summary>A user who can be picked in the share drawer.</summary>
public sealed record ShareCandidate(string UserId, string FullName, bool HasRoleRead, bool HasRoleWrite, bool AlreadyHasAccess, string? Title = null);

/// <summary>
/// Row sharing from the document form. Who may share a document:
/// <list type="bullet">
/// <item>an administrator;</item>
/// <item>the owner of the document;</item>
/// <item>a user whose role scope lets them write the document;</item>
/// <item>a user the document was shared with together with the <c>Share</c> right.</item>
/// </list>
/// Write can only be granted by someone who can write the document, and Share by someone allowed to share it.
/// Every change is written to the document's history and the target user is notified.
/// </summary>
public sealed class DocShareService(
    IDocShareStore shares,
    DocumentService documents,
    IDocumentStore store,
    IMetadataProvider metadata,
    IPermissionService permissions,
    IUserDirectory users,
    INotificationStore notifications,
    TimeProvider clock,
    IShareUserEnricher? enricher = null,
    INotificationLiveFeed? liveFeed = null,
    IAssignmentStore? assignments = null)
{
    public const string AuditShared = "Shared";
    public const string AuditUnshared = "Unshared";
    public const string ShareRevokedCloseNote = "Document share removed";

    private CompiledDocType TopLevel(string docType)
    {
        if (!metadata.Current.TryGet(docType, out var m) || m.Def.IsChild || m.Def.IsSingle)
            throw new DocumentNotFoundException("DocType", docType);
        return m;
    }

    /// <summary>Rights of <paramref name="actor"/> on the share drawer of a document they can read.</summary>
    public async Task<ShareRights> RightsAsync(UserContext actor, string docType, string name, CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        var doc = await documents.GetAsync(actor, docType, name, ct); // read permission, row scope or share
        var own = await shares.FindAsync(actor.TenantId, docType, name, actor.Id, ct);
        return Rights(actor, meta, doc, own);
    }

    private ShareRights Rights(UserContext actor, CompiledDocType meta, Document doc, DocShare? own)
    {
        var roleWrite = permissions.Can(actor, meta, DocActions.Write) && permissions.InScope(actor, meta, DocActions.Write, doc.Owner, doc.Data);
        var shareWrite = own?.CanWrite == true && (permissions.Can(actor, meta, DocActions.Write) || own.ElevatedWrite);
        var canManage = actor.IsAdmin
                        || string.Equals(doc.Owner, actor.Id, StringComparison.OrdinalIgnoreCase)
                        || roleWrite
                        || own?.CanShare == true;
        var canGrantElevatedWrite = canManage && (actor.IsAdmin || roleWrite);
        return new ShareRights(canManage, canManage && (actor.IsAdmin || roleWrite || shareWrite), canManage, canGrantElevatedWrite);
    }

    public async Task<IReadOnlyList<ShareView>> ListAsync(UserContext actor, string docType, string name, CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        await documents.GetAsync(actor, docType, name, ct);
        var list = await shares.ForDocumentAsync(actor.TenantId, docType, name, ct);
        var resolved = new List<(DocShare Share, UserContext? User)>(list.Count);
        foreach (var s in list)
        {
            var u = await users.FindAsync(s.UserId, ct);
            resolved.Add((s, u is not null && u.TenantId == actor.TenantId ? u : null));
        }
        var extra = await EnrichUsersAsync(actor.TenantId, resolved.Where(x => x.User is not null).Select(x => x.User!).ToList(), ct);
        var result = new List<ShareView>(list.Count);
        foreach (var (s, u) in resolved)
        {
            if (u is null)
            {
                result.Add(new ShareView(s, s.UserId, false, false));
                continue;
            }
            var (displayName, title) = ResolveDisplay(u, extra);
            result.Add(new ShareView(s, displayName,
                permissions.Can(u, meta, DocActions.Read),
                permissions.Can(u, meta, DocActions.Write),
                title));
        }
        return result;
    }

    /// <summary>Active users of the tenant except the actor, with whether a share would take effect for them.</summary>
    public async Task<IReadOnlyList<ShareCandidate>> CandidatesAsync(UserContext actor, string docType, string name, CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        var doc = await documents.GetAsync(actor, docType, name, ct);
        var stored = await store.GetAsync(actor.TenantId, docType, name, ct) ?? throw new DocumentNotFoundException(meta.Title, name);
        var candidateUsers = (await users.ListAsync(actor.TenantId, ct))
            .Where(u => !string.Equals(u.Id, actor.Id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var extra = await EnrichUsersAsync(actor.TenantId, candidateUsers, ct);
        return candidateUsers
            .Select(u =>
            {
                var (displayName, title) = ResolveDisplay(u, extra);
                return new ShareCandidate(u.Id, displayName,
                    permissions.Can(u, meta, DocActions.Read), permissions.Can(u, meta, DocActions.Write),
                    string.Equals(u.Id, doc.Owner, StringComparison.OrdinalIgnoreCase) || permissions.InScope(u, meta, DocActions.Read, stored.Owner, stored.Data),
                    title);
            })
            .OrderBy(c => c.FullName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private async Task<IReadOnlyDictionary<string, ShareUserInfo>?> EnrichUsersAsync(
        string tenantId, IReadOnlyList<UserContext> targetUsers, CancellationToken ct)
    {
        if (enricher is null || targetUsers.Count == 0) return null;
        return await enricher.EnrichAsync(tenantId, targetUsers, ct);
    }

    private static (string DisplayName, string? Title) ResolveDisplay(
        UserContext user, IReadOnlyDictionary<string, ShareUserInfo>? extra)
    {
        ShareUserInfo? info = null;
        extra?.TryGetValue(user.Id, out info);
        var displayName = !string.IsNullOrWhiteSpace(info?.DisplayName) ? info.DisplayName! : user.FullName;
        var title = !string.IsNullOrWhiteSpace(info?.Title)
            ? info.Title
            : !string.IsNullOrWhiteSpace(info?.Department)
                ? info.Department
                : user.Attr("department");
        return (displayName, title);
    }

    /// <summary>Shares the document with a user, or changes the rights of an existing share.</summary>
    public Task<DocShare> ShareAsync(UserContext actor, string docType, string name, string userId, bool canWrite, bool canShare, CancellationToken ct = default) =>
        ShareAsync(actor, docType, name, userId, canWrite, canShare, expiresAt: null, ct);

    /// <summary>Shares the document with a user (with an optional or required expiration), or changes the rights of an existing share.</summary>
    public Task<DocShare> ShareAsync(UserContext actor, string docType, string name, string userId, bool canWrite, bool canShare, DateTimeOffset? expiresAt, CancellationToken ct = default) =>
        ShareAsync(actor, docType, name, userId, canWrite, canShare, expiresAt, note: null, notify: true, ct);

    /// <summary>Shares the document with a user (with optional expiration, note, and notification control), or changes the rights of an existing share.</summary>
    public async Task<DocShare> ShareAsync(UserContext actor, string docType, string name, string userId, bool canWrite, bool canShare, DateTimeOffset? expiresAt, string? note, bool notify = true, CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        await documents.GetAsync(actor, docType, name, ct);
        var doc = await store.GetAsync(actor.TenantId, docType, name, ct) ?? throw new DocumentNotFoundException(meta.Title, name);
        var rights = Rights(actor, meta, doc, await shares.FindAsync(actor.TenantId, docType, name, actor.Id, ct));
        if (!rights.CanManage) throw new PermissionDeniedException($"You are not allowed to share {meta.Title} {name}.");
        if (canWrite && !rights.CanGrantWrite) throw new PermissionDeniedException($"You can only share {name} as read-only: you cannot edit it yourself.");
        if (canShare && !rights.CanGrantShare) throw new PermissionDeniedException($"You are not allowed to let others share {name}.");

        var target = (userId ?? "").Trim();
        if (target.Length == 0) throw new InvalidPayloadException("Choose a user to share with.", ["user"]);
        if (string.Equals(target, actor.Id, StringComparison.OrdinalIgnoreCase)) throw new InvalidPayloadException("You cannot share a document with yourself.", ["user"]);
        var u = await users.FindAsync(target, ct);
        if (u is null || u.TenantId != actor.TenantId) throw new InvalidPayloadException($"User '{target}' was not found.", ["user"]);
        if (string.Equals(u.Id, doc.Owner, StringComparison.OrdinalIgnoreCase)) throw new InvalidPayloadException($"{u.FullName} owns this document already.", ["user"]);

        var trimmedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (trimmedNote is { Length: > DocShareLimits.MaxNoteLength })
            throw new InvalidPayloadException($"Note cannot exceed {DocShareLimits.MaxNoteLength} characters.", ["note"]);

        var now = clock.GetUtcNow();
        expiresAt = expiresAt?.ToUniversalTime();
        var targetHasRoleWrite = permissions.Can(u, meta, DocActions.Write);
        var elevatedWrite = canWrite && !targetHasRoleWrite;
        if (elevatedWrite)
        {
            if (!rights.CanGrantElevatedWrite)
                throw new PermissionDeniedException($"You are not allowed to grant temporary edit access to {u.FullName}, because they have no role that can edit {meta.Title}.");
            if (expiresAt is null)
                throw new InvalidPayloadException($"Temporary edit access requires an expiration date (maximum {DocShareLimits.MaxElevatedWriteDays} days).", ["expiresAt"]);
        }
        if (expiresAt is { } exp)
        {
            if (exp <= now)
                throw new InvalidPayloadException("Expiration date must be in the future.", ["expiresAt"]);
            if (elevatedWrite && exp > now.AddDays(DocShareLimits.MaxElevatedWriteDays))
                throw new InvalidPayloadException($"Temporary edit access cannot exceed {DocShareLimits.MaxElevatedWriteDays} days.", ["expiresAt"]);
        }

        var existing = await shares.ForDocumentAsync(actor.TenantId, docType, name, ct);
        var previous = existing.FirstOrDefault(s => string.Equals(s.UserId, u.Id, StringComparison.OrdinalIgnoreCase));
        if (previous is null && existing.Count >= DocShareLimits.MaxSharesPerDocument)
            throw new InvalidPayloadException($"{name} is already shared with {DocShareLimits.MaxSharesPerDocument} users.", ["user"]);

        var share = new DocShare(actor.TenantId, docType, name, u.Id, canWrite, canShare, actor.Id, previous?.SharedAt ?? now, expiresAt, elevatedWrite);
        await shares.UpsertAsync(share, ct);
        var rightsText = RightsText(share);
        var noteSuffix = trimmedNote is not null ? $" — {trimmedNote}" : "";
        await AuditAsync(doc, actor, AuditShared, previous is null
            ? $"Shared with {u.FullName} ({rightsText}){noteSuffix}"
            : $"Share with {u.FullName} changed from {RightsText(previous)} to {rightsText}{noteSuffix}", ct);
        if (notify && previous is null)
        {
            var body = trimmedNote is not null ? $"Access: {rightsText}. {trimmedNote}" : $"Access: {rightsText}.";
            var notification = new Notification(Guid.NewGuid(), actor.TenantId, u.Id, $"{actor.FullName} shared {meta.Title} {name} with you",
                body, docType, name, now, Category: NotificationCategories.Share);
            notifications.Add(notification);
            if (liveFeed is not null)
                await liveFeed.PublishAsync(notification, ct);
        }
        return share;
    }

    /// <summary>Removes a share. Allowed for whoever may manage shares of the document, and for the user it was shared with.</summary>
    public async Task<bool> UnshareAsync(UserContext actor, string docType, string name, string userId, CancellationToken ct = default)
    {
        var meta = TopLevel(docType);
        await documents.GetAsync(actor, docType, name, ct);
        var doc = await store.GetAsync(actor.TenantId, docType, name, ct) ?? throw new DocumentNotFoundException(meta.Title, name);
        var self = string.Equals(userId, actor.Id, StringComparison.OrdinalIgnoreCase);
        if (!self && !Rights(actor, meta, doc, await shares.FindAsync(actor.TenantId, docType, name, actor.Id, ct)).CanManage)
            throw new PermissionDeniedException($"You are not allowed to change the sharing of {meta.Title} {name}.");
        var share = await shares.FindAsync(actor.TenantId, docType, name, userId, ct);
        if (share is null) return false;
        await shares.RemoveAsync(actor.TenantId, docType, name, userId, ct);
        var u = await users.FindAsync(share.UserId, ct);
        await AuditAsync(doc, actor, AuditUnshared, self ? "Left the share" : $"Stopped sharing with {u?.FullName ?? share.UserId}", ct);

        // Cancel open assignments on this document if the user no longer has read access after unsharing.
        if (assignments is not null && u is not null
            && !await permissions.CanAccessAsync(shares, u, meta, DocActions.Read, doc, ct, clock))
        {
            var openAssignments = await assignments.QueryAsync(new AssignmentQuery(
                actor.TenantId,
                AssignedTo: u.Id,
                Statuses: [AssignmentStatus.Open],
                DocType: docType,
                DocName: name), ct);
            var now = clock.GetUtcNow();
            foreach (var a in openAssignments)
            {
                var updated = a with
                {
                    Status = AssignmentStatus.Cancelled,
                    ClosedAt = now,
                    ClosedBy = actor.Id,
                    CloseNote = ShareRevokedCloseNote
                };
                if (await assignments.UpdateAsync(updated, a.Version, ct))
                    await AuditAsync(doc, actor, AssignmentAuditActions.Cancelled, $"Assignment for {u.FullName} cancelled ({ShareRevokedCloseNote})", ct);
            }
        }
        return true;
    }

    private static string RightsText(DocShare s)
    {
        var baseRights = s.CanWrite ? (s.CanShare ? "read, write, share" : "read, write") : s.CanShare ? "read, share" : "read";
        if (s.ElevatedWrite) baseRights += " — temporary edit";
        if (s.ExpiresAt is { } exp) baseRights += $", expires {exp.ToUniversalTime():yyyy-MM-dd HH:mm} UTC";
        return baseRights;
    }

    private async Task AuditAsync(Document doc, UserContext actor, string action, string comment, CancellationToken ct)
    {
        var uow = new UnitOfWork();
        uow.Audits.Add(new AuditEntry
        {
            TenantId = doc.TenantId, DocType = doc.DocType, DocName = doc.Name, Action = action, Actor = actor.FullName,
            At = clock.GetUtcNow(), Comment = comment, SchemaVersion = doc.SchemaVersion,
        });
        await store.CommitAsync(uow, ct);
    }
}

/// <summary>Removes the shares of a permanently deleted document (kept while it is in the Trash, so a restore keeps them).</summary>
public sealed class DocShareCleanupHandler(IDocShareStore shares) : IEventHandler
{
    public bool CanHandle(string eventType) => eventType == EventTypes.DocumentPurged;

    public async Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        var docType = message.Payload.GetValueOrDefault("docType");
        var docName = message.Payload.GetValueOrDefault("name");
        if (string.IsNullOrWhiteSpace(docType) || string.IsNullOrWhiteSpace(docName)) return;
        await shares.RemoveDocumentAsync(message.TenantId, docType, docName, ct);
    }
}
