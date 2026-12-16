using Framework.Documents;
using Framework.Notifications;
using Framework.Persistence;
using Framework.Security;
using Framework.Web.Services;

namespace Framework.Web.Inbox;

/// <summary>Display metadata for the sender of an Inbox notification or approval item.</summary>
public sealed record InboxSender(string Name, string Initials, string? PhotoUrl);

/// <summary>
/// Resolves sender name, initials, and avatar photo URL for Inbox notifications and approval documents.
/// Default implementation reads <see cref="UserAccount"/> profiles; domain modules such as ERP
/// replace it to include Employee names and profile photos.
/// </summary>
public interface IInboxSenderResolver
{
    Task<IReadOnlyDictionary<Guid, InboxSender>> ResolveNotificationsAsync(
        UserContext viewer,
        IReadOnlyList<Notification> notifications,
        CancellationToken ct = default);

    Task<IReadOnlyDictionary<(string DocType, string DocName), InboxSender>> ResolveDocumentsAsync(
        UserContext viewer,
        IReadOnlyList<Document> docs,
        CancellationToken ct = default);
}

/// <summary>Shared formatting and heuristic helpers for sender resolution.</summary>
public static class InboxSenderHelpers
{
    public static readonly InboxSender SystemSender = new("FrogFrame System", "FF", null);

    public static string Initials(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        var parts = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return "?";
        if (parts.Length == 1)
            return parts[0].Length >= 2
                ? parts[0][..2].ToUpperInvariant()
                : parts[0][..1].ToUpperInvariant();
        return string.Concat(char.ToUpperInvariant(parts[0][0]), char.ToUpperInvariant(parts[^1][0]));
    }

    public static string? PhotoUrl(string? fileId) =>
        string.IsNullOrWhiteSpace(fileId) ? null : FileAccessService.Url(FileSource.Field, fileId);

    public static bool IsSystemActor(string? actor) =>
        string.IsNullOrWhiteSpace(actor)
        || string.Equals(actor, "system", StringComparison.OrdinalIgnoreCase);

    public static bool IsApprovalPrompt(Notification n) =>
        n.Subject.Contains("awaits your approval", StringComparison.OrdinalIgnoreCase)
        || n.Subject.Contains("delegated to you", StringComparison.OrdinalIgnoreCase)
        || n.Subject.Contains("for your approval", StringComparison.OrdinalIgnoreCase)
        || n.Body.Contains("waiting for your decision", StringComparison.OrdinalIgnoreCase);

    public static bool IsActivityNotification(Notification n) =>
        string.Equals(n.Category, NotificationCategories.Following, StringComparison.OrdinalIgnoreCase)
        || string.Equals(n.Category, NotificationCategories.Mention, StringComparison.OrdinalIgnoreCase)
        || string.Equals(n.Category, NotificationCategories.Assignment, StringComparison.OrdinalIgnoreCase)
        || string.Equals(n.Category, NotificationCategories.Share, StringComparison.OrdinalIgnoreCase)
        || n.Subject.Contains(" commented", StringComparison.OrdinalIgnoreCase)
        || n.Subject.Contains(" mentioned", StringComparison.OrdinalIgnoreCase)
        || n.Subject.Contains(" assigned", StringComparison.OrdinalIgnoreCase)
        || n.Subject.Contains(" shared", StringComparison.OrdinalIgnoreCase);

    public static string? ExtractSubjectPersonName(Notification n)
    {
        // Matches "{Title} from {Person} awaits your approval"
        const string fromToken = " from ";
        const string awaitsToken = " awaits your approval";
        var fromIdx = n.Subject.IndexOf(fromToken, StringComparison.OrdinalIgnoreCase);
        var awaitsIdx = n.Subject.IndexOf(awaitsToken, StringComparison.OrdinalIgnoreCase);
        if (fromIdx > 0 && awaitsIdx > fromIdx + fromToken.Length)
        {
            var candidate = n.Subject[(fromIdx + fromToken.Length)..awaitsIdx].Trim();
            if (candidate.Length > 0) return candidate;
        }
        return null;
    }

    public static TAccount? MatchLeadingUser<TAccount>(
        string subject,
        IEnumerable<TAccount> accounts,
        Func<TAccount, string?> getName) where TAccount : class
    {
        foreach (var account in accounts)
        {
            var name = getName(account)?.Trim();
            if (string.IsNullOrWhiteSpace(name) || name.Length < 2) continue;
            if (subject.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase))
                return account;
        }
        return null;
    }

    public static InboxSender FromUserAccount(UserAccount account)
    {
        var name = !string.IsNullOrWhiteSpace(account.FullName) ? account.FullName : account.Id;
        return new InboxSender(name, Initials(name), PhotoUrl(account.AvatarId));
    }

    public static async Task<Dictionary<(string DocType, string DocName), Document>> LoadDocumentsAsync(
        IDocumentStore store,
        string tenantId,
        IEnumerable<(string? DocType, string? DocName)> refs,
        CancellationToken ct)
    {
        var result = new Dictionary<(string DocType, string DocName), Document>();
        var distinct = refs
            .Where(r => !string.IsNullOrWhiteSpace(r.DocType) && !string.IsNullOrWhiteSpace(r.DocName))
            .Select(r => (DocType: r.DocType!, DocName: r.DocName!))
            .Distinct()
            .ToList();

        foreach (var group in distinct.GroupBy(d => d.DocType, StringComparer.Ordinal))
        {
            var names = group.Select(d => d.DocName).ToList();
            if (names.Count == 1)
            {
                try
                {
                    if (await store.GetAsync(tenantId, group.Key, names[0], ct) is { } single)
                        result[(group.Key, single.Name)] = single;
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { }
                continue;
            }

            try
            {
                var query = new StoreQuery(
                    tenantId,
                    group.Key,
                    RowScope.All,
                    [new FilterClause("name", "in", names)],
                    null, [], [], 0, names.Count)
                { CountTotal = false };
                var found = await store.QueryAsync(query, ct);
                foreach (var doc in found.Items)
                    result[(doc.DocType, doc.Name)] = doc;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                foreach (var name in names)
                {
                    try
                    {
                        if (await store.GetAsync(tenantId, group.Key, name, ct) is { } single)
                            result[(group.Key, single.Name)] = single;
                    }
                    catch (Exception inner) when (inner is not OperationCanceledException) { }
                }
            }
        }
        return result;
    }
}

