using Apps.Erp;
using Apps.Erp.Ess;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Persistence;
using Framework.Files;
using Framework.Jobs;
using Framework.Metadata;
using Framework.Security;
using Framework.Web;
using Framework.Web.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// ESS mobile attendance tests: geofence, device binding, mock location, offline window, double-tap, night shift rules,
/// idempotent punch store, cross-tenant/cross-employee ID isolation, cache invalidation on HR edits, and photo aggregation onto Attendance.
/// </summary>
sealed partial class Tests
{
    private static readonly TimeZoneInfo EssZone = EssAttendanceService.ResolveTimeZone("Asia/Jakarta");
    private static readonly EssSite EssHq = new("JKT-HQ", "Headquarters Jakarta", -6.225100m, 106.809000m, 150);
    private static readonly EssSite EssWarehouse = new("CKR-WH", "Cikarang Warehouse", -6.348000m, 107.165000m, 300);
    private static readonly EssEmployeeProfile EssEmp = new()
    {
        Employee = "EMP-0001", FullName = "Ahmad", LocationCode = "JKT-HQ", DeviceId = "phone-1", AttendanceMode = EssAttendanceMode.AssignedLocation,
    };

    private static EssPunchRequest EssReq(string type = "in", decimal lat = -6.2252m, decimal lon = 106.8091m, decimal accuracy = 10m, string device = "phone-1") =>
        new() { Id = Guid.NewGuid(), Type = type, Latitude = lat, Longitude = lon, Accuracy = accuracy, DeviceId = device };

    private static EssPunch EssStored(string type, DateTimeOffset at, DateOnly workDate) => new()
    {
        Id = Guid.NewGuid(), TenantId = "acme", Employee = "EMP-0001", UserId = "u", PunchType = type, Status = EssPunchStatus.Accepted,
        ServerTime = at, PunchTime = at, WorkDate = workDate,
    };

    [Test]
    public Task Ess_punch_inside_radius_is_accepted_and_outside_is_rejected()
    {
        var now = new DateTimeOffset(2026, 11, 18, 1, 0, 0, TimeSpan.Zero); // 08:00 WIB
        var policy = new EssAttendancePolicy();
        var ok = EssAttendanceRules.Evaluate(EssReq(), "in", EssEmp, [EssHq, EssWarehouse], policy, null, now, EssZone);
        Assert.Equal(EssPunchStatus.Accepted, ok.Status, "punch inside office radius is accepted");
        Assert.Equal("JKT-HQ", ok.Site?.Code, "matched assigned employee work location");
        Assert.Equal(new DateOnly(2026, 11, 18), ok.WorkDate, "work date matches local WIB date");

        // ~1.1 km from office; Assigned location mode only matches assigned site.
        var far = EssAttendanceRules.Evaluate(EssReq(lat: -6.2350m), "in", EssEmp, [EssHq, EssWarehouse], policy, null, now, EssZone);
        Assert.Equal(EssPunchStatus.Rejected, far.Status, "outside radius is rejected");
        Assert.True(far.Reasons.Contains(EssReason.OutsideGeofence), "outside_geofence reason recorded");

        var lenient = EssAttendanceRules.Evaluate(EssReq(lat: -6.2350m), "in", EssEmp, [EssHq], policy with { RejectOutsideGeofence = false }, null, now, EssZone);
        Assert.Equal(EssPunchStatus.Flagged, lenient.Status, "lenient policy accepts but flags outside geofence");

        var anyOffice = EssAttendanceRules.Evaluate(EssReq(lat: -6.3481m, lon: 107.1651m), "in", EssEmp with { AttendanceMode = EssAttendanceMode.AnyOffice },
            [EssHq, EssWarehouse], policy, null, now, EssZone);
        Assert.Equal("CKR-WH", anyOffice.Site?.Code, "Any office mode matches nearest site");
        Assert.Equal(EssPunchStatus.Accepted, anyOffice.Status, "punch at warehouse accepted in Any office mode");

        var anywhere = EssAttendanceRules.Evaluate(EssReq(lat: -7.25m, lon: 112.75m), "in", EssEmp with { AttendanceMode = EssAttendanceMode.Anywhere },
            [EssHq], policy, null, now, EssZone);
        Assert.Equal(EssPunchStatus.Accepted, anywhere.Status, "field staff (Anywhere) is not restricted by radius");
        return Task.CompletedTask;
    }

