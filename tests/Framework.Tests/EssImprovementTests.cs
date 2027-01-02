using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Apps.Erp;
using Apps.Erp.Ess;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Persistence;
using Framework.Security;
using Framework.Web;
using Framework.Web.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

/// <summary>
/// ESS over HTTP: shift swap approval cannot be taken by the people who swap, approvals of every request type, cancelling
/// approved leave, leave preview and balances, notices with push, and changing one's own password.
/// </summary>
sealed partial class Tests
{
    /// <summary>The ESS API on a local port; <c>X-Test-User</c> signs in as a <see cref="MatrixUser"/>.</summary>
    private sealed class EssHost : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required HttpClient Http { get; init; }
        public required RecordingPushSender Push { get; init; }
        public IServiceProvider Services => App.Services;

        public async Task<(int Status, JsonElement Body)> SendAsync(string user, HttpMethod method, string path, object? body = null)
        {
            using var req = new HttpRequestMessage(method, "/api/ess/v1" + path);
            req.Headers.Add("X-Test-User", user);
            if (body is not null) req.Content = JsonContent.Create(body);
            using var res = await Http.SendAsync(req);
            var text = await res.Content.ReadAsStringAsync();
            return ((int)res.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
        }

        public Task<(int Status, JsonElement Body)> GetAsync(string user, string path) => SendAsync(user, HttpMethod.Get, path);
        public Task<(int Status, JsonElement Body)> PostAsync(string user, string path, object? body = null) => SendAsync(user, HttpMethod.Post, path, body ?? new { });

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
        }
    }

    private static async Task<EssHost> StartEssAsync(params UserContext[] users)
    {
        var erpMetadataPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Apps.Erp", "Metadata"));
        var push = new RecordingPushSender();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.Services.AddFrogFramework(o => o.LoadFrom(erpMetadataPath));
        builder.Services.AddFrogFrameworkIdentity();
        builder.Services.AddErpHooks();
        builder.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        builder.Services.Replace(ServiceDescriptor.Singleton<IUserDirectory>(new FixedUserDirectory(() => users)));
        builder.Services.Replace(ServiceDescriptor.Singleton<IEssPushSender>(push));

        var app = builder.Build();
        app.UseRateLimiter();
        app.Use(async (HttpContext ctx, Func<Task> next) =>
        {
            if (users.FirstOrDefault(u => u.Id == ctx.Request.Headers["X-Test-User"].ToString()) is { } u)
            {
                var claims = new List<Claim>
                {
                    new(ClaimTypes.NameIdentifier, u.Id), new(ClaimTypes.Name, u.Id), new(FrogFrameClaims.Tenant, u.TenantId), new(FrogFrameClaims.FullName, u.FullName),
                };
                claims.AddRange(u.Roles.Select(r => new Claim(ClaimTypes.Role, r)));
                if (u.Attr("employee") is { } e) claims.Add(new Claim(FrogFrameClaims.AttributeClaims["employee"], e));
                ctx.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
            }
            await next();
        });
        app.MapEssApi();
        await app.StartAsync();
        var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        http.DefaultRequestHeaders.Add("Authorization", "Bearer test"); // changing data needs the header, not only a cookie
        return new EssHost { App = app, Http = http, Push = push };
    }

    private static string EssDay(int offset) => D.Iso(MatrixToday.AddDays(offset));

    private static async Task EssShiftsAsync(DocumentService docs, int day, params (string Employee, string Shift)[] rows)
    {
        var sys = UserContext.System("acme");
        foreach (var shift in rows.Select(r => r.Shift).Distinct())
            await docs.InsertAsync(sys, "ShiftType", new Dictionary<string, object?>
            {
                ["shift_name"] = shift, ["start_time"] = shift == "Morning" ? "06:00" : "14:00", ["end_time"] = shift == "Morning" ? "14:00" : "22:00",
            });
        foreach (var (employee, shift) in rows)
            await docs.InsertAsync(sys, "EmployeeDailySchedule", new Dictionary<string, object?>
            {
                ["employee"] = employee, ["work_date"] = EssDay(day), ["schedule_type"] = "WORK", ["shift_type"] = shift,
            });
    }

    [Test]
    public async Task Ess_shift_swap_is_never_approved_by_the_people_who_swap()
    {
        var staffA = MatrixUser("STAFF-A");
        var mgrA = MatrixUser("MGR-A", "Employee", "Manager");
        var pmB = MatrixUser("PM-B", "Employee", "Manager");
        await using var ess = await StartEssAsync(staffA, MatrixUser("STAFF-B"), mgrA, pmB, MatrixUser("SPONSOR"), MatrixUser("HR-USER", "HR", "Employee"));
        var docs = ess.Services.GetRequiredService<DocumentService>();
        await MatrixSetupAsync((ServiceProvider)ess.Services);
        await EssShiftsAsync(docs, 5, ("STAFF-A", "Morning"), ("STAFF-B", "Afternoon"), ("MGR-A", "Morning"));

        // The requester names himself as the approver through the general API: the system still chooses the line approver.
        var swap = await docs.InsertAsync(staffA, "ShiftSwapRequest", new Dictionary<string, object?>
        {
            ["requester"] = "STAFF-A", ["target_employee"] = "STAFF-B", ["swap_date"] = EssDay(5), ["approver"] = "STAFF-A", ["reason"] = "Family",
        });
        Assert.Equal("MGR-A", swap.Data.Str("approver"), "line approver, not the payload");
        await docs.RunActionAsync(staffA, "ShiftSwapRequest", swap.Name, "Submit for peer acceptance", swap.Version, null);
        Assert.Equal(200, (await ess.PostAsync("u-STAFF-B", $"/shift-swaps/{swap.Name}/accept")).Status, "colleague accepts");
        Assert.Equal(403, (await ess.PostAsync("u-STAFF-A", $"/approvals/ShiftSwapRequest/{swap.Name}/approve")).Status, "requester cannot approve");
        Assert.Equal(403, (await ess.PostAsync("u-PM-B", $"/approvals/ShiftSwapRequest/{swap.Name}/approve")).Status, "another manager is not the approver");
        Assert.Equal(200, (await ess.PostAsync("u-MGR-A", $"/approvals/ShiftSwapRequest/{swap.Name}/approve")).Status, "the line approver decides");

        // A manager swaps his own shift: his own approver decides, not he himself.
        var own = await ess.PostAsync("u-MGR-A", "/shift-swaps", new { targetEmployee = "STAFF-B", swapDate = EssDay(5), reason = "Trip", submit = true });
        Assert.Equal(201, own.Status, own.Body.ToString());
        var name = own.Body.GetProperty("name").GetString();
        await ess.PostAsync("u-STAFF-B", $"/shift-swaps/{name}/accept");
        Assert.Equal(403, (await ess.PostAsync("u-MGR-A", $"/approvals/ShiftSwapRequest/{name}/approve")).Status, "a Manager role is not enough for his own swap");
        Assert.Equal(200, (await ess.PostAsync("u-SPONSOR", $"/approvals/ShiftSwapRequest/{name}/approve")).Status, "his approver decides");

        // Swapping with one's own approver: that person has an interest, so the next level decides.
        var withBoss = await docs.InsertAsync(staffA, "ShiftSwapRequest", new Dictionary<string, object?>
        {
            ["requester"] = "STAFF-A", ["target_employee"] = "MGR-A", ["swap_date"] = EssDay(5), ["reason"] = "Exam",
        });
        Assert.Equal("SPONSOR", withBoss.Data.Str("approver"), "the approver's own approver");
    }

    [Test]
    public async Task Ess_approved_leave_is_cancelled_through_the_approver_and_returns_the_days()
    {
        var hr = MatrixUser("HR-USER", "HR", "Employee");
        await using var ess = await StartEssAsync(MatrixUser("STAFF-A"), MatrixUser("STAFF-B"), MatrixUser("MGR-A"), hr);
        var docs = ess.Services.GetRequiredService<DocumentService>();
        var sys = UserContext.System("acme");
        await MatrixSetupAsync((ServiceProvider)ess.Services);
        await ess.Services.GetRequiredService<IEssDeviceStore>().UpsertAsync(PushDevice("u-MGR-A", "MGR-A", "tok-mgr"));
        await docs.InsertAsync(sys, "LeaveType", new Dictionary<string, object?> { ["leave_type_name"] = "Quota leave", ["is_annual_quota"] = true, ["is_paid"] = true, ["include_holidays"] = true });
        await docs.InsertAsync(sys, "LeaveType", new Dictionary<string, object?> { ["leave_type_name"] = "Maternity", ["is_paid"] = true, ["applicable_gender"] = "Female" });
        foreach (var (from, to, days) in new[] { (EssDay(-10), EssDay(200), 12m), (EssDay(201), EssDay(500), 14m) })
        {
            var a = await docs.InsertAsync(sys, "LeaveAllocation", new Dictionary<string, object?>
            {
                ["employee"] = "STAFF-A", ["leave_type"] = "Quota leave", ["from_date"] = from, ["to_date"] = to, ["new_leaves"] = days,
            });
            await docs.RunActionAsync(sys, "LeaveAllocation", a.Name, Framework.Metadata.DocActions.Submit, a.Version, null);
        }

        async Task<JsonElement> QuotaAsync(string query = "")
        {
            var (_, body) = await ess.GetAsync("u-STAFF-A", "/leave/types" + query);
            Assert.True(body.GetProperty("items").EnumerateArray().All(t => t.GetProperty("leaveType").GetString() != "Maternity"), "types for the other gender are left out");
            return body.GetProperty("items").EnumerateArray().Single(t => t.GetProperty("leaveType").GetString() == "Quota leave");
        }

        // Preview: the same answer as saving, nothing saved.
        var preview = await ess.PostAsync("u-STAFF-A", "/leave/preview", new { leaveType = "Quota leave", fromDate = EssDay(30), toDate = EssDay(32) });
        Assert.True(preview.Status == 200 && preview.Body.GetProperty("totalDays").GetDecimal() == 3m && preview.Body.GetProperty("balanceAfter").GetDecimal() == 9m
                    && preview.Body.GetProperty("canSubmit").GetBoolean(), preview.Body.ToString());
        var tooLong = await ess.PostAsync("u-STAFF-A", "/leave/preview", new { leaveType = "Quota leave", fromDate = EssDay(30), toDate = EssDay(60) });
        Assert.True(!tooLong.Body.GetProperty("canSubmit").GetBoolean() && tooLong.Body.ToString().Contains("Only 12 days"), "the reason of the refusal is shown before submitting");
        Assert.Equal(14m, (await QuotaAsync("?asOf=" + EssDay(300))).GetProperty("balance").GetDecimal(), "balance of the next period");

        var leave = await ess.PostAsync("u-STAFF-A", "/leave/applications", new { leaveType = "Quota leave", fromDate = EssDay(30), toDate = EssDay(32), halfDay = false, reason = "Holiday" });
        Assert.Equal(201, leave.Status, leave.Body.ToString());
        var name = leave.Body.GetProperty("name").GetString()!;
        var pending = await QuotaAsync();
        Assert.True(pending.GetProperty("used").GetDecimal() == 0m && pending.GetProperty("pending").GetDecimal() == 3m
                    && pending.GetProperty("balance").GetDecimal() == 12m && pending.GetProperty("available").GetDecimal() == 9m, "a waiting request is pending, not used: " + pending);
        var home = await ess.GetAsync("u-STAFF-A", "/home");
        Assert.True(home.Status == 200 && home.Body.GetProperty("myPendingRequests").GetInt32() == 1, "home counts the waiting request");
        Assert.Equal(1, (await ess.GetAsync("u-MGR-A", "/home")).Body.GetProperty("pendingApprovals").GetInt32(), "home counts the approver's work");

        Assert.Equal(422, (await ess.PostAsync("u-STAFF-A", $"/leave/applications/{name}/cancel", new { reason = "x" })).Status, "a pending request is withdrawn, not cancelled");
        await ess.PostAsync("u-MGR-A", $"/approvals/LeaveApplication/{name}/approve");
        Assert.True((await QuotaAsync()).GetProperty("used").GetDecimal() == 3m, "approved leave is used");

        Assert.Equal(404, (await ess.PostAsync("u-STAFF-B", $"/leave/applications/{name}/cancel", new { reason = "x" })).Status, "not someone else's leave");
        Assert.Equal(422, (await ess.PostAsync("u-STAFF-A", $"/leave/applications/{name}/cancel", new { reason = " " })).Status, "a reason is needed");
        var cancel = await ess.PostAsync("u-STAFF-A", $"/leave/applications/{name}/cancel", new { reason = "Trip postponed" });
        Assert.True(cancel.Status == 201 && cancel.Body.GetProperty("state").GetString() == "Pending Approval" && cancel.Body.GetProperty("approver").GetString() == "MGR-A", cancel.Body.ToString());
        Assert.Equal(422, (await ess.PostAsync("u-STAFF-A", $"/leave/applications/{name}/cancel", new { reason = "again" })).Status, "one open request per leave");
        var row = (await ess.GetAsync("u-STAFF-A", $"/leave/applications?year={MatrixToday.AddDays(30).Year}")).Body.GetProperty("items").EnumerateArray().Single();
        Assert.True(row.GetProperty("state").GetString() == "Approved" && row.GetProperty("pendingCancellation").GetString() is { Length: > 0 }
                    && !row.GetProperty("canRequestCancellation").GetBoolean(), "still approved while the request waits");

        await ess.Services.GetRequiredService<EssPushQueue>().DrainAsync();
        Assert.True(ess.Push.Sent.Any(p => p.Device.Token == "tok-mgr" && p.Message.DocType == "LeaveCancellation" && p.Message.Type == "approval"), "the approver gets a push");
        var cancelName = cancel.Body.GetProperty("name").GetString();
        Assert.Equal(403, (await ess.PostAsync("u-STAFF-A", $"/approvals/LeaveCancellation/{cancelName}/approve")).Status, "not by the employee");
        Assert.Equal(200, (await ess.PostAsync("u-MGR-A", $"/approvals/LeaveCancellation/{cancelName}/approve")).Status, "approver agrees");
        await DrainErpOutboxAsync(ess.Services);
        Assert.Equal("Cancelled", (await docs.GetAsync(sys, "LeaveApplication", name)).WorkflowState, "the leave is cancelled");
        Assert.True((await QuotaAsync()).GetProperty("balance").GetDecimal() == 12m, "the days are back");

        // Leave that has started is changed by HR.
        var started = await LeaveForAsync(docs, "STAFF-B", MatrixToday.AddDays(-1), MatrixToday.AddDays(3), approve: true);
        Assert.Equal(422, (await ess.PostAsync("u-STAFF-B", $"/leave/applications/{started.Name}/cancel", new { reason = "x" })).Status, "already started");
    }

    [Test]
    public async Task Ess_approvals_cover_every_request_type_with_push()
    {
        await using var ess = await StartEssAsync(MatrixUser("STAFF-A"), MatrixUser("MGR-A"), MatrixUser("HR-USER", "HR", "Employee"));
        var docs = ess.Services.GetRequiredService<DocumentService>();
        await MatrixSetupAsync((ServiceProvider)ess.Services);
        await ess.Services.GetRequiredService<IEssDeviceStore>().UpsertAsync(PushDevice("u-MGR-A", "MGR-A", "tok-mgr"));
        var staff = MatrixUser("STAFF-A");

        var training = await docs.InsertAsync(staff, "TrainingRequest", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A", ["training_title"] = "Excel", ["training_type"] = "Online", ["preferred_date"] = EssDay(20), ["justification"] = "Reports",
        });
        await docs.RunActionAsync(staff, "TrainingRequest", training.Name, "Submit for approval", training.Version, null);
        var purchase = await docs.InsertAsync(staff, "PurchaseRequest", new Dictionary<string, object?>
        {
            ["requested_by"] = "STAFF-A", ["required_by"] = EssDay(30), ["company"] = "ACME", ["purpose"] = "Laptop",
            ["items"] = new List<Dictionary<string, object?>> { new() { ["item_name"] = "Laptop", ["qty"] = 1m, ["estimated_rate"] = 1000m } },
        });
        await docs.RunActionAsync(staff, "PurchaseRequest", purchase.Name, "Submit for approval", purchase.Version, null);
        Assert.Equal(201, (await ess.PostAsync("u-STAFF-A", "/advances", new { purpose = "Trip", amount = 500000 })).Status, "advance");

        var inbox = await ess.GetAsync("u-MGR-A", "/approvals");
        var types = inbox.Body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("doctype").GetString()).Order().ToList();
        Assert.Equal("EmployeeAdvance,PurchaseRequest,TrainingRequest", string.Join(",", types), "every type is in the approver's list");
        Assert.True(inbox.Body.GetProperty("items").EnumerateArray().All(i => i.GetProperty("employee").GetString() == "STAFF-A"), "who asks is filled in");
        Assert.Equal(200, (await ess.GetAsync("u-MGR-A", $"/approvals/PurchaseRequest/{purchase.Name}")).Status, "detail");
        Assert.Equal(3, (await ess.GetAsync("u-STAFF-A", "/home")).Body.GetProperty("myPendingRequests").GetInt32(), "counted for the requester");
        Assert.Equal(200, (await ess.PostAsync("u-MGR-A", $"/approvals/PurchaseRequest/{purchase.Name}/approve")).Status, "approved from the phone");

        await ess.Services.GetRequiredService<EssPushQueue>().DrainAsync();
        Assert.Equal("EmployeeAdvance,PurchaseRequest,TrainingRequest",
            string.Join(",", ess.Push.Sent.Where(p => p.Device.Token == "tok-mgr" && p.Message.Type == "approval").Select(p => p.Message.DocType).Distinct().Order()), "a push for each");
    }

    [Test]
    public async Task Ess_payslips_and_announcements_are_announced_once()
    {
        await using var ess = await StartEssAsync(MatrixUser("STAFF-A"), MatrixUser("STAFF-B"));
        var docs = ess.Services.GetRequiredService<DocumentService>();
        var store = ess.Services.GetRequiredService<IDocumentStore>();
        var inbox = ess.Services.GetRequiredService<INotificationStore>();
        var sys = UserContext.System("acme");
        await MatrixSetupAsync((ServiceProvider)ess.Services);
        await ess.Services.GetRequiredService<IEssDeviceStore>().UpsertAsync(PushDevice("u-STAFF-A", "STAFF-A", "tok-a"));

        var now = DateTimeOffset.UtcNow;
        Document Slip(string name, string employee, int docStatus, DateTimeOffset modified) => new()
        {
            TenantId = "acme", DocType = "Payslip", Name = name, DocStatus = docStatus, Owner = "system", ModifiedBy = "system", Created = modified, Modified = modified, Version = 1,
            Data = new Dictionary<string, object?> { ["employee"] = employee, ["period"] = "2026-11", ["net_pay"] = 7_500_000m },
        };
        var uow = new UnitOfWork();
        uow.Upserts.Add((Slip("PSL-1", "STAFF-A", DocStatus.Submitted, now), null));
        uow.Upserts.Add((Slip("PSL-2", "STAFF-B", DocStatus.Draft, now), null));
        uow.Upserts.Add((Slip("PSL-OLD", "STAFF-A", DocStatus.Submitted, now.AddDays(-40)), null));
        await store.CommitAsync(uow);
        await docs.InsertAsync(sys, "Announcement", new Dictionary<string, object?> { ["title"] = "Office closed", ["body"] = "Friday", ["is_published"] = true, ["publish_from"] = EssDay(0) });
        await docs.InsertAsync(sys, "Announcement", new Dictionary<string, object?> { ["title"] = "Later", ["body"] = "Next month", ["is_published"] = true, ["publish_from"] = EssDay(20) });

        Task<EssPublishedNoticeJob.RunResult> RunAsync() => EssPublishedNoticeJob.RunAsync(store, docs, ess.Services.GetRequiredService<IUserDirectory>(), inbox, "acme",
            TimeProvider.System, Framework.Metadata.FieldTypeSettings.DefaultTimeZone);
        Assert.Equal(new EssPublishedNoticeJob.RunResult(1, 1), await RunAsync(), "one new payslip, one announcement");
        var mine = inbox.ForUser("acme", "u-STAFF-A");
        Assert.True(mine.Count == 2 && mine.Any(n => n.DocName == "PSL-1") && mine.Any(n => n.Subject == "Office closed"), "payslip and announcement");
        Assert.True(mine.All(n => !n.Subject.Contains("500") && !n.Body.Contains("500")), "no amount in the message");
        Assert.True(inbox.ForUser("acme", "u-STAFF-B").Single().DocType == "Announcement", "a draft payslip is not announced");

        await RunAsync();
        await ess.Services.GetRequiredService<EssPushQueue>().DrainAsync();
        Assert.Equal(2, inbox.ForUser("acme", "u-STAFF-A").Count, "running again tells nobody twice");
        Assert.Equal(2, ess.Push.Sent.Count(p => p.Device.Token == "tok-a"), "one push per notice");
    }

    [Test]
    public async Task Password_change_clears_the_default_password_and_counts_wrong_attempts()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Security:DefaultUserPassword"] = "Default2026Pass" }).Build();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddFrogFramework(o => o.LoadFrom(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Apps.Erp", "Metadata"))));
        services.AddFrogFrameworkIdentity();
        await using var root = services.BuildServiceProvider();
        await using var scope = root.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<UserAccount>>();
        var account = new UserAccount { UserName = "budi", FullName = "Budi", TenantId = "acme", Roles = ["Employee"], MustChangePassword = true };
        Assert.True((await users.CreateAsync(account, "Default2026Pass")).Succeeded, "account with the default password");

        async Task<string?> TryAsync(string current, string next) => (await PasswordChange.ChangeAsync(users, config, account, current, next)).FirstOrDefault()?.Path;
        Assert.Equal("newPassword", await TryAsync("Default2026Pass", "Default2026Pass"), "must differ");
        Assert.Equal("newPassword", await TryAsync("Default2026Pass", "short"), "password rules");
        Assert.Equal("currentPassword", await TryAsync("Wrong2026Pass", "Another2026Pass"), "current password checked");
        Assert.Equal(1, await users.GetAccessFailedCountAsync(account), "a wrong password counts towards the lockout");
        Assert.True(account.MustChangePassword, "still has to change");
        var stamp = account.SecurityStamp;
        Assert.Equal(null, await TryAsync("Default2026Pass", "Another2026Pass"), "changed");
        Assert.True(!account.MustChangePassword && account.SecurityStamp != stamp && await users.CheckPasswordAsync(account, "Another2026Pass"), "flag cleared, other sessions end");
        for (var i = 0; i < 5; i++) await TryAsync("Wrong2026Pass", "Third2026Passw");
        Assert.True((await PasswordChange.ChangeAsync(users, config, account, "Another2026Pass", "Third2026Passw")).Single().Message.Contains("Too many"), "locked after repeated failures");
    }
}
