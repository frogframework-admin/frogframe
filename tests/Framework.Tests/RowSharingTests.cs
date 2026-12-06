using Framework.Documents;
using Framework.Jobs;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Persistence.PostgreSql;
using Framework.Security;
using Framework.Sharing;
using Framework.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

/// <summary>
/// Row sharing (P1-6): per-document read / write / share grants widen the row scope of users whose roles already
/// give the DocType permission. Covers list and single-document access, edit through a write share, who may share
/// and with which rights, audit and notification, leaving a share, cleanup on delete, and (with FROGFRAME_TEST_PG)
/// the PostgreSQL store and query scope.
/// </summary>
sealed partial class Tests
{
    private sealed class ShareTestDirectory(IEnumerable<UserContext> list) : IUserDirectory
    {
        private readonly List<UserContext> users = list.ToList();
        public Task<UserContext?> FindAsync(string userId, CancellationToken ct = default) =>
            Task.FromResult(users.FirstOrDefault(u => string.Equals(u.Id, userId, StringComparison.OrdinalIgnoreCase)));
        public Task<IReadOnlyList<UserContext>> ListAsync(string tenantId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<UserContext>>(users.Where(u => u.TenantId == tenantId).ToList());
    }

    private static UserContext ShareUser(string id, string tenant, params string[] roles) =>
        new(id, char.ToUpperInvariant(id[0]) + id[1..], tenant, new HashSet<string>(roles), new Dictionary<string, string>());

