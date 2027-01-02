using System.Globalization;
using Framework.Actions;
using Framework.Documents;
using Framework.Hooks;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Apps.Erp.Hooks;

public sealed class Announcement { }

/// <summary>
/// Which announcements an employee sees on the Home page: published, inside the publish window, for the employee's
/// company (or all), and for the employee's unit (or all). With "include sub-units" an announcement for a unit also
/// reaches every unit below it. The employee's current company and unit are read from the Employee record, so a
/// transfer takes effect at once.
/// </summary>
internal static class Announcements
{
    public const int MaxShown = 5;

    public static async Task<IReadOnlyList<Document>> VisibleAsync(Masters m, string? employeeId, DateOnly today, CancellationToken ct)
    {
        var emp = string.IsNullOrEmpty(employeeId) ? null : await m.GetAsync("Employee", employeeId, ct);
        var result = new List<Document>();
        foreach (var a in await m.QueryAsync("Announcement", [new FilterClause("is_published", "=", true)], ct, "publish_from", "desc", 200))
        {
            if (!await ReachesAsync(m, a, emp, today, ct)) continue;
            result.Add(a);
            if (result.Count >= MaxShown) break;
        }
        return result;
    }

    /// <summary>The announcement is inside its publish window and meant for this employee's company and unit.</summary>
    public static async Task<bool> ReachesAsync(Masters m, Document announcement, Document? emp, DateOnly today, CancellationToken ct)
    {
        var d = announcement.Data;
        if (d.Date("publish_from") is { } from && from > today) return false;
        if (d.Date("publish_to") is { } to && to < today) return false;
        if (d.Str("target_company") is { } company && !string.Equals(company, emp?.Data.Str("company"), StringComparison.Ordinal)) return false;
        if (d.Str("target_unit") is not { } unit) return true;
        var chain = await UnitChainAsync(m, emp?.Data.Str("organization_unit"), ct);
        return chain.Count > 0 && (chain[0] == unit || (d.Bool("include_sub_units") && chain.Contains(unit)));
    }

    /// <summary>The unit and its parents, nearest first (max. 25 levels, stops on a cycle).</summary>
    public static async Task<List<string>> UnitChainAsync(Masters m, string? unit, CancellationToken ct)
    {
        var chain = new List<string>();
        while (!string.IsNullOrEmpty(unit) && !chain.Contains(unit) && chain.Count < 25)
        {
            chain.Add(unit);
            unit = await m.StrAsync("OrganizationUnit", unit, "parent_org_unit", ct);
        }
        return chain;
    }

    public static bool Acknowledged(Document announcement, string? employeeId) =>
        !string.IsNullOrEmpty(employeeId) && announcement.Data.Rows("acknowledgments").Any(r => r.Str("employee") == employeeId);

    /// <summary>
    /// Records the employee on a mandatory announcement (once). Returns false when concurrent edits kept winning.
    /// An already recorded acknowledgment counts as success.
    /// </summary>
    public static async Task<bool> AcknowledgeAsync(DocumentService docs, IDocumentStore store, TimeProvider clock, string tenantId, string name, string empId, CancellationToken ct)
    {
        var sys = UserContext.System(tenantId);
        var m = new Masters(store, tenantId);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var current = await docs.GetAsync(sys, "Announcement", name, ct);
            if (Acknowledged(current, empId)) return true;
            var rows = current.Data.Rows("acknowledgments").Select(r => new Dictionary<string, object?>(r)).ToList();
            rows.Add(new Dictionary<string, object?>
            {
                ["employee"] = empId,
                ["employee_name"] = await m.StrAsync("Employee", empId, "full_name", ct),
                ["acknowledged_at"] = clock.GetUtcNow().ToString(DatetimeFieldType.Format, CultureInfo.InvariantCulture),
            });
            try
            {
                await docs.UpdateAsync(sys, "Announcement", current.Name, current.Version,
                    new Dictionary<string, object?> { ["acknowledgments"] = rows }, ct);
                return true;
            }
            catch (ConcurrencyException) { /* someone else acknowledged at the same moment: read again */ }
        }
        return false;
    }

    public static bool NeedsAcknowledgment(Document announcement, string? employeeId) =>
        announcement.Data.Bool("require_acknowledgment") && !string.IsNullOrEmpty(employeeId) && !Acknowledged(announcement, employeeId);
}

/// <summary>Announcement: number of acknowledgments; acknowledgment rows come only from the "I have read this" action, the time employees were notified only from the job.</summary>
public sealed class AnnouncementHook : IBeforeValidate<Announcement>
{
    public Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        if (!c.User.IsAdmin && c.Previous is not null)
            d["acknowledgments"] = c.Previous.Data.Rows("acknowledgments").Select(r => new Dictionary<string, object?>(r)).ToList();
        else if (!c.User.IsAdmin)
            d["acknowledgments"] = new List<Dictionary<string, object?>>();
        // Set by EssPublishedNoticeJob only.
        if (!c.User.IsAdmin) d["notified_at"] = c.Previous?.Data.GetValueOrDefault("notified_at");
        d["ack_count"] = (long)d.Rows("acknowledgments").Count;
        return Task.CompletedTask;
    }
}

/// <summary>"I have read this": records the employee once on a mandatory announcement.</summary>
public sealed class AnnouncementAcknowledgeAction(TimeProvider clock) : IFormAction<Announcement>
{
    public string ActionId => "erp.announcement.acknowledge";
    public string Label => "I have read this";
    public string Icon => "check";
    public string Tone => "positive";

    public bool IsVisible(UserContext user, Document doc) => Announcements.NeedsAcknowledgment(doc, user.Attr("employee"));

    public async Task<FormActionResult> ExecuteAsync(FormActionContext ctx, CancellationToken ct)
    {
        var empId = ctx.User.Attr("employee");
        if (string.IsNullOrEmpty(empId)) return FormActionResult.Fail("Your account is not linked to an employee.");
        return await Announcements.AcknowledgeAsync(ctx.Docs, ctx.Services.GetRequiredService<IDocumentStore>(), clock, ctx.Doc.TenantId, ctx.Doc.Name, empId, ct)
            ? FormActionResult.Ok("Thank you, your acknowledgment was recorded.")
            : FormActionResult.Fail("Please try again.");
    }
}
