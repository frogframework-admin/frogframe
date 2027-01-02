using Apps.Erp;
using Apps.Erp.Ess;
using Framework.Documents;
using Framework.Files;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

/// <summary>
/// ESS expense claims (types, receipt upload, submit, withdraw, approval notifications) and push devices
/// (registration moves a token between users, dispatch to the recipient's devices only).
/// </summary>
sealed partial class Tests
{
    private sealed class RecordingPushSender : IEssPushSender
    {
        public List<(EssDevice Device, EssPushMessage Message)> Sent { get; } = [];
        public IReadOnlyList<string> DeadTokens { get; set; } = [];

        public Task<IReadOnlyList<string>> SendAsync(IReadOnlyList<EssDevice> devices, EssPushMessage message, CancellationToken ct = default)
        {
            lock (Sent) foreach (var d in devices) Sent.Add((d, message));
            return Task.FromResult(DeadTokens);
        }
    }

    private static EssDevice PushDevice(string user, string employee, string token) =>
        new("acme", token, user, employee, "android", "1.0", "Pixel", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    [Test]
    public async Task Ess_expense_claim_flows_through_approvers_and_notifies_with_push()
    {
        var directory = new FixedUserDirectory(() => [MatrixUser("STAFF-A"), MatrixUser("MGR-A"), MatrixUser("FIN-USER", "Finance-Payable", "Employee")]);
        var sender = new RecordingPushSender();
        await using var sp = BuildEssRequestProvider(s =>
        {
            s.Replace(ServiceDescriptor.Singleton<IUserDirectory>(directory));
            s.AddSingleton<IEssDeviceStore, InMemoryEssDeviceStore>();
            s.AddSingleton<IEssPushSender>(sender);
            s.AddSingleton<EssPushDispatcher>();
            s.AddSingleton<EssClaimService>();
        });
        var notifications = sp.GetRequiredService<INotificationStore>();
        var devices = sp.GetRequiredService<IEssDeviceStore>();
        var (docs, _, _) = await MatrixSetupAsync(sp);
        var claims = sp.GetRequiredService<EssClaimService>();
        var svc = sp.GetRequiredService<EssRequestService>();
        var sys = UserContext.System("acme");
        var staff = MatrixUser("STAFF-A");
        var manager = MatrixUser("MGR-A");
        var finance = MatrixUser("FIN-USER", "Finance-Payable", "Employee");

        await docs.InsertAsync(sys, "Account", new Dictionary<string, object?>
        {
            ["account_code"] = "5100", ["account_name"] = "Travel Expense", ["root_type"] = "Expense", ["report_type"] = "Profit and Loss",
            ["normal_balance"] = "Debit", ["is_group"] = false, ["is_active"] = true,
        });
        await docs.InsertAsync(sys, "ExpenseClaimType", new Dictionary<string, object?>
        {
            ["type_name"] = "Transport", ["default_account"] = "5100", ["requires_receipt"] = true, ["max_amount_per_item"] = 500000m,
        });
        await devices.UpsertAsync(PushDevice("u-MGR-A", "MGR-A", "tok-mgr"));
        await devices.UpsertAsync(PushDevice("u-STAFF-A", "STAFF-A", "tok-staff"));

        // Types list the rules and what was claimed so far this year.
        var year = MatrixToday.Year;
        var type = (await claims.TypesAsync(staff, "STAFF-A", year, default)).Single(t => t.Name == "Transport");
        Assert.True(type.RequiresReceipt && type.MaxAmountPerItem == 500000m && type.ClaimedThisYear == 0m, "type rules, nothing claimed yet");

        EssClaimRequest Request(string? receipt, decimal amount = 100000m) => new("Client visit", null,
            [new EssClaimItemRequest(MatrixToday.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), "Transport", "Taxi", amount, receipt)], true);

        await Assert.Throws<ValidationFailedException>(() => claims.CreateAsync(staff, "STAFF-A", new EssClaimRequest("x", null, [], true), default), "at least one expense");
        await Assert.Throws<ValidationFailedException>(() => claims.CreateAsync(staff, "STAFF-A", Request(null), default), "type requires a receipt");

        var receipt = await claims.UploadReceiptAsync(staff, "taxi.pdf", new MemoryStream("%PDF-1.4\n%test"u8.ToArray()), default);
        await Assert.Throws<ValidationFailedException>(() => claims.CreateAsync(staff, "STAFF-A", Request(receipt, 600000m), default), "over the per-item limit");

        var claim = await claims.CreateAsync(staff, "STAFF-A", Request(receipt), default);
        Assert.True(claim.WorkflowState == "Pending Manager" && Equals(claim.Data.GetValueOrDefault("expense_approver"), "MGR-A"), "submitted to the line approver");
        Assert.Equal(100000m, Convert.ToDecimal(claim.Data.GetValueOrDefault("total_claimed"), System.Globalization.CultureInfo.InvariantCulture), "total");

        Assert.Equal(100000m, (await claims.TypesAsync(staff, "STAFF-A", year, default)).Single(t => t.Name == "Transport").ClaimedThisYear, "claimed this year");
        Assert.Equal(claim.Name, (await claims.MineAsync(staff, "STAFF-A", 10, default)).Single().Name, "own claims listed");
        Assert.Equal(claim.Name, (await claims.GetOwnAsync(staff, "STAFF-A", claim.Name, default)).Name, "own claim readable");
        await Assert.Throws<DocumentNotFoundException>(() => claims.GetOwnAsync(MatrixUser("STAFF-B"), "STAFF-B", claim.Name, default), "not someone else's claim");
        await Assert.Throws<DocumentNotFoundException>(() => svc.WithdrawAsync(MatrixUser("STAFF-B"), "ExpenseClaim", "employee", "STAFF-B", claim.Name, default), "not withdrawable by others");

        // The approver is told (inbox + push to their phone only).
        var inbox = notifications.ForUser("acme", "u-MGR-A").Single(n => n.DocName == claim.Name);
        Assert.True(inbox.Subject.Contains("awaits your approval"), "approver notified");
        await sp.GetRequiredService<EssPushQueue>().DrainAsync();
        Assert.True(sender.Sent.Count == 1 && sender.Sent[0].Device.Token == "tok-mgr" && sender.Sent[0].Message.Type == "claim_approval"
                    && sender.Sent[0].Message.DocName == claim.Name, "push to the approver's device with the claim_approval tap target");
        Assert.True((await svc.ApprovalInboxAsync(manager, false, default)).Any(i => i.Doc.Name == claim.Name), "claim in the approver's ESS inbox");

        // Manager approves → Finance review; Finance rejects → the employee is told.
        Assert.Equal("Pending Finance Review", (await svc.DecideAsync(manager, "ExpenseClaim", claim.Name, "approve", null, null, default)).WorkflowState, "manager stage");
        Assert.True(notifications.ForUser("acme", "u-FIN-USER").Any(n => n.DocName == claim.Name), "Finance notified by role");
        await Assert.Throws<ValidationFailedException>(() => svc.DecideAsync(finance, "ExpenseClaim", claim.Name, "reject", null, null, default), "reason needed to reject");
        Assert.Equal("Rejected", (await svc.DecideAsync(finance, "ExpenseClaim", claim.Name, "reject", null, "Receipt unreadable", default)).WorkflowState, "Finance rejects");
        Assert.True(notifications.ForUser("acme", "u-STAFF-A").Any(n => n.DocName == claim.Name && n.Subject.Contains("rejected")), "employee told");
        await sp.GetRequiredService<EssPushQueue>().DrainAsync();
        var toStaff = sender.Sent.Where(x => x.Device.Token == "tok-staff").ToList();
        Assert.True(toStaff.Count == 1 && toStaff[0].Message.Type == "claim_status", "push to the employee's device with the claim_status tap target");
        Assert.Equal(0m, (await claims.TypesAsync(staff, "STAFF-A", year, default)).Single(t => t.Name == "Transport").ClaimedThisYear, "rejected claims do not count");

        // A second claim can be withdrawn by its owner while pending.
        async Task<string> NewReceiptAsync() => await claims.UploadReceiptAsync(staff, "r.pdf", new MemoryStream("%PDF-1.4\n%test"u8.ToArray()), default);
        var second = await claims.CreateAsync(staff, "STAFF-A", Request(await NewReceiptAsync(), 50000m), default);
        Assert.Equal("Cancelled", (await svc.WithdrawAsync(staff, "ExpenseClaim", "employee", "STAFF-A", second.Name, default)).WorkflowState, "withdrawn");

        // A draft stays a draft.
        var draft = await claims.CreateAsync(staff, "STAFF-A", Request(await NewReceiptAsync()) with { Submit = false }, default);
        Assert.Equal("Draft", draft.WorkflowState ?? "Draft", "draft not submitted");
    }

