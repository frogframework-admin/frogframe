using System.Collections.Concurrent;
using Framework.Security;
using Microsoft.Extensions.Configuration;

namespace Framework.Web.AI;

/// <summary>
/// Daily token budgets per tenant and per user (<c>AI:Quota:TenantTokensPerDay</c>, <c>AI:Quota:UserTokensPerDay</c>; 0 = unlimited).
/// <see cref="Demand"/> is called BEFORE the model is called; <see cref="Record"/> adds the tokens actually used afterwards.
/// A day is the server's local calendar day. Counters are kept in memory (per node), which is enough to stop runaway cost
/// from one tenant or user; a shared counter can replace this class later without changing callers.
/// </summary>
public sealed class AiQuotaService(TimeProvider clock, IConfiguration? configuration = null)
{
    private readonly ConcurrentDictionary<(string Scope, string Key, DateOnly Day), long> used = new();

    public void Demand(UserContext user)
    {
        var quota = AiOptions.From(configuration).Quota;
        var day = Today();
        Purge(day);

        if (quota.UserTokensPerDay > 0 && Used("user", UserKey(user), day) >= quota.UserTokensPerDay)
            throw new InvalidOperationException("You have reached your daily AI usage limit. Try again tomorrow, or ask an administrator to raise AI:Quota:UserTokensPerDay.");
        if (quota.TenantTokensPerDay > 0 && Used("tenant", user.TenantId, day) >= quota.TenantTokensPerDay)
            throw new InvalidOperationException("Your organization has reached its daily AI usage limit. Try again tomorrow, or ask an administrator to raise AI:Quota:TenantTokensPerDay.");
    }

    public void Record(UserContext user, long tokens)
    {
        if (tokens <= 0) return;
        var day = Today();
        used.AddOrUpdate(("user", UserKey(user), day), tokens, (_, current) => current + tokens);
        used.AddOrUpdate(("tenant", user.TenantId, day), tokens, (_, current) => current + tokens);
    }

    /// <summary>Tokens used today by the user (for display and tests).</summary>
    public long UsedToday(UserContext user) => Used("user", UserKey(user), Today());

    private long Used(string scope, string key, DateOnly day) => used.TryGetValue((scope, key, day), out var v) ? v : 0;
    private static string UserKey(UserContext user) => user.TenantId + "/" + user.Id.ToLowerInvariant();
    private DateOnly Today() => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);

    private void Purge(DateOnly today)
    {
        foreach (var key in used.Keys)
            if (key.Day < today) used.TryRemove(key, out _);
    }
}
