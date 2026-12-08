using Framework.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Framework.Web.Services;

public sealed record DemoPersona(
    string Id,
    string UserName,
    string FullName,
    string TenantId,
    string Department,
    string? EmployeeId,
    IReadOnlyList<string> Roles,
    string Designation
);

public static class DemoUsers
{
    public const string DefaultPassword = Framework.Hosting.DemoMode.PublicPassword;

    /// <summary>Framework demo account: the administrator. Applications add their own personas with <see cref="Register"/>.</summary>
    public static readonly DemoPersona Administrator =
        new("admin", "admin", "Admin Sistem", "acme", "IT", null, [UserContext.Administrator, UserContext.SystemManager], "System Administrator");

    private static readonly object Gate = new();
    private static DemoPersona[] _appPersonas = [];
    private static string[] _retiredIds = [];

    /// <summary>Demo accounts seeded in demo mode and listed on the sign-in page: the administrator, then the application's personas.</summary>
    public static IReadOnlyList<DemoPersona> All => [Administrator, .. _appPersonas];

    /// <summary>Adds demo personas (for example the ERP's HR, Finance and IT staff). A persona with the same id replaces the earlier one.</summary>
    public static void Register(IEnumerable<DemoPersona> personas)
    {
        lock (Gate)
        {
            var list = _appPersonas.ToList();
            foreach (var p in personas)
            {
                if (string.Equals(p.Id, Administrator.Id, StringComparison.OrdinalIgnoreCase)) continue;
                list.RemoveAll(x => string.Equals(x.Id, p.Id, StringComparison.OrdinalIgnoreCase));
                list.Add(p);
            }
            _appPersonas = [.. list];
        }
    }

    /// <summary>Ids of demo accounts from earlier versions that are deleted when the demo accounts are seeded.</summary>
    public static void RegisterRetiredIds(IEnumerable<string> ids)
    {
        lock (Gate) _retiredIds = [.. _retiredIds.Union(ids, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Test support: forgets the registered personas and retired ids.</summary>
    public static void ResetRegistrations()
    {
        lock (Gate)
        {
            _appPersonas = [];
            _retiredIds = [];
        }
    }

    /// <summary>
    /// Memastikan seluruh sample persona demo terdaftar di repositori user dan memiliki role yang sesuai.
    /// </summary>
    public static async Task EnsureDemoUsersAsync(IServiceProvider sp, string? password = null, CancellationToken ct = default)
    {
        await using var scope = sp.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<IUserAccountRepository>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<UserAccount>>();
        var pwd = string.IsNullOrWhiteSpace(password) ? DefaultPassword : password;
        foreach (var tenant in All.Select(p => p.TenantId).Distinct())
            await Framework.Web.Tenancy.TenantRegistration.EnsureAsync(scope.ServiceProvider, tenant, tenant == "acme" ? "ACME (demo)" : null, ct);

        // Clean up legacy demo accounts that have been replaced or dropped (registered by the application)
        foreach (var leg in _retiredIds)
        {
            var oldUser = await accounts.FindByIdAsync(leg, ct);
            if (oldUser is not null)
            {
                await accounts.DeleteAsync(leg, ct);
            }
        }

        var personas = All;
        foreach (var p in personas)
        {
            var existing = await accounts.FindByIdAsync(p.Id, ct);
            if (existing is null)
            {
                var user = new UserAccount
                {
                    Id = p.Id,
                    UserName = p.UserName,
                    FullName = p.FullName,
                    Email = $"{p.UserName}@{p.TenantId}.co.id",
                    TenantId = p.TenantId,
                    Department = p.Department,
                    EmployeeId = p.EmployeeId,
                    Roles = p.Roles.ToList(),
                    IsActive = true
                };
                await userManager.CreateAsync(user, pwd);
            }
            else
            {
                var updated = false;
                if (existing.FullName != p.FullName)
                {
                    existing.FullName = p.FullName;
                    updated = true;
                }
                if (existing.Department != p.Department)
                {
                    existing.Department = p.Department;
                    updated = true;
                }
                if (existing.EmployeeId != p.EmployeeId)
                {
                    existing.EmployeeId = p.EmployeeId;
                    updated = true;
                }
                if (!existing.Roles.SequenceEqual(p.Roles, StringComparer.OrdinalIgnoreCase))
                {
                    existing.Roles = p.Roles.ToList();
                    updated = true;
                }
                if (updated)
                {
                    await accounts.UpdateAsync(existing, ct);
                }
            }
        }
    }
}
