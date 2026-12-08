namespace Framework.Navigation;

/// <summary>
/// Default navigation an application adds to every tenant: its applications (top-level switcher), modules, menu groups
/// and menu items. The factories receive the tenant id and the seeding time; IDs should be stable and tenant-scoped
/// (for example <c>$"mod_{tenantId}_hr"</c>) because seeding matches existing rows by ID.
/// Register it with <see cref="NavigationMenuDefaults.Register"/>.
/// </summary>
public sealed class NavigationDefaultsContribution
{
    /// <summary>Unique key of the contribution (for example the application name). Registering a key again replaces it.</summary>
    public required string Key { get; init; }

    public Func<string, DateTimeOffset, IEnumerable<NavigationApplication>> Applications { get; init; } = static (_, _) => [];
    public Func<string, DateTimeOffset, IEnumerable<NavigationModule>> Modules { get; init; } = static (_, _) => [];
    public Func<string, DateTimeOffset, IEnumerable<NavigationMenuGroup>> Groups { get; init; } = static (_, _) => [];
    public Func<string, DateTimeOffset, IEnumerable<NavigationMenuItem>> Items { get; init; } = static (_, _) => [];
}