    private static ServiceProvider BuildShareProvider(IEnumerable<UserContext> users, Action<IServiceCollection>? extra = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "frogframe-share-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "ShareNote.doctype.json"), """
        {
          "name": "ShareNote", "version": 1, "title": "Share Note", "module": "CORE",
          "naming": { "pattern": "SN-{#####}" },
          "document": { "allowDelete": true },
          "listView": { "titleField": "subject", "searchFields": ["name", "subject"] },
          "fields": [ { "name": "subject", "type": "Data", "label": "Subject", "requiredWhen": "true", "inListView": true } ],
          "permissions": [
            { "role": "Staff", "actions": ["read", "create", "write", "delete"], "scope": "owner" },
            { "role": "Viewer", "actions": ["read"], "scope": "owner" }
          ]
        }
        """);
        File.WriteAllText(Path.Combine(dir, "SecureNote.doctype.json"), """
        {
          "name": "SecureNote", "version": 1, "title": "Secure Note", "module": "CORE",
          "naming": { "pattern": "SEC-{#####}" },
          "document": { "allowDelete": true, "allowSubmit": true },
          "listView": { "titleField": "subject", "searchFields": ["name", "subject"] },
          "fields": [
            { "name": "subject", "type": "Data", "label": "Subject", "requiredWhen": "true", "inListView": true },
            { "name": "secret", "type": "Data", "label": "Secret", "permLevel": 1 }
          ],
          "permissions": [
            { "role": "Staff", "actions": ["read", "create", "write", "submit", "delete"], "scope": "owner" },
            { "role": "Staff", "permLevel": 1, "actions": ["read", "write"], "scope": "owner" },
            { "role": "Viewer", "actions": ["read"], "scope": "owner" }
          ]
        }
        """);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection().Build());
        extra?.Invoke(services);
        services.AddFrogFramework(o => o.LoadFrom(dir));
        services.Replace(ServiceDescriptor.Singleton<IUserDirectory>(new ShareTestDirectory(users)));
        return services.BuildServiceProvider();
    }

    [Test]
    public async Task RowSharing_grants_read_write_share_within_role_permissions()
    {
        UserContext ana = ShareUser("ana", "acme", "Staff"), budi = ShareUser("budi", "acme", "Staff"), cici = ShareUser("cici", "acme", "Staff"),
            eve = ShareUser("eve", "acme", "Viewer"), dodi = ShareUser("dodi", "acme", "Other"), zed = ShareUser("zed", "globex", "Staff");
        await using var provider = BuildShareProvider([ana, budi, cici, eve, dodi, zed]);
        var docs = provider.GetRequiredService<DocumentService>();
        var sharing = provider.GetRequiredService<DocShareService>();
        var inbox = provider.GetRequiredService<INotificationStore>();
        const string DT = "ShareNote";
        async Task<IReadOnlyList<string>> Visible(UserContext u) =>
            (await docs.ListAsync(u, DT, new ListRequest(), allowAllReadableFields: true)).Items.Select(i => (string)i["name"]!).ToList();

        var n1 = await docs.InsertAsync(ana, DT, new Dictionary<string, object?> { ["subject"] = "Budget draft" });
        var n2 = await docs.InsertAsync(ana, DT, new Dictionary<string, object?> { ["subject"] = "Private" });
        var b1 = await docs.InsertAsync(budi, DT, new Dictionary<string, object?> { ["subject"] = "Budi's own" });

        // Before sharing: owner scope only.
        Assert.True((await Visible(budi)).SequenceEqual([b1.Name]), "budi sees only his own note");
        await Assert.Throws<DocumentNotFoundException>(() => docs.GetAsync(budi, DT, n1.Name), "not shared: not found");
        await Assert.Throws<DocumentNotFoundException>(() => sharing.ShareAsync(budi, DT, n1.Name, "cici", false, false), "cannot share what you cannot see");

        // Read share.
        await sharing.ShareAsync(ana, DT, n1.Name, "BUDI", canWrite: false, canShare: false);
        Assert.True((await Visible(budi)).OrderBy(x => x).SequenceEqual(new[] { b1.Name, n1.Name }.OrderBy(x => x)), "shared note joins budi's list (owner OR shared)");
        Assert.Equal("Budget draft", (await docs.GetAsync(budi, DT, n1.Name)).Data["subject"], "budi can open the shared note");
        await Assert.Throws<DocumentNotFoundException>(() => docs.GetAsync(budi, DT, n2.Name), "other notes stay private");
        await Assert.Throws<PermissionDeniedException>(() =>
            docs.UpdateAsync(budi, DT, n1.Name, n1.Version, new Dictionary<string, object?> { ["subject"] = "x" }), "read share: no edit");
        var budiRights = await sharing.RightsAsync(budi, DT, n1.Name);
        Assert.True(!budiRights.CanManage, "read share without Share right cannot manage shares");
        await Assert.Throws<PermissionDeniedException>(() => sharing.ShareAsync(budi, DT, n1.Name, "cici", false, false), "and cannot share further");
        Assert.True(inbox.ForUser("acme", "budi").Any(n => n.DocName == n1.Name && n.Subject.Contains("shared")), "budi is notified");

        // Upgrade to write + share: budi edits and passes it on; he may grant write because he can write.
        await sharing.ShareAsync(ana, DT, n1.Name, "budi", canWrite: true, canShare: true);
        Assert.Equal(1, (await sharing.ListAsync(ana, DT, n1.Name)).Count, "upgrade replaces the share");
        var edited = await docs.UpdateAsync(budi, DT, n1.Name, n1.Version, new Dictionary<string, object?> { ["subject"] = "Budget v2" });
        Assert.Equal("Budget v2", edited.Data["subject"], "write share: edit allowed");
        var r = await sharing.RightsAsync(budi, DT, n1.Name);
        Assert.True(r.CanManage && r.CanGrantWrite && r.CanGrantShare, "write + share rights");
        await sharing.ShareAsync(budi, DT, n1.Name, "cici", canWrite: false, canShare: false);
        Assert.True((await Visible(cici)).Contains(n1.Name), "cici got it from budi");
        Assert.True(!(await sharing.RightsAsync(cici, DT, n1.Name)).CanGrantWrite, "cici (read only) cannot grant write");

        // Normal read-only share stays within roles; elevated write requires an expiration date (tested in detail below).
        await Assert.Throws<InvalidPayloadException>(() =>
            sharing.ShareAsync(ana, DT, n1.Name, "eve", canWrite: true, canShare: false), "write share without write role requires expiration");
        await sharing.ShareAsync(ana, DT, n1.Name, "eve", canWrite: false, canShare: false);
        Assert.Equal("Budget v2", (await docs.GetAsync(eve, DT, n1.Name)).Data["subject"], "viewer reads the shared note");
        await Assert.Throws<PermissionDeniedException>(() =>
            docs.UpdateAsync(eve, DT, n1.Name, edited.Version, new Dictionary<string, object?> { ["subject"] = "y" }), "read share without a write role: no edit");
        await sharing.ShareAsync(ana, DT, n1.Name, "dodi", canWrite: false, canShare: false);
        await Assert.Throws<PermissionDeniedException>(() => docs.ListAsync(dodi, DT, new ListRequest()), "no role: read-only share has no effect");
        var views = await sharing.ListAsync(ana, DT, n1.Name);
        var dodiView = views.Single(v => v.Share.UserId == "dodi");
        var eveView = views.Single(v => v.Share.UserId == "eve");
        Assert.True(!dodiView.HasRoleRead && eveView.HasRoleRead && !eveView.HasRoleWrite, "drawer warns about missing roles");
        await Assert.Throws<PermissionDeniedException>(() =>
            docs.DeleteAsync(budi, DT, n1.Name, edited.Version), "a share never grants delete");

        // Invalid targets.
        await Assert.Throws<InvalidPayloadException>(() => sharing.ShareAsync(ana, DT, n1.Name, "ana", false, false), "not with yourself");
        await Assert.Throws<InvalidPayloadException>(() => sharing.ShareAsync(budi, DT, n1.Name, "ana", false, false), "not with the owner");
        await Assert.Throws<InvalidPayloadException>(() => sharing.ShareAsync(ana, DT, n1.Name, "zed", false, false), "not across tenants");
        await Assert.Throws<InvalidPayloadException>(() => sharing.ShareAsync(ana, DT, n1.Name, "nobody", false, false), "unknown user");

        // History.
        var audit = await docs.GetAuditAsync(ana, DT, n1.Name);
        Assert.True(audit.Any(a => a.Action == DocShareService.AuditShared && a.Comment == "Shared with Budi (read)"), "share recorded");
        Assert.True(audit.Any(a => a.Comment == "Share with Budi changed from read to read, write, share"), "change recorded");

        // Leaving and stopping.
        await Assert.Throws<PermissionDeniedException>(() => sharing.UnshareAsync(cici, DT, n1.Name, "eve"), "cici cannot remove others");
        Assert.True(await sharing.UnshareAsync(cici, DT, n1.Name, "cici"), "cici leaves");
        await Assert.Throws<DocumentNotFoundException>(() => docs.GetAsync(cici, DT, n1.Name), "and loses access");
        Assert.True(await sharing.UnshareAsync(ana, DT, n1.Name, "eve"), "owner stops sharing with eve");
        Assert.True(audit.Count < (await docs.GetAuditAsync(ana, DT, n1.Name)).Count, "unshares recorded");

        // Shares stay intact while in Trash (so Restore preserves them), and are cleaned up on permanent purge.
        var current = await docs.GetAsync(ana, DT, n1.Name);
        await docs.DeleteAsync(ana, DT, n1.Name, current.Version);
        Assert.True((await Visible(budi)).SequenceEqual([b1.Name]), "trashed document hidden from budi's list");
        var trashed = (await docs.ListDeletedAsync(ana, DT, n1.Name)).Items.Single();
        var restored = await docs.RestoreAsync(ana, DT, n1.Name, trashed.Version);
        Assert.True((await Visible(budi)).Contains(n1.Name), "share preserved after restore from Trash");

        await docs.DeleteAsync(ana, DT, n1.Name, restored.Version);
        var trashedAgain = (await docs.ListDeletedAsync(ana, DT, n1.Name)).Items.Single();
        await docs.PurgeAsync(ana, DT, n1.Name, trashedAgain.Version);
        var cleanup = provider.GetServices<IEventHandler>().OfType<DocShareCleanupHandler>().Single();
        await cleanup.HandleAsync(new OutboxMessage
        {
            TenantId = "acme", Type = Framework.Jobs.EventTypes.DocumentPurged, IdempotencyKey = Guid.NewGuid().ToString(),
            Payload = new() { ["docType"] = DT, ["name"] = n1.Name },
        }, CancellationToken.None);
        Assert.Equal(0, (await provider.GetRequiredService<IDocShareStore>().ForDocumentAsync("acme", DT, n1.Name)).Count, "shares removed on permanent purge");
        Assert.True((await Visible(budi)).SequenceEqual([b1.Name]), "budi's list is back to his own");
    }

    [Test]
    public async Task RowSharing_postgres_store_and_query_scope()
    {
        var pg = Environment.GetEnvironmentVariable("FROGFRAME_TEST_PG");
        if (string.IsNullOrEmpty(pg)) return; // runs with a PostgreSQL test database
        var tenant = "share-" + Guid.NewGuid().ToString("N")[..8];
        UserContext ana = ShareUser("ana", tenant, "Staff"), budi = ShareUser("Budi", tenant, "Staff");
        await using var provider = BuildShareProvider([ana, budi], s => s.AddFrogFrameworkPostgreSql(pg));
        await provider.MigrateFrogFrameworkDatabaseAsync();
        var docs = provider.GetRequiredService<DocumentService>();
        var sharing = provider.GetRequiredService<DocShareService>();
        var store = provider.GetRequiredService<IDocShareStore>();
        Assert.True(store is Framework.Persistence.PostgreSql.PostgresDocShareStore, "PostgreSQL share store is registered");

        var n1 = await docs.InsertAsync(ana, "ShareNote", new Dictionary<string, object?> { ["subject"] = "Shared" });
        await docs.InsertAsync(ana, "ShareNote", new Dictionary<string, object?> { ["subject"] = "Private" });
        var b1 = await docs.InsertAsync(budi, "ShareNote", new Dictionary<string, object?> { ["subject"] = "Own" });
        async Task<List<string>> Visible() => (await docs.ListAsync(budi, "ShareNote", new ListRequest(), allowAllReadableFields: true)).Items.Select(i => (string)i["name"]!).OrderBy(x => x).ToList();

        Assert.True((await Visible()).SequenceEqual([b1.Name]), "before sharing (SQL owner scope)");
        await sharing.ShareAsync(ana, "ShareNote", n1.Name, "budi", canWrite: false, canShare: false);
        Assert.True((await Visible()).SequenceEqual(new[] { b1.Name, n1.Name }.OrderBy(x => x)), "SQL scope: owner OR name = ANY(shared)");
        Assert.Equal("Budi", (await store.FindAsync(tenant, "ShareNote", n1.Name, "BUDI"))?.UserId, "case-insensitive lookup keeps the stored id");
        await Assert.Throws<PermissionDeniedException>(() =>
            docs.UpdateAsync(budi, "ShareNote", n1.Name, n1.Version, new Dictionary<string, object?> { ["subject"] = "x" }), "read share");
        await sharing.ShareAsync(ana, "ShareNote", n1.Name, "BUDI", canWrite: true, canShare: false);
        Assert.Equal(1, (await store.ForDocumentAsync(tenant, "ShareNote", n1.Name)).Count, "upsert on LOWER(user_id)");
        var upd = await docs.UpdateAsync(budi, "ShareNote", n1.Name, n1.Version, new Dictionary<string, object?> { ["subject"] = "Edited by Budi" });
        Assert.Equal("Edited by Budi", upd.Data["subject"], "write share in PostgreSQL");
        Assert.True(await sharing.UnshareAsync(ana, "ShareNote", n1.Name, "budi"), "unshare");
        Assert.True((await Visible()).SequenceEqual([b1.Name]), "back to owner scope");
        Assert.Equal(0, await store.RemoveDocumentAsync(tenant, "ShareNote", n1.Name), "nothing left to remove");
    }

    private sealed class StubShareUserEnricher(IReadOnlyDictionary<string, ShareUserInfo> map) : IShareUserEnricher
    {
        public Task<IReadOnlyDictionary<string, ShareUserInfo>> EnrichAsync(
            string tenantId, IReadOnlyList<UserContext> users, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, ShareUserInfo>>(
                users.Where(u => map.ContainsKey(u.Id)).ToDictionary(u => u.Id, u => map[u.Id], StringComparer.OrdinalIgnoreCase));
    }

    [Test]
    public async Task RowSharing_enriches_candidates_and_shares_with_display_name_and_title()
    {
        UserContext ana = ShareUser("ana", "acme", "Staff"),
            emp01 = new("emp01", "emp01", "acme", new HashSet<string> { "Staff" }, new Dictionary<string, string> { ["department"] = "IT" }),
            fin01 = new("fin01", "Finance Staff", "acme", new HashSet<string> { "Staff" }, new Dictionary<string, string> { ["department"] = "FINANCE" });

        var enricher = new StubShareUserEnricher(new Dictionary<string, ShareUserInfo>(StringComparer.OrdinalIgnoreCase)
        {
            ["emp01"] = new("Budi Santoso", "Software Engineer", "IT"),
        });

        await using var provider = BuildShareProvider([ana, emp01, fin01], s => s.AddSingleton<IShareUserEnricher>(enricher));
        var docs = provider.GetRequiredService<DocumentService>();
        var sharing = provider.GetRequiredService<DocShareService>();

        var n1 = await docs.InsertAsync(ana, "ShareNote", new Dictionary<string, object?> { ["subject"] = "Spec" });
        var candidates = await sharing.CandidatesAsync(ana, "ShareNote", n1.Name);
        var budi = candidates.Single(c => c.UserId == "emp01");
        var finance = candidates.Single(c => c.UserId == "fin01");

        Assert.Equal("Budi Santoso", budi.FullName, "enriched display name");
        Assert.Equal("Software Engineer", budi.Title, "enriched job title");
        Assert.Equal("Finance Staff", finance.FullName, "fallback user FullName");
        Assert.Equal("FINANCE", finance.Title, "fallback department");

        await sharing.ShareAsync(ana, "ShareNote", n1.Name, "emp01", canWrite: false, canShare: false);
        var views = await sharing.ListAsync(ana, "ShareNote", n1.Name);
        Assert.Equal("Budi Santoso", views.Single().UserName, "enriched share view name");
        Assert.Equal("Software Engineer", views.Single().Title, "enriched share view title");
    }

    private sealed class ShareClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Test]
    public async Task RowSharing_temporary_elevated_write_allows_single_doc_edit_until_expiry()
    {
        var clock = new ShareClock(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero));
        UserContext hr = ShareUser("hr", "acme", "Staff"),
            it = ShareUser("it", "acme", "Viewer"),     // read role only (like IT Staff on Onboarding)
            other = ShareUser("other", "acme", "Other"), // neither read nor write role
            bob = ShareUser("bob", "acme", "Viewer"),
            admin = ShareUser("admin", "acme", UserContext.SystemManager);

        await using var provider = BuildShareProvider([hr, it, other, bob, admin], s => s.AddSingleton<TimeProvider>(clock));
        var docs = provider.GetRequiredService<DocumentService>();
        var sharing = provider.GetRequiredService<DocShareService>();

        var sec1 = await docs.InsertAsync(hr, "SecureNote", new Dictionary<string, object?> { ["subject"] = "Onboarding A", ["secret"] = "TOP" });
        var sec2 = await docs.InsertAsync(hr, "SecureNote", new Dictionary<string, object?> { ["subject"] = "Onboarding B", ["secret"] = "TOP2" });

        // Elevated write requires an expiration date and max 30 days.
        await Assert.Throws<InvalidPayloadException>(() =>
            sharing.ShareAsync(hr, "SecureNote", sec1.Name, "it", canWrite: true, canShare: false, expiresAt: null), "expiry mandatory");
        await Assert.Throws<InvalidPayloadException>(() =>
            sharing.ShareAsync(hr, "SecureNote", sec1.Name, "it", canWrite: true, canShare: false, expiresAt: clock.Now.AddDays(31)), "max 30 days");
        await Assert.Throws<InvalidPayloadException>(() =>
            sharing.ShareAsync(hr, "SecureNote", sec1.Name, "it", canWrite: true, canShare: false, expiresAt: clock.Now), "must be future");

        // Grant IT temporary edit (with Reshare) for 7 days using a non-UTC (+07:00) timestamp, and Other (no read role) for 3 days.
        var wibExpiry = clock.Now.AddDays(7).ToOffset(TimeSpan.FromHours(7));
        var itShare = await sharing.ShareAsync(hr, "SecureNote", sec1.Name, "it", canWrite: true, canShare: true, expiresAt: wibExpiry);
        Assert.True(itShare.ElevatedWrite, "marked as elevated write");
        Assert.Equal(TimeSpan.Zero, itShare.ExpiresAt!.Value.Offset, "expiration normalized to UTC");
        var otherShare = await sharing.ShareAsync(hr, "SecureNote", sec1.Name, "other", canWrite: true, canShare: false, expiresAt: clock.Now.AddDays(3));
        Assert.True(otherShare.ElevatedWrite, "marked as elevated write for user without read role");

        // IT can read & edit level-0 fields on sec1 only; permLevel 1 stays hidden and unwritable.
        var itLoaded = await docs.GetAsync(it, "SecureNote", sec1.Name);
        Assert.True(!itLoaded.Data.ContainsKey("secret"), "permLevel 1 field stays redacted");
        var updatedByIt = await docs.UpdateAsync(it, "SecureNote", sec1.Name, sec1.Version, new Dictionary<string, object?> { ["subject"] = "Onboarding A (IT checked)" });
        Assert.Equal("Onboarding A (IT checked)", updatedByIt.Data["subject"], "IT updated level-0 field");
        await Assert.Throws<PermissionDeniedException>(() =>
            docs.UpdateAsync(it, "SecureNote", sec1.Name, updatedByIt.Version, new Dictionary<string, object?> { ["secret"] = "HACK" }), "cannot modify permLevel 1 field");
        await Assert.Throws<PermissionDeniedException>(() =>
            docs.DeleteAsync(it, "SecureNote", sec1.Name, updatedByIt.Version), "cannot delete");
        await Assert.Throws<PermissionDeniedException>(() =>
            docs.RunActionAsync(it, "SecureNote", sec1.Name, DocActions.Submit, updatedByIt.Version, null), "cannot submit");
        await Assert.Throws<DocumentNotFoundException>(() =>
            docs.GetAsync(it, "SecureNote", sec2.Name), "cannot access unshared document");

        // User with NO read role at all ('other') sees only sec1 in list & can edit it.
        var otherList = await docs.ListAsync(other, "SecureNote", new ListRequest(), allowAllReadableFields: true);
        Assert.Equal(1, otherList.Items.Count, "other sees only the single shared doc");
        Assert.Equal(sec1.Name, (string)otherList.Items[0]["name"]!, "other list returns sec1");
        var updatedByOther = await docs.UpdateAsync(other, "SecureNote", sec1.Name, updatedByIt.Version, new Dictionary<string, object?> { ["subject"] = "Onboarding A (Other)" });
        Assert.Equal("Onboarding A (Other)", updatedByOther.Data["subject"], "other edited level-0 field");

        // IT (who only has temporary edit, not role-write) CANNOT grant temporary edit to another non-writer.
        var itRights = await sharing.RightsAsync(it, "SecureNote", sec1.Name);
        Assert.True(itRights.CanManage, "IT can manage via CanShare");
        Assert.True(!itRights.CanGrantElevatedWrite, "IT cannot grant elevated write");
        await Assert.Throws<PermissionDeniedException>(() =>
            sharing.ShareAsync(it, "SecureNote", sec1.Name, "bob", canWrite: true, canShare: false, expiresAt: clock.Now.AddDays(2)), "resharer cannot elevate");

        // Normal share can have an optional expiration > 30 days.
        UserContext hr2 = ShareUser("hr2", "acme", "Staff");
        await using var provider2 = BuildShareProvider([hr, hr2, it], s => s.AddSingleton<TimeProvider>(clock));
        var docs2 = provider2.GetRequiredService<DocumentService>();
        var sharing2 = provider2.GetRequiredService<DocShareService>();
        var n2 = await docs2.InsertAsync(hr, "SecureNote", new Dictionary<string, object?> { ["subject"] = "Normal expiry" });
        var normShare = await sharing2.ShareAsync(hr, "SecureNote", n2.Name, "hr2", canWrite: true, canShare: false, expiresAt: clock.Now.AddDays(45));
        Assert.True(!normShare.ElevatedWrite, "normal share is not elevated");
        Assert.True(await docs2.ShareForAsync(hr2, "SecureNote", n2.Name) is not null, "active normal share before expiry");

        // Advance clock past 3 days -> 'other' expires, 'it' still active.
        clock.Now = clock.Now.AddDays(4);
        Assert.True(await docs.ShareForAsync(other, "SecureNote", sec1.Name) is null, "other share expired");
        await Assert.Throws<PermissionDeniedException>(() =>
            docs.GetAsync(other, "SecureNote", sec1.Name), "other blocked after expiry");
        await Assert.Throws<PermissionDeniedException>(() =>
            docs.UpdateAsync(other, "SecureNote", sec1.Name, updatedByOther.Version, new Dictionary<string, object?> { ["subject"] = "Late" }), "other cannot edit after expiry");
        Assert.True(await docs.ShareForAsync(it, "SecureNote", sec1.Name) is not null, "IT share still active at day 4");

        // Advance clock past 7 days -> 'it' expires too.
        clock.Now = clock.Now.AddDays(4);
        Assert.True(await docs.ShareForAsync(it, "SecureNote", sec1.Name) is null, "IT share expired at day 8");
        await Assert.Throws<PermissionDeniedException>(() =>
            docs.UpdateAsync(it, "SecureNote", sec1.Name, updatedByOther.Version, new Dictionary<string, object?> { ["subject"] = "Too late" }), "IT cannot edit after expiry");
        Assert.Equal(0, (await sharing.ListAsync(hr, "SecureNote", sec1.Name)).Count, "expired shares no longer active in drawer list");

        // Submitted documents cannot be edited even with active elevated share.
        await sharing.ShareAsync(hr, "SecureNote", sec1.Name, "it", canWrite: true, canShare: false, expiresAt: clock.Now.AddDays(5));
        var submitted = await docs.RunActionAsync(hr, "SecureNote", sec1.Name, DocActions.Submit, updatedByOther.Version, null);
        await Assert.Throws<InvalidStateException>(() =>
            docs.UpdateAsync(it, "SecureNote", sec1.Name, submitted.Version, new Dictionary<string, object?> { ["subject"] = "Submitted" }), "submitted doc locked");
    }

    private sealed class AssignShareStubEnricher(IReadOnlyDictionary<string, ShareUserInfo> map) : IShareUserEnricher
    {
        public Task<IReadOnlyDictionary<string, ShareUserInfo>> EnrichAsync(string tenantId, IReadOnlyList<UserContext> users, CancellationToken ct = default) =>
            Task.FromResult(map);
    }

    [Test]
    public async Task RowSharing_note_live_notification_unshare_cancels_assignment_and_enriched_candidates()
    {
        UserContext ana = ShareUser("ana", "acme", "Staff"),
            budi = ShareUser("budi", "acme", "Staff"),
            other = ShareUser("other", "acme", "Other");
        var clock = new ShareClock(new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.Zero));
        var enricher = new AssignShareStubEnricher(new Dictionary<string, ShareUserInfo>(StringComparer.OrdinalIgnoreCase)
        {
            ["ana"] = new("Ana Wijaya", "Finance Lead", "Finance"),
            ["budi"] = new("Budi Santoso", "Procurement Officer", "Procurement"),
            ["other"] = new("Oki Pratama", "IT Support", "IT")
        });

        await using var provider = BuildShareProvider([ana, budi, other], s =>
        {
            s.AddSingleton<TimeProvider>(clock);
            s.AddSingleton<IShareUserEnricher>(enricher);
        });
        var docs = provider.GetRequiredService<DocumentService>();
        var sharing = provider.GetRequiredService<DocShareService>();
        var assignSvc = provider.GetRequiredService<Framework.Assignments.AssignmentService>();
        var inbox = provider.GetRequiredService<INotificationStore>();
        var liveFeed = provider.GetRequiredService<Framework.Notifications.INotificationLiveFeed>();
        const string DT = "ShareNote";

        var n1 = await docs.InsertAsync(ana, DT, new Dictionary<string, object?> { ["subject"] = "Vendor review" });

        // Enriched candidates show display name, job title, and NeedsShare flag.
        var candidates = await assignSvc.ListCandidatesAsync(ana, DT, n1.Name, includeShareable: true);
        var budiCand = candidates.Single(c => c.UserId == "budi");
        Assert.Equal("Budi Santoso", budiCand.FullName, "enriched display name");
        Assert.Equal("Procurement Officer", budiCand.Title, "enriched job title");
        Assert.True(budiCand.NeedsShare && budiCand.HasRoleRead, "budi needs row share");

        // Share with note publishes real-time live notification and stores note in audit + inbox.
        Notification? liveReceived = null;
        using var sub = liveFeed.Subscribe("acme", "budi", n => { liveReceived = n; return Task.CompletedTask; });
        await sharing.ShareAsync(ana, DT, n1.Name, "budi", canWrite: false, canShare: false, expiresAt: null, note: "Please double-check vendor pricing.", notify: true);
        Assert.True(liveReceived is not null && liveReceived.Body.Contains("Please double-check vendor pricing."), "live share notification received with note");
        var audit = await docs.GetAuditAsync(ana, DT, n1.Name);
        Assert.True(audit.Any(a => a.Action == DocShareService.AuditShared && a.Comment is not null && a.Comment.Contains("Please double-check vendor pricing.")), "share note recorded in audit");

        // Assign budi, then unshare -> open assignment is automatically cancelled because budi loses read access.
        var assignedBudi = await assignSvc.AssignAsync(ana, DT, n1.Name, ["budi"], description: "Check pricing");
        Assert.Equal(1, assignedBudi.Count, "budi assigned after share");
        await sharing.UnshareAsync(ana, DT, n1.Name, "budi");
        var afterUnshare = await assignSvc.ListForDocumentAsync(ana, DT, n1.Name);
        Assert.Equal(Framework.Assignments.AssignmentStatus.Cancelled, afterUnshare.Single(a => a.AssignedTo == "budi").Status, "open assignment cancelled on unshare");
        Assert.Equal(DocShareService.ShareRevokedCloseNote, afterUnshare.Single(a => a.AssignedTo == "budi").CloseNote, "close note explains share removal");

        // Auto-share with notify: false + elevated write allows assigning a user without a read role, with no duplicate share notification.
        await sharing.ShareAsync(ana, DT, n1.Name, "other", canWrite: true, canShare: false, expiresAt: clock.Now.AddDays(5), note: null, notify: false);
        Assert.Equal(0, inbox.ForUser("acme", "other").Count, "notify:false suppresses duplicate share notification");
        var assignedOther = await assignSvc.AssignAsync(ana, DT, n1.Name, ["other"], description: "Fill IT details");
        Assert.Equal(1, assignedOther.Count, "user with elevated write share can be assigned");
        var otherTasks = await assignSvc.ListMyTasksAsync(other);
        Assert.Equal(1, otherTasks.Count, "assigned task is visible in My Tasks via elevated write share");
    }
}