    [Test]
    public Task Ess_device_mock_location_and_double_tap_rules()
    {
        var now = new DateTimeOffset(2026, 11, 18, 1, 0, 0, TimeSpan.Zero);
        var policy = new EssAttendancePolicy();

        var otherPhone = EssAttendanceRules.Evaluate(EssReq(device: "phone-2"), "in", EssEmp, [EssHq], policy, null, now, EssZone);
        Assert.Equal(EssPunchStatus.Rejected, otherPhone.Status, "unregistered phone rejected when device binding is active");
        Assert.True(otherPhone.Reasons.Contains(EssReason.DeviceNotRegistered), "device_not_registered reason recorded");

        var firstPhone = EssAttendanceRules.Evaluate(EssReq(device: "phone-9"), "in", EssEmp with { DeviceId = null }, [EssHq], policy, null, now, EssZone);
        Assert.True(firstPhone.BindDevice && firstPhone.Status == EssPunchStatus.Accepted, "first phone is accepted and marked for binding");

        var mock = EssAttendanceRules.Evaluate(EssReq() with { IsMockLocation = true }, "in", EssEmp, [EssHq], policy, null, now, EssZone);
        Assert.Equal(EssPunchStatus.Rejected, mock.Status, "mock location is rejected");

        var noGps = EssAttendanceRules.Evaluate(EssReq() with { Latitude = null, Longitude = null }, "in", EssEmp, [EssHq], policy, null, now, EssZone);
        Assert.True(noGps.Status == EssPunchStatus.Rejected && noGps.Reasons.Contains(EssReason.LocationMissing), "missing GPS rejected");

        var lowAccuracy = EssAttendanceRules.Evaluate(EssReq(accuracy: 250m), "in", EssEmp, [EssHq], policy, null, now, EssZone);
        Assert.True(lowAccuracy.Status == EssPunchStatus.Flagged && lowAccuracy.Reasons.Contains(EssReason.LowAccuracy), "low GPS accuracy flagged");

        var previous = EssStored("in", now.AddSeconds(-20), new DateOnly(2026, 11, 18));
        var doubleTap = EssAttendanceRules.Evaluate(EssReq(), "in", EssEmp, [EssHq], policy, previous, now, EssZone);
        Assert.True(doubleTap.Status == EssPunchStatus.Rejected && doubleTap.Reasons.Contains(EssReason.TooSoon), "double-tap rejected");
        return Task.CompletedTask;
    }

    [Test]
    public Task Ess_impossible_travel_and_compromised_device_are_flagged_and_can_be_rejected()
    {
        var now = new DateTimeOffset(2026, 11, 18, 1, 0, 0, TimeSpan.Zero);
        // Previous punch 5 minutes ago at the warehouse (about 42 km from HQ): needs roughly 500 km/h.
        var previous = EssStored("in", now.AddMinutes(-5), new DateOnly(2026, 11, 18)) with
        {
            Latitude = EssWarehouse.Latitude, Longitude = EssWarehouse.Longitude, AccuracyM = 10m,
        };
        var anywhere = EssEmp with { AttendanceMode = EssAttendanceMode.Anywhere };
        var policy = new EssAttendancePolicy { MinPunchIntervalMinutes = 1 };

        var jump = EssAttendanceRules.Evaluate(EssReq("out"), "out", anywhere, [EssHq, EssWarehouse], policy, previous, now, EssZone);
        Assert.True(jump.Reasons.Contains(EssReason.ImpossibleTravel), "a 42 km jump in 5 minutes is flagged");
        Assert.Equal(EssPunchStatus.Flagged, jump.Status, "flagged, not rejected, by default");

        var strict = EssAttendanceRules.Evaluate(EssReq("out"), "out", anywhere, [EssHq, EssWarehouse],
            policy with { RejectImpossibleTravel = true }, previous, now, EssZone);
        Assert.Equal(EssPunchStatus.Rejected, strict.Status, "rejected when the policy says so");

        var slow = EssAttendanceRules.Evaluate(EssReq("out"), "out", anywhere, [EssHq, EssWarehouse], policy, previous with { PunchTime = now.AddHours(-3), ServerTime = now.AddHours(-3) }, now, EssZone);
        Assert.True(!slow.Reasons.Contains(EssReason.ImpossibleTravel), "the same trip in 3 hours is plausible");

        var jitter = previous with { Latitude = EssHq.Latitude + 0.002m, Longitude = EssHq.Longitude }; // about 220 m away
        var near = EssAttendanceRules.Evaluate(EssReq("out"), "out", anywhere, [EssHq], policy, jitter with { PunchTime = now.AddSeconds(-90) }, now, EssZone);
        Assert.True(!near.Reasons.Contains(EssReason.ImpossibleTravel), "hops under 1 km are GPS jitter");

        var rooted = EssAttendanceRules.Evaluate(EssReq() with { IsDeviceCompromised = true }, "in", EssEmp, [EssHq], new EssAttendancePolicy(), null, now, EssZone);
        Assert.True(rooted.Status == EssPunchStatus.Flagged && rooted.Reasons.Contains(EssReason.DeviceCompromised), "rooted phone is flagged by default");
        var rootedStrict = EssAttendanceRules.Evaluate(EssReq() with { IsDeviceCompromised = true }, "in", EssEmp, [EssHq],
            new EssAttendancePolicy { RejectCompromisedDevice = true }, null, now, EssZone);
        Assert.Equal(EssPunchStatus.Rejected, rootedStrict.Status, "rooted phone rejected when the policy says so");
        return Task.CompletedTask;
    }

