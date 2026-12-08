namespace Framework.Security;

public static class RoleDefaults
{
    private static readonly object Gate = new();
    private static (string Name, string Description)[] _appRoles = [];

    /// <summary>
    /// Roles an application adds to every tenant's role list (created if missing, see EnsureDefaultRolesAsync).
    /// Idempotent: registering the same name again replaces its description.
    /// </summary>
    public static void RegisterAppRoles(IEnumerable<(string Name, string Description)> roles)
    {
        lock (Gate)
        {
            var map = _appRoles.ToDictionary(r => r.Name, r => r.Description, StringComparer.OrdinalIgnoreCase);
            foreach (var (name, description) in roles) map[name] = description;
            _appRoles = map.Select(kv => (kv.Key, kv.Value)).ToArray();
        }
    }

    /// <summary>Roles registered by the application (in registration order is not guaranteed).</summary>
    public static IReadOnlyList<(string Name, string Description)> AppRoles => _appRoles;

    /// <summary>
    /// Role every ordinary signed-in user holds, used as the default for new users, new API keys and new permission rules,
    /// and hidden from the role summary of the user menu. The framework default is "User"; an application can change it
    /// (the ERP uses "Employee").
    /// </summary>
    public static string DefaultMemberRole
    {
        get => _defaultMemberRole;
        set => _defaultMemberRole = string.IsNullOrWhiteSpace(value) ? "User" : value.Trim();
    }
    private static string _defaultMemberRole = "User";

    /// <summary>Test support: forgets the registered application roles and restores the default member role.</summary>
    public static void ResetRegistrations()
    {
        lock (Gate)
        {
            _appRoles = [];
            _defaultMemberRole = "User";
        }
    }

    public static IReadOnlyList<RoleDef> CreateDefaultRoles(string tenantId, DateTimeOffset now)
    {
        var builtIn = BuiltIn(tenantId, now);
        var names = builtIn.Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. builtIn, .. _appRoles.Where(r => !names.Contains(r.Name)).Select(r => new RoleDef
        {
            Id = RoleId(tenantId, r.Name),
            TenantId = tenantId,
            Name = r.Name,
            Description = r.Description,
            IsSystem = false,
            CreatedAt = now,
            UpdatedAt = now,
        })];
    }

    private static RoleDef Role(string tenantId, string name, string description, bool isSystem, DateTimeOffset now) => new()
    {
        Id = RoleId(tenantId, name),
        TenantId = tenantId,
        Name = name,
        Description = description,
        IsSystem = isSystem,
        CreatedAt = now,
        UpdatedAt = now
    };

    /// <summary>Stable role id: <c>role_{tenant}_{name}</c> in lower case, spaces and dashes as underscores.</summary>
    public static string RoleId(string tenantId, string name) =>
        $"role_{tenantId}_{name.ToLowerInvariant().Replace(' ', '_').Replace('-', '_')}";

    // Framework roles only. Business roles (Employee, HR, Finance, ...) are registered by the application
    // with RegisterAppRoles; their ids follow the same pattern, so existing rows are matched.
    private static List<RoleDef> BuiltIn(string tenantId, DateTimeOffset now) =>
    [
        Role(tenantId, UserContext.Administrator, "Full access to all system configurations, data, and user management.", true, now),
        Role(tenantId, UserContext.SystemManager, "Technical system manager (DocTypes, workflows, API integrations).", true, now),
        Role(tenantId, "User", "Standard application user.", false, now),
        Role(tenantId, "Manager", "Division manager / document approval supervisor.", false, now),
    ];
}
