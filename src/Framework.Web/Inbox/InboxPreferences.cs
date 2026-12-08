using System.Collections.Concurrent;
using Framework.Preferences;
using Framework.Security;
using Framework.Web.Home;
using Framework.Web.Identity;

namespace Framework.Web.Inbox;

/// <summary>A filter of the Inbox saved under a name (left pane, "Saved views").</summary>
public sealed class InboxSavedView
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "";
    /// <summary>approvals, notifications or archive.</summary>
    public string Folder { get; set; } = "notifications";
    public string? Category { get; set; }
    public bool OnlyUnread { get; set; }
    public string? Search { get; set; }
}

/// <summary>
/// The user's out-of-office period. While it is active the Inbox shows a banner, and the delegate (when set) sees the
/// user's approval queue in "Delegated to me".
/// </summary>
public sealed class InboxOutOfOffice
{
    public DateOnly From { get; set; }
    public DateOnly Until { get; set; }
    public string? Message { get; set; }
    /// <summary>User id of the colleague who looks after the user's approvals; null for none.</summary>
    public string? DelegateId { get; set; }

    public bool IsActiveOn(DateOnly day) => day >= From && day <= Until;
}

/// <summary>Inbox settings of one user, stored as one user preference (<see cref="InboxPreferences.SettingsKey"/>).</summary>
public sealed class InboxSettings
{
    /// <summary>Notification categories hidden from "All" and from the unread counts (still reachable by their chip).</summary>
    public List<string> MutedCategories { get; set; } = [];
    public List<InboxSavedView> Views { get; set; } = [];
    public InboxOutOfOffice? OutOfOffice { get; set; }

    public bool IsMuted(string category) => MutedCategories.Contains(category, StringComparer.Ordinal);
}

/// <summary>A colleague who is out of office and delegated their approvals to the current user.</summary>
public sealed record InboxDelegator(UserContext User, InboxOutOfOffice OutOfOffice);

/// <summary>A user that may be chosen as delegate.</summary>
public sealed record InboxPerson(string Id, string Name);

/// <summary>
/// Inbox settings: muted categories, saved views, out-of-office and delegation. Stored in <see cref="IUserPreferenceStore"/>.
/// A delegate keeps a list of who delegated to them (<see cref="DelegatorsKey"/>); it is only an index, every entry is
/// checked against the delegator's own settings, so a stale entry has no effect.
/// <para>
/// Delegation shows the delegator's approval queue to the delegate, by the delegator's consent. It does not grant
/// workflow authority: the delegate runs only the actions their own roles allow (approval authority itself stays in the
/// workflow and application configuration, e.g. acting approvers).
/// </para>
/// </summary>
public sealed class InboxPreferences(IUserPreferenceStore prefs, TimeProvider clock, IUserAccountRepository? accounts = null)
{
    public const string SettingsKey = "inbox:settings";
    public const string DelegatorsKey = "inbox:delegators";
    public const int MaxViews = 10;
    public const int MaxViewNameLength = 40;
    public const int MaxMessageLength = 500;
    public const int MaxOutOfOfficeDays = 366;

    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<string, (InboxSettings Settings, DateTimeOffset At)> _cache = new(StringComparer.Ordinal);

    private static string CacheKey(UserContext user) => $"{user.TenantId}\u001f{user.Id}";

    public DateOnly Today => HomeClock.Today(clock);