    [Test]
    public Task Ess_offline_punch_and_night_shift_work_date()
    {
        var now = new DateTimeOffset(2026, 11, 18, 2, 0, 0, TimeSpan.Zero); // 09:00 WIB
        var policy = new EssAttendancePolicy();

        var offlineAt = now.AddHours(-1);
        var offline = EssAttendanceRules.Evaluate(EssReq() with { IsOffline = true, DeviceTime = offlineAt }, "in", EssEmp, [EssHq], policy, null, now, EssZone);
        Assert.Equal(offlineAt, offline.PunchTime, "offline punch uses device timestamp");
        Assert.Equal(EssPunchStatus.Flagged, offline.Status, "offline punch is flagged for review");

        var tooOld = EssAttendanceRules.Evaluate(EssReq() with { IsOffline = true, DeviceTime = now.AddHours(-30) }, "in", EssEmp, [EssHq], policy, null, now, EssZone);
        Assert.Equal(EssPunchStatus.Rejected, tooOld.Status, "offline punch older than 24 hours is rejected");

        // Night shift: clock-in 18-11 22:00 WIB, clock-out 19-11 06:00 WIB -> work date 18-11.
        var checkIn = EssStored("in", new DateTimeOffset(2026, 11, 18, 15, 0, 0, TimeSpan.Zero), new DateOnly(2026, 11, 18));
        var morning = new DateTimeOffset(2026, 11, 18, 23, 0, 0, TimeSpan.Zero);
        var checkOut = EssAttendanceRules.Evaluate(EssReq("out"), "out", EssEmp, [EssHq], policy, checkIn, morning, EssZone);
        Assert.Equal(new DateOnly(2026, 11, 18), checkOut.WorkDate, "clock-out after midnight inherits clock-in date");
        Assert.Equal(EssPunchStatus.Accepted, checkOut.Status, "night shift clock-out accepted");

        var orphanOut = EssAttendanceRules.Evaluate(EssReq("out"), "out", EssEmp, [EssHq], policy, null, now, EssZone);
        Assert.True(orphanOut.Status == EssPunchStatus.Flagged && orphanOut.Reasons.Contains(EssReason.OutWithoutIn), "clock-out without clock-in is flagged");
        return Task.CompletedTask;
    }

    [Test]
    public async Task Ess_punch_store_is_idempotent_and_tracks_pending_days()
    {
        var store = new InMemoryEssPunchStore();
        var at = new DateTimeOffset(2026, 11, 18, 1, 0, 0, TimeSpan.Zero);
        var punch = EssStored("in", at, new DateOnly(2026, 11, 18));
        var (_, created) = await store.InsertAsync(punch);
        var (again, createdAgain) = await store.InsertAsync(punch with { Status = EssPunchStatus.Rejected });
        Assert.True(created && !createdAgain, "replaying with identical ID does not create a duplicate record");
        Assert.Equal(EssPunchStatus.Accepted, again.Status, "replay returns initial evaluation status");

        var pending = await store.PendingDaysAsync("acme", 10);
        Assert.Equal(1, pending.Count, "one employee-day awaiting aggregation");
        await store.MarkProcessedAsync("acme", [punch.Id], "ATT-2026-0000001", null, at);
        Assert.Equal(0, (await store.PendingDaysAsync("acme", 10)).Count, "processed day is no longer pending");

        Assert.True(await store.SetPhotoAsync("acme", punch.Id, "EMP-0001", "f_photo"), "photo linked to own punch");
        Assert.True(!await store.SetPhotoAsync("acme", punch.Id, "EMP-0002", "f_other"), "photo cannot be linked to another employee's punch");
        Assert.Equal(1, (await store.PendingDaysAsync("acme", 10)).Count, "new photo marks work day for re-aggregation");
        Assert.Equal("f_photo", (await store.GetAsync("acme", punch.Id))?.PhotoFileId, "punch retrieved with attached photo ID");
        Assert.True(await store.GetAsync("globex", punch.Id) is null, "cross-tenant punch is isolated");

        var distance = EssAttendanceRules.DistanceMeters(-6.2251m, 106.8090m, -6.2350m, 106.8090m);
        Assert.True(distance is > 1090 and < 1110, $"Haversine distance ~1.1 km (actual {distance:0})");
    }