    [Test]
    public async Task Ess_push_devices_belong_to_one_user_and_dead_tokens_are_removed()
    {
        var sender = new RecordingPushSender();
        var devices = new InMemoryEssDeviceStore();
        var dispatcher = new EssPushDispatcher(devices, sender, Microsoft.Extensions.Logging.Abstractions.NullLogger<EssPushDispatcher>.Instance);
        await devices.UpsertAsync(PushDevice("u-A", "A", "tok-1"));
        await devices.UpsertAsync(PushDevice("u-A", "A", "tok-2"));

        // The same phone is used by another employee: the token moves, the previous owner stops receiving pushes.
        await devices.UpsertAsync(PushDevice("u-B", "B", "tok-1"));
        Assert.Equal("tok-2", (await devices.ListForUsersAsync("acme", ["u-A"])).Single().Token, "A keeps only the second phone");
        Assert.Equal("tok-1", (await devices.ListForUsersAsync("acme", ["u-B"])).Single().Token, "B owns the moved token");
        Assert.True(!await devices.RemoveAsync("acme", "u-A", "tok-1"), "A cannot remove B's token");
        Assert.True(await devices.RemoveAsync("acme", "u-B", "tok-1"), "owner removes it");
        Assert.True(!await devices.RemoveAsync("acme", "u-B", "tok-1"), "removal is idempotent");

        // Dispatch goes to the recipient only; tokens reported dead are dropped.
        sender.DeadTokens = ["tok-2"];
        var n = new Notification(Guid.NewGuid(), "acme", "u-A", "Your leave application LV-1 was approved", "LV-1: Approved.", "LeaveApplication", "LV-1", DateTimeOffset.UtcNow);
        await dispatcher.DispatchAsync([n]);
        Assert.True(sender.Sent.Count == 1 && sender.Sent[0].Message.Type == "leave_status", "one push, leave_status");
        Assert.Equal(0, (await devices.ListForUsersAsync("acme", ["u-A"])).Count, "dead token removed");

        Assert.Equal("leave_approval", EssPushDispatcher.TypeOf(n with { Subject = "Leave Application from Budi awaits your approval" }), "approver tap target");
        Assert.Equal("info", EssPushDispatcher.TypeOf(n with { DocType = null }), "no document");
    }
}
