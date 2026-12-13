using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Metadata;
using Framework.Security;
using Framework.Social;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Attendance codes (ONT, LI, EO, LI/EO, NCIN, NCOUT, ABS, TO-ND, TO-D, DO, INV), daily records for days without
/// punches, and the monthly recap used by payroll (docs/guides/attendance-codes.md).
/// </summary>
sealed partial class Tests
{
    [Test]
    public Task Attendance_classifier_rules()
    {
        var day = new DateOnly(2026, 11, 9); // a Monday
        DateTime At(int h, int m = 0, int addDays = 0) => day.AddDays(addDays).ToDateTime(new TimeOnly(h, m));
        var work = new AttendanceDayInput
        {
            ScheduleType = "WORK", HasShift = true, ScheduledStart = At(8), ScheduledEnd = At(17), LateGraceMinutes = 10, EarlyOutGraceMinutes = 5,
            Now = At(23, 0, 3),
        };
        AttendanceDayResult R(AttendanceDayInput i) => AttendanceClassifier.Classify(i);

        Assert.Equal("ONT", R(work with { CheckIn = At(8, 10), CheckOut = At(16, 55) }).Code, "within both grace periods");
        var li = R(work with { CheckIn = At(8, 25), CheckOut = At(17) });
        Assert.True(li.Code == "LI" && li.LateMinutes == 15 && li.Final, "late 25 min − 10 grace = 15");
        var lo = R(work with { CheckIn = At(8), CheckOut = At(16, 30) });
        Assert.True(lo.Code == "EO" && lo.EarlyOutMinutes == 25, "left 30 min early − 5 grace = 25");
        var both = R(work with { CheckIn = At(8, 40), CheckOut = At(16) });
        Assert.True(both.Code == "LI/EO" && both.LateMinutes == 30 && both.EarlyOutMinutes == 55, "late and early out on the same day");
        Assert.Equal("NCIN", R(work with { CheckOut = At(17) }).Code, "clock-out only");
        var ncout = R(work with { CheckIn = At(8, 20) });
        Assert.True(ncout.Code == "NCOUT" && ncout.LateMinutes == 10, "clock-in only; lateness still recorded");
        Assert.Equal("ABS", R(work).Code, "working day without punches");
        Assert.Equal("ONT", R(work with { CurrentStatus = "Work from home" }).Code, "work from home entered by HR");

        var running = work with { Now = At(19) }; // before 17:00 + 4 h
        Assert.True(R(running).Code is null && !R(running).Final, "absence not decided before the deadline");
        Assert.True(R(running with { CheckIn = At(8) }).Code is null, "no clock-out yet: waiting");
        Assert.Equal("ABS", R(work with { Now = At(21) }).Code, "decided at 17:00 + 4 h");

        Assert.Equal("TO-ND", R(work with { LeaveIsPaid = true, LeaveType = "Annual" }).Code, "paid leave");
        Assert.Equal("TO-D", R(work with { LeaveIsPaid = false, LeaveType = "Unpaid" }).Code, "leave type not 'Paid': salary deducted");
        Assert.Equal("TO-D", R(work with { LeaveIsPaid = false, CheckIn = At(8), CheckOut = At(17) }).Code, "full-day leave wins over punches");
        Assert.Equal("ONT", R(work with { LeaveIsPaid = true, LeaveIsHalfDay = true, CheckIn = At(13), CheckOut = At(17) }).Code, "half-day leave: lateness not counted");
        Assert.Equal("TO-ND", R(work with { LeaveIsPaid = true, LeaveIsHalfDay = true }).Code, "half-day leave without punches");

        var rest = work with { ScheduleType = "REST" };
        Assert.Equal("DO", R(rest).Code, "scheduled rest day");
        Assert.Equal("DO", R(work with { IsPublicHoliday = true }).Code, "public holiday on a working schedule");
        Assert.Equal("DO", R(rest with { CheckIn = At(9), CheckOut = At(12) }).Code, "day off stays DO even with clock-in/out");
        Assert.Equal("DO", R(rest with { CheckIn = At(9), CheckOut = At(12), HasApprovedOvertime = true }).Code, "worked on a day off with approved overtime");
        Assert.Equal("DO", R(work with { ScheduleType = null, CurrentStatus = "Day off", CheckIn = At(9), CheckOut = At(12) }).Code, "status Day off without WORK schedule stays DO");

        Assert.Equal("INV", R(work with { CheckIn = At(3), CheckOut = At(17) }).Code, "clock-in more than 4 h before the shift");
        Assert.Equal("INV", R(work with { CheckIn = At(18), CheckOut = At(19) }).Code, "clock-in after the shift end");
        Assert.Equal("INV", R(work with { CheckIn = At(8), CheckOut = At(17), FlaggedPunches = "Check-in 08:00: outside location radius" }).Code, "flagged mobile punch");

        // Night shift 22:00–06:00: clock-in 22:20, clock-out 06:00 next day.
        var night = work with { ScheduledStart = At(22), ScheduledEnd = At(6, 0, 1), CheckIn = At(22, 20), CheckOut = At(6, 0, 1) };
        Assert.True(R(night) is { Code: "LI", LateMinutes: 10 }, "cross-midnight shift");
        Assert.True(R(work with { HasShift = false, ScheduledStart = null, ScheduledEnd = null }).Code is null, "no shift: no code");

        Assert.Equal("Absent", AttendanceCodes.StatusFor("ABS", "Present"), "ABS keeps payroll's Absent status");
        Assert.Equal("Work from home", AttendanceCodes.StatusFor("LI", "Work from home"), "present codes keep WFH");
        Assert.Equal("Day off", AttendanceCodes.StatusFor("DO", "Present"), "DO status");
        return Task.CompletedTask;
    }

