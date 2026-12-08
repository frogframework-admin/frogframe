using Framework.Metadata;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Framework.Web;

/// <summary>
/// Who may see a navigation menu item that points at an application page (not a DocType list), for example the ERP's
/// <c>hr/roster-calendar</c>. Menu items under <c>app/{DocType}</c> are checked against the DocType's read permission
/// by the framework; other pages are shown to everyone allowed by the menu's roles unless an access rule is registered
/// with <see cref="DeskSectionServiceCollectionExtensions.AddDeskPageAccess"/>.
/// </summary>
/// <param name="Href">Menu href without leading slash, for example <c>hr/roster-calendar</c>.</param>
/// <param name="CanAccess">Extra check on top of the menu item's allowed roles.</param>
public sealed record DeskPageAccess(string Href, Func<UserContext, MetadataSnapshot, IPermissionService, bool> CanAccess)
{
    /// <summary>Other hrefs of the same page (old or localized URLs).</summary>
    public IReadOnlyList<string> Aliases { get; init; } = [];

    public bool Matches(string href) =>
        string.Equals(Href.Trim('/'), href, StringComparison.OrdinalIgnoreCase)
        || Aliases.Any(a => string.Equals(a.Trim('/'), href, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// A URL section of application pages (for example <c>/hr/...</c>), used for the breadcrumb: the module the pages belong
/// to, where its first crumb leads, and readable titles of the pages.
/// </summary>
/// <param name="Prefix">First URL segment, for example <c>hr</c>.</param>
/// <param name="ModuleCode">Navigation module code the section belongs to, for example <c>HR</c>.</param>
/// <param name="DefaultModuleName">Breadcrumb label when the module is not found, for example "Human Resources".</param>
/// <param name="LandingHref">Where the module crumb leads, for example <c>/app/Employee</c>.</param>
public sealed record DeskSection(string Prefix, string ModuleCode, string DefaultModuleName, string LandingHref)
{
    /// <summary>Page titles by second URL segment (case-insensitive), for example <c>roster-calendar</c> → "Roster Calendar".</summary>
    public IReadOnlyDictionary<string, string> PageTitles { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public string? TitleOf(string segment)
    {
        foreach (var (key, title) in PageTitles)
            if (string.Equals(key, segment, StringComparison.OrdinalIgnoreCase)) return title;
        return null;
    }
}

public static class DeskSectionServiceCollectionExtensions
{
    /// <summary>Registers an access rule for an application page shown in the navigation menu.</summary>
    public static IServiceCollection AddDeskPageAccess(this IServiceCollection services, DeskPageAccess access) => services.AddSingleton(access);

    /// <summary>Registers a URL section of application pages for the breadcrumb.</summary>
    public static IServiceCollection AddDeskSection(this IServiceCollection services, DeskSection section) => services.AddSingleton(section);
}
