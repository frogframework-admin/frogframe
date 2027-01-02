using System.Text.Json;
using Apps.Erp.Ess;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// ESS records of the employee: yearly tax, own documents, training, joining and leaving checklists, self review; and what must
/// stay hidden or unchanged (scores of colleagues, what someone else wrote on an IT ticket).
/// </summary>
sealed partial class Tests
{
    [Test]
    public async Task Training_scores_of_colleagues_are_not_readable()
    {
        await using var ess = await StartEssAsync(MatrixUser("STAFF-A"), MatrixUser("STAFF-B"));
        var docs = ess.Services.GetRequiredService<DocumentService>();
        await MatrixSetupAsync((ServiceProvider)ess.Services);
        var training = await docs.InsertAsync(UserContext.System("acme"), "TrainingEvent", new Dictionary<string, object?>
        {
            ["event_name"] = "First aid", ["company"] = "ACME", ["start_at"] = $"{EssDay(3)}T02:00:00Z", ["end_at"] = $"{EssDay(3)}T09:00:00Z",
            ["attendees"] = new List<Dictionary<string, object?>> { new() { ["employee"] = "STAFF-B", ["attendance"] = "Attended", ["score"] = 41m, ["manager_impact_notes"] = "weak" } },
        });
        var seen = await docs.GetAsync(MatrixUser("STAFF-A"), "TrainingEvent", training.Name);
        Assert.Equal("First aid", seen.Data.Str("event_name"), "the event itself is open to all");
        Assert.True(!seen.Data.ContainsKey("attendees") || seen.Data.Rows("attendees").Count == 0, "not who scored what");
        Assert.Equal(1, (await docs.GetAsync(MatrixUser("HR-T", "HR-Talent"), "TrainingEvent", training.Name)).Data.Rows("attendees").Count, "HR-Talent keeps it");
    }

    [Test]
    public async Task It_ticket_replies_of_others_cannot_be_rewritten()
    {
        var staff = MatrixUser("STAFF-A");
        var agent = MatrixUser("PLT-A", "Employee", "IT-Service-Desk");
        await using var ess = await StartEssAsync(staff, agent);
        var docs = ess.Services.GetRequiredService<DocumentService>();
        await MatrixSetupAsync((ServiceProvider)ess.Services);
        var inc = await docs.InsertAsync(staff, "ITIncident", new Dictionary<string, object?> { ["requested_by"] = "STAFF-A", ["short_description"] = "No wifi", ["description"] = "x" });
        inc = await docs.UpdateAsync(agent, "ITIncident", inc.Name, inc.Version, new Dictionary<string, object?>
        {
            ["comments"] = new List<Dictionary<string, object?>> { new() { ["note_date"] = EssDay(0), ["author"] = "PLT-A", ["note"] = "We do not cover private phones" } },
        });
        async Task<bool> RefusedAsync(params (string Author, string Note)[] rows)
        {
            try
            {
                await docs.UpdateAsync(staff, "ITIncident", inc.Name, inc.Version, new Dictionary<string, object?>
                {
                    ["comments"] = rows.Select(r => new Dictionary<string, object?> { ["note_date"] = EssDay(0), ["author"] = r.Author, ["note"] = r.Note }).ToList(),
                });
                return false;
            }
            catch (ValidationFailedException) { return true; }
        }
        Assert.True(await RefusedAsync(("PLT-A", "We pay for a new phone")), "the reply of IT was changed");
        Assert.True(await RefusedAsync(), "the reply of IT was removed");
        Assert.True(await RefusedAsync(("PLT-A", "We do not cover private phones"), ("PLT-A", "Approved")), "a reply in the name of IT");
        Assert.True(!await RefusedAsync(("PLT-A", "We do not cover private phones"), ("STAFF-A", "Thanks")), "an own reply is fine");
    }

