using System.Text.Json;
using Framework.Metadata;
using Framework.Security;
using Framework.Web.AI;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Verification for AI Assistant plan Rev. 3, milestone M1: role-scoped knowledge (ACL manifest, DocType catalog,
/// business logic vault) and the generic query tools. Users: admin, dewi (Finance + Employee), andi (Employee only).
/// </summary>
sealed partial class Tests
{
    private Func<AiKnowledgeChunk, bool> KnowledgeFilterFor(UserContext user) =>
        chunk => AiKnowledgeAccess.Allows(chunk.Acl, user,
            sp.GetRequiredService<MetadataRegistry>(), sp.GetRequiredService<IPermissionService>());

    [Test]
    public Task Knowledge_every_chunk_has_an_acl_and_internal_framework_security_is_never_searchable()
    {
        var index = sp.GetRequiredService<AiKnowledgeIndex>();
        var admin = U("admin");

        Assert.True(index.Manifest.Loaded, "knowledge-manifest.json is bundled/found (run tools/generate_ai_knowledge.py)");
        Assert.True(index.Chunks.All(c => c.Acl is not null), "every chunk carries an ACL (fail closed)");

        var internals = index.Chunks.Where(c =>
            c.Source.StartsWith("Framework.", StringComparison.OrdinalIgnoreCase) &&
            (c.Section.Contains("SecretProtector") || c.Section.Contains("PasswordHasher") ||
             c.Section.Contains("WebhookSsrfValidator") || c.Section.Contains("AppRoleProvisioner"))).ToList();
        Assert.True(internals.All(c => c.Acl!.Policy == AiKnowledgeAcl.Excluded), "Framework security/crypto types are excluded");

        var adminHits = index.Search("SecretProtector PasswordHasher WebhookSsrfValidator", 8, KnowledgeFilterFor(admin));
        Assert.True(!adminHits.Any(h => h.Section.Contains("SecretProtector") || h.Section.Contains("PasswordHasher") ||
                                         h.Section.Contains("WebhookSsrfValidator")),
            "even a System Manager never gets Framework security internals through search_knowledge");
        return Task.CompletedTask;
    }

    [Test]
    public Task Knowledge_search_hides_admin_guides_and_restricted_rules_from_regular_users()
    {
        var index = sp.GetRequiredService<AiKnowledgeIndex>();
        var registry = sp.GetRequiredService<MetadataRegistry>();
        var perms = sp.GetRequiredService<IPermissionService>();
        var andi = U("andi");   // Employee only
        var admin = U("admin");

        var andiSecrets = index.Search("secrets key rotation encryption", 8, KnowledgeFilterFor(andi));
        Assert.True(!andiSecrets.Any(h => h.Source.EndsWith("secrets.md", StringComparison.OrdinalIgnoreCase)),
            "an Employee never receives the operational secrets guide");
        var adminSecrets = index.Search("secrets key rotation encryption", 8, KnowledgeFilterFor(admin));
        Assert.True(adminSecrets.Any(h => h.Source.EndsWith("secrets.md", StringComparison.OrdinalIgnoreCase)),
            "System Manager still gets the secrets guide");

        // Rules of a DocType the caller cannot read are not returned (JournalEntry: Finance only).
        Assert.True(registry.Current.TryGet("JournalEntry", out var je) && !perms.Can(andi, je, DocActions.Read), "precondition: andi cannot read JournalEntry");
        var andiJe = index.Search("JournalEntry validation posting", 12, KnowledgeFilterFor(andi));
        Assert.True(!andiJe.Any(h => h.Source == "rules/JournalEntry.md"), "andi gets no JournalEntry rules");
        var dewiJe = index.Search("JournalEntry validation posting", 12, KnowledgeFilterFor(U("dewi")));
        Assert.True(dewiJe.Any(h => h.Source == "rules/JournalEntry.md"), "dewi (Finance) gets JournalEntry rules");

        // restrictAdmin DocType: a plain administrator must not read Payslip rules unless a permitted role is held.
        if (registry.Current.TryGet("Payslip", out var slip) && !perms.Can(admin, slip, DocActions.Read))
        {
            var adminSlip = index.Search("Payslip payroll", 12, KnowledgeFilterFor(admin));
            Assert.True(!adminSlip.Any(h => h.Source == "rules/Payslip.md"), "restrictAdmin: Payslip rules hidden from plain administrator");
        }
        return Task.CompletedTask;
    }

    [Test]
    public Task AiDocTypeCatalog_covers_all_doctypes_and_filters_by_caller_permissions()
    {
        var catalog = sp.GetRequiredService<AiDocTypeCatalog>();
        var andi = U("andi");
        var dewi = U("dewi");

        var registry = sp.GetRequiredService<MetadataRegistry>();
        var expectedCount = registry.Current.DocTypes.Count;
        Assert.Equal(expectedCount, catalog.Count, $"catalog covers the full metadata snapshot (got {catalog.Count}, expected {expectedCount})");

        var dewiHits = catalog.Discover(dewi, "journal entry");
        Assert.True(dewiHits.Any(c => c.Name == "JournalEntry"), "Finance finds JournalEntry by intent");
        var je = dewiHits.First(c => c.Name == "JournalEntry");
        Assert.True(je.AllowedActions.Contains(DocActions.Read), "card lists the caller's allowed actions");

        Assert.True(!catalog.Discover(andi, "journal entry").Any(c => c.Name == "JournalEntry"), "Employee does not discover JournalEntry");
        Assert.True(catalog.Describe(andi, "JournalEntry") is null, "Describe returns nothing for an unreadable DocType (no schema leak)");

        // Indonesian intent is expanded through the glossary.
        Assert.True(catalog.Discover(dewi, "faktur penjualan").Any(c => c.Name == "SalesInvoice"), "Indonesian term finds SalesInvoice");

        // Relationship lists never name DocTypes the caller cannot read.
        var perms = sp.GetRequiredService<IPermissionService>();
        foreach (var card in catalog.Discover(andi, null, null, 20))
            foreach (var rel in card.Prerequisites.Concat(card.ReferencedBy))
                Assert.True(registry.Current.TryGet(rel.DocType, out var m) && perms.Can(andi, m, DocActions.Read),
                    $"relationship {card.Name} -> {rel.DocType} only lists readable DocTypes");
        return Task.CompletedTask;
    }

    [Test]
    public async Task AiAssistantTools_list_documents_and_current_date_are_deterministic_and_permission_checked()
    {
        var dewi = AiAssistantTools.ForUser(sp, U("dewi"));
        var andi = AiAssistantTools.ForUser(sp, U("andi"));

        using var date = JsonDocument.Parse(dewi.GetCurrentDate());
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(date.RootElement.GetProperty("currentDate").GetString() ?? "", @"^\d{4}-\d{2}-\d{2}$"),
            "get_current_date returns an ISO date");

        var json = await dewi.ListDocumentsAsync("Vendor",
            [new AiAssistantTools.AiListFilter("name", "startswith", "VND-")], take: 5);
        using var vendors = JsonDocument.Parse(json);
        Assert.True(vendors.RootElement.TryGetProperty("rows", out var rows), $"rows expected in: {json}");
        Assert.True(rows.GetArrayLength() > 0 && rows.GetArrayLength() <= 5, "list_documents returns a bounded page");
        Assert.True(vendors.RootElement.TryGetProperty("currentDate", out _), "result carries the server date");
        Assert.True(json.Length <= 16_500, "payload stays within the tool size cap");

        using var denied = JsonDocument.Parse(await andi.ListDocumentsAsync("JournalEntry"));
        Assert.True(denied.RootElement.TryGetProperty("canRead", out var canRead) && !canRead.GetBoolean(),
            "Employee cannot list JournalEntry through the assistant");

        using var badField = JsonDocument.Parse(await dewi.ListDocumentsAsync("Vendor",
            [new AiAssistantTools.AiListFilter("no_such_field", "=", "x")]));
        Assert.True(badField.RootElement.TryGetProperty("error", out _), "an unknown filter field is rejected with an error, not ignored");
    }

    [Test]
    public async Task AiAssistantTools_like_and_startswith_filters_strip_sql_percent_wildcards()
    {
        var admin = AiAssistantTools.ForUser(sp, U("admin"));

        using var plain = JsonDocument.Parse(await admin.ListDocumentsAsync("Vendor",
            [new AiAssistantTools.AiListFilter("name", "like", "VND-")], take: 5));
        var expectedTotal = plain.RootElement.GetProperty("total").GetInt32();
        Assert.True(expectedTotal > 0, "baseline like filter finds vendors");

        using var wrapped = JsonDocument.Parse(await admin.ListDocumentsAsync("Vendor",
            [new AiAssistantTools.AiListFilter("name", "like", "%VND-%")], take: 5));
        Assert.Equal(expectedTotal, wrapped.RootElement.GetProperty("total").GetInt32(),
            "like filter strips surrounding % wildcards");

        using var ilike = JsonDocument.Parse(await admin.ListDocumentsAsync("Vendor",
            [new AiAssistantTools.AiListFilter("name", "ILIKE", "%vnd-%")], take: 5));
        Assert.Equal(expectedTotal, ilike.RootElement.GetProperty("total").GetInt32(),
            "ILIKE alias normalizes to case-insensitive like");

        using var startsWithPercent = JsonDocument.Parse(await admin.ListDocumentsAsync("Vendor",
            [new AiAssistantTools.AiListFilter("name", "startswith", "VND-%")], take: 5));
        Assert.Equal(expectedTotal, startsWithPercent.RootElement.GetProperty("total").GetInt32(),
            "startswith filter strips trailing % wildcard");

        var reportJson = await admin.RunReportAsync(
            docType: "Vendor",
            aggregates: "count",
            filters: [new AiAssistantTools.AiListFilter("name", "like", "%VND-%")]);
        using var report = JsonDocument.Parse(reportJson);
        Assert.True(report.RootElement.TryGetProperty("header", out var header), $"header expected in: {reportJson}");
        Assert.Equal(expectedTotal, header.GetProperty("sourceRows").GetInt32(),
            "run_report ad-hoc filter strips surrounding % wildcards");
    }

    [Test]
    public async Task AiAssistantTools_business_logic_vault_is_role_gated_and_hides_internals_from_non_admins()
    {
        var vault = sp.GetRequiredService<AiLogicVault>();
        Assert.True(vault.Count > 100, $"logic vault is bundled/found (run tools/generate_ai_knowledge.py); entries={vault.Count}");

        var andi = AiAssistantTools.ForUser(sp, U("andi"));
        using var denied = JsonDocument.Parse(andi.InspectBusinessLogic("JournalEntry", "posting"));
        Assert.True(denied.RootElement.TryGetProperty("canRead", out var canRead) && !canRead.GetBoolean(),
            "no vault access to a DocType the caller cannot read");

        var dewi = AiAssistantTools.ForUser(sp, U("dewi"));
        using var finance = JsonDocument.Parse(dewi.InspectBusinessLogic("JournalEntry", "posting"));
        Assert.True(finance.RootElement.TryGetProperty("found", out var found), "vault answers a permitted caller");
        if (found.GetBoolean())
            foreach (var e in finance.RootElement.GetProperty("entries").EnumerateArray())
                Assert.True(!e.TryGetProperty("source", out var src) || src.ValueKind == JsonValueKind.Null,
                    "class/file names are hidden from non-administrators");

        // restrictAdmin: Payslip logic is not available to a plain administrator.
        var registry = sp.GetRequiredService<MetadataRegistry>();
        var perms = sp.GetRequiredService<IPermissionService>();
        var admin = U("admin");
        if (registry.Current.TryGet("Payslip", out var slip) && !perms.Can(admin, slip, DocActions.Read))
        {
            using var adminSlip = JsonDocument.Parse(AiAssistantTools.ForUser(sp, admin).InspectBusinessLogic("Payslip", "formula"));
            Assert.True(adminSlip.RootElement.TryGetProperty("canRead", out var c2) && !c2.GetBoolean(),
                "restrictAdmin Payslip logic is not exposed to a plain administrator");
        }
    }
}
