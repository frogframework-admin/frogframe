using Framework.Security;

namespace Framework.Administration;

/// <summary>Area of the platform configuration a finding belongs to (the groups of the administrator's home page).</summary>
public enum AdminArea
{
    Metadata,
    Users,
    Roles,
    Menus,
    Api,
    Other,
    /// <summary>Tenants (platform administrators only).</summary>
    Tenants,
}

/// <summary>How urgent a finding is. Critical findings are listed first.</summary>
public enum AdminSeverity
{
    Info,
    Warning,
    Critical,
}

/// <summary>
/// One configuration problem the administrator should look at, for example "3 locked accounts".
/// <paramref name="Title"/> is an English text with <c>{0}</c> for <paramref name="Count"/>; the page translates it.
/// <paramref name="Examples"/> are a few names (user names, key names) shown under the title, not translated.
/// </summary>
public sealed record AdminFinding(
    string Id,
    AdminArea Area,
    AdminSeverity Severity,
    string Title,
    int Count,
    string Href,
    IReadOnlyList<string>? Examples = null);

/// <summary>
/// A check of the platform configuration shown on the administrator's home page. The framework registers checks of
/// users, roles and API keys; an application adds its own with <c>services.AddAdminCheck&lt;T&gt;()</c>.
/// A check returns only problems (no finding = all good), runs for one tenant, and must not throw for missing data.
/// </summary>
public interface IAdminCheck
{
    /// <summary>Stable id, used in logs when the check fails.</summary>
    string Id { get; }

    Task<IReadOnlyList<AdminFinding>> RunAsync(UserContext admin, CancellationToken ct = default);
}

internal static class AdminCheckHelpers
{
    public const int MaxExamples = 3;

    public static IReadOnlyList<string> Examples<T>(IEnumerable<T> items, Func<T, string> name) =>
        items.Select(name).Where(n => !string.IsNullOrWhiteSpace(n)).Take(MaxExamples).ToList();