    [Test]
    public async Task Ess_yearly_tax_matches_the_report_and_offers_the_official_file()
    {
        await using var ess = await StartEssAsync(MatrixUser("STAFF-A"), MatrixUser("STAFF-B"));
        var (docs, store, _) = await MatrixSetupAsync((ServiceProvider)ess.Services);
        var sys = UserContext.System("acme");
        Document Component(string name, bool regular, bool bpjs) => new()
        {
            DocType = "SalaryComponent", Name = name, TenantId = "acme", Owner = "hr", ModifiedBy = "hr", Version = 1,
            Data = new Dictionary<string, object?> { ["component_name"] = name, ["is_taxable"] = true, ["is_regular"] = regular, ["in_bpjs_base"] = bpjs },
        };
        Document Slip(string employee, int month, bool last) => new()
        {
            DocType = "Payslip", Name = $"PS-{employee}-{month:00}", TenantId = "acme", Owner = "hr", ModifiedBy = "hr", Version = 1, DocStatus = DocStatus.Submitted,
            Data = new Dictionary<string, object?>
            {
                ["employee"] = employee, ["period"] = $"2026-{month:00}", ["jkk"] = 10m, ["pph21"] = 5m, ["ptkp_status"] = "TK/0", ["is_last_period"] = last,
                ["ytd_taxable_gross"] = last ? 3_330m : 0m, ["position_cost"] = last ? 100m : 0m, ["pension_contributions"] = last ? 30m : 0m, ["ptkp_amount"] = last ? 2_000m : 0m, ["pkp"] = last ? 1_200m : 0m, ["pph21_annual"] = last ? 15m : 0m,
                ["earnings"] = new List<Dictionary<string, object?>>
                {
                    new() { ["salary_component"] = "Basic", ["amount"] = 1_000m }, new() { ["salary_component"] = "Meal", ["amount"] = 50m }, new() { ["salary_component"] = "THR", ["amount"] = last ? 150m : 0m },
                },
            },
        };
        var uow = new UnitOfWork();
        foreach (var d in new[] { Component("Basic", true, true), Component("Meal", true, false), Component("THR", false, false), Slip("STAFF-A", 10, false), Slip("STAFF-A", 11, false), Slip("STAFF-A", 12, true), Slip("STAFF-B", 12, false) })
            uow.Upserts.Add((d, null));
        await store.CommitAsync(uow);

        var y = (await ess.GetAsync("u-STAFF-A", "/tax/2026")).Body;
        decimal Of(string f) => y.GetProperty(f).GetDecimal();
        Assert.Equal((3_000m, 150m, 150m, 30m, 3_330m), (Of("salary"), Of("otherAllowances"), Of("bonus"), Of("employerInsurance"), Of("gross")), "the lines of the form");
        Assert.Equal((3_200m, 1_200m, 15m, 15m), (Of("netIncome"), Of("taxableIncome"), Of("taxDue"), Of("taxWithheld")), "the result of the year");
        Assert.True(y.GetProperty("isFinal").GetBoolean() && !y.GetProperty("isOfficial").GetBoolean(), "final, but a recap and not the certificate");
        var report = await new Apps.Erp.Reports.Pph21AnnualReport(store, TimeProvider.System).RunAsync(MatrixUser("HR-P", "HR-Payroll"), new Dictionary<string, string?> { ["year_of"] = "2026-06-01" }, docs, CancellationToken.None);
        var row = report.Rows.Single(r => r["employee"] as string == "STAFF-A");
        Assert.Equal((3_330m, 3_200m, 15m), ((decimal)row["l8_gross"]!, (decimal)row["l14_net"]!, (decimal)row["l20_withheld"]!), "the report says the same");
        Assert.Equal(JsonValueKind.Null, (await ess.GetAsync("u-STAFF-B", "/tax/2026")).Body.GetProperty("taxDue").ValueKind, "not known before the last payslip");
        Assert.Equal(404, (await ess.GetAsync("u-STAFF-A", "/tax/2020")).Status, "no payslips");

        var files = ess.Services.GetRequiredService<Framework.Files.IFileStore>();
        async Task<string> FileAsync(string id, string type)
        {
            await files.SaveAsync(new Framework.Files.FileRecord { Id = id, TenantId = "acme", UploadedBy = sys.Id, ContentType = type, Size = 3, Sha256 = "x", CreatedAt = DateTimeOffset.UtcNow, FileName = id }, [1, 2, 3]);
            return id;
        }
        Dictionary<string, object?> Certificate(string file) => new() { ["employee"] = "STAFF-A", ["tax_year"] = 2026, ["certificate_type"] = "BPA1", ["certificate_no"] = "2600001", ["document"] = file };
        await Assert.Throws<ValidationFailedException>(async () => await docs.InsertAsync(sys, "TaxCertificate", Certificate(await FileAsync("f_aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "image/png"))), "PDF only");
        var made = await docs.InsertAsync(sys, "TaxCertificate", Certificate(await FileAsync("f_bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "application/pdf")));
        await Assert.Throws<ValidationFailedException>(async () => await docs.InsertAsync(sys, "TaxCertificate", Certificate(await FileAsync("f_cccccccccccccccccccccccccccccccc", "application/pdf"))), "twice");
        Assert.True(ess.Services.GetRequiredService<INotificationStore>().ForUser("acme", "u-STAFF-A").Any(n => n.DocName == made.Name), "the employee is told");
        var years = (await ess.GetAsync("u-STAFF-A", "/tax")).Body.GetProperty("items");
        Assert.Equal("/files/f_bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", years[0].GetProperty("certificates")[0].GetProperty("fileUrl").GetString(), "with the file");
        Assert.True((await ess.GetAsync("u-STAFF-B", "/tax")).Body.GetProperty("items")[0].GetProperty("certificates").GetArrayLength() == 0, "nobody else's");
    }

    [Test]
    public async Task Ess_training_documents_and_checklists_show_only_the_own_records()
    {
        var staff = MatrixUser("STAFF-A");
        await using var ess = await StartEssAsync(staff, MatrixUser("STAFF-B"), MatrixUser("MGR-A"));
        var (docs, store, _) = await MatrixSetupAsync((ServiceProvider)ess.Services);
        var sys = UserContext.System("acme");
        var files = ess.Services.GetRequiredService<Framework.Files.IFileStore>();
        await files.SaveAsync(new Framework.Files.FileRecord { Id = "f_dddddddddddddddddddddddddddddddd", TenantId = "acme", UploadedBy = sys.Id, ContentType = "application/pdf", Size = 3, Sha256 = "x", CreatedAt = DateTimeOffset.UtcNow, FileName = "cert.pdf" }, [1, 2, 3]);
        Dictionary<string, object?> Event(string title, int day, params Dictionary<string, object?>[] people) => new()
        {
            ["event_name"] = title, ["company"] = "ACME", ["start_at"] = $"{EssDay(day)}T02:00:00Z", ["end_at"] = $"{EssDay(day)}T09:00:00Z", ["attendees"] = people.ToList(),
        };
        await docs.InsertAsync(sys, "TrainingEvent", Event("Safety", 5, new Dictionary<string, object?> { ["employee"] = "STAFF-A", ["attendance"] = "Invited" }));
        var past = await docs.InsertAsync(sys, "TrainingEvent", Event("Excel", -9,
            new Dictionary<string, object?> { ["employee"] = "STAFF-A", ["attendance"] = "Attended", ["score"] = 88m, ["certificate"] = "f_dddddddddddddddddddddddddddddddd" }, new Dictionary<string, object?> { ["employee"] = "STAFF-B", ["attendance"] = "Attended", ["score"] = 41m }));
        var inbox = ess.Services.GetRequiredService<INotificationStore>().ForUser("acme", "u-STAFF-A");
        Assert.True(inbox.Any(n => n.Subject == "You are invited to Safety") && !inbox.Any(n => n.Subject.Contains("Excel")), "told of a coming event, not of a past one");
        var events = (await ess.GetAsync("u-STAFF-A", "/training/events")).Body;
        Assert.Equal("Invited", events.GetProperty("upcoming")[0].GetProperty("myStatus").GetString(), "invited");
        Assert.Equal(88m, events.GetProperty("history")[0].GetProperty("myScore").GetDecimal(), "own score");
        Assert.True(!events.ToString().Contains("41") || !events.ToString().Contains("STAFF-B"), "not the colleague's");
        Assert.Equal(404, (await ess.GetAsync("u-STAFF-B", $"/training/events/{past.Name}/certificate")).Status, "a colleague has no certificate here");
        using (var req = new HttpRequestMessage(HttpMethod.Get, $"/api/ess/v1/training/events/{past.Name}/certificate"))
        {
            req.Headers.Add("X-Test-User", "u-STAFF-A");
            using var res = await ess.Http.SendAsync(req);
            Assert.Equal("application/pdf", res.Content.Headers.ContentType?.MediaType, "the own certificate");
        }

        var (status, asked) = await ess.PostAsync("u-STAFF-A", "/training/requests", new { title = "Python", trainingType = "Online", preferredDate = EssDay(30), estimatedCost = 500_000, justification = "Reports" });
        Assert.Equal(201, status, asked.ToString());
        Assert.Equal("Pending Manager", asked.GetProperty("state").GetString(), "sent to the supervisor");
        Assert.True((await ess.GetAsync("u-MGR-A", "/approvals")).Body.ToString().Contains("Python"), "who sees it in the approvals");
        Assert.Equal("Cancelled", (await ess.PostAsync("u-STAFF-A", $"/training/requests/{asked.GetProperty("name").GetString()}/withdraw")).Body.GetProperty("state").GetString(), "taken back");

        var uow = new UnitOfWork();
        Document Row(string type, string name, string employee, int s, Dictionary<string, object?> data)
        {
            data["employee"] = employee;
            return new() { DocType = type, Name = name, TenantId = "acme", Owner = "hr", ModifiedBy = "hr", Version = 1, DocStatus = s, Data = data };
        }
        foreach (var d in new[]
        {
            Row("EmploymentContract", "CTR-1", "STAFF-A", DocStatus.Submitted, new() { ["contract_type"] = "PKWT", ["start_date"] = "2026-01-01", ["end_date"] = "2026-12-31", ["document"] = "f_ctr" }),
            Row("EmploymentContract", "CTR-2", "STAFF-A", DocStatus.Draft, new() { ["contract_type"] = "PKWTT", ["start_date"] = "2027-01-01" }),
            Row("DisciplinaryAction", "SP-1", "STAFF-B", DocStatus.Submitted, new() { ["warning_level"] = "SP1", ["issued_date"] = "2026-05-01" }),
            Row("OnboardingList", "ONB-1", "STAFF-A", DocStatus.Draft, new() { ["status"] = "In Progress", ["start_date"] = "2026-01-01", ["mentor"] = "MGR-A",
                ["checklist"] = new List<Dictionary<string, object?>> { new() { ["task"] = "Laptop", ["responsible"] = "IT", ["is_done"] = true }, new() { ["task"] = "ID card", ["responsible"] = "HR", ["is_done"] = false } } }),
        }) uow.Upserts.Add((d, null));
        await store.CommitAsync(uow);
        var mine = (await ess.GetAsync("u-STAFF-A", "/my-documents")).Body.GetProperty("items");
        Assert.Equal(1, mine.GetArrayLength(), "the signed contract; not the draft, not the warning of a colleague");
        Assert.Equal("2026-12-31", mine[0].GetProperty("validUntil").GetString(), "with its end date");
        var list = (await ess.GetAsync("u-STAFF-A", "/checklists")).Body.GetProperty("items")[0];
        Assert.Equal((1, 2, "MGR-A"), (list.GetProperty("done").GetInt32(), list.GetProperty("total").GetInt32(), list.GetProperty("mentor").GetProperty("fullName").GetString()!), "progress and mentor");
    }

    [Test]
    public async Task Ess_self_review_is_sent_once_and_shows_the_result_when_completed()
    {
        await using var ess = await StartEssAsync(MatrixUser("STAFF-A"), MatrixUser("STAFF-B"), MatrixUser("MGR-A"));
        var (docs, _, _) = await MatrixSetupAsync((ServiceProvider)ess.Services);
        var sys = UserContext.System("acme");
        var cycle = await docs.InsertAsync(sys, "AppraisalCycle", new Dictionary<string, object?> { ["cycle_name"] = "2026", ["company"] = "ACME", ["start_date"] = "2026-01-01", ["end_date"] = "2026-12-31", ["status"] = "In progress" });
        var apr = await docs.InsertAsync(sys, "Appraisal", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A", ["appraisal_cycle"] = cycle.Name,
            ["goals"] = new List<Dictionary<string, object?>> { new() { ["goal"] = "Sales", ["weight"] = 60m }, new() { ["goal"] = "Quality", ["weight"] = 40m } },
        });
        var path = $"/appraisals/{apr.Name}";
        Assert.Equal(1, (await ess.GetAsync("u-STAFF-A", "/appraisals")).Body.GetProperty("items").GetArrayLength(), "listed");
        Assert.True((await ess.GetAsync("u-STAFF-B", path)).Status is 403 or 404, "not a colleague");
        Assert.Equal(404, (await ess.GetAsync("u-MGR-A", path)).Status, "the supervisor uses the desk, not the employee's screen");
        Assert.Equal(422, (await ess.SendAsync("u-STAFF-A", HttpMethod.Put, path + "/self-review", new { goals = new[] { new { index = 0, selfScore = 7 } } })).Status, "1 to 5");
        Assert.Equal(200, (await ess.SendAsync("u-STAFF-A", HttpMethod.Put, path + "/self-review", new { goals = new[] { new { index = 0, selfScore = 4 } }, selfComments = "Good year" })).Status, "saved in parts");
        Assert.Equal(422, (await ess.PostAsync("u-STAFF-A", path + "/submit")).Status, "one score is empty");
        await ess.SendAsync("u-STAFF-A", HttpMethod.Put, path + "/self-review", new { goals = new[] { new { index = 1, selfScore = 3 } } });
        var sent = await ess.PostAsync("u-STAFF-A", path + "/submit");
        Assert.Equal("Self review done", sent.Body.GetProperty("appraisal").GetProperty("state").GetString(), sent.Body.ToString());
        Assert.Equal(4m, sent.Body.GetProperty("goals")[0].GetProperty("selfScore").GetDecimal(), "the first score was kept");
        Assert.Equal(422, (await ess.SendAsync("u-STAFF-A", HttpMethod.Put, path + "/self-review", new { selfComments = "x" })).Status, "sent is sent");

        var boss = MatrixUser("MGR-A");
        var doc = await docs.GetAsync(boss, "Appraisal", apr.Name);
        var goals = doc.Data.Rows("goals").Select(r => new Dictionary<string, object?>(r) { ["manager_score"] = 5L }).ToList();
        doc = await docs.UpdateAsync(boss, "Appraisal", apr.Name, doc.Version, new Dictionary<string, object?> { ["goals"] = goals, ["reviewer_comments"] = "Well done" });
        var during = (await ess.GetAsync("u-STAFF-A", path)).Body;
        Assert.True(during.GetProperty("goals")[0].GetProperty("managerScore").ValueKind == JsonValueKind.Null && during.GetProperty("reviewerComments").ValueKind == JsonValueKind.Null, "not while the supervisor is writing");
        await docs.RunActionAsync(boss, "Appraisal", apr.Name, "Complete review", doc.Version, null);
        var done = (await ess.GetAsync("u-STAFF-A", path)).Body;
        Assert.Equal(("Outstanding", 5m), (done.GetProperty("appraisal").GetProperty("rating").GetString()!, done.GetProperty("goals")[0].GetProperty("managerScore").GetDecimal()), "the result");
    }

    [Test]
    public async Task Appraisal_result_is_hidden_from_the_employee_on_the_desk_until_completed()
    {
        var staff = MatrixUser("STAFF-A");
        var boss = MatrixUser("MGR-A");
        var hr = MatrixUser("HR-T", "HR-Talent");
        await using var ess = await StartEssAsync(staff, boss, hr);
        var (docs, store, _) = await MatrixSetupAsync((ServiceProvider)ess.Services);
        var sys = UserContext.System("acme");
        async Task<string> CycleAsync(string name) => (await docs.InsertAsync(sys, "AppraisalCycle", new Dictionary<string, object?>
            { ["cycle_name"] = name, ["company"] = "ACME", ["start_date"] = "2026-01-01", ["end_date"] = "2026-12-31", ["status"] = "In progress" })).Name;
        async Task<Document> ReviewedAsync(string cycle, long score)
        {
            var a = await docs.InsertAsync(sys, "Appraisal", new Dictionary<string, object?>
            {
                ["employee"] = "STAFF-A", ["appraisal_cycle"] = await CycleAsync(cycle),
                ["goals"] = new List<Dictionary<string, object?>> { new() { ["goal"] = "Sales", ["weight"] = 60m, ["self_score"] = 4 }, new() { ["goal"] = "Quality", ["weight"] = 40m, ["self_score"] = 4 } },
            });
            a = await docs.RunActionAsync(staff, "Appraisal", a.Name, "Submit self review", a.Version, null);
            var rows = (await docs.GetAsync(boss, "Appraisal", a.Name)).Data.Rows("goals").Select(r => new Dictionary<string, object?>(r) { ["manager_score"] = score, ["comments"] = "Late reports" }).ToList();
            return await docs.UpdateAsync(boss, "Appraisal", a.Name, a.Version, new Dictionary<string, object?> { ["goals"] = rows, ["reviewer_comments"] = "Weak" });
        }
        var old = await ReviewedAsync("2025", 5);
        old = await docs.RunActionAsync(boss, "Appraisal", old.Name, "Complete review", old.Version, null);
        var now = await ReviewedAsync("2026", 2);
        Assert.Equal(("Needs improvement", 2m), (now.Data.Str("rating")!, now.Data.Dec("final_score")), "the reviewer sees what they write");

        string[] secret = ["rating", "final_score", "reviewer_comments"];
        var mine = await docs.GetAsync(staff, "Appraisal", now.Name);
        Assert.True(secret.All(f => mine.Data.GetValueOrDefault(f) is null), "not on the form");
        Assert.True(mine.Data.Rows("goals").All(r => r.GetValueOrDefault("manager_score") is null && r.GetValueOrDefault("weighted_score") is null && r.GetValueOrDefault("comments") is null && r.Dec("self_score") == 4),
            "nor in the goals; the own scores stay");
        Assert.True(await docs.GetFieldAsync(staff, "Appraisal", now.Name, "rating") is null, "nor field by field");
        Assert.True(((List<Dictionary<string, object?>>)(await docs.GetFieldAsync(staff, "Appraisal", now.Name, "goals"))!).All(r => r.GetValueOrDefault("manager_score") is null), "nor the table field by field");
        var changed = (await docs.GetAuditAsync(staff, "Appraisal", now.Name)).SelectMany(a => a.Changes).ToList();
        Assert.True(!changed.Any(c => c.New == "Weak" || c.New == "Needs improvement"), "nor in the history");
        Assert.True((await docs.GetAuditAsync(hr, "Appraisal", now.Name)).SelectMany(a => a.Changes).Any(c => c.New == "Weak"), "HR keeps the history");

        // The list: blank for the open one, and it cannot be guessed with a filter or the order.
        var list = await docs.ListAsync(staff, "Appraisal", new ListRequest(), allowAllReadableFields: true);
        object? Cell(ListResponse l, string name, string f) => l.Items.Single(r => (string)r["name"]! == name).GetValueOrDefault(f);
        Assert.True(list.Total == 2 && Cell(list, now.Name, "rating") is null && Cell(list, now.Name, "final_score") is null && (string?)Cell(list, old.Name, "rating") == "Outstanding", "the finished one is shown");
        async Task<ListResponse> ByRatingAsync(UserContext u, string rating) => await docs.ListAsync(u, "Appraisal", new ListRequest { Filters = [new("rating", "=", rating)] }, allowAllReadableFields: true);
        Assert.Equal(0, (await ByRatingAsync(staff, "Needs improvement")).Total, "a filter tells nothing");
        Assert.Equal(1, (await ByRatingAsync(staff, "Outstanding")).Total, "finished ones can be filtered");
        Assert.Equal(1, (await ByRatingAsync(hr, "Needs improvement")).Total, "HR can filter all");
        Assert.True((await docs.QueryForReportAsync(hr, "Appraisal", [new("rating", "=", "Needs improvement")])).Count == 1, "reports of HR are complete");

        // Returned to the employee: what they save does not touch the scores they do not see.
        now = await docs.RunActionAsync(boss, "Appraisal", now.Name, "Return to employee", now.Version, "Please add an example");
        mine = await docs.GetAsync(staff, "Appraisal", now.Name);
        var edited = mine.Data.Rows("goals").Select(r => new Dictionary<string, object?>(r) { ["self_score"] = 3 }).ToList();
        await docs.UpdateAsync(staff, "Appraisal", now.Name, mine.Version, new Dictionary<string, object?> { ["goals"] = edited, ["self_comments"] = "Example", ["reviewer_comments"] = null, ["rating"] = null });
        var kept = (await store.GetAsync("acme", "Appraisal", now.Name))!;
        Assert.True(kept.Data.Rows("goals").All(r => r.Dec("manager_score") == 2 && r.Dec("self_score") == 3) && kept.Data.Str("reviewer_comments") == "Weak" && kept.Data.Dec("final_score") == 2m, "both sides are kept");
        await Assert.Throws<PermissionDeniedException>(() => docs.UpdateAsync(staff, "Appraisal", now.Name, kept.Version, new Dictionary<string, object?> { ["reviewer_comments"] = "Great" }), "cannot write what is hidden");

        now = await docs.GetAsync(staff, "Appraisal", now.Name);
        now = await docs.RunActionAsync(staff, "Appraisal", now.Name, "Submit self review", now.Version, null);
        await docs.RunActionAsync(boss, "Appraisal", now.Name, "Complete review", now.Version, null);
        mine = await docs.GetAsync(staff, "Appraisal", now.Name);
        Assert.Equal(("Needs improvement", 2m, "Weak"), (mine.Data.Str("rating")!, mine.Data.Rows("goals")[0].Dec("manager_score"), mine.Data.Str("reviewer_comments")!), "all visible once completed");

        // An employee who makes the appraisal cannot fill in the supervisor's part.
        var own = await docs.InsertAsync(staff, "Appraisal", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A", ["appraisal_cycle"] = await CycleAsync("2027"), ["goals"] = new List<Dictionary<string, object?>> { new() { ["goal"] = "Sales", ["weight"] = 100m, ["manager_score"] = 5 } },
        });
        Assert.Equal(0m, (await store.GetAsync("acme", "Appraisal", own.Name))!.Data.Rows("goals")[0].Dec("manager_score"), "not taken over");
    }

    [Test]
    public async Task Ess_training_time_change_offboarding_and_letters()
    {
        await using var ess = await StartEssAsync(MatrixUser("STAFF-A"), MatrixUser("STAFF-B"));
        var (docs, store, _) = await MatrixSetupAsync((ServiceProvider)ess.Services);
        var sys = UserContext.System("acme");
        var inbox = ess.Services.GetRequiredService<INotificationStore>();
        var training = await docs.InsertAsync(sys, "TrainingEvent", new Dictionary<string, object?>
        {
            ["event_name"] = "Safety", ["company"] = "ACME", ["start_at"] = $"{EssDay(5)}T02:00:00Z", ["end_at"] = $"{EssDay(5)}T09:00:00Z",
            ["attendees"] = new List<Dictionary<string, object?>> { new() { ["employee"] = "STAFF-A", ["attendance"] = "Invited" } },
        });
        training = await docs.UpdateAsync(sys, "TrainingEvent", training.Name, training.Version, new Dictionary<string, object?> { ["location"] = "Room 2" });
        Assert.Equal(1, inbox.ForUser("acme", "u-STAFF-A").Count, "another change is no news");
        await docs.UpdateAsync(sys, "TrainingEvent", training.Name, training.Version, new Dictionary<string, object?> { ["start_at"] = $"{EssDay(6)}T02:00:00Z", ["end_at"] = $"{EssDay(6)}T09:00:00Z" });
        Assert.Equal(1, inbox.ForUser("acme", "u-STAFF-A").Count(n => n.Subject == "Safety has a new time" && n.Body.Contains(EssDay(6))), "told of the new time");
        Assert.Equal(0, inbox.ForUser("acme", "u-STAFF-B").Count, "only who is invited");

        var uow = new UnitOfWork();
        Document Row(string type, string name, int s, string? state, Dictionary<string, object?> data)
        {
            data["employee"] = "STAFF-A";
            return new() { DocType = type, Name = name, TenantId = "acme", Owner = "hr", ModifiedBy = "hr", Version = 1, DocStatus = s, WorkflowState = state, Data = data };
        }
        foreach (var d in new[]
        {
            Row("JobChange", "JC-1", DocStatus.Submitted, "Approved", new() { ["change_reason"] = "Promotion", ["effective_date"] = "2026-07-01", ["decree_no"] = "SK-7", ["attachment"] = "f_1" }),
            Row("JobChange", "JC-2", DocStatus.Draft, "Pending HR", new() { ["change_reason"] = "Transfer", ["effective_date"] = "2027-02-01" }),
            Row("DisciplinaryAction", "SP-1", DocStatus.Submitted, null, new() { ["warning_level"] = "SP1", ["issued_date"] = "2026-05-01", ["valid_until"] = "2026-11-01", ["warning_status"] = "Active" }),
            Row("OffboardingList", "OFF-1", DocStatus.Draft, null, new() { ["status"] = "In Progress", ["last_working_date"] = "2026-12-31",
                ["checklist"] = new List<Dictionary<string, object?>> { new() { ["task"] = "Return laptop", ["responsible"] = "IT", ["is_done"] = false } } }),
            Row("OffboardingList", "OFF-0", DocStatus.Draft, null, new() { ["status"] = "Cancelled" }),
        }) uow.Upserts.Add((d, null));
        await store.CommitAsync(uow);
        var letters = (await ess.GetAsync("u-STAFF-A", "/my-documents")).Body.GetProperty("items").EnumerateArray().Select(x => $"{x.GetProperty("kind").GetString()}:{x.GetProperty("name").GetString()}").ToList();
        Assert.Equal("job_change:JC-1, warning:SP-1", string.Join(", ", letters), "decided job changes and warnings, newest first; not one that waits for HR");
        var lists = (await ess.GetAsync("u-STAFF-A", "/checklists")).Body.GetProperty("items");
        Assert.True(lists.GetArrayLength() == 1 && lists[0].GetProperty("kind").GetString() == "offboarding" && lists[0].GetProperty("date").GetString() == "2026-12-31", "the running one, not the cancelled one");
        Assert.Equal(0, (await ess.GetAsync("u-STAFF-B", "/my-documents")).Body.GetProperty("items").GetArrayLength(), "nobody else's");
    }
}
