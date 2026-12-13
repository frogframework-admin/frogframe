using Apps.Erp.Ess;
using Apps.Erp.Ess.Face;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

/// <summary>
/// ESS face recognition: score scale shared with the app, template averaging, and flagging a stored punch after the
/// server's own face check (the ONNX models themselves are not part of the test run).
/// </summary>
sealed partial class Tests
{
    [Test]
    public Task Ess_face_score_scale_matches_the_server_default()
    {
        Assert.Equal(0m, FaceEngine.ScoreFromCosine(-0.2), "negative cosine");
        Assert.Equal(0.8m, FaceEngine.ScoreFromCosine(FaceEngine.CosineThreshold), "OpenCV's SFace threshold is the default ess_min_face_score");
        Assert.True(FaceEngine.ScoreFromCosine(0.30) < 0.8m, "below the threshold: below 0.8");
        Assert.True(FaceEngine.ScoreFromCosine(0.45) is > 0.8m and < 1m, "above the threshold: between 0.8 and 1");
        Assert.Equal(1m, FaceEngine.ScoreFromCosine(0.95), "capped at 1");

        var t = FaceEngine.Average([[1f, 0f, 0f], [0f, 1f, 0f]]);
        Assert.True(Math.Abs(Math.Sqrt(t.Sum(x => x * x)) - 1) < 1e-9, "averaged template has length 1");
        Assert.True(Math.Abs(FaceEngine.Cosine([1f, 0f, 0f], t) - Math.Sqrt(0.5)) < 1e-6, "cosine against the template");
        return Task.CompletedTask;
    }

    [Test]
    public async Task Ess_face_server_check_flags_an_accepted_punch_once()
    {
        var store = new InMemoryEssPunchStore();
        var now = DateTimeOffset.UtcNow;
        var punch = new EssPunch
        {
            Id = Guid.NewGuid(), TenantId = "acme", Employee = "EMP-1", UserId = "u1", PunchType = "in", Status = EssPunchStatus.Accepted,
            ServerTime = now, PunchTime = now, WorkDate = DateOnly.FromDateTime(now.Date),
        };
        await store.InsertAsync(punch);
        await store.MarkProcessedAsync("acme", [punch.Id], "ATT-1", null, now);

        Assert.True(!await store.AddReasonAsync("acme", punch.Id, "EMP-2", EssReason.FaceServerMismatch), "another employee's punch is not touched");
        Assert.True(await store.AddReasonAsync("acme", punch.Id, "EMP-1", EssReason.FaceServerMismatch), "reason added");
        var flagged = (await store.GetAsync("acme", punch.Id))!;
        Assert.True(flagged is { Status: EssPunchStatus.Flagged, ProcessedAt: null } && flagged.Reasons.SequenceEqual([EssReason.FaceServerMismatch]),
            "accepted punch becomes flagged and its day is re-aggregated");
        Assert.True(!await store.AddReasonAsync("acme", punch.Id, "EMP-1", EssReason.FaceServerMismatch), "same reason only once");
        Assert.True(EssReason.Message(EssReason.FaceServerNoFace) != EssReason.FaceServerNoFace, "reason has a message for the employee");
        Assert.True(EssReason.Message(EssReason.PhotoMissing) != EssReason.PhotoMissing, "photo_missing has a message");
    }

    private sealed class EssFaceClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan d) => now += d;
    }

    [Test]
    public async Task Ess_aggregation_flags_punch_missing_photo_after_grace_period()
    {
        var start = new DateTimeOffset(2026, 6, 15, 8, 0, 0, TimeSpan.FromHours(7));
        var clock = new EssFaceClock(start);
        await using var sp = BuildEssRequestProvider(s =>
        {
            s.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock));
        });
        var (docs, _, _) = await MatrixSetupAsync(sp);
        var sys = Framework.Security.UserContext.System("acme");
        var punches = sp.GetRequiredService<IEssPunchStore>();

        await docs.SetSingleAsync(sys, "HRSettings", new Dictionary<string, object?> { ["ess_require_face"] = true });

        var punchId = Guid.NewGuid();
        var workDate = new DateOnly(2026, 6, 15);
        await punches.InsertAsync(new EssPunch
        {
            Id = punchId, TenantId = "acme", Employee = "STAFF-A", UserId = "u-STAFF-A",
            PunchType = "in", Status = EssPunchStatus.Accepted,
            ServerTime = start, PunchTime = start, WorkDate = workDate,
        });

        var job = new EssAttendanceAggregationJob();
        // 1. Within 5-minute grace window: punch is not flagged yet, stays unprocessed for re-check.
        clock.Advance(TimeSpan.FromMinutes(2));
        await job.ExecuteAsync(new Framework.Jobs.ScheduledJobContext
        {
            TenantId = "acme",
            SystemUser = sys,
            Docs = docs,
            Services = sp,
            ScheduledTime = clock.GetUtcNow(),
        }, default);
        var early = (await punches.GetAsync("acme", punchId))!;
        Assert.Equal(EssPunchStatus.Accepted, early.Status, "still accepted within grace period");
        Assert.True(early.ProcessedAt is null, "remains unprocessed while waiting for photo");

        // 2. Past 5-minute grace window without a photo: punch is flagged photo_missing and recorded on Attendance.
        clock.Advance(TimeSpan.FromMinutes(4));
        await job.ExecuteAsync(new Framework.Jobs.ScheduledJobContext
        {
            TenantId = "acme",
            SystemUser = sys,
            Docs = docs,
            Services = sp,
            ScheduledTime = clock.GetUtcNow(),
        }, default);
        var late = (await punches.GetAsync("acme", punchId))!;
        Assert.Equal(EssPunchStatus.Flagged, late.Status, "flagged after grace period without photo");
        Assert.True(late.Reasons.Contains(EssReason.PhotoMissing), "carries photo_missing reason");
        Assert.True(late.ProcessedAt is not null, "marked processed after flagging");

        var att = await docs.GetAsync(sys, "Attendance", late.AttendanceName!);
        Assert.True((att.Data.GetValueOrDefault("ess_flags")?.ToString() ?? "").Contains("No attendance photo"),
            "Attendance.ess_flags notes the missing photo for HR review");
    }
}
