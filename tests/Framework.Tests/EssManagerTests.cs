using System.Text.Json;
using Apps.Erp.Ess;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// ESS for supervisors and help tickets: approvals handed to a substitute and back, the team of the day, HR and IT tickets, and
/// the attendance and employer part of a payslip.
/// </summary>
sealed partial class Tests
{
    private static async Task<string?> EssApproverAsync(EssHost ess, string docType, string name, string field = "approver") =>
        (await ess.Services.GetRequiredService<IDocumentStore>().GetAsync("acme", docType, name, CancellationToken.None))!.Data.Str(field);

    private static async Task<Document> EssOvertimeAsync(DocumentService docs, UserContext who, int daysAgo)
    {
        var ot = await docs.InsertAsync(who, "OvertimeRequest", new Dictionary<string, object?>
        {
            ["employee"] = who.Attr("employee"), ["overtime_date"] = EssDay(-daysAgo), ["hours"] = 1m, ["day_type"] = "Working day", ["reason"] = "Fix",
        });
        return await docs.RunActionAsync(who, "OvertimeRequest", ot.Name, "Submit for approval", ot.Version, null);
    }

    private static Task EssDelegationJobAsync(EssHost ess, DateOnly day) => new ApprovalDelegationRefreshJob().ExecuteAsync(new Framework.Jobs.ScheduledJobContext
    {
        TenantId = "acme", SystemUser = UserContext.System("acme"), Docs = ess.Services.GetRequiredService<DocumentService>(), Services = ess.Services,
        ScheduledTime = new DateTimeOffset(day.ToDateTime(new TimeOnly(3, 0)), TimeSpan.Zero),
    }, CancellationToken.None);

    [Test]
    public async Task Ess_supervisor_hands_approvals_to_a_substitute_and_gets_them_back()
    {
        var staff = MatrixUser("STAFF-A");
        await using var ess = await StartEssAsync(staff, MatrixUser("STAFF-B"), MatrixUser("MGR-A"), MatrixUser("PM-B"), MatrixUser("SPONSOR"), MatrixUser("HR-USER", "HR", "Employee"));
        var docs = ess.Services.GetRequiredService<DocumentService>();
        await MatrixSetupAsync((ServiceProvider)ess.Services);

        var before = await EssOvertimeAsync(docs, staff, 1);
        Assert.Equal("MGR-A", before.Data.Str("approver"), "the supervisor");

        // Refused: oneself, someone without a login, a day in the past, too long.
        async Task RefusedAsync(string to, int from, int until, string path, string why)
        {
            var (code, problem) = await ess.PostAsync("u-MGR-A", "/delegations", new { @delegate = to, fromDate = EssDay(from), toDate = EssDay(until) });
            Assert.Equal(422, code, why);
            Assert.Equal(path, problem.GetProperty("errors")[0].GetProperty("path").GetString(), why);
        }
        await RefusedAsync("MGR-A", 0, 5, "delegate", "oneself");
        await RefusedAsync("PLT-A", 0, 5, "delegate", "no login");
        await RefusedAsync("PM-B", -2, 5, "from_date", "past");
        await RefusedAsync("PM-B", 0, 120, "to_date", "too long");

        var candidates = (await ess.GetAsync("u-MGR-A", "/delegations/candidates")).Body.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("employee").GetString()).ToList();
        Assert.True(candidates.Contains("STAFF-A") && candidates.Contains("PM-B") && candidates.Contains("SPONSOR"), "own team, colleagues and supervisor");
        Assert.True(!candidates.Contains("PLT-A") && !candidates.Contains("MGR-A"), "not without a login, not oneself");

        var (status, made) = await ess.PostAsync("u-MGR-A", "/delegations", new { @delegate = "PM-B", fromDate = EssDay(0), toDate = EssDay(5), reason = "Leave", includeExpenses = false });
        Assert.Equal(201, status, made.ToString());
        Assert.Equal("active", made.GetProperty("status").GetString(), "starts today");
        var name = made.GetProperty("name").GetString()!;
        await DrainErpOutboxAsync(ess.Services);