    public async Task<InboxSettings> GetAsync(UserContext user, CancellationToken ct = default)
    {
        InboxSettings settings;
        try { settings = await prefs.GetAsync<InboxSettings>(user.TenantId, user.Id, SettingsKey, ct) ?? new InboxSettings(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { settings = new InboxSettings(); }
        _cache[CacheKey(user)] = (settings, clock.GetUtcNow());
        return settings;
    }

    /// <summary>
    /// The settings last read on this server (refreshed every 5 minutes in the background), for synchronous callers such
    /// as the sidebar badge. Defaults until the first read.
    /// </summary>
    public InboxSettings Cached(UserContext user)
    {
        var key = CacheKey(user);
        if (_cache.TryGetValue(key, out var entry))
        {
            if (clock.GetUtcNow() - entry.At > CacheFor)
            {
                _cache[key] = (entry.Settings, clock.GetUtcNow());
                _ = RefreshAsync(user);
            }
            return entry.Settings;
        }
        _cache[key] = (new InboxSettings(), clock.GetUtcNow());
        _ = RefreshAsync(user);
        return _cache[key].Settings;
    }

    private async Task RefreshAsync(UserContext user)
    {
        try { await GetAsync(user); }
        catch (Exception) { /* the next read tries again */ }
    }

    private async Task SaveAsync(UserContext user, InboxSettings settings, CancellationToken ct)
    {
        await prefs.SetAsync(user.TenantId, user.Id, SettingsKey, settings, ct);
        _cache[CacheKey(user)] = (settings, clock.GetUtcNow());
    }

    public async Task<InboxSettings> SetMutedAsync(UserContext user, string category, bool muted, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        var s = await GetAsync(user, ct);
        s.MutedCategories.RemoveAll(c => c == category);
        if (muted) s.MutedCategories.Add(category);
        await SaveAsync(user, s, ct);
        return s;
    }

    public async Task<InboxSettings> SaveViewAsync(UserContext user, InboxSavedView view, CancellationToken ct = default)
    {
        var name = view.Name?.Trim() ?? "";
        if (name.Length == 0) throw new ArgumentException("Enter a name for the view.");
        if (name.Length > MaxViewNameLength) throw new ArgumentException("The name of the view may have at most 40 characters.");
        if (view.Folder is not ("approvals" or "notifications" or "archive")) throw new ArgumentException("Unknown folder.");
        var s = await GetAsync(user, ct);
        s.Views.RemoveAll(v => v.Id == view.Id || string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
        if (s.Views.Count >= MaxViews) throw new InvalidOperationException("At most 10 saved views. Delete one first.");
        view.Name = name;
        view.Search = string.IsNullOrWhiteSpace(view.Search) ? null : view.Search.Trim();
        s.Views.Add(view);
        await SaveAsync(user, s, ct);
        return s;
    }

    public async Task<InboxSettings> DeleteViewAsync(UserContext user, string viewId, CancellationToken ct = default)
    {
        var s = await GetAsync(user, ct);
        s.Views.RemoveAll(v => v.Id == viewId);
        await SaveAsync(user, s, ct);
        return s;
    }

    /// <summary>Active colleagues of the tenant who may be chosen as delegate (not the user).</summary>
    public async Task<IReadOnlyList<InboxPerson>> DelegateCandidatesAsync(UserContext user, CancellationToken ct = default) =>
        accounts is null ? [] : (await accounts.ListAsync(user.TenantId, ct))
            .Where(a => a.IsActive && a.Id != user.Id)
            .OrderBy(a => a.FullName, StringComparer.OrdinalIgnoreCase)
            .Select(a => new InboxPerson(a.Id, string.IsNullOrWhiteSpace(a.FullName) ? a.UserName : a.FullName))
            .ToList();

    /// <summary>Sets (or, with null, turns off) the user's out-of-office period and updates the delegate's index.</summary>
    public async Task<InboxSettings> SetOutOfOfficeAsync(UserContext user, InboxOutOfOffice? ooo, CancellationToken ct = default)
    {
        if (ooo is not null)
        {
            if (ooo.Until < ooo.From) throw new ArgumentException("The end date is before the start date.");
            if (ooo.Until < Today) throw new ArgumentException("The end date has already passed.");
            if (ooo.Until.DayNumber - ooo.From.DayNumber >= MaxOutOfOfficeDays) throw new ArgumentException("An out-of-office period may last at most 366 days.");
            ooo.Message = string.IsNullOrWhiteSpace(ooo.Message) ? null : ooo.Message.Trim();
            if (ooo.Message is { Length: > MaxMessageLength }) throw new ArgumentException("The message may have at most 500 characters.");
            ooo.DelegateId = string.IsNullOrWhiteSpace(ooo.DelegateId) ? null : ooo.DelegateId.Trim();
            if (ooo.DelegateId is { } delegateId)
            {
                if (accounts is null) throw new InvalidOperationException("Delegation needs user accounts (AddFrogFrameworkIdentity).");
                if (delegateId == user.Id) throw new ArgumentException("You cannot delegate to yourself.");
                var account = await accounts.FindByIdAsync(delegateId, ct);
                if (account is null || account.TenantId != user.TenantId || !account.IsActive)
                    throw new ArgumentException("The delegate is not an active user of this tenant.");
            }
        }

        var s = await GetAsync(user, ct);
        var previousDelegate = s.OutOfOffice?.DelegateId;
        s.OutOfOffice = ooo;
        await SaveAsync(user, s, ct);

        if (previousDelegate is not null && previousDelegate != ooo?.DelegateId)
            await UpdateIndexAsync(user.TenantId, previousDelegate, user.Id, add: false, ct);
        if (ooo?.DelegateId is { } newDelegate)
            await UpdateIndexAsync(user.TenantId, newDelegate, user.Id, add: true, ct);
        return s;
    }

    private async Task UpdateIndexAsync(string tenantId, string delegateId, string delegatorId, bool add, CancellationToken ct)
    {
        var list = await prefs.GetAsync<List<string>>(tenantId, delegateId, DelegatorsKey, ct) ?? [];
        list.RemoveAll(id => id == delegatorId);
        if (add) list.Add(delegatorId);
        if (list.Count == 0) await prefs.DeleteAsync(tenantId, delegateId, DelegatorsKey, ct);
        else await prefs.SetAsync(tenantId, delegateId, DelegatorsKey, list, ct);
    }

    /// <summary>
    /// Colleagues who are out of office today and delegated to the user. Each entry of the index is checked against the
    /// delegator's own settings, and the delegator must still be an active user of the same tenant.
    /// </summary>
    public async Task<IReadOnlyList<InboxDelegator>> DelegatorsAsync(UserContext user, CancellationToken ct = default)
    {
        List<string> ids;
        try { ids = await prefs.GetAsync<List<string>>(user.TenantId, user.Id, DelegatorsKey, ct) ?? []; }
        catch (Exception ex) when (ex is not OperationCanceledException) { return []; }

        if (accounts is null) return [];
        var today = Today;
        var result = new List<InboxDelegator>();
        foreach (var id in ids.Distinct(StringComparer.Ordinal))
        {
            var account = await accounts.FindByIdAsync(id, ct);
            if (account is null || !account.IsActive || account.TenantId != user.TenantId) continue;
            var settings = await prefs.GetAsync<InboxSettings>(user.TenantId, id, SettingsKey, ct);
            if (settings?.OutOfOffice is not { } ooo || ooo.DelegateId != user.Id || !ooo.IsActiveOn(today)) continue;
            result.Add(new InboxDelegator(ClaimsUserMapper.FromAccount(account), ooo));
        }
        return result.OrderBy(d => d.User.FullName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Display name of a user id (the id itself when unknown).</summary>
    public async Task<string> NameOfAsync(string tenantId, string userId, CancellationToken ct = default) =>
        accounts is not null && await accounts.FindByIdAsync(userId, ct) is { } a && a.TenantId == tenantId && !string.IsNullOrWhiteSpace(a.FullName) ? a.FullName : userId;
}