    [Test]
    public async Task Attendance_days_and_monthly_recap_from_schedule_punches_and_leave()
    {
        await using var provider = BuildErpProvider();
        var (docs, store, m) = await MatrixSetupAsync(provider);
        var sys = UserContext.System("acme");
        var hr = MatrixUser("HR-USER", "HR", "Employee");
        await docs.InsertAsync(sys, "ShiftType", new Dictionary<string, object?>
        {
            ["shift_name"] = "Office 08-17", ["start_time"] = "08:00:00", ["end_time"] = "17:00:00", ["break_minutes"] = 60, ["working_hours_per_day"] = 8,
            ["working_days_per_week"] = "5", ["late_grace_minutes"] = 10, ["early_out_grace_minutes"] = 5, ["is_night_shift"] = false,
        });
        foreach (var e in new[] { "STAFF-A", "STAFF-B" })
        {
            var emp = await docs.GetAsync(sys, "Employee", e);
            await docs.UpdateAsync(sys, "Employee", e, emp.Version, new Dictionary<string, object?> { ["shift_type"] = "Office 08-17" });
        }
        await docs.InsertAsync(sys, "LeaveType", new Dictionary<string, object?> { ["leave_type_name"] = "Unpaid", ["is_annual_quota"] = false, ["is_paid"] = false, ["max_consecutive_days"] = 30 });

        var monday = MatrixToday.AddDays(-14);
        while (monday.DayOfWeek != DayOfWeek.Monday) monday = monday.AddDays(-1);
        var zone = FieldTypeSettings.DefaultTimeZone;
        string Utc(DateOnly d, int h, int min = 0)
        {
            var local = d.ToDateTime(new TimeOnly(h, min));
            return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime().ToString(DatetimeFieldType.Format, System.Globalization.CultureInfo.InvariantCulture);
        }
        async Task<Document> Leave(string emp, string type, DateOnly d)
        {
            var l = await docs.InsertAsync(hr, "LeaveApplication", new Dictionary<string, object?>
                { ["employee"] = emp, ["leave_type"] = type, ["from_date"] = D.Iso(d), ["to_date"] = D.Iso(d), ["reason"] = "Away" });
            l = await docs.RunActionAsync(hr, "LeaveApplication", l.Name, "Submit for approval", l.Version, null);
            return await docs.RunActionAsync(hr, "LeaveApplication", l.Name, "Approve (HR)", l.Version, "OK");
        }
        async Task<Document> Punch(string emp, DateOnly d, (int H, int M)? @in, (int H, int M)? @out, string? status = null)
        {
            var data = new Dictionary<string, object?> { ["employee"] = emp, ["attendance_date"] = D.Iso(d), ["source"] = "Machine" };
            if (@in is { } i) data["check_in"] = Utc(d, i.H, i.M);
            if (@out is { } o) data["check_out"] = Utc(d, o.H, o.M);
            if (status is not null) data["status"] = status;
            return await docs.InsertAsync(hr, "Attendance", data);
        }

        await Leave("STAFF-A", "Unpaid", monday.AddDays(4));            // Friday
        await Leave("STAFF-B", "Annual", monday);                       // Monday
        var li = await Punch("STAFF-A", monday, (8, 25), (17, 0));
        Assert.True(li.Data.Str("attendance_code") == "LI" && li.Data.Dec("late_minutes") == 15 && li.Data.Bool("code_final"), "LI with 15 minutes");
        var lo = await Punch("STAFF-A", monday.AddDays(1), (7, 55), (16, 30));
        Assert.True(lo.Data.Str("attendance_code") == "EO" && lo.Data.Dec("early_out_minutes") == 25, "EO with 25 minutes");
        Assert.Equal("NCOUT", (await Punch("STAFF-A", monday.AddDays(2), (8, 30), null)).Data.Str("attendance_code"), "NCOUT");
        Assert.Equal("ONT", (await Punch("STAFF-B", monday.AddDays(1), (7, 50), (17, 5))).Data.Str("attendance_code"), "ONT");
        Assert.Equal("INV", (await Punch("STAFF-B", monday.AddDays(2), (3, 0), (17, 0))).Data.Str("attendance_code"), "INV outside the shift window");
        Assert.Equal("DO", (await Punch("STAFF-B", monday.AddDays(5), (9, 0), (12, 0))).Data.Str("attendance_code"), "DO on Saturday even with punches");
        var manual = await docs.InsertAsync(hr, "Attendance", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-B", ["attendance_date"] = D.Iso(monday.AddDays(3)), ["status"] = "Work from home", ["code_manual"] = true, ["attendance_code"] = "LI",
        });
        Assert.True(manual.Data.Str("attendance_code") == "LI" && manual.Data.Str("status") == "Work from home", "code and status set by HR are kept");

