using System.Text.Json;
using Framework.Documents;
using Framework.Web.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Verification for AI Assistant plan Rev. 3, milestone M2: human-in-the-loop insert/update proposals, the write policy,
/// concurrency, the strict Markdown sanitizer and daily token quotas. The assistant tools only PREPARE; only the executor
/// (called from a UI click) writes.
/// </summary>
sealed partial class Tests
{
    private static Dictionary<string, JsonElement> J(params (string K, object? V)[] kv) =>
        kv.ToDictionary(x => x.K, x => JsonSerializer.SerializeToElement(x.V));

    private static string NewMarker() => "AiOps_" + Guid.NewGuid().ToString("N")[..8];

    [Test]
    public async Task AiProposals_insert_is_only_prepared_by_the_tool_and_saved_by_the_executor_for_the_owner()
    {
        var admin = U("admin");
        using var scope = sp.CreateScope();
        var tools = AiAssistantTools.ForUser(scope.ServiceProvider, admin);
        var sink = scope.ServiceProvider.GetRequiredService<AiProposalSink>();
        var executor = sp.GetRequiredService<AiProposalExecutor>();
        int Total() => Docs.ListAsync(admin, "Vendor", new ListRequest(PageSize: 1)).GetAwaiter().GetResult().Total;

        var before = Total();
        var json = await tools.ProposeDocumentInsertAsync("Vendor", J(
            ("vendor_name", NewMarker() + " Proposed Vendor"), ("category", "Jasa"), ("npwp", "444444444444000")));
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("AwaitingUserConfirmation", doc.RootElement.GetProperty("status").GetString(), "tool reports awaiting confirmation");
        Assert.True(!doc.RootElement.GetProperty("saved").GetBoolean(), "tool says nothing was saved");
        Assert.True(doc.RootElement.GetProperty("missingOrInvalid").GetArrayLength() == 0, $"valid draft has no problems: {json}");
        Assert.Equal(before, Total(), "calling propose_document_insert never inserts a document");
        Assert.Equal(1, sink.Proposals.Count, "the card is handed to the UI through the per-request sink");

        var id = doc.RootElement.GetProperty("proposalId").GetString()!;
        Assert.True(await executor.ApplyAsync(U("dewi"), id) is null, "another user cannot see or apply someone else's proposal");
        Assert.Equal(before, Total(), "still nothing saved after a foreign apply attempt");

        var applied = await executor.ApplyAsync(admin, id);
        Assert.Equal(AiProposalStatus.Applied, applied!.Status, $"owner click applies the proposal: {applied.ResultMessage}");
        Assert.Equal(before + 1, Total(), "exactly one document is created on confirmation");

        var again = await executor.ApplyAsync(admin, id);
        Assert.Equal(AiProposalStatus.Applied, again!.Status, "a second click does not apply again");
        Assert.Equal(before + 1, Total(), "no duplicate document from a repeated click");
    }

    [Test]
    public async Task AiProposals_invalid_draft_reports_problems_and_cannot_be_applied()
    {
        var admin = U("admin");
        using var scope = sp.CreateScope();
        var tools = AiAssistantTools.ForUser(scope.ServiceProvider, admin);
        var sink = scope.ServiceProvider.GetRequiredService<AiProposalSink>();

        using var doc = JsonDocument.Parse(await tools.ProposeDocumentInsertAsync("Vendor", J(("category", "Jasa"))));
        Assert.True(doc.RootElement.GetProperty("missingOrInvalid").GetArrayLength() > 0, "missing required vendor_name is reported");
        var proposal = sink.Proposals.Single();
        Assert.True(!proposal.CanApply, "a proposal with problems has no Create button");

        var result = await sp.GetRequiredService<AiProposalExecutor>().ApplyAsync(admin, proposal.ProposalId);
        Assert.Equal(AiProposalStatus.Pending, result!.Status, "the executor refuses a proposal with problems and leaves it pending");
    }

    [Test]
    public async Task AiWritePolicy_denies_security_and_system_generated_doctypes_even_for_administrators()
    {
        var admin = U("admin");
        using var scope = sp.CreateScope();
        var tools = AiAssistantTools.ForUser(scope.ServiceProvider, admin);
        var sink = scope.ServiceProvider.GetRequiredService<AiProposalSink>();

        foreach (var name in new[] { "UserAccount", "Role", "PermissionRule", "Payslip" })
        {
            var json = await tools.ProposeDocumentInsertAsync(name, J(("name", "x")));
            Assert.True(!json.Contains("AwaitingUserConfirmation"), $"{name}: no write proposal is created ({json})");
        }
        Assert.Equal(0, sink.Proposals.Count, "no card was produced for denied DocTypes");
        Assert.True(AiWritePolicy.SystemDenyList.Contains("UserAccount") && AiWritePolicy.SystemDenyList.Contains("PermissionRule"),
            "the deny-list names the framework security DocTypes");

        // Ordinary master data stays allowed for someone who may create it.
        using var ok = JsonDocument.Parse(await tools.ProposeDocumentInsertAsync("Vendor", J(
            ("vendor_name", NewMarker()), ("category", "Jasa"), ("npwp", "666666666666000"))));
        Assert.True(ok.RootElement.TryGetProperty("proposalId", out _), "Vendor is eligible for a proposal");
    }