    public static bool IsAdminRole(string role) =>
        string.Equals(role, UserContext.SystemManager, StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, UserContext.Administrator, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// User account hygiene: locked accounts, administrators without two-factor authentication, initial passwords not
/// changed, accounts unused for 90 days, users without a role, and users holding conflicting roles (segregation of duty).
/// </summary>
public sealed class UserAccountAdminCheck(IUserAccountRepository users, TimeProvider clock) : IAdminCheck
{
    /// <summary>Days without sign-in after which an active account counts as unused.</summary>
    public const int UnusedDays = 90;

    public string Id => "users";

    public async Task<IReadOnlyList<AdminFinding>> RunAsync(UserContext admin, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var active = (await users.ListAsync(admin.TenantId, ct)).Where(u => u.IsActive).OrderBy(u => u.UserName, StringComparer.OrdinalIgnoreCase).ToList();
        var findings = new List<AdminFinding>();

        void Add(string id, AdminSeverity severity, string title, IReadOnlyList<UserAccount> matches, string href = "/admin/users")
        {
            if (matches.Count > 0)
                findings.Add(new(id, AdminArea.Users, severity, title, matches.Count, href, AdminCheckHelpers.Examples(matches, u => u.UserName)));
        }

        Add("users.admins-without-2fa", AdminSeverity.Critical, "{0} administrators without two-factor authentication",
            active.Where(u => u.Roles.Any(AdminCheckHelpers.IsAdminRole) && !u.TwoFactorEnabled).ToList());

        var conflicts = active.Select(u => (User: u, Conflicts: RoleGroups.FindConflicts(u.Roles))).Where(x => x.Conflicts.Count > 0).ToList();
        if (conflicts.Count > 0)
            findings.Add(new("users.role-conflicts", AdminArea.Users, AdminSeverity.Critical, "{0} users hold conflicting roles", conflicts.Count,
                "/admin/users", conflicts.Take(AdminCheckHelpers.MaxExamples).Select(x => $"{x.User.UserName}: {x.Conflicts[0]}").ToList()));

        Add("users.locked", AdminSeverity.Warning, "{0} locked accounts",
            active.Where(u => u.LockoutEnd is { } end && end > now).ToList());

        Add("users.without-role", AdminSeverity.Warning, "{0} active users without a role",
            active.Where(u => u.Roles.Count == 0).ToList());

        Add("users.must-change-password", AdminSeverity.Info, "{0} users have not changed their initial password",
            active.Where(u => u.MustChangePassword).ToList());

        Add("users.unused", AdminSeverity.Info, "{0} active accounts not used for 90 days",
            active.Where(u => (u.LastLoginAt ?? u.CreatedAt) < now.AddDays(-UnusedDays)).ToList());

        return findings;
    }
}

/// <summary>
/// Role master: users holding a role that is not in the role list (typo or deleted role), and roles no active user
/// holds (directly or through a role group).
/// </summary>
public sealed class RoleAdminCheck(IRoleStore roles, IUserAccountRepository users) : IAdminCheck
{
    public string Id => "roles";

    public async Task<IReadOnlyList<AdminFinding>> RunAsync(UserContext admin, CancellationToken ct = default)
    {
        var roleList = await roles.ListAsync(admin.TenantId, ct);
        var known = roleList.Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var active = (await users.ListAsync(admin.TenantId, ct)).Where(u => u.IsActive).ToList();
        var findings = new List<AdminFinding>();

        var unknown = active.SelectMany(u => u.Roles).Where(r => !known.Contains(r)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (unknown.Count > 0)
            findings.Add(new("roles.unknown-assigned", AdminArea.Roles, AdminSeverity.Warning,
                "{0} roles assigned to users are missing from the role list", unknown.Count, "/admin/roles",
                unknown.Take(AdminCheckHelpers.MaxExamples).ToList()));

        var held = active.SelectMany(u => RoleGroups.Expand(u.Roles)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unheld = roleList.Where(r => !r.IsSystem && !held.Contains(r.Name)
                                         && !string.Equals(r.Name, RoleDefaults.DefaultMemberRole, StringComparison.OrdinalIgnoreCase))
            .Select(r => r.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (unheld.Count > 0)
            findings.Add(new("roles.unassigned", AdminArea.Roles, AdminSeverity.Info,
                "{0} roles are not held by any active user", unheld.Count, "/admin/roles",
                unheld.Take(AdminCheckHelpers.MaxExamples).ToList()));

        return findings;
    }
}

/// <summary>
/// API keys: active keys owned by a disabled or deleted user, keys expiring within 14 days, keys unused for 90 days,
/// and keys without an expiry date.
/// </summary>
public sealed class ApiKeyAdminCheck(IApiKeyStore keys, IUserAccountRepository users, TimeProvider clock) : IAdminCheck
{
    public const int ExpiringDays = 14;
    public const int UnusedDays = 90;

    public string Id => "api-keys";

    public async Task<IReadOnlyList<AdminFinding>> RunAsync(UserContext admin, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var active = (await keys.ListAsync(admin.TenantId, ct))
            .Where(k => k.RevokedAt is null && (k.ExpiresAt is null || k.ExpiresAt > now))
            .OrderBy(k => k.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (active.Count == 0) return [];

        var activeUsers = (await users.ListAsync(admin.TenantId, ct)).Where(u => u.IsActive).Select(u => u.Id).ToHashSet(StringComparer.Ordinal);
        var findings = new List<AdminFinding>();

        void Add(string id, AdminSeverity severity, string title, IReadOnlyList<ApiKey> matches)
        {
            if (matches.Count > 0)
                findings.Add(new(id, AdminArea.Api, severity, title, matches.Count, "/admin/api-keys", AdminCheckHelpers.Examples(matches, k => k.Name)));
        }

        Add("api-keys.orphaned", AdminSeverity.Critical, "{0} active API keys belong to disabled or deleted users",
            active.Where(k => !activeUsers.Contains(k.UserId)).ToList());
        Add("api-keys.expiring", AdminSeverity.Warning, "{0} API keys expire within 14 days",
            active.Where(k => k.ExpiresAt is { } e && e <= now.AddDays(ExpiringDays)).ToList());
        Add("api-keys.unused", AdminSeverity.Info, "{0} active API keys not used for 90 days",
            active.Where(k => (k.LastUsedAt ?? k.CreatedAt) < now.AddDays(-UnusedDays)).ToList());
        Add("api-keys.no-expiry", AdminSeverity.Info, "{0} API keys never expire",
            active.Where(k => k.ExpiresAt is null).ToList());

        return findings;
    }
}