        var r = await AttendanceDays.EnsureAsync(docs, store, "acme", monday, monday.AddDays(6), recalculateAll: true, TimeProvider.System, null, default, employee: "STAFF-A");
        Assert.True(r.Created == 4 && r.Failed == 0, $"Thursday (ABS), Friday (leave), Saturday and Sunday (DO) created: {r}");
        var thu = (await m.QueryAsync("Attendance", [new("employee", "=", "STAFF-A"), new("attendance_date", "=", D.Iso(monday.AddDays(3)))], default)).Single();
        Assert.True(thu.Data.Str("attendance_code") == "ABS" && thu.Data.Str("status") == "Absent" && thu.Data.Str("source") == "System", "ABS record for a day without punches");

        await AttendanceDays.EnsureAsync(docs, store, "acme", monday, monday.AddDays(6), recalculateAll: true, TimeProvider.System, null, default, employee: "STAFF-B");
        var rows = (await AttendanceDays.RecapAsync(store, "acme", monday, monday.AddDays(6), default)).ToDictionary(x => x.Employee);
        var a = rows["STAFF-A"];
        Assert.Equal("LI1 EO1 NCOUT1 ABS1 TO-D1 DO2", $"LI{a.Count("LI")} EO{a.Count("EO")} NCOUT{a.Count("NCOUT")} ABS{a.Count("ABS")} TO-D{a.Count("TO-D")} DO{a.Count("DO")}", "STAFF-A week");
        Assert.True(a is { LateDays: 1, LateMinutes: 15, EarlyOutDays: 1, EarlyOutMinutes: 25, UnclassifiedDays: 0 }, "minutes and open days");
        var b = rows["STAFF-B"];
        Assert.Equal("TO-ND1 ONT1 INV1 LI1 DO2", $"TO-ND{b.Count("TO-ND")} ONT{b.Count("ONT")} INV{b.Count("INV")} LI{b.Count("LI")} DO{b.Count("DO")}",
            "STAFF-B week: the code set by HR is kept by Recalculate");
        Assert.True(b.Count("ABS") == 1, "Friday without punches");
    }

    [Test]
    public Task Attendance_recap_cutoff_range()
    {
        Assert.Equal((new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)),
            AttendanceDays.RecapRange(2026, 11, 1, 31), "default full calendar month");
        Assert.Equal((new DateOnly(2026, 10, 21), new DateOnly(2026, 11, 20)),
            AttendanceDays.RecapRange(2026, 11, 21, 20), "cut-off 21..20 spans previous month to selected month");
        Assert.Equal((new DateOnly(2025, 12, 21), new DateOnly(2026, 1, 20)),
            AttendanceDays.RecapRange(2026, 1, 21, 20), "January cut-off crosses year boundary");
        Assert.Equal((new DateOnly(2026, 2, 28), new DateOnly(2026, 3, 30)),
            AttendanceDays.RecapRange(2026, 3, 31, 30), "days are clamped to month length");
        return Task.CompletedTask;
    }

    [Test]
    public async Task Payslip_attendance_tab_uses_hr_cutoff()
    {
        await using var provider = BuildErpProvider();
        var (docs, _, _) = await MatrixSetupAsync(provider);
        var sys = UserContext.System("acme");
        var hrPayroll = MatrixUser("HR-PAY", "HR-Payroll", "HR");

        await docs.SetSingleAsync(sys, "HRSettings", new Dictionary<string, object?>
        {
            ["attendance_cutoff_start_day"] = 21,
            ["attendance_cutoff_end_day"] = 20,
        });

        await docs.InsertAsync(sys, "ShiftType", new Dictionary<string, object?>
        {
            ["shift_name"] = "Office 08-17", ["start_time"] = "08:00:00", ["end_time"] = "17:00:00", ["break_minutes"] = 60,
            ["working_hours_per_day"] = 8, ["working_days_per_week"] = "5", ["late_grace_minutes"] = 10, ["early_out_grace_minutes"] = 5, ["is_night_shift"] = false,
        });
        var emp = await docs.GetAsync(sys, "Employee", "STAFF-A");
        await docs.UpdateAsync(sys, "Employee", "STAFF-A", emp.Version, new Dictionary<string, object?> { ["shift_type"] = "Office 08-17", ["ptkp_status"] = "TK/0" });

        await docs.InsertAsync(sys, "SalaryComponent", new Dictionary<string, object?> { ["component_name"] = "Gaji Pokok", ["component_type"] = "Earning", ["is_active"] = true, ["is_taxable"] = true, ["is_regular"] = true, ["in_bpjs_base"] = true });
        await docs.InsertAsync(sys, "Account", new Dictionary<string, object?> { ["account_code"] = "5100", ["account_name"] = "Salary Expense", ["root_type"] = "Expense", ["report_type"] = "Profit and Loss", ["normal_balance"] = "Debit", ["is_group"] = false });
        await docs.InsertAsync(sys, "Account", new Dictionary<string, object?> { ["account_code"] = "2110", ["account_name"] = "Salary Payable", ["root_type"] = "Liability", ["report_type"] = "Balance Sheet", ["normal_balance"] = "Credit", ["is_group"] = false });
        await docs.SetSingleAsync(sys, "PayrollSettings", new Dictionary<string, object?> { ["base_salary_component"] = "Gaji Pokok", ["salary_expense_account"] = "5100", ["salary_payable_account"] = "2110", ["pph21_payable_account"] = "2110" });

        var sa = await docs.InsertAsync(sys, "SalaryAssignment", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A", ["company"] = "ACME", ["from_date"] = "2026-01-01", ["is_active"] = true,
            ["earnings"] = new List<Dictionary<string, object?>> { new() { ["salary_component"] = "Gaji Pokok", ["amount"] = 5_000_000m } },
        });
        await docs.RunActionAsync(sys, "SalaryAssignment", sa.Name, DocActions.Submit, sa.Version, null);

        // Insert Attendance inside cut-off (2026-10-21..2026-11-20) and outside cut-off (2026-10-20, 2026-11-23).
        var zone = FieldTypeSettings.DefaultTimeZone;
        string Utc(DateOnly d, int h, int min = 0)
        {
            var local = d.ToDateTime(new TimeOnly(h, min));
            return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime().ToString(DatetimeFieldType.Format, System.Globalization.CultureInfo.InvariantCulture);
        }
        async Task Punch(DateOnly d)
        {
            await docs.InsertAsync(sys, "Attendance", new Dictionary<string, object?>
            {
                ["employee"] = "STAFF-A", ["attendance_date"] = D.Iso(d), ["source"] = "Machine",
                ["check_in"] = Utc(d, 8, 0), ["check_out"] = Utc(d, 17, 0),
            });
        }
        await Punch(new DateOnly(2026, 10, 20)); // before cut-off
        await Punch(new DateOnly(2026, 10, 21)); // first day of cut-off
        await Punch(new DateOnly(2026, 11, 20)); // last day of cut-off
        await Punch(new DateOnly(2026, 11, 23)); // after cut-off

        var run = await docs.InsertAsync(sys, "PayrollRun", new Dictionary<string, object?> { ["company"] = "ACME", ["period"] = "2026-11", ["posting_date"] = "2026-11-30" });
        var slip = await docs.InsertAsync(hrPayroll, "Payslip", new Dictionary<string, object?> { ["payroll_run"] = run.Name, ["employee"] = "STAFF-A" });

        Assert.Equal("2026-10-21", slip.Data.Str("attendance_from_date"), "cut-off starts on 21st of previous month");
        Assert.Equal("2026-11-20", slip.Data.Str("attendance_to_date"), "cut-off ends on 20th of current month");
        Assert.Equal(2m, slip.Data.Dec("att_on_time_days"), "summary counts only records inside cut-off");
        var rows = slip.Data.Rows("attendance_records");
        Assert.Equal(2, rows.Count, "daily attendance table contains only records in cut-off range");
        Assert.Equal("2026-10-21 (Wed)", rows[0].Str("attendance_date"), "first row date with day");
        Assert.Equal("2026-11-20 (Fri)", rows[1].Str("attendance_date"), "last row date with day");

        // Employee OnLoad populates Attendance & Daily attendance tabs for the current cut-off period.
        await Punch(MatrixToday);
        var loadedEmp = await docs.GetAsync(sys, "Employee", "STAFF-A");
        Assert.True(!string.IsNullOrEmpty(loadedEmp.Data.Str("attendance_from_date")), "Employee OnLoad sets attendance_from_date");
        Assert.True(!string.IsNullOrEmpty(loadedEmp.Data.Str("attendance_to_date")), "Employee OnLoad sets attendance_to_date");
        Assert.True(loadedEmp.Data.Rows("attendance_records").Any(r => r.Str("attendance_date") == PayslipHook.FormatAttendanceDateWithDay(MatrixToday)), "Employee OnLoad includes today's attendance with day in cut-off");

        // Selecting Month & Year combo boxes on Employee refreshes Attendance & Daily attendance even for read-only Manager.
        var manager = MatrixUser("MGR-1", "Manager");
        var empData = new Dictionary<string, object?>(loadedEmp.Data)
        {
            ["attendance_month"] = "11 - November",
            ["attendance_year"] = "2026",
        };
        await docs.ApplyFieldChangeAsync(manager, "Employee", empData, "attendance_month", docName: "STAFF-A");
        Assert.Equal("2026-10-21", empData.Str("attendance_from_date"), "month/year combo box selects 2026-10-21 start");
        Assert.Equal("2026-11-20", empData.Str("attendance_to_date"), "month/year combo box selects 2026-11-20 end");
        Assert.Equal(2m, empData.Dec("att_on_time_days"), "month/year combo box refreshes summary");
        Assert.Equal(2, empData.Rows("attendance_records").Count, "month/year combo box refreshes daily attendance rows");
        Assert.Equal("2026-10-21 (Wed)", empData.Rows("attendance_records")[0].Str("attendance_date"), "daily attendance row includes day of week");
    }

    [Test]
    public async Task Attendance_history_validates_90_day_limit_orders_by_latest_punch_and_flags_late_or_early()
    {
        var start = new DateOnly(2026, 11, 1);
        Assert.True(AttendanceDays.ValidateHistoryRange(start, start) is null, "single day is valid");
        Assert.True(AttendanceDays.ValidateHistoryRange(start, start.AddDays(89)) is null, "90 inclusive days is valid");
        Assert.True(AttendanceDays.ValidateHistoryRange(start, start.AddDays(90)) is not null, "91 inclusive days is rejected");
        Assert.True(AttendanceDays.ValidateHistoryRange(start.AddDays(1), start) is not null, "end before start is rejected");

        await using var provider = BuildErpProvider();
        var (docs, store, _) = await MatrixSetupAsync(provider);
        var sys = UserContext.System("acme");
        await docs.InsertAsync(sys, "ShiftType", new Dictionary<string, object?>
        {
            ["shift_name"] = "Office 08-17", ["start_time"] = "08:00:00", ["end_time"] = "17:00:00",
            ["break_minutes"] = 60, ["working_hours_per_day"] = 8, ["working_days_per_week"] = "5",
            ["late_grace_minutes"] = 5, ["early_out_grace_minutes"] = 5, ["is_night_shift"] = false,
        });
        await docs.InsertAsync(sys, "JobProfile", new Dictionary<string, object?>
        {
            ["job_code"] = "JP-DEV", ["job_title"] = "Software Engineer",
        });
        var staffA = await docs.GetAsync(sys, "Employee", "STAFF-A");
        var pos = await docs.InsertAsync(sys, "Position", new Dictionary<string, object?>
        {
            ["position_title"] = "Software Engineer",
            ["job_profile"] = "JP-DEV",
            ["organization_unit"] = staffA.Data.Str("organization_unit"),
        });
        foreach (var e in new[] { "STAFF-A", "STAFF-B" })
        {
            var emp = await docs.GetAsync(sys, "Employee", e);
            await docs.UpdateAsync(sys, "Employee", e, emp.Version, new Dictionary<string, object?>
            {
                ["shift_type"] = "Office 08-17",
                ["position"] = pos.Name,
            });
        }

        var zone = FieldTypeSettings.DefaultTimeZone;
        string Utc(DateOnly d, int h, int min = 0)
        {
            var local = d.ToDateTime(new TimeOnly(h, min));
            return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime()
                .ToString(DatetimeFieldType.Format, System.Globalization.CultureInfo.InvariantCulture);
        }

        var day1 = new DateOnly(2026, 11, 9);
        var day2 = new DateOnly(2026, 11, 10);

        // STAFF-A day1: late in (08:20) and early out (16:30) -> latest punch = day1 16:30
        var attA1 = await docs.InsertAsync(sys, "Attendance", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A", ["attendance_date"] = D.Iso(day1), ["source"] = "Machine",
            ["check_in"] = Utc(day1, 8, 20), ["check_out"] = Utc(day1, 16, 30),
        });
        var social = provider.GetRequiredService<DocSocialService>();
        var socialStore = provider.GetRequiredService<IDocSocialStore>();
        await social.AddTagAsync(sys, "Attendance", attA1.Name, "Urgent");
        // STAFF-B day1: on time (07:55 - 17:05) -> latest punch = day1 17:05
        await docs.InsertAsync(sys, "Attendance", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-B", ["attendance_date"] = D.Iso(day1), ["source"] = "Machine",
            ["check_in"] = Utc(day1, 7, 55), ["check_out"] = Utc(day1, 17, 5),
        });
        // STAFF-A day2: only clock-in (08:30, late) -> latest punch = day2 08:30 (newest overall)
        await docs.InsertAsync(sys, "Attendance", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A", ["attendance_date"] = D.Iso(day2), ["source"] = "Mobile app",
            ["check_in"] = Utc(day2, 8, 30),
        });
        // STAFF-B day2: no punches yet -> goes last
        await docs.InsertAsync(sys, "Attendance", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-B", ["attendance_date"] = D.Iso(day2), ["source"] = "System",
        });

        var allRows = await AttendanceDays.HistoryAsync(store, "acme", RowScope.All, day1, day2, default, social: socialStore);
        Assert.Equal(4, allRows.Count, "all 4 rows in 2-day window returned");
        Assert.Equal("STAFF-A", allRows[0].EmployeeCode, "newest punch (day2 08:30) first");
        Assert.Equal(day2, allRows[0].Date, "newest punch date");
        Assert.True(allRows[0].IsLate && !allRows[0].IsEarlyOut, "day2 clock-in flagged late");

        Assert.Equal("STAFF-B", allRows[1].EmployeeCode, "second newest punch (day1 17:05)");
        Assert.True(!allRows[1].IsLate && !allRows[1].IsEarlyOut, "on-time row not flagged late/early");

        Assert.Equal("STAFF-A", allRows[2].EmployeeCode, "third newest punch (day1 16:30)");
        Assert.True(allRows[2].IsLate && allRows[2].IsEarlyOut, "LI/EO row flagged both late and early out");
        Assert.Equal("Office 08-17", allRows[2].ShiftType, "shift populated on row");
        Assert.Equal("Software Engineer", allRows[2].PositionTitle, "position title populated on row");
        Assert.True(allRows[2].Tags.SequenceEqual(["Urgent"]), "tags populated on history row");

        Assert.Equal("STAFF-B", allRows[3].EmployeeCode, "unpunched record ordered last");
        Assert.True(allRows[3].LatestPunch is null, "unpunched record has null LatestPunch");

        // Single-day filter only returns that day.
        var day1Only = await AttendanceDays.HistoryAsync(store, "acme", RowScope.All, day1, day1, default);
        Assert.Equal(2, day1Only.Count, "single-day filter excludes day2");
        Assert.Equal("STAFF-B", day1Only[0].EmployeeCode, "day1 17:05 before day1 16:30");

        // RowScope restricts to employee's own rows using Attendance's configured Employee scope.
        var perms = provider.GetRequiredService<IPermissionService>();
        var attMeta = provider.GetRequiredService<IMetadataProvider>().Current.Get("Attendance");
        var empUser = MatrixUser("STAFF-A", "Employee");
        var empScope = perms.ScopeFor(empUser, attMeta, DocActions.Read);
        var ownOnly = await AttendanceDays.HistoryAsync(store, "acme", empScope, day1, day2, default);
        Assert.Equal(2, ownOnly.Count, "employee scope sees only own rows");
        Assert.True(ownOnly.All(r => r.EmployeeCode == "STAFF-A"), "all scoped rows belong to STAFF-A");

        // Exceeding 90 days throws.
        var threw = false;
        try
        {
            await AttendanceDays.HistoryAsync(store, "acme", RowScope.All, day1, day1.AddDays(90), default);
        }
        catch (ArgumentOutOfRangeException)
        {
            threw = true;
        }
        Assert.True(threw, "HistoryAsync rejects ranges over 90 days");
    }
}