    [Test]
    public async Task Ess_service_photo_attachment_device_binding_cache_invalidation_and_aggregation()
    {
        var erpMetadataPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Apps.Erp", "Metadata"));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection().Build());
        services.AddFrogFramework(o => o.LoadFrom(erpMetadataPath));
        services.AddFrogFrameworkIdentity();
        services.AddErpHooks();
        await using var provider = services.BuildServiceProvider();

        var docs = provider.GetRequiredService<DocumentService>();
        var ess = provider.GetRequiredService<EssAttendanceService>();
        var files = provider.GetRequiredService<IFileStore>();
        var sys = UserContext.System("acme");

        // Seed minimal HR masters and Employee for ESS flow
        await docs.InsertAsync(sys, "Currency", new Dictionary<string, object?>
        {
            ["currency_code"] = "IDR",
            ["currency_name"] = "Indonesian Rupiah",
        });
        await docs.InsertAsync(sys, "Company", new Dictionary<string, object?>
        {
            ["company_code"] = "ACME",
            ["company_name"] = "PT Acme Nusantara",
            ["base_currency"] = "IDR",
            ["country"] = "ID",
        });
        await docs.InsertAsync(sys, "OrganizationUnit", new Dictionary<string, object?>
        {
            ["org_unit_code"] = "DEPT-IT",
            ["org_unit_name"] = "IT Department",
            ["unit_type"] = "Department",
            ["company"] = "ACME",
            ["staffing_model"] = "Job",
            ["effective_from"] = "2025-01-01",
        });
        await docs.InsertAsync(sys, "JobProfile", new Dictionary<string, object?>
        {
            ["job_code"] = "JOB-IT",
            ["job_title"] = "IT Staff",
            ["job_level"] = "Staff",
        });
        await docs.InsertAsync(sys, "Location", new Dictionary<string, object?>
        {
            ["location_code"] = "JKT-HQ",
            ["location_name"] = "Headquarters Jakarta",
            ["is_active"] = true,
            ["allow_mobile_attendance"] = true,
            ["geolocation"] = "-6.225100,106.809000",
            ["attendance_radius_m"] = 150,
        });
        await docs.InsertAsync(sys, "ShiftType", new Dictionary<string, object?>
        {
            ["shift_name"] = "Office 08-17",
            ["start_time"] = "08:00:00",
            ["end_time"] = "17:00:00",
            ["break_minutes"] = 60,
        });
        await docs.SetSingleAsync(sys, "HRSettings", new Dictionary<string, object?>
        {
            ["default_shift_type"] = "Office 08-17",
            ["ess_bind_device"] = true,
            ["ess_reject_outside_geofence"] = true,
            ["ess_reject_mock_location"] = true,
        });
        var empDoc = await docs.InsertAsync(sys, "Employee", new Dictionary<string, object?>
        {
            ["employee_number"] = "EMP-0001",
            ["full_name"] = "Ahmad Fadilah",
            ["gender"] = "Male",
            ["date_of_birth"] = "1995-05-10",
            ["company"] = "ACME",
            ["organization_unit"] = "DEPT-IT",
            ["job_profile"] = "JOB-IT",
            ["hire_date"] = "2025-01-01",
            ["status"] = "Active",
            ["location"] = "JKT-HQ",
            ["shift_type"] = "Office 08-17",
            ["attendance_mode"] = EssAttendanceMode.AssignedLocation,
        });
        await docs.InsertAsync(sys, "Employee", new Dictionary<string, object?>
        {
            ["employee_number"] = "EMP-0002",
            ["full_name"] = "Budi Santoso",
            ["gender"] = "Male",
            ["date_of_birth"] = "1994-03-15",
            ["company"] = "ACME",
            ["organization_unit"] = "DEPT-IT",
            ["job_profile"] = "JOB-IT",
            ["hire_date"] = "2025-01-01",
            ["status"] = "Active",
            ["location"] = "JKT-HQ",
            ["shift_type"] = "Office 08-17",
            ["attendance_mode"] = EssAttendanceMode.AssignedLocation,
        });

        var empUser = new UserContext(
            "ahmad@acme.co.id",
            "Ahmad Fadilah",
            "acme",
            new HashSet<string> { "Employee" },
            new Dictionary<string, string> { ["employee"] = empDoc.Name });

        // 1. First punch binds phone-A to Employee.ess_device_id
        var inReq = EssReq("in", device: "phone-A");
        var inRes = await ess.PunchAsync(empUser, empDoc.Name, inReq, CancellationToken.None);
        Assert.Equal(EssPunchStatus.Accepted, inRes.Punch.Status, "first punch accepted");
        var updatedEmp = await docs.GetAsync(sys, "Employee", empDoc.Name);
        Assert.Equal("phone-A", updatedEmp.Data["ess_device_id"] as string, "device bound on Employee document");

        // 2. Punch from phone-B is rejected while phone-A is bound
        var wrongPhone = await ess.PunchAsync(empUser, empDoc.Name, EssReq("out", device: "phone-B"), CancellationToken.None);
        Assert.Equal(EssPunchStatus.Rejected, wrongPhone.Punch.Status, "different device rejected");

        // 3. HR resets ess_device_id -> EssCacheInvalidationHook invalidates profile cache immediately -> phone-B is accepted
        await docs.UpdateAsync(sys, "Employee", empDoc.Name, updatedEmp.Version, new Dictionary<string, object?> { ["ess_device_id"] = null });
        var outReq = EssReq("out", device: "phone-B");
        var outRes = await ess.PunchAsync(empUser, empDoc.Name, outReq, CancellationToken.None);
        Assert.Equal(EssPunchStatus.Accepted, outRes.Punch.Status, "new phone accepted immediately after HR reset without stale cache");

        // 4. Cross-employee and cross-tenant UUID collision is blocked (Anti-IDOR)
        var otherEmpUser = new UserContext(
            "budi@acme.co.id",
            "Budi Santoso",
            "acme",
            new HashSet<string> { "Employee" },
            new Dictionary<string, string> { ["employee"] = "EMP-0002" });
        await Assert.Throws<ValidationFailedException>(() =>
            ess.PunchAsync(otherEmpUser, "EMP-0002", inReq, CancellationToken.None), "cross-employee reuse of punch UUID is rejected");

        // 5. Upload PNG selfie to clock-in punch and verify OrphanFileCleanupJob does not prune it
        byte[] validPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52];
        var photoId = await ess.AttachPhotoAsync(empUser, empDoc.Name, inReq.Id, new MemoryStream(validPng), CancellationToken.None);
        Assert.Equal(0, await files.PruneOrphansAsync(DateTimeOffset.UtcNow.AddDays(2)), "punch photo is bound to Attendance and not pruned as orphan");

