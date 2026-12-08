using Framework.Metadata;
using Framework.Security;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Framework.Web.Home;

/// <summary>Where a registered panel is rendered on the home page (<c>/</c>).</summary>
public enum HomeSlot
{
    /// <summary>Full width, above everything else (setup checklists, important banners).</summary>
    Top,

    /// <summary>The user's own day: shift, leave balance, own requests. Shown first for users without approvals waiting.</summary>
    Personal,

    /// <summary>Main column, after the framework's own sections.</summary>
    Main,

    /// <summary>Right-hand column (company information, shortcuts).</summary>
    Side,

    /// <summary>
    /// The administrator's home page (shown instead of the work home to administrators, see AdminHomeMode), below the
    /// system status: setup checklists and application-specific administration panels.
    /// </summary>
    Admin,
}

/// <summary>
/// A Blazor component an application adds to the home page. The component receives no parameters; it injects what it
/// needs (for example <see cref="CurrentUser"/>). <paramref name="Visible"/> decides per user whether it is rendered.
/// </summary>
public sealed record HomePanel(string Id, Type Component, HomeSlot Slot, int Order = 100, Func<UserContext, bool>? Visible = null);

/// <summary>
/// A "Create new" shortcut in the home page hero. With <paramref name="DocType"/> the shortcut is shown only when the
/// DocType exists and the user may create it; with <paramref name="Roles"/> only to users holding one of the roles.
/// </summary>
public sealed record HomeQuickAction(string Id, string Label, string Href, string Icon = "plus", string? DocType = null,
    IReadOnlyList<string>? Roles = null, int Order = 100);

public static class HomeServiceCollectionExtensions
{
    /// <summary>Adds a panel to the home page. Ids must be unique; a later registration with the same id replaces the earlier one.</summary>
    public static IServiceCollection AddHomePanel<TComponent>(this IServiceCollection services, string id, HomeSlot slot, int order = 100,
        Func<UserContext, bool>? visible = null) where TComponent : IComponent
    {
        services.AddSingleton(new HomePanel(id, typeof(TComponent), slot, order, visible));
        return services;
    }

    /// <summary>Adds a "Create new" shortcut to the home page hero.</summary>
    public static IServiceCollection AddHomeQuickAction(this IServiceCollection services, HomeQuickAction action)
    {
        services.AddSingleton(action);
        return services;
    }

    /// <summary>Shortcut for a "new document" action: <c>/app/{docType}/new</c>, shown when the user may create the DocType.</summary>
    public static IServiceCollection AddHomeQuickAction(this IServiceCollection services, string docType, string label, string icon = "plus", int order = 100) =>
        services.AddHomeQuickAction(new HomeQuickAction(docType, label, $"/app/{Uri.EscapeDataString(docType)}/new", icon, docType, null, order));
}

/// <summary>Resolves the panels and quick actions registered by applications for one user.</summary>
public sealed class HomeRegistry(IEnumerable<HomePanel> panels, IEnumerable<HomeQuickAction> actions, IMetadataProvider metadata, IPermissionService permissions)
{
    private readonly IReadOnlyList<HomePanel> _panels = panels.GroupBy(p => p.Id).Select(g => g.Last()).ToList();
    private readonly IReadOnlyList<HomeQuickAction> _actions = actions.GroupBy(a => a.Id).Select(g => g.Last()).ToList();

    public IReadOnlyList<HomePanel> PanelsFor(UserContext user, HomeSlot slot) =>
        _panels.Where(p => p.Slot == slot && (p.Visible is null || p.Visible(user)))
            .OrderBy(p => p.Order).ThenBy(p => p.Id, StringComparer.Ordinal).ToList();

    public IReadOnlyList<HomeQuickAction> QuickActionsFor(UserContext user, int max = 6) =>
        _actions.Where(a => Allowed(user, a)).OrderBy(a => a.Order).ThenBy(a => a.Label, StringComparer.Ordinal).Take(max).ToList();

    private bool Allowed(UserContext user, HomeQuickAction a)
    {
        if (a.Roles is { Count: > 0 } roles && !roles.Any(user.HasRole)) return false;
        if (a.DocType is null) return true;
        return metadata.Current.TryGet(a.DocType, out var meta) && !meta.Def.IsChild && !meta.Def.IsSingle
               && permissions.Can(user, meta, DocActions.Create);
    }
}

/// <summary>A user-pinned sidebar menu item shown as a quick-link shortcut on the Home page.</summary>
public sealed record HomeShortcut(string Href, string Title, string Icon = "bookmark");