/// <summary>Default <see cref="IInboxSenderResolver"/> using <see cref="IUserAccountRepository"/> and <see cref="IDocumentStore"/>.</summary>
public sealed class DefaultInboxSenderResolver(
    IDocumentStore store,
    IUserAccountRepository? users = null) : IInboxSenderResolver
{
    public async Task<IReadOnlyDictionary<Guid, InboxSender>> ResolveNotificationsAsync(
        UserContext viewer,
        IReadOnlyList<Notification> notifications,
        CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, InboxSender>(notifications.Count);
        if (notifications.Count == 0) return result;

        var accounts = users is null
            ? Array.Empty<UserAccount>()
            : await users.ListAsync(viewer.TenantId, ct);
        var byId = accounts.ToDictionary(u => u.Id, StringComparer.OrdinalIgnoreCase);

        var docs = await InboxSenderHelpers.LoadDocumentsAsync(
            store, viewer.TenantId,
            notifications.Select(n => (n.DocType, n.DocName)), ct);

        foreach (var n in notifications)
        {
            Document? doc = null;
            if (!string.IsNullOrWhiteSpace(n.DocType) && !string.IsNullOrWhiteSpace(n.DocName))
                docs.TryGetValue((n.DocType!, n.DocName!), out doc);

            result[n.Id] = ResolveOneNotification(n, doc, accounts, byId);
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<(string DocType, string DocName), InboxSender>> ResolveDocumentsAsync(
        UserContext viewer,
        IReadOnlyList<Document> docs,
        CancellationToken ct = default)
    {
        var result = new Dictionary<(string DocType, string DocName), InboxSender>(docs.Count);
        if (docs.Count == 0) return result;

        var accounts = users is null
            ? Array.Empty<UserAccount>()
            : await users.ListAsync(viewer.TenantId, ct);
        var byId = accounts.ToDictionary(u => u.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var doc in docs)
            result[(doc.DocType, doc.Name)] = ResolveByUserId(doc.Owner, byId) ?? InboxSenderHelpers.SystemSender;

        return result;
    }

    private static InboxSender ResolveOneNotification(
        Notification n,
        Document? doc,
        IReadOnlyList<UserAccount> accounts,
        Dictionary<string, UserAccount> byId)
    {
        if (InboxSenderHelpers.IsApprovalPrompt(n))
        {
            if (doc is not null && ResolveByUserId(doc.Owner, byId) is { } ownerSender)
                return ownerSender;
            if (InboxSenderHelpers.ExtractSubjectPersonName(n) is { } extracted)
                return new InboxSender(extracted, InboxSenderHelpers.Initials(extracted), null);
            return InboxSenderHelpers.SystemSender;
        }

        if (InboxSenderHelpers.IsActivityNotification(n))
        {
            if (InboxSenderHelpers.MatchLeadingUser(n.Subject, accounts, a => a.FullName) is { } matched)
                return InboxSenderHelpers.FromUserAccount(matched);
            if (doc is not null && !InboxSenderHelpers.IsSystemActor(doc.ModifiedBy))
                return ResolveByUserId(doc.ModifiedBy, byId) ?? InboxSenderHelpers.SystemSender;
            if (doc is not null)
                return ResolveByUserId(doc.Owner, byId) ?? InboxSenderHelpers.SystemSender;
            return InboxSenderHelpers.SystemSender;
        }

        if (doc is not null)
        {
            if (!InboxSenderHelpers.IsSystemActor(doc.ModifiedBy))
                return ResolveByUserId(doc.ModifiedBy, byId) ?? InboxSenderHelpers.SystemSender;
            return InboxSenderHelpers.SystemSender;
        }

        if (InboxSenderHelpers.MatchLeadingUser(n.Subject, accounts, a => a.FullName) is { } fallbackMatched)
            return InboxSenderHelpers.FromUserAccount(fallbackMatched);

        return InboxSenderHelpers.SystemSender;
    }

    private static InboxSender? ResolveByUserId(string? userId, Dictionary<string, UserAccount> byId)
    {
        if (InboxSenderHelpers.IsSystemActor(userId)) return null;
        if (byId.TryGetValue(userId!, out var account))
            return InboxSenderHelpers.FromUserAccount(account);
        return new InboxSender(userId!, InboxSenderHelpers.Initials(userId), null);
    }
}
