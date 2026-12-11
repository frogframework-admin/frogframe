using Apps.Erp.Ess;
using Framework.Documents;
using Framework.Metadata;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

/// <summary>ESS goals (OKR): own / team / company lists and the check-in on a key result (progress recomputed by the hook).</summary>
sealed partial class Tests
{
    [Test]
    public async Task Ess_goals_list_by_scope_and_key_result_check_in_recomputes_progress()
    {
        await using var sp = BuildEssRequestProvider(s => s.TryAddSingleton<EssGoalService>());
        var (docs, _, _) = await MatrixSetupAsync(sp);
        var svc = sp.GetRequiredService<EssGoalService>();
        var staff = MatrixUser("STAFF-A");
        var manager = MatrixUser("MGR-A");
        var other = MatrixUser("STAFF-B");

        var goal = await docs.InsertAsync(staff, "OkrObjective", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A", ["period"] = "2026-Q1", ["title"] = "Ship onboarding", ["status"] = "Active",
            ["start_date"] = "2026-01-01", ["end_date"] = "2026-03-31",
            ["key_results"] = new List<Dictionary<string, object?>>
            {
                new() { ["description"] = "Forms signed", ["direction"] = "Increase", ["start_value"] = 0m, ["target_value"] = 100m, ["current_value"] = 0m, ["weight"] = 60m },
                new() { ["description"] = "Handbook published", ["direction"] = "Milestone", ["weight"] = 40m },
            },
        });

        Assert.Equal(1, (await svc.ListAsync(staff, "STAFF-A", null, null, default)).Count, "own goals by default");
        Assert.Equal(0, (await svc.ListAsync(staff, "STAFF-A", "mine", "2026-Q2", default)).Count, "period filter");
        Assert.Equal(1, (await svc.ListAsync(manager, "MGR-A", "team", null, default)).Count, "the manager sees the report's goal");
        Assert.Equal(0, (await svc.ListAsync(other, "STAFF-B", "mine", null, default)).Count, "a peer has none of their own");
        await Assert.Throws<ValidationFailedException>(() => svc.ListAsync(staff, "STAFF-A", "everyone", null, default), "unknown scope");

        var step = await svc.CheckInAsync(staff, "STAFF-A", goal.Name, 0,
            new EssKeyResultCheckIn(50m, null, "At risk", "Half of the forms are in"), default);
        var kr = ((IReadOnlyList<Dictionary<string, object?>>)step.Data["key_results"]!)[0];
        Assert.Equal(50m, Convert.ToDecimal(kr["progress_percent"], System.Globalization.CultureInfo.InvariantCulture), "key result progress recomputed");
        Assert.Equal("At risk", kr["confidence"]?.ToString(), "confidence saved");
        Assert.Equal(30m, Convert.ToDecimal(step.Data["progress_percent"], System.Globalization.CultureInfo.InvariantCulture), "60% weight at 50 and 40% weight at 0");

        var done = await svc.CheckInAsync(staff, "STAFF-A", goal.Name, 1, new EssKeyResultCheckIn(null, true, null, null), default);
        Assert.Equal(70m, Convert.ToDecimal(done.Data["progress_percent"], System.Globalization.CultureInfo.InvariantCulture), "milestone done adds 40");

        await Assert.Throws<ValidationFailedException>(() => svc.CheckInAsync(staff, "STAFF-A", goal.Name, 1, new EssKeyResultCheckIn(5m, null, null, null), default), "a milestone has no value");
        await Assert.Throws<ValidationFailedException>(() => svc.CheckInAsync(staff, "STAFF-A", goal.Name, 0, new EssKeyResultCheckIn(null, true, null, null), default), "only a milestone is marked done");
        await Assert.Throws<ValidationFailedException>(() => svc.CheckInAsync(staff, "STAFF-A", goal.Name, 0, new EssKeyResultCheckIn(null, null, "Fine", null), default), "unknown confidence");
        await Assert.Throws<ValidationFailedException>(() => svc.CheckInAsync(staff, "STAFF-A", goal.Name, 9, new EssKeyResultCheckIn(1m, null, null, null), default), "unknown key result");
        await Assert.Throws<InvalidStateException>(() => svc.CheckInAsync(manager, "MGR-A", goal.Name, 0, new EssKeyResultCheckIn(80m, null, null, null), default), "only the owner checks in");
    }
}
