using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Notifications;
using Framework.Persistence;
using Framework.Security;
using Framework.Web.Inbox;

namespace Apps.Erp.Ess;

/// <summary>
/// Enriches Inbox notifications and approval items with Employee full names and profile photos
/// (falling back to linked <see cref="UserAccount"/> profiles when no Employee photo is present).
/// </summary>
public sealed class ErpInboxSenderResolver(
    IDocumentStore store,
    IUserAccountRepository? users = null) : IInboxSenderResolver
{
    private static readonly string[] RequesterEmpFields = ["employee", "requested_by", "requester", "applicant"];
    private static readonly string[] RequesterNameFields = ["employee_name", "requester_name", "applicant_name"];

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
        var usersById = accounts.ToDictionary(u => u.Id, StringComparer.OrdinalIgnoreCase);

        var docs = await InboxSenderHelpers.LoadDocumentsAsync(
            store, viewer.TenantId,
            notifications.Select(n => (n.DocType, n.DocName)), ct);

        var empIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var userIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var acc in accounts)
        {
            userIds.Add(acc.Id);
            if (!string.IsNullOrWhiteSpace(acc.EmployeeId)) empIds.Add(acc.EmployeeId);
        }
        foreach (var doc in docs.Values)
        {
            foreach (var field in RequesterEmpFields)
                if (doc.Data.Str(field) is { Length: > 0 } eid) empIds.Add(eid);
            if (!InboxSenderHelpers.IsSystemActor(doc.Owner)) userIds.Add(doc.Owner);
            if (!InboxSenderHelpers.IsSystemActor(doc.ModifiedBy)) userIds.Add(doc.ModifiedBy!);
        }

        var (empById, empByUserId, employees) = await LoadEmployeesAsync(viewer.TenantId, empIds, userIds, ct);

        foreach (var n in notifications)
        {
            Document? doc = null;
            if (!string.IsNullOrWhiteSpace(n.DocType) && !string.IsNullOrWhiteSpace(n.DocName))
                docs.TryGetValue((n.DocType!, n.DocName!), out doc);

            result[n.Id] = ResolveOneNotification(n, doc, accounts, usersById, employees, empById, empByUserId);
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
        var usersById = accounts.ToDictionary(u => u.Id, StringComparer.OrdinalIgnoreCase);

        var empIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var userIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var acc in accounts)
        {
            userIds.Add(acc.Id);
            if (!string.IsNullOrWhiteSpace(acc.EmployeeId)) empIds.Add(acc.EmployeeId);
        }
        foreach (var doc in docs)
        {
            foreach (var field in RequesterEmpFields)
                if (doc.Data.Str(field) is { Length: > 0 } eid) empIds.Add(eid);
            if (!InboxSenderHelpers.IsSystemActor(doc.Owner)) userIds.Add(doc.Owner);
        }

        var (empById, empByUserId, _) = await LoadEmployeesAsync(viewer.TenantId, empIds, userIds, ct);

        foreach (var doc in docs)
            result[(doc.DocType, doc.Name)] = ResolveRequester(doc, usersById, empById, empByUserId);

        return result;
    }

    private static InboxSender ResolveOneNotification(
        Notification n,
        Document? doc,
        IReadOnlyList<UserAccount> accounts,
        Dictionary<string, UserAccount> usersById,
        IReadOnlyList<Document> employees,
        Dictionary<string, Document> empById,
        Dictionary<string, Document> empByUserId)
    {
        if (InboxSenderHelpers.IsApprovalPrompt(n))
        {
            if (doc is not null)
                return ResolveRequester(doc, usersById, empById, empByUserId);
            if (InboxSenderHelpers.ExtractSubjectPersonName(n) is { } extracted)
                return ResolveByDisplayName(extracted, accounts, employees)
                    ?? new InboxSender(extracted, InboxSenderHelpers.Initials(extracted), null);
            return InboxSenderHelpers.SystemSender;
        }

        if (InboxSenderHelpers.IsActivityNotification(n))
        {
            if (InboxSenderHelpers.MatchLeadingUser(n.Subject, accounts, a => a.FullName) is { } matchedAcc)
                return ResolveFromPerson(matchedAcc.Id, matchedAcc.EmployeeId, matchedAcc.FullName, usersById, empById, empByUserId);
            if (InboxSenderHelpers.MatchLeadingUser(n.Subject, employees, e => e.Data.Str("full_name")) is { } matchedEmp)
                return ResolveFromPerson(matchedEmp.Data.Str("user_id"), matchedEmp.Name, matchedEmp.Data.Str("full_name"), usersById, empById, empByUserId);
            if (doc is not null && !InboxSenderHelpers.IsSystemActor(doc.ModifiedBy))
                return ResolveFromPerson(doc.ModifiedBy, null, null, usersById, empById, empByUserId);
            if (doc is not null)
                return ResolveRequester(doc, usersById, empById, empByUserId);
            return InboxSenderHelpers.SystemSender;
        }

        if (doc is not null)
        {
            if (!InboxSenderHelpers.IsSystemActor(doc.ModifiedBy))
                return ResolveFromPerson(doc.ModifiedBy, null, null, usersById, empById, empByUserId);
            return InboxSenderHelpers.SystemSender;
        }

        if (InboxSenderHelpers.MatchLeadingUser(n.Subject, accounts, a => a.FullName) is { } fallbackAcc)
            return ResolveFromPerson(fallbackAcc.Id, fallbackAcc.EmployeeId, fallbackAcc.FullName, usersById, empById, empByUserId);
        if (InboxSenderHelpers.MatchLeadingUser(n.Subject, employees, e => e.Data.Str("full_name")) is { } fallbackEmp)
            return ResolveFromPerson(fallbackEmp.Data.Str("user_id"), fallbackEmp.Name, fallbackEmp.Data.Str("full_name"), usersById, empById, empByUserId);

        return InboxSenderHelpers.SystemSender;
    }

    private static InboxSender ResolveRequester(
        Document doc,
        Dictionary<string, UserAccount> usersById,
        Dictionary<string, Document> empById,
        Dictionary<string, Document> empByUserId)
    {
        string? empId = null;
        foreach (var field in RequesterEmpFields)
        {
            if (doc.Data.Str(field) is { Length: > 0 } val) { empId = val; break; }
        }

        string? fallbackName = null;
        foreach (var field in RequesterNameFields)
        {
            if (doc.Data.Str(field) is { Length: > 0 } val) { fallbackName = val; break; }
        }

        var owner = InboxSenderHelpers.IsSystemActor(doc.Owner) ? null : doc.Owner;
        if (empId is null && owner is null && fallbackName is null)
            return InboxSenderHelpers.SystemSender;

        return ResolveFromPerson(owner, empId, fallbackName, usersById, empById, empByUserId);
    }

    private static InboxSender? ResolveByDisplayName(
        string displayName,
        IReadOnlyList<UserAccount> accounts,
        IReadOnlyList<Document> employees)
    {
        var emp = employees.FirstOrDefault(e => string.Equals(e.Data.Str("full_name"), displayName, StringComparison.OrdinalIgnoreCase));
        var acc = accounts.FirstOrDefault(a => string.Equals(a.FullName, displayName, StringComparison.OrdinalIgnoreCase));
        if (emp is null && acc is null) return null;

        var name = emp?.Data.Str("full_name") is { Length: > 0 } en ? en
            : acc?.FullName is { Length: > 0 } an ? an
            : displayName;
        var photo = InboxSenderHelpers.PhotoUrl(emp?.Data.Str("photo"))
            ?? InboxSenderHelpers.PhotoUrl(acc?.AvatarId);
        return new InboxSender(name, InboxSenderHelpers.Initials(name), photo);
    }

    private static InboxSender ResolveFromPerson(
        string? userId,
        string? employeeId,
        string? fallbackName,
        Dictionary<string, UserAccount> usersById,
        Dictionary<string, Document> empById,
        Dictionary<string, Document> empByUserId)
    {
        Document? emp = null;
        if (!string.IsNullOrWhiteSpace(employeeId))
            empById.TryGetValue(employeeId, out emp);

        UserAccount? account = null;
        if (!string.IsNullOrWhiteSpace(userId))
            usersById.TryGetValue(userId, out account);

        if (emp is null && !string.IsNullOrWhiteSpace(account?.EmployeeId))
            empById.TryGetValue(account.EmployeeId, out emp);
        if (emp is null && !string.IsNullOrWhiteSpace(userId))
            empByUserId.TryGetValue(userId, out emp);

        if (account is null && emp?.Data.Str("user_id") is { Length: > 0 } empUserId)
            usersById.TryGetValue(empUserId, out account);

        var name = FirstNonEmpty(
            emp?.Data.Str("full_name"),
            account?.FullName,
            fallbackName,
            employeeId,
            userId) ?? InboxSenderHelpers.SystemSender.Name;

        var photoUrl = InboxSenderHelpers.PhotoUrl(emp?.Data.Str("photo"))
            ?? InboxSenderHelpers.PhotoUrl(account?.AvatarId);

        return new InboxSender(name, InboxSenderHelpers.Initials(name), photoUrl);
    }

    private async Task<(Dictionary<string, Document> ById, Dictionary<string, Document> ByUserId, List<Document> All)> LoadEmployeesAsync(
        string tenantId,
        HashSet<string> empIds,
        HashSet<string> userIds,
        CancellationToken ct)
    {
        var byId = new Dictionary<string, Document>(StringComparer.OrdinalIgnoreCase);
        var byUserId = new Dictionary<string, Document>(StringComparer.OrdinalIgnoreCase);
        var all = new List<Document>();

        void Collect(IReadOnlyList<Document> items)
        {
            foreach (var d in items)
            {
                if (byId.TryAdd(d.Name, d)) all.Add(d);
                if (d.Data.Str("user_id") is { Length: > 0 } uid)
                    byUserId.TryAdd(uid, d);
            }
        }

        if (empIds.Count > 0)
        {
            var ids = empIds.ToList();
            var res = await store.QueryAsync(new StoreQuery(
                tenantId, "Employee", RowScope.All,
                [new FilterClause("name", "in", ids)],
                null, [], [], 0, ids.Count)
            { CountTotal = false }, ct);
            Collect(res.Items);
        }

        var missingUsers = userIds.Where(u => !byUserId.ContainsKey(u)).ToList();
        if (missingUsers.Count > 0)
        {
            var res = await store.QueryAsync(new StoreQuery(
                tenantId, "Employee", RowScope.All,
                [new FilterClause("user_id", "in", missingUsers)],
                null, [], [], 0, missingUsers.Count)
            { CountTotal = false }, ct);
            Collect(res.Items);
        }

        return (byId, byUserId, all);
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}