        Assert.Equal("PM-B", await EssApproverAsync(ess, "OvertimeRequest", before.Name), "the waiting request moved");
        var during = await EssOvertimeAsync(docs, staff, 2);
        Assert.Equal("PM-B", during.Data.Str("approver"), "a new request goes to the substitute, also when the supervisor is not on leave");
        var advance = await docs.InsertAsync(staff, "EmployeeAdvance", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A", ["purpose"] = "Trip", ["advance_amount"] = 100_000m, ["posting_date"] = EssDay(0),
        });
        Assert.Equal("MGR-A", advance.Data.Str("expense_approver"), "money stays with the supervisor");

        Assert.True((await ess.PostAsync("u-MGR-A", $"/approvals/OvertimeRequest/{during.Name}/approve")).Status is 403 or 404, "the supervisor handed it over");
        Assert.Equal(200, (await ess.PostAsync("u-PM-B", $"/approvals/OvertimeRequest/{during.Name}/approve")).Status, "the substitute decides");

        // The substitute's own requests still go to their own supervisor, and the substitute cannot delegate back.
        Assert.Equal("SPONSOR", (await EssOvertimeAsync(docs, MatrixUser("PM-B"), 1)).Data.Str("approver"), "own requests are not affected");
        Assert.Equal(422, (await ess.PostAsync("u-PM-B", "/delegations", new { @delegate = "MGR-A", fromDate = EssDay(0), toDate = EssDay(2) })).Status, "not to each other");
        Assert.Equal(422, (await ess.PostAsync("u-MGR-A", "/delegations", new { @delegate = "SPONSOR", fromDate = EssDay(3), toDate = EssDay(8) })).Status, "one substitute at a time");
        Assert.Equal(1, (await ess.GetAsync("u-PM-B", "/delegations")).Body.GetProperty("forOthers").GetArrayLength(), "the substitute sees it");
        Assert.True((await ess.PostAsync("u-PM-B", $"/delegations/{name}/end")).Status is 403 or 404, "only the supervisor ends it");

        await EssDelegationJobAsync(ess, MatrixToday);
        Assert.Equal("PM-B", await EssApproverAsync(ess, "OvertimeRequest", before.Name), "the daily job leaves it with the substitute");

        var ended = (await ess.PostAsync("u-MGR-A", $"/delegations/{name}/end")).Body;
        Assert.Equal("ended", ended.GetProperty("status").GetString(), "stopped");
        await DrainErpOutboxAsync(ess.Services);
        Assert.Equal("MGR-A", await EssApproverAsync(ess, "OvertimeRequest", before.Name), "what still waits returns to the supervisor");
        Assert.Equal("MGR-A", (await EssOvertimeAsync(docs, staff, 3)).Data.Str("approver"), "and new requests too");
        Assert.Equal(422, (await ess.PostAsync("u-MGR-A", $"/delegations/{name}/end")).Status, "closed");
    }

    [Test]
    public async Task Ess_delegation_ends_by_itself_and_covers_project_and_it_requests()
    {
        var staff = MatrixUser("STAFF-A");
        await using var ess = await StartEssAsync(staff, MatrixUser("STAFF-B"), MatrixUser("MGR-A"), MatrixUser("PM-B"), MatrixUser("SPONSOR"), MatrixUser("HR-USER", "HR", "Employee"));
        var docs = ess.Services.GetRequiredService<DocumentService>();
        var (_, _, m) = await MatrixSetupAsync((ServiceProvider)ess.Services);
        var sys = UserContext.System("acme");
        var item = (await docs.InsertAsync(sys, "ITServiceCatalogItem", new Dictionary<string, object?> { ["item_name"] = "Laptop", ["requires_approval"] = true })).Name;

        async Task<string> LaptopAsync()
        {
            var (code, body) = await ess.PostAsync("u-STAFF-A", "/tickets", new { type = "it-request", catalogItem = item, description = "Mine is broken" });
            Assert.Equal(201, code, body.ToString());
            return body.GetProperty("ticket").GetProperty("name").GetString()!;
        }
        var first = await LaptopAsync();
        Assert.Equal("MGR-A", await EssApproverAsync(ess, "ITServiceRequest", first), "the line manager");

        var ot = await docs.InsertAsync(staff, "OvertimeRequest", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A", ["overtime_date"] = EssDay(-1), ["hours"] = 1m, ["day_type"] = "Working day", ["reason"] = "Go live", ["project"] = "PRJ-X",
        });
        ot = await docs.RunActionAsync(staff, "OvertimeRequest", ot.Name, "Submit for project approval", ot.Version, null);
        Assert.Equal("PM-B", ot.Data.Str("project_approver"), "project manager");

        Assert.Equal(201, (await ess.PostAsync("u-PM-B", "/delegations", new { @delegate = "STAFF-B", fromDate = EssDay(0), toDate = EssDay(1) })).Status, "project manager");
        Assert.Equal(201, (await ess.PostAsync("u-MGR-A", "/delegations", new { @delegate = "SPONSOR", fromDate = EssDay(0), toDate = EssDay(1) })).Status, "line manager");
        await DrainErpOutboxAsync(ess.Services);
        Assert.Equal("STAFF-B", await EssApproverAsync(ess, "OvertimeRequest", ot.Name, "project_approver"), "project stage moved");
        Assert.Equal("SPONSOR", await EssApproverAsync(ess, "ITServiceRequest", first), "IT request moved");
        Assert.Equal("SPONSOR", await EssApproverAsync(ess, "ITServiceRequest", await LaptopAsync()), "a new IT request goes there too");

        await EssDelegationJobAsync(ess, MatrixToday.AddDays(2));
        Assert.Equal("PM-B", await EssApproverAsync(ess, "OvertimeRequest", ot.Name, "project_approver"), "the period is over: back to the project manager");
        Assert.Equal("MGR-A", await EssApproverAsync(ess, "ITServiceRequest", first), "and to the line manager");
        var left = await m.QueryAsync("ApprovalDelegation", [], CancellationToken.None, take: 10);
        Assert.True(left.All(x => x.Data.Str("status") == "Ended"), "marked as ended");
    }

    [Test]
    public async Task Ess_team_today_shows_the_supervisor_their_own_team_only()
    {
        await using var ess = await StartEssAsync(MatrixUser("STAFF-A"), MatrixUser("MGR-A"), MatrixUser("SPONSOR"), MatrixUser("HR-USER", "HR", "Employee"));
        var docs = ess.Services.GetRequiredService<DocumentService>();
        await MatrixSetupAsync((ServiceProvider)ess.Services);
        var sys = UserContext.System("acme");
        await LeaveForAsync(docs, "PM-B", MatrixToday, MatrixToday.AddDays(2), approve: true);
        await LeaveForAsync(docs, "PLT-A", MatrixToday.AddDays(6), MatrixToday.AddDays(8), approve: false);
        await docs.InsertAsync(sys, "Attendance", new Dictionary<string, object?>
        {
            ["employee"] = "MGR-A", ["attendance_date"] = EssDay(0), ["status"] = "Present", ["check_in"] = $"{EssDay(0)}T01:10:00Z", ["source"] = "Manual",
        });
        await EssShiftsAsync(docs, 0, ("MGR-A", "Morning"), ("PLT-A", "Afternoon"));

        var (status, team) = await ess.GetAsync("u-SPONSOR", $"/team/today?date={EssDay(0)}"); // the test data uses the UTC date, the default is the date in Jakarta
        Assert.Equal(200, status, team.ToString());
        Assert.Equal(3, team.GetProperty("total").GetInt32(), "three direct reports");
        string Of(string e) => team.GetProperty("items").EnumerateArray().First(x => x.GetProperty("employee").GetString() == e).GetProperty("status").GetString()!;
        Assert.Equal("leave", Of("PM-B"), "approved leave");
        Assert.True(Of("MGR-A") is "present" or "late", $"checked in, got {Of("MGR-A")}");
        Assert.True(Of("PLT-A") is "not_checked_in" or "scheduled", "nothing yet; which of the two depends on the time of the test");
        var leaves = team.GetProperty("leaves").EnumerateArray().ToList();
        Assert.Equal(2, leaves.Count, "approved and requested leave of the coming two weeks");
        Assert.True(leaves.Any(l => l.GetProperty("state").GetString() == "Pending Approval"), "with the state");

        Assert.Equal(0, (await ess.GetAsync("u-STAFF-A", "/team/today")).Body.GetProperty("total").GetInt32(), "no team, nothing to see");
        Assert.Equal(422, (await ess.GetAsync("u-SPONSOR", $"/team/today?date={EssDay(2)}")).Status, "not a coming day");
        Assert.True((await ess.PostAsync("u-MGR-A", "/leave/preview", new { leaveType = "Annual", fromDate = EssDay(10), toDate = EssDay(12) })).Body.GetProperty("suggestSubstitute").GetBoolean(),
            "a supervisor is asked to name a substitute");
        Assert.True(!(await ess.PostAsync("u-STAFF-A", "/leave/preview", new { leaveType = "Annual", fromDate = EssDay(10), toDate = EssDay(12) })).Body.GetProperty("suggestSubstitute").GetBoolean(),
            "staff is not");
    }

    [Test]
    public async Task Ess_hr_and_it_tickets_from_question_to_answer()
    {
        var agent = MatrixUser("PLT-A", "Employee", "Case-Agent", "IT-Service-Desk");
        await using var ess = await StartEssAsync(MatrixUser("STAFF-A"), MatrixUser("STAFF-B"), agent, MatrixUser("MGR-A"));
        var docs = ess.Services.GetRequiredService<DocumentService>();
        var (_, store, _) = await MatrixSetupAsync((ServiceProvider)ess.Services);
        var inbox = ess.Services.GetRequiredService<INotificationStore>();
        var sys = UserContext.System("acme");
        await docs.InsertAsync(sys, "CaseTeam", new Dictionary<string, object?>
        {
            ["team_name"] = "HR Desk", ["is_active"] = true, ["supervisor"] = "MGR-A",
            ["members"] = new List<Dictionary<string, object?>> { new() { ["employee"] = "PLT-A", ["is_active"] = true } },
        });
        await docs.InsertAsync(sys, "CaseType", new Dictionary<string, object?> { ["type_name"] = "HR question", ["requester_kind"] = "Employee", ["is_active"] = true, ["default_team"] = "HR Desk" });
        await docs.InsertAsync(sys, "CaseType", new Dictionary<string, object?> { ["type_name"] = "Complaint", ["requester_kind"] = "Customer", ["is_active"] = true });
        var options = (await ess.GetAsync("u-STAFF-A", "/tickets/options")).Body;
        Assert.Equal(1, options.GetProperty("hr").GetArrayLength(), "only kinds for employees");

        Assert.Equal(422, (await ess.PostAsync("u-STAFF-A", "/tickets", new { type = "hr", subject = "BPJS card" })).Status, "description and kind are needed");
        var (status, made) = await ess.PostAsync("u-STAFF-A", "/tickets", new { type = "hr", caseType = "HR question", subject = "BPJS card", description = "My card is not active" });
        Assert.Equal(201, status, made.ToString());
        var name = made.GetProperty("ticket").GetProperty("name").GetString()!;
        Assert.True(inbox.ForUser("acme", "u-PLT-A").Any(n => n.DocName == name && n.Subject.StartsWith("New case from")), "the team is told");
        Assert.Equal(404, (await ess.GetAsync("u-STAFF-B", $"/tickets/hr/{name}")).Status is 403 or 404 ? 404 : 0, "a colleague cannot read it");

        async Task AgentAsync(string action, string? comment)
        {
            var c = await docs.GetAsync(agent, "Case", name);
            await docs.RunActionAsync(agent, "Case", name, action, c.Version, comment);
        }
        await AgentAsync("Accept", null);
        var doc = await docs.GetAsync(agent, "Case", name);
        await docs.UpdateAsync(agent, "Case", name, doc.Version, new Dictionary<string, object?>
        {
            ["updates"] = new List<Dictionary<string, object?>> { new() { ["update_type"] = "Internal note", ["note"] = "SECRET: check his record", ["update_date"] = $"{EssDay(0)}T01:00:00Z" } },
        });
        await AgentAsync("Wait for requester", "What is your card number?");
        Assert.True(inbox.ForUser("acme", "u-STAFF-A").Any(n => n.Subject == $"{name} needs your answer"), "the employee is asked");

        var asked = (await ess.GetAsync("u-STAFF-A", $"/tickets/hr/{name}")).Body;
        Assert.Equal("waiting_for_you", asked.GetProperty("ticket").GetProperty("status").GetString(), "the app shows whose turn it is");
        Assert.True(asked.ToString().Contains("What is your card number?"), "the question");
        Assert.True(!asked.ToString().Contains("SECRET"), "never the internal log");

        var replied = (await ess.PostAsync("u-STAFF-A", $"/tickets/hr/{name}/reply", new { text = "0001234\nthanks" })).Body;
        Assert.Equal("In Progress", replied.GetProperty("ticket").GetProperty("state").GetString(), "back with HR");
        var messages = replied.GetProperty("messages").EnumerateArray().ToList();
        Assert.Equal(2, messages.Count, "question and answer");
        Assert.True(messages.Any(x => x.GetProperty("mine").GetBoolean() && x.GetProperty("text").GetString() == "0001234\nthanks"), "the answer as written");
        Assert.True(inbox.ForUser("acme", "u-PLT-A").Any(n => n.Subject.EndsWith($"answered {name}")), "the agent is told");

        doc = await docs.GetAsync(agent, "Case", name);
        await docs.UpdateAsync(agent, "Case", name, doc.Version, new Dictionary<string, object?> { ["resolution_type"] = "Explanation / information", ["resolution_summary"] = "Active again" });
        Assert.Equal(JsonValueKind.Null, (await ess.GetAsync("u-STAFF-A", $"/tickets/hr/{name}")).Body.GetProperty("resolution").ValueKind, "not shown while HR is drafting it");
        await AgentAsync("Resolve", null);
        var solved = (await ess.GetAsync("u-STAFF-A", $"/tickets/hr/{name}")).Body;
        Assert.Equal("Active again", solved.GetProperty("resolution").GetProperty("text").GetString(), "the resolution");
        Assert.Equal(422, (await ess.PostAsync("u-STAFF-A", $"/tickets/hr/{name}/reply", new { text = "x" })).Status, "reopen instead");
        Assert.Equal(422, (await ess.PostAsync("u-STAFF-A", $"/tickets/hr/{name}/reopen")).Status, "with a reason");
        var closed = await ess.PostAsync("u-STAFF-A", $"/tickets/hr/{name}/close", new { rating = 5, comment = "Quick" });
        Assert.Equal(200, closed.Status, closed.Body.ToString());
        Assert.Equal("closed", closed.Body.GetProperty("ticket").GetProperty("status").GetString(), "closed by the employee");
        Assert.Equal(5m, (await store.GetAsync("acme", "Case", name))!.Data.Dec("satisfaction"), "the rating is kept");

        // IT: comments go both ways, work notes stay inside; the times of the steps are recorded.
        var group = (await docs.InsertAsync(sys, "ITAssignmentGroup", new Dictionary<string, object?>
        {
            ["group_name"] = "Desk", ["is_active"] = true, ["members"] = new List<Dictionary<string, object?>> { new() { ["employee"] = "PLT-A", ["is_active"] = true } },
        })).Name;
        var category = (await docs.InsertAsync(sys, "ITServiceCategory", new Dictionary<string, object?> { ["category_name"] = "Network", ["applies_to"] = "Incident", ["default_group"] = group, ["is_active"] = true })).Name;
        var incident = (await ess.PostAsync("u-STAFF-A", "/tickets", new { type = "it-incident", subject = "No wifi", description = "Since this morning", category })).Body;
        var inc = incident.GetProperty("ticket").GetProperty("name").GetString()!;
        Assert.True(inbox.ForUser("acme", "u-PLT-A").Any(n => n.DocName == inc), "the group of the category is told");
        var it = await docs.GetAsync(agent, "ITIncident", inc);
        it = await docs.RunActionAsync(agent, "ITIncident", inc, "Start work", it.Version, null);
        Assert.True(it.Data.Str("responded_at") is not null || it.Data.GetValueOrDefault("responded_at") is not null, "first response time");
        await docs.UpdateAsync(agent, "ITIncident", inc, it.Version, new Dictionary<string, object?>
        {
            ["comments"] = new List<Dictionary<string, object?>> { new() { ["note_date"] = EssDay(0), ["author"] = "PLT-A", ["note"] = "Restart please" } },
            ["work_notes"] = new List<Dictionary<string, object?>> { new() { ["note_date"] = EssDay(0), ["author"] = "PLT-A", ["note"] = "SECRET switch 4" } },
        });
        Assert.True(inbox.ForUser("acme", "u-STAFF-A").Any(n => n.Subject == $"New reply on {inc}"), "the employee is told of the reply");
        var talk = (await ess.PostAsync("u-STAFF-A", $"/tickets/it-incident/{inc}/reply", new { text = "Works" })).Body;
        Assert.Equal(2, talk.GetProperty("messages").GetArrayLength(), "both sides");
        Assert.True(!talk.ToString().Contains("SECRET"), "never the work notes");

        Assert.Equal(1, (await ess.GetAsync("u-STAFF-A", "/tickets?open=true")).Body.GetProperty("items").GetArrayLength(), "one open");
        Assert.Equal(2, (await ess.GetAsync("u-STAFF-A", "/tickets")).Body.GetProperty("items").GetArrayLength(), "two in all");
        Assert.Equal(0, (await ess.GetAsync("u-STAFF-B", "/tickets")).Body.GetProperty("items").GetArrayLength(), "only one's own");
        Assert.Equal(404, (await ess.GetAsync("u-STAFF-A", "/tickets/employee/EMP-1")).Status, "no other DocTypes");
    }

    [Test]
    public async Task Ess_payslip_shows_attendance_and_what_the_company_pays()
    {
        await using var ess = await StartEssAsync(MatrixUser("STAFF-A"), MatrixUser("STAFF-B"));
        await MatrixSetupAsync((ServiceProvider)ess.Services);
        var uow = new UnitOfWork();
        uow.Upserts.Add((new Document
        {
            DocType = "Payslip", Name = "PSL-1", TenantId = "acme", Owner = "hr", ModifiedBy = "hr", DocStatus = DocStatus.Submitted, Version = 1,
            Data = new Dictionary<string, object?>
            {
                ["employee"] = "STAFF-A", ["period"] = "2026-10", ["net_pay"] = 5_000_000m, ["jkk"] = 12_000m, ["jht_employer"] = 185_000m, ["employer_contributions"] = 197_000m,
                ["attendance_from_date"] = "2026-10-01", ["attendance_to_date"] = "2026-10-31", ["att_present_days"] = 20m, ["att_late_days"] = 2m, ["att_late_minutes"] = 35m,
                ["benefits"] = new List<Dictionary<string, object?>> { new() { ["salary_component"] = "Health insurance", ["amount"] = 300_000m } }, ["total_benefits"] = 300_000m,
            },
        }, null));
        await ess.Services.GetRequiredService<IDocumentStore>().CommitAsync(uow);
        var slip = (await ess.GetAsync("u-STAFF-A", "/payslips/PSL-1")).Body;
        Assert.Equal(20m, slip.GetProperty("attendance").GetProperty("presentDays").GetDecimal(), "attendance recap");
        Assert.Equal(35m, slip.GetProperty("attendance").GetProperty("lateMinutes").GetDecimal(), "late minutes");
        Assert.Equal(197_000m, slip.GetProperty("employer").GetProperty("total").GetDecimal(), "employer contributions");
        Assert.Equal("Health insurance", slip.GetProperty("benefits")[0].GetProperty("component").GetString(), "benefits");
        Assert.Equal(404, (await ess.GetAsync("u-STAFF-B", "/payslips/PSL-1")).Status, "nobody else's");
    }
}
