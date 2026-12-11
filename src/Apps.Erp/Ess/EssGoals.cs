using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Ess;

/// <summary>Check-in on one key result: only the fields sent are changed.</summary>
public sealed record EssKeyResultCheckIn(decimal? CurrentValue, bool? IsDone, string? Confidence, string? LatestUpdate);

/// <summary>
/// ESS: goals (OKR) of the signed-in employee, of their direct reports and of the company, and the check-in on a key result
/// (docs/guides/ess-mobile-api.md section 22). Reads and writes run with the employee's own permissions; progress is
/// recomputed by <see cref="OkrObjectiveHook"/>, so the app never calculates it.
/// </summary>
public sealed class EssGoalService(DocumentService docs, IDocumentStore store)
{
    private static readonly string[] Confidence = ["On track", "At risk", "Off track"];
    private static readonly string[] Closed = ["Achieved", "Missed", "Cancelled"];

    /// <param name="scope"><c>mine</c> (default), <c>team</c> (direct reports, read only) or <c>company</c> (company-level goals).</param>
    public async Task<IReadOnlyList<Document>> ListAsync(UserContext user, string employee, string? scope, string? period, CancellationToken ct)
    {
        var filters = scope?.ToLowerInvariant() switch
        {
            "team" => new List<FilterClause> { new("reports_to", "=", employee) },
            "company" => new List<FilterClause> { new("level", "=", "Company") },
            null or "" or "mine" => new List<FilterClause> { new("employee", "=", employee) },
            _ => throw new ValidationFailedException([new FieldError("scope", "Use mine, team or company")]),
        };
        if (!string.IsNullOrWhiteSpace(period)) filters.Add(new FilterClause("period", "=", period.Trim()));
        var items = await new Masters(store, user.TenantId).QueryAsync("OkrObjective", filters, ct, "end_date", "desc", 100);
        return items.Where(g => g.Data.Str("status") != "Cancelled").ToList();
    }

    public Task<Document> GetAsync(UserContext user, string name, CancellationToken ct) =>
        docs.GetAsync(user, "OkrObjective", name, ct); // the document permissions decide what the employee may read

    public async Task<string?> TitleOfAsync(UserContext user, string? name, CancellationToken ct) =>
        string.IsNullOrEmpty(name) ? null : await new Masters(store, user.TenantId).StrAsync("OkrObjective", name, "title", ct);

    /// <summary>Updates one key result of the employee's own goal.</summary>
    public async Task<Document> CheckInAsync(UserContext user, string employee, string name, int index, EssKeyResultCheckIn body, CancellationToken ct)
    {
        var doc = await docs.GetAsync(user, "OkrObjective", name, ct);
        if (doc.Data.Str("employee") != employee)
            throw new InvalidStateException("Only the owner of the goal can check in on its key results.");
        if (Closed.Contains(doc.Data.Str("status")))
            throw new InvalidStateException("This goal is closed; its key results can no longer be changed.");

        var rows = doc.Data.Rows("key_results").Select(r => new Dictionary<string, object?>(r)).ToList();
        if (index < 0 || index >= rows.Count)
            throw new ValidationFailedException([new FieldError("index", $"Key result {index} does not exist")]);
        var row = rows[index];
        var direction = row.Str("direction") ?? GoalMath.Increase;

        if (body.CurrentValue is { } value)
        {
            if (direction == GoalMath.Milestone)
                throw new ValidationFailedException([new FieldError("currentValue", "A milestone has no value; send isDone")]);
            row["current_value"] = value;
        }
        if (body.IsDone is { } done)
        {
            if (direction != GoalMath.Milestone)
                throw new ValidationFailedException([new FieldError("isDone", "Only a milestone is marked done; send currentValue")]);
            row["is_done"] = done;
        }
        if (body.Confidence is { } confidence)
        {
            if (!Confidence.Contains(confidence))
                throw new ValidationFailedException([new FieldError("confidence", $"Choose one of {string.Join(", ", Confidence)}")]);
            row["confidence"] = confidence;
        }
        if (body.LatestUpdate is { } update)
            row["latest_update"] = string.IsNullOrWhiteSpace(update) ? null : update.Trim() is var t && t.Length > 200 ? t[..200] : update.Trim();

        return await docs.UpdateAsync(user, "OkrObjective", name, doc.Version, new Dictionary<string, object?> { ["key_results"] = rows }, ct);
    }

    public static object Dto(Document d, bool detail, string? parentTitle = null) => new
    {
        name = d.Name, title = d.Data.Str("title"), period = d.Data.Str("period"), level = d.Data.Str("level"),
        status = d.Data.Str("status"), progressPercent = d.Data.Dec("progress_percent"),
        employee = d.Data.Str("employee"), employeeName = d.Data.Str("employee_name"),
        startDate = d.Data.Str("start_date"), endDate = d.Data.Str("end_date"),
        description = detail ? d.Data.Str("description") : null,
        parent = detail && d.Data.Str("parent_objective") is { } p ? new { name = p, title = parentTitle } : null,
        keyResults = d.Data.Rows("key_results").Select((r, i) => new
        {
            index = i, description = r.Str("description"), direction = r.Str("direction") ?? GoalMath.Increase,
            startValue = r.Dec("start_value"), targetValue = r.Dec("target_value"), currentValue = r.Dec("current_value"),
            uom = r.Str("uom"), isDone = r.Bool("is_done"), weight = r.Dec("weight"),
            progressPercent = r.Dec("progress_percent"), confidence = r.Str("confidence") ?? "On track", latestUpdate = r.Str("latest_update"),
        }),
    };
}