        // 6. Run EssAttendanceAggregationJob -> materializes Attendance document with check_in, check_out, and check_in_photo
        var job = new EssAttendanceAggregationJob();
        await job.ExecuteAsync(new ScheduledJobContext
        {
            TenantId = "acme",
            SystemUser = sys,
            Docs = docs,
            Services = provider,
            ScheduledTime = DateTimeOffset.UtcNow,
        }, CancellationToken.None);

        var punchAfter = await provider.GetRequiredService<IEssPunchStore>().GetAsync("acme", inReq.Id);
        Assert.True(punchAfter?.AttendanceName is { Length: > 0 } && punchAfter.ProcessError is null,
            $"aggregation succeeded without process_error (got error: {punchAfter?.ProcessError})");

        var attDoc = await docs.GetAsync(empUser, "Attendance", punchAfter!.AttendanceName!);
        Assert.Equal(photoId, attDoc.Data["check_in_photo"] as string, "selfie photo linked onto Attendance document");
        var fileInfo = await files.GetInfoAsync("acme", photoId);
        Assert.Equal(attDoc.Name, fileInfo?.DocName, "file record linked to materialized Attendance document");
    }

    [Test]
    public async Task Ess_subordinates_lists_direct_reports_with_filters()
    {
        await using var sp = BuildEssRequestProvider();
        var (docs, _, _) = await MatrixSetupAsync(sp);
        var sys = UserContext.System("acme");
        var ess = sp.GetRequiredService<EssAttendanceService>();

        var pos = await docs.InsertAsync(sys, "Position", new Dictionary<string, object?>
        {
            ["position_title"] = "Backend Engineer",
            ["organization_unit"] = "DEPT-A",
            ["job_profile"] = "JOB-STD",
        });

        await docs.InsertAsync(sys, "Employee", new Dictionary<string, object?>
        {
            ["employee_number"] = "SUB-001",
            ["full_name"] = "Zara Pratama",
            ["gender"] = "Female",
            ["date_of_birth"] = "1995-04-12",
            ["hire_date"] = "2023-01-10",
            ["company"] = "ACME",
            ["organization_unit"] = "DEPT-A",
            ["position"] = pos.Name,
            ["job_profile"] = "JOB-STD",
            ["work_email"] = "zara@acme.co.id",
            ["reports_to"] = "MGR-A",
            ["status"] = "Active",
        });

        await docs.InsertAsync(sys, "Employee", new Dictionary<string, object?>
        {
            ["employee_number"] = "SUB-002",
            ["full_name"] = "Andi Wijaya",
            ["gender"] = "Male",
            ["date_of_birth"] = "1993-08-20",
            ["hire_date"] = "2022-05-01",
            ["company"] = "ACME",
            ["organization_unit"] = "DEPT-A",
            ["job_profile"] = "JOB-STD",
            ["work_email"] = "andi@acme.co.id",
            ["reports_to"] = "MGR-A",
            ["status"] = "Left",
        });

        var active = await ess.GetSubordinatesAsync("acme", "MGR-A", includeInactive: false, search: null, skip: 0, take: 10, CancellationToken.None);
        Assert.Equal(2, active.Total, "active direct reports include STAFF-A (from MatrixSetup) and SUB-001, excluding Left SUB-002");
        Assert.True(!active.HasMore, "all 2 fit on first page of 10");
        Assert.Equal("Zara Pratama", active.Items[1].FullName, "sorted alphabetically by full_name");
        Assert.Equal("Backend Engineer", active.Items[1].JobTitle, "position_title resolved for jobTitle");

        var page1 = await ess.GetSubordinatesAsync("acme", "MGR-A", includeInactive: false, search: null, skip: 0, take: 1, CancellationToken.None);
        Assert.Equal(2, page1.Total, "total stays 2 when take=1");
        Assert.Equal(1, page1.Items.Count, "first page has 1 item");
        Assert.True(page1.HasMore, "hasMore is true when more items remain");

        var page2 = await ess.GetSubordinatesAsync("acme", "MGR-A", includeInactive: false, search: null, skip: 1, take: 1, CancellationToken.None);
        Assert.Equal(1, page2.Items.Count, "second page has 1 item");
        Assert.True(!page2.HasMore, "hasMore is false on last page");

        var all = await ess.GetSubordinatesAsync("acme", "MGR-A", includeInactive: true, search: null, skip: 0, take: 10, CancellationToken.None);
        Assert.Equal(3, all.Total, "includeInactive includes Left employees");

        var filtered = await ess.GetSubordinatesAsync("acme", "MGR-A", includeInactive: false, search: "backend", skip: 0, take: 10, CancellationToken.None);
        Assert.Equal(1, filtered.Total, "search filters by jobTitle");
        Assert.Equal("SUB-001", filtered.Items[0].Employee, "matched expected subordinate");

        var none = await ess.GetSubordinatesAsync("acme", "STAFF-A", includeInactive: false, search: null, skip: 0, take: 10, CancellationToken.None);
        Assert.Equal(0, none.Total, "non-manager has no subordinates");
    }

    [Test]
    public Task Ess_shift3_overnight_cutoff_uses_scheduled_end_and_approved_overtime()
    {
        var policy = new EssAttendancePolicy { OvernightWindowHours = 16, FinalizeAfterHours = 4 };
        var day1 = new DateOnly(2026, 12, 13);
        var day2 = day1.AddDays(1);
        DateTimeOffset Local(DateOnly d, int h, int m = 0) => new(d.ToDateTime(new TimeOnly(h, m)), TimeSpan.FromHours(7));

        var checkInAt = Local(day1, 22, 0);
        var schedEnd = Local(day2, 7, 0);
        var openIn = new EssPunch
        {
            Id = Guid.NewGuid(), TenantId = "acme", Employee = "EMP-0001", UserId = "u1",
            PunchType = "in", Status = EssPunchStatus.Accepted,
            ServerTime = checkInAt, PunchTime = checkInAt, WorkDate = day1,
        };

        // 1. Normal clock-out at 07:05 -> inherits day1 work date.
        var normalOut = EssAttendanceRules.Evaluate(EssReq("out"), "out", EssEmp, [EssHq], policy, openIn, Local(day2, 7, 5), EssZone, schedEnd, 0);
        Assert.Equal(EssPunchStatus.Accepted, normalOut.Status, "Shift 3 clock-out at 07:05 accepted");
        Assert.Equal(day1, normalOut.WorkDate, "Shift 3 clock-out inherits day1 WorkDate");

        // 2. Missed clock-out at 07:00; attempting clock-out at 13:00 (past 07:00 + 4h = 11:00 cutoff, no OT) -> flagged OutWithoutIn.
        var lateOutNoOt = EssAttendanceRules.Evaluate(EssReq("out"), "out", EssEmp, [EssHq], policy, openIn, Local(day2, 13, 0), EssZone, schedEnd, 0);
        Assert.Equal(EssPunchStatus.Flagged, lateOutNoOt.Status, "13:00 clock-out past 11:00 cutoff is flagged");
        Assert.True(lateOutNoOt.Reasons.Contains(EssReason.OutWithoutIn), "flagged as OutWithoutIn instead of attaching 15h shift to day1");
        Assert.Equal(day2, lateOutNoOt.WorkDate, "does not attach to day1 after cutoff");

        // 3. Same 13:00 clock-out WITH 3h approved overtime (07:00 + 3h + 4h = 14:00 cutoff) -> accepted on day1.
        var lateOutWithOt = EssAttendanceRules.Evaluate(EssReq("out"), "out", EssEmp, [EssHq], policy, openIn, Local(day2, 13, 0), EssZone, schedEnd, openShiftApprovedOvertimeHours: 3m);
        Assert.Equal(EssPunchStatus.Accepted, lateOutWithOt.Status, "13:00 clock-out with 3h approved overtime accepted");
        Assert.Equal(day1, lateOutWithOt.WorkDate, "inherits day1 WorkDate when within overtime-extended cutoff");

        // 4. Missed clock-out on day1, then clocking in again for Shift 3 on day2 at 22:00 -> accepted for day2.
        var nextIn = EssAttendanceRules.Evaluate(EssReq("in"), "in", EssEmp, [EssHq], policy, openIn, Local(day2, 22, 0), EssZone, schedEnd, 0);
        Assert.Equal(EssPunchStatus.Accepted, nextIn.Status, "next night Shift 3 clock-in accepted");
        Assert.Equal(day2, nextIn.WorkDate, "next night Shift 3 clock-in starts day2");

        // 5. Without scheduledEnd, falls back to OvernightWindowHours (16h -> 14:00).
        Assert.Equal(Local(day2, 14, 0), EssAttendanceRules.OvernightCutoff(checkInAt, policy), "fallback uses OvernightWindowHours");
        Assert.Equal(Local(day2, 11, 0), EssAttendanceRules.OvernightCutoff(checkInAt, policy, schedEnd, 0), "scheduled cutoff is 07:00 + 4h");
        return Task.CompletedTask;
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }

    [Test]
    public async Task Ess_clockout_reminder_and_ncout_alert_are_idempotent_for_shift3()
    {
        await using var provider = BuildErpProvider();
        var (docs, store, _) = await MatrixSetupAsync(provider);
        var users = new SocialUsers(new UserContext("u-staff-a", "Staff A", "acme", new HashSet<string> { "Employee" },
            new Dictionary<string, string> { ["employee"] = "STAFF-A" }));
        var inbox = provider.GetRequiredService<INotificationStore>();
        var sys = UserContext.System("acme");

        await docs.InsertAsync(sys, "ShiftType", new Dictionary<string, object?>
        {
            ["shift_name"] = "Shift 3 22-07", ["start_time"] = "22:00:00", ["end_time"] = "07:00:00",
            ["break_minutes"] = 60, ["working_hours_per_day"] = 8, ["working_days_per_week"] = "5",
            ["late_grace_minutes"] = 5, ["early_out_grace_minutes"] = 5, ["is_night_shift"] = true,
        });
        var empA = await docs.GetAsync(sys, "Employee", "STAFF-A");
        await docs.UpdateAsync(sys, "Employee", "STAFF-A", empA.Version, new Dictionary<string, object?> { ["shift_type"] = "Shift 3 22-07" });

        var day1 = new DateOnly(2026, 12, 14); // Monday
        var day2 = day1.AddDays(1);
        var zone = FieldTypeSettings.DefaultTimeZone;
        DateTimeOffset Local(DateOnly d, int h, int min = 0)
        {
            var local = d.ToDateTime(new TimeOnly(h, min));
            return new DateTimeOffset(local, zone.GetUtcOffset(local));
        }

        // STAFF-A clocks in for Shift 3 on day1 at 22:00 and forgets to clock out at 07:00.
        await docs.InsertAsync(sys, "Attendance", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A",
            ["attendance_date"] = D.Iso(day1),
            ["shift_type"] = "Shift 3 22-07",
            ["source"] = "Mobile app",
            ["check_in"] = Local(day1, 22, 0).ToUniversalTime().ToString(DatetimeFieldType.Format, System.Globalization.CultureInfo.InvariantCulture),
        });

        var clock = new MutableClock(Local(day2, 7, 10)); // 10 min after 07:00 -> too early (< 15 min)
        var r0 = await EssClockOutReminderJob.RunAsync(store, users, inbox, "acme", clock);
        Assert.Equal(0, r0.RemindersSent, "no reminder before 15 minutes after scheduled end");
        Assert.Equal(0, r0.NcoutAlertsSent, "no NCOUT alert before deadline");

        clock.Now = Local(day2, 7, 20); // 20 min after 07:00 -> reminder sent once
        var r1 = await EssClockOutReminderJob.RunAsync(store, users, inbox, "acme", clock);
        Assert.Equal(1, r1.RemindersSent, "one clock-out reminder sent at 07:20");
        Assert.Equal(0, r1.NcoutAlertsSent, "no NCOUT alert yet");

        clock.Now = Local(day2, 7, 35); // next 15-minute tick -> idempotent, no duplicate
        var r2 = await EssClockOutReminderJob.RunAsync(store, users, inbox, "acme", clock);
        Assert.Equal(0, r2.RemindersSent, "reminder is not duplicated on subsequent runs");

        clock.Now = Local(day2, 11, 5); // past 07:00 + 4h = 11:00 deadline -> NCOUT alert sent once
        var r3 = await EssClockOutReminderJob.RunAsync(store, users, inbox, "acme", clock);
        Assert.Equal(0, r3.RemindersSent, "reminder window closed after deadline");
        Assert.Equal(1, r3.NcoutAlertsSent, "one NCOUT alert sent after deadline");

        clock.Now = Local(day2, 11, 20); // next tick -> idempotent, no duplicate
        var r4 = await EssClockOutReminderJob.RunAsync(store, users, inbox, "acme", clock);
        Assert.Equal(0, r4.NcoutAlertsSent, "NCOUT alert is not duplicated on subsequent runs");

        var notifications = inbox.ForUser("acme", "u-staff-a").ToList();
        Assert.Equal(2, notifications.Count, "user inbox has exactly 1 reminder + 1 NCOUT alert");
        Assert.True(notifications.Any(n => n.DocType == "Attendance"), "reminder links to Attendance");
        Assert.True(notifications.Any(n => n.DocType == "AttendanceCorrection"), "NCOUT alert links to AttendanceCorrection");
    }

    [Test]
    public Task Ess_who_is_away_paginates_by_WhoIsAwayPageSize_and_filters_by_scope_and_search()
    {
        var date = new DateOnly(2026, 12, 16);
        var awayToday = Enumerable.Range(1, 7)
            .Select(i => new Apps.Erp.Home.AwayEntry(
                Employee: $"EMP-{i:000}",
                FullName: $"Employee {i:00}",
                Position: i % 2 == 0 ? "Engineer" : "Analyst",
                Kind: i <= 3 ? "Time off" : "Day off",
                Detail: i <= 3 ? "Annual" : "Weekly off",
                From: date,
                To: date,
                HalfDay: false,
                Photo: i == 1 ? "file-1" : null))
            .ToList();
        var upcoming = new List<Apps.Erp.Home.AwayEntry>
        {
            new("EMP-099", "Zara Upcoming", "Manager", "Time off", "Annual", date.AddDays(2), date.AddDays(4), false),
        };
        var overview = new Apps.Erp.Home.TeamOverview(date, [], awayToday, 4, upcoming, CompanyWide: true);

        var defaultPageSize = new Framework.Web.UiOptions().WhoIsAwayPageSize;
        Assert.Equal(5, defaultPageSize, "default WhoIsAwayPageSize is 5");

        var page1 = EssAttendanceService.PaginateWhoIsAway(overview, scope: null, search: null, skip: 0, take: defaultPageSize);
        Assert.Equal("today", page1.Scope, "defaults to today scope");
        Assert.Equal(7, page1.Total, "total is 7");
        Assert.Equal(5, page1.Items.Count, "first page has 5 items");
        Assert.True(page1.HasMore, "page 1 has more");
        Assert.Equal("/files/file-1", page1.Items[0].PhotoUrl, "photoUrl mapped");

        var page2 = EssAttendanceService.PaginateWhoIsAway(overview, scope: "today", search: null, skip: 5, take: defaultPageSize);
        Assert.Equal(2, page2.Items.Count, "second page has remaining 2 items");
        Assert.True(!page2.HasMore, "page 2 is last");

        var filtered = EssAttendanceService.PaginateWhoIsAway(overview, scope: "today", search: "Engineer", skip: 0, take: defaultPageSize);
        Assert.Equal(3, filtered.Total, "search filters by position");

        var up = EssAttendanceService.PaginateWhoIsAway(overview, scope: "upcoming", search: null, skip: 0, take: defaultPageSize);
        Assert.Equal("upcoming", up.Scope, "upcoming scope");
        Assert.Equal(1, up.Total, "upcoming total is 1");
        Assert.Equal("EMP-099", up.Items[0].Employee, "upcoming entry returned");
        return Task.CompletedTask;
    }
}