/// <summary>Outcome of toggling a user shortcut on the Home page.</summary>
public sealed record HomeShortcutToggleResult(bool Added, bool LimitReached, IReadOnlyList<HomeShortcut> Shortcuts);

/// <summary>Per-user home page state kept in <see cref="Framework.Preferences.IUserPreferenceStore"/>.</summary>
public static class HomePreferences
{
    /// <summary>Ids of banners and panels the user has hidden (for example "two-factor" or "erp-setup").</summary>
    public const string DismissedKey = "home.dismissed";

    /// <summary>User-pinned sidebar shortcuts displayed as quick links on the Home page.</summary>
    public const string ShortcutsKey = "home.shortcuts";

    /// <summary>Maximum number of pinned shortcuts allowed per user.</summary>
    public const int MaxShortcuts = 5;

    public static async Task<HashSet<string>> DismissedAsync(Framework.Preferences.IUserPreferenceStore prefs, UserContext user, CancellationToken ct = default) =>
        (await prefs.GetAsync<List<string>>(user.TenantId, user.Id, DismissedKey, ct))?.ToHashSet(StringComparer.Ordinal) ?? new(StringComparer.Ordinal);

    public static async Task DismissAsync(Framework.Preferences.IUserPreferenceStore prefs, UserContext user, string id, CancellationToken ct = default)
    {
        var set = await DismissedAsync(prefs, user, ct);
        if (set.Add(id)) await prefs.SetAsync(user.TenantId, user.Id, DismissedKey, set.OrderBy(x => x, StringComparer.Ordinal).ToList(), ct);
    }

    public static string NormalizeHref(string? href) =>
        (href ?? string.Empty).Trim().TrimStart('/');

    public static async Task<List<HomeShortcut>> GetShortcutsAsync(Framework.Preferences.IUserPreferenceStore prefs, UserContext user, CancellationToken ct = default)
    {
        var saved = await prefs.GetAsync<List<HomeShortcut>>(user.TenantId, user.Id, ShortcutsKey, ct);
        if (saved is null || saved.Count == 0) return [];
        var list = new List<HomeShortcut>(MaxShortcuts);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in saved)
        {
            var href = NormalizeHref(item.Href);
            if (string.IsNullOrEmpty(href) || !seen.Add(href)) continue;
            list.Add(item with
            {
                Href = href,
                Title = string.IsNullOrWhiteSpace(item.Title) ? href : item.Title.Trim(),
                Icon = string.IsNullOrWhiteSpace(item.Icon) ? "bookmark" : item.Icon.Trim()
            });
            if (list.Count >= MaxShortcuts) break;
        }
        return list;
    }

    public static async Task<HomeShortcutToggleResult> ToggleShortcutAsync(
        Framework.Preferences.IUserPreferenceStore prefs,
        UserContext user,
        HomeShortcut shortcut,
        CancellationToken ct = default)
    {
        var href = NormalizeHref(shortcut.Href);
        var list = await GetShortcutsAsync(prefs, user, ct);
        var existingIndex = list.FindIndex(s => string.Equals(s.Href, href, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0)
        {
            list.RemoveAt(existingIndex);
            await prefs.SetAsync(user.TenantId, user.Id, ShortcutsKey, list, ct);
            return new HomeShortcutToggleResult(false, false, list);
        }

        if (string.IsNullOrEmpty(href))
            return new HomeShortcutToggleResult(false, false, list);

        if (list.Count >= MaxShortcuts)
            return new HomeShortcutToggleResult(false, true, list);

        var normalized = shortcut with
        {
            Href = href,
            Title = string.IsNullOrWhiteSpace(shortcut.Title) ? href : shortcut.Title.Trim(),
            Icon = string.IsNullOrWhiteSpace(shortcut.Icon) ? "bookmark" : shortcut.Icon.Trim()
        };
        list.Add(normalized);
        await prefs.SetAsync(user.TenantId, user.Id, ShortcutsKey, list, ct);
        return new HomeShortcutToggleResult(true, false, list);
    }

    public static async Task<List<HomeShortcut>> RemoveShortcutAsync(
        Framework.Preferences.IUserPreferenceStore prefs,
        UserContext user,
        string href,
        CancellationToken ct = default)
    {
        var normalizedHref = NormalizeHref(href);
        var list = await GetShortcutsAsync(prefs, user, ct);
        var removed = list.RemoveAll(s => string.Equals(s.Href, normalizedHref, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed)
            await prefs.SetAsync(user.TenantId, user.Id, ShortcutsKey, list, ct);
        return list;
    }
}
