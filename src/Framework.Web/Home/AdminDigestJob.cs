using System.Security.Cryptography;
using System.Text;
using Framework.Administration;
using Framework.Documents;
using Framework.Email;
using Framework.Jobs;
using Framework.Localization;
using Framework.Notifications;
using Framework.Persistence;
using Framework.Preferences;
using Framework.Security;
using Framework.Tenancy;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Framework.Web.Home;

/// <summary>
/// Daily summary for administrators: when the administration home (<see cref="AdminOverviewService"/>) has critical or
/// warning items, every active administrator of the tenant gets an inbox notification listing them (and an e-mail with
/// <c>Admin:DailyDigest:SendEmail=true</c>). By default it is sent only when the list changed since the last summary
/// (<c>Admin:DailyDigest:OnlyWhenChanged</c>, default true), so an unresolved item is not repeated every day.
/// <c>Admin:DailyDigest:Enabled=false</c> turns it off. See docs/guides/home-page.md.
/// </summary>
public sealed class AdminDigestJob : IScheduledJob
{
    public const string SignatureKey = "admin.digest.signature";
    private const string SystemUserId = "system";
    public const int MaxLines = 10;

    public string Name => "Framework.AdminDigest";
    public string Schedule => "@daily";

    public async Task ExecuteAsync(ScheduledJobContext context, CancellationToken ct)
    {
        var sp = context.Services;
        var config = sp.GetService<IConfiguration>();
        if (!config.GetFlag("Admin:DailyDigest:Enabled", true)) return;
        if (sp.GetService<AdminOverviewService>() is not { } overviewService) return;

        var tenant = context.TenantId;
        var overview = await overviewService.GetAsync(UserContext.System(tenant), refresh: true, ct);
        var findings = overview.Findings.Where(f => f.Severity >= AdminSeverity.Warning).ToList();
        var signals = overview.Health.Where(h => h.State is AdminHealthState.Critical or AdminHealthState.Warning).ToList();

        var prefs = sp.GetService<IUserPreferenceStore>();
        var signature = Signature(findings, signals);
        var previous = prefs is null ? null : await prefs.GetAsync<string>(tenant, SystemUserId, SignatureKey, ct);
        if (prefs is not null && previous != signature)
            await prefs.SetAsync(tenant, SystemUserId, SignatureKey, signature, ct);
        if (findings.Count == 0 && signals.Count == 0) return;
        if (config.GetFlag("Admin:DailyDigest:OnlyWhenChanged", true) && previous == signature) return;

        var admins = (await sp.GetRequiredService<IUserAccountRepository>().ListAsync(tenant, ct))
            .Where(u => u.IsActive && u.Roles.Any(r => r is UserContext.SystemManager or UserContext.Administrator)).ToList();
        if (admins.Count == 0) return;

        var language = await LanguageAsync(sp, config, tenant, ct);
        var catalog = sp.GetService<TranslationCatalog>();
        string T(string text) => catalog?.Text(tenant, language, text) ?? text;
        string F(string format, params object?[] args) => string.Format(T(format), args);

        var critical = findings.Count(f => f.Severity == AdminSeverity.Critical) + signals.Count(s => s.State == AdminHealthState.Critical);
        var warnings = findings.Count(f => f.Severity == AdminSeverity.Warning) + signals.Count(s => s.State == AdminHealthState.Warning);
        var subject = F("Administration: {0} critical, {1} warnings", critical, warnings);

        var lines = signals.Select(s => $"• {T(s.Label)}: {F(s.Summary, s.Count)}")
            .Concat(findings.Select(f => $"• {F(f.Title, f.Count)}" + (f.Examples is { Count: > 0 } ex ? $" ({string.Join(", ", ex)})" : "")))
            .ToList();
        var body = string.Join("\n", lines.Take(MaxLines))
                   + (lines.Count > MaxLines ? "\n" + F("…and {0} more", lines.Count - MaxLines) : "")
                   + "\n\n" + T("Open the home page for details.");

        var inbox = sp.GetRequiredService<INotificationStore>();
        var live = sp.GetService<INotificationLiveFeed>();
        var emailQueue = config.GetFlag("Admin:DailyDigest:SendEmail", false) ? sp.GetService<IEmailQueue>() : null;
        var day = context.ScheduledTime.ToString("yyyy-MM-dd");
        foreach (var admin in admins)
        {
            var id = new Guid(MD5.HashData(Encoding.UTF8.GetBytes($"{tenant}|admin-digest|{day}|{admin.Id}")));
            var notification = new Notification(id, tenant, admin.Id, subject, body, null, null, context.ScheduledTime,
                Category: NotificationCategories.System);
            inbox.Add(notification);
            if (live is not null) await live.PublishAsync(notification, ct);
            if (emailQueue is not null && !string.IsNullOrWhiteSpace(admin.Email))
                await emailQueue.QueueAsync(tenant, new EmailMessage { To = [admin.Email], Subject = subject, BodyText = body },
                    idempotencyKey: $"admin-digest:{tenant}:{day}:{admin.Id}", ct: ct);
        }
        sp.GetService<ILogger<AdminDigestJob>>()?.LogInformation(
            "Administration summary for tenant {Tenant} sent to {Count} administrator(s): {Critical} critical, {Warnings} warnings",
            tenant, admins.Count, critical, warnings);
    }

    /// <summary>Identifies the content of a summary: the ids and counts of its items, not their order.</summary>
    public static string Signature(IEnumerable<AdminFinding> findings, IEnumerable<AdminHealthSignal> signals)
    {
        var parts = findings.Select(f => $"f:{f.Id}:{f.Count}").Concat(signals.Select(s => $"s:{s.Id}:{s.State}:{s.Count}"))
            .Order(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|", parts))));
    }

    private static async Task<string> LanguageAsync(IServiceProvider sp, IConfiguration? config, string tenant, CancellationToken ct)
    {
        string? tenantLanguage = null;
        if (sp.GetService<TenantDirectory>() is { } tenants)
        {
            try { tenantLanguage = (await tenants.SettingsAsync(tenant, ct)).DefaultLanguage; }
            catch (Exception ex) when (ex is not OperationCanceledException) { /* default language below */ }
        }
        return Languages.Normalize(tenantLanguage) ?? Languages.Normalize(config?["Localization:DefaultLanguage"]) ?? Languages.English;
    }
}

internal static class AdminDigestConfig
{
    public static bool GetFlag(this IConfiguration? config, string key, bool fallback) =>
        bool.TryParse(config?[key], out var value) ? value : fallback;
}