    [Test]
    public async Task AiProposals_update_shows_a_diff_applies_on_click_and_detects_concurrent_changes()
    {
        var admin = U("admin");
        var executor = sp.GetRequiredService<AiProposalExecutor>();
        var vendor = await Docs.InsertAsync(admin, "Vendor", P(
            ("vendor_name", NewMarker() + " Update Target"), ("category", "Jasa"), ("npwp", "777777777777000")));

        using var scope = sp.CreateScope();
        var tools = AiAssistantTools.ForUser(scope.ServiceProvider, admin);
        var sink = scope.ServiceProvider.GetRequiredService<AiProposalSink>();

        // 1. Diff only: the document is untouched until the click.
        using var first = JsonDocument.Parse(await tools.ProposeDocumentUpdateAsync("Vendor", vendor.Name, J(("category", "Perangkat keras"))));
        Assert.Equal(1, first.RootElement.GetProperty("changes").GetArrayLength(), $"one field changes: {first.RootElement}");
        Assert.Equal(vendor.Version, (await Docs.GetAsync(admin, "Vendor", vendor.Name)).Version, "propose_document_update does not modify the document");
        var update = (AiUpdateProposal)sink.Proposals.Last();
        Assert.Equal(vendor.Version, update.ExpectedVersion, "the diff is bound to the inspected version");

        var applied = await executor.ApplyAsync(admin, update.ProposalId);
        Assert.Equal(AiProposalStatus.Applied, applied!.Status, $"click applies the update: {applied.ResultMessage}");
        var after = await Docs.GetAsync(admin, "Vendor", vendor.Name);
        Assert.Equal(vendor.Version + 1, after.Version, "version increments on apply");
        Assert.Equal("Perangkat keras", after.Data["category"]?.ToString(), "the field was changed");

        // 2. Someone else edits between proposal and click: conflict, nothing overwritten.
        using var second = JsonDocument.Parse(await tools.ProposeDocumentUpdateAsync("Vendor", vendor.Name, J(("category", "Jasa"))));
        var stale = (AiUpdateProposal)sink.Proposals.Last();
        await Docs.UpdateAsync(admin, "Vendor", vendor.Name, after.Version, P(("npwp", "888888888888000")));
        var conflict = await executor.ApplyAsync(admin, stale.ProposalId);
        Assert.Equal(AiProposalStatus.Conflict, conflict!.Status, "a concurrent edit produces a conflict");
        Assert.Equal("Perangkat keras", (await Docs.GetAsync(admin, "Vendor", vendor.Name)).Data["category"]?.ToString(),
            "the newer data was not overwritten");

        // 3. Standard/forbidden fields and unknown documents never become applicable proposals.
        using var forbidden = JsonDocument.Parse(await tools.ProposeDocumentUpdateAsync("Vendor", vendor.Name, J(("docstatus", 1))));
        Assert.True(forbidden.RootElement.TryGetProperty("problems", out var problems) && problems.GetArrayLength() > 0,
            "writing a system field is reported as a problem");
        Assert.True(!sink.Proposals.Last().CanApply, "and cannot be applied");

        using var missing = JsonDocument.Parse(await tools.ProposeDocumentUpdateAsync("Vendor", "VND-DOES-NOT-EXIST", J(("category", "Jasa"))));
        Assert.True(!missing.RootElement.GetProperty("found").GetBoolean(), "an unknown document ID is rejected, not guessed");
    }

    [Test]
    public Task AiMarkdownSanitizer_strips_remote_media_and_external_links_but_keeps_application_links()
    {
        var html = AiMarkdownSanitizer.Render(
            "![leak](https://attacker.test/a.png?q=secret) [site](https://attacker.test/x) [doc](/app/Vendor/VND-0001) " +
            "[proto](//attacker.test) [js](javascript:alert(1)) [report](/reports/TrialBalance) <script>alert(1)</script> <img src=\"x\">");

        Assert.True(!html.Contains("<img", StringComparison.OrdinalIgnoreCase), "no image tags survive");
        Assert.True(!html.Contains("attacker.test", StringComparison.OrdinalIgnoreCase), "no external URL survives");
        Assert.True(!html.Contains("javascript:", StringComparison.OrdinalIgnoreCase), "no script URL survives");
        Assert.True(!html.Contains("<script", StringComparison.OrdinalIgnoreCase), "no script tag survives");
        Assert.True(html.Contains("href=\"/app/Vendor/VND-0001\""), $"same-origin document link is kept: {html}");
        Assert.True(html.Contains("href=\"/reports/TrialBalance\""), "report link is kept");
        Assert.True(AiMarkdownSanitizer.IsAllowedLink("/app/Employee/EMP-0001?tab=1") && !AiMarkdownSanitizer.IsAllowedLink("/other/path") &&
                    !AiMarkdownSanitizer.IsAllowedLink("/app/../etc"), "link allowlist");
        return Task.CompletedTask;
    }

    [Test]
    public Task AiQuotaService_blocks_a_user_after_the_daily_token_budget_is_used()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:Quota:UserTokensPerDay"] = "100",
            ["AI:Quota:TenantTokensPerDay"] = "150",
        }).Build();
        var quota = new AiQuotaService(TimeProvider.System, config);
        var andi = U("andi");
        var dewi = U("dewi");

        quota.Demand(andi);
        quota.Record(andi, 100);
        Assert.Throws<InvalidOperationException>(() => quota.Demand(andi), "user over budget is refused before the model is called");
        quota.Demand(dewi); // a different user in the same tenant still has budget
        quota.Record(dewi, 60); // tenant total is now 160 >= 150, while dewi herself is still under her own 100
        Assert.Throws<InvalidOperationException>(() => quota.Demand(dewi), "the tenant budget stops everyone in the tenant");

        var unlimited = new AiQuotaService(TimeProvider.System, null);
        unlimited.Record(andi, 1_000_000);
        unlimited.Demand(andi); // no configuration = unlimited
        return Task.CompletedTask;
    }
}
