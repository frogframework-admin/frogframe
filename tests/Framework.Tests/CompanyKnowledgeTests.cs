using System.Text.Json;
using Framework.Assistant;
using Framework.Documents;
using Framework.Jobs;
using Framework.Persistence;
using Framework.Security;
using Framework.Web.AI;
using Microsoft.Extensions.DependencyInjection;

/// <summary>Verification for AI Assistant plan Rev. 3, milestone M5: the lexical company-document index and its access rules.</summary>
sealed partial class Tests
{
    private async Task DrainIndexAsync()
    {
        var processor = new OutboxProcessor(sp.GetRequiredService<IOutboxStore>(), sp.GetServices<IEventHandler>(), TimeProvider.System);
        while ((await processor.ProcessDueAsync()).Processed > 0) { }
        var indexer = sp.GetRequiredService<AiIndexer>();
        while (await indexer.RunOnceAsync() > 0) { }
    }

    private async Task<JsonElement> SearchCompanyAsync(string user, string query)
    {
        using var scope = sp.CreateScope();
        var tools = AiCompanyKnowledgeTools.ForUser(scope.ServiceProvider, U(user))!;
        return JsonDocument.Parse(await tools.SearchCompanyDocumentsAsync(query, 8)).RootElement.Clone();
    }

    private static string[] Names(JsonElement result) =>
        result.TryGetProperty("results", out var r) ? r.EnumerateArray().Select(x => x.GetProperty("name").GetString()!).ToArray() : [];

    [Test]
    public async Task AiChunker_splits_with_overlap_strips_html_and_extracts_safe_terms()
    {
        var text = string.Join(" ", Enumerable.Range(1, 400).Select(i => $"Kalimat nomor {i}."));
        var chunks = AiChunker.Chunk("Judul", text, 500, 100);
        Assert.True(chunks.Count > 3 && chunks.All(c => c.Content.Length <= 500), "text is cut into chunks of at most the requested size");
        Assert.True(chunks.Select((c, i) => c.Index == i).All(x => x), "chunks are numbered in order");
        Assert.True(chunks.Zip(chunks.Skip(1)).All(p => p.First.Content[^30..].Split(' ').Any(w => w.Length > 3 && p.Second.Content.Contains(w))), "neighbouring chunks overlap");
        Assert.Equal(0, AiChunker.Chunk("x", "   ").Count, "blank text gives no chunks");

        var plain = AiChunker.StripHtml("<p>Reset <b>VPN</b> &amp; Wi-Fi</p><script>alert(1)</script><p>Langkah dua</p>");
        Assert.True(plain.Contains("Reset VPN & Wi-Fi") && plain.Contains("Langkah dua") && !plain.Contains("alert") && !plain.Contains('<'), "markup and scripts are removed");

        var terms = AiChunker.Terms("Cara reset VPN; DROP TABLE x -- 'a' | & !");
        Assert.True(terms.All(t => t.All(char.IsLetterOrDigit)), "terms hold letters and digits only, so they are safe in a tsquery");
        Assert.True(terms.Contains("vpn") && !terms.Contains("a"), "terms are lower case and at least two characters");
    }

    [Test]
    public async Task AiIndexPolicy_is_opt_in_and_refuses_restricted_child_and_sensitive_field_setups()
    {
        var snapshot = sp.GetRequiredService<Framework.Metadata.MetadataRegistry>().Current;
        Assert.True(AiIndexPolicy.Eligible(snapshot.Get("KnowledgeNote")), "an opted-in DocType is eligible");
        Assert.True(!AiIndexPolicy.Eligible(snapshot.Get("Vendor")), "indexing is opt-in");
        Assert.True(!AiIndexPolicy.Eligible(snapshot.Get("SecretNote")), "restrictAdmin DocTypes are never indexed, even when the metadata asks for it");

        var bad = new Framework.Metadata.DocTypeDef
        {
            Name = "Bad", Ai = new() { Index = true, Fields = ["salary"] },
            Fields = [new() { Name = "salary", Type = "Data", PermLevel = 1 }],
        };
        Assert.True(AiIndexPolicy.Problem(bad)?.Contains("permLevel") == true, "a field above permission level 0 is rejected");
        bad.Fields[0].PermLevel = 0; bad.Fields[0].Type = "Currency";
        Assert.True(AiIndexPolicy.Problem(bad)?.Contains("searchable text") == true, "non-text fields are rejected");

        // The handler leaves ineligible DocTypes alone: no queue row, no index entry.
        var store = new InMemoryAiKnowledgeStore();
        var handler = new AiIndexEventHandler(store, sp.GetRequiredService<Framework.Metadata.MetadataRegistry>());
        await handler.HandleAsync(new OutboxMessage { TenantId = "acme", Type = EventTypes.DocumentInserted, IdempotencyKey = "t1", Payload = new() { ["docType"] = "SecretNote", ["name"] = "SN-0001" } }, default);
        await handler.HandleAsync(new OutboxMessage { TenantId = "acme", Type = EventTypes.DocumentInserted, IdempotencyKey = "t2", Payload = new() { ["docType"] = "KnowledgeNote", ["name"] = "KN-9999" } }, default);
        var queued = await store.DequeueDueAsync(10, DateTimeOffset.UtcNow);
        Assert.True(queued.Count == 1 && queued[0].DocType == "KnowledgeNote", "only the eligible DocType is queued");
    }

    [Test]
    public async Task CompanyDocuments_follow_events_and_every_hit_respects_the_callers_permissions()
    {
        var admin = U("admin");
        var token = "Prosedur" + Guid.NewGuid().ToString("N")[..8];
        var kn = await Docs.InsertAsync(admin, "KnowledgeNote", P(("title", "Reset VPN " + token), ("body", "<p>Buka portal lalu pilih <b>reset</b> kata sandi " + token + "</p>")));
        var fn = await Docs.InsertAsync(admin, "FinanceNote", P(("title", "Tutup buku " + token), ("body", "Rekonsiliasi bank sebelum tutup buku " + token)));
        await DrainIndexAsync();

        var asAndi = await SearchCompanyAsync("andi", token);
        Assert.True(Names(asAndi).SequenceEqual([kn.Name]), "an Employee finds the knowledge note but not the Finance-only note");
        var asDewi = await SearchCompanyAsync("dewi", token);
        Assert.True(Names(asDewi).Contains(kn.Name) && Names(asDewi).Contains(fn.Name), "Finance + Employee finds both");
        Assert.True(asDewi.GetProperty("results").EnumerateArray().All(r => !r.GetProperty("text").GetString()!.Contains('<')), "rich text is indexed as plain text");
        var tenantOther = await SearchCompanyAsync("tono", token);
        Assert.Equal(0, Names(tenantOther).Length, "another tenant never sees these documents");

        // An update replaces the text; the old words no longer match.
        var gone = "Lama" + Guid.NewGuid().ToString("N")[..8];
        var current = await Docs.GetAsync(admin, "KnowledgeNote", kn.Name);
        await Docs.UpdateAsync(admin, "KnowledgeNote", kn.Name, current.Version, P(("body", "Isi baru tanpa kata sandi " + gone)));
        await DrainIndexAsync();
        Assert.True(Names(await SearchCompanyAsync("andi", gone)).Contains(kn.Name), "updated text is searchable");

        // Deleting removes it from the index; an index that lags can still never show a document the user can no longer open.
        var latest = await Docs.GetAsync(admin, "KnowledgeNote", kn.Name);
        await Docs.DeleteAsync(admin, "KnowledgeNote", kn.Name, latest.Version);
        Assert.Equal(0, Names(await SearchCompanyAsync("andi", gone)).Length, "a trashed document is not returned even before the worker runs");
        await DrainIndexAsync();
        Assert.Equal(0, Names(await SearchCompanyAsync("dewi", gone)).Length, "and is removed from the index afterwards");
    }

    [Test]
    public async Task KnowledgeStore_ignores_old_or_unchanged_versions_and_honours_shared_documents()
    {
        var clock = new StepClock(DateTimeOffset.UtcNow);
        var store = new InMemoryAiKnowledgeStore(clock);
        AiIndexedSource Src(int version, string hash, string text) => new("acme", "FinanceNote", "FN-1", "Judul", "/app/FinanceNote/FN-1", version, hash, "admin",
            AiChunker.Chunk("Judul", text));

        Assert.True(await store.UpsertAsync(Src(3, "h3", "isi versi tiga")), "first write");
        Assert.True(!await store.UpsertAsync(Src(2, "h2", "isi versi dua")), "an older version (out-of-order event) is ignored");
        Assert.True(!await store.UpsertAsync(Src(3, "h3", "isi versi tiga")), "an unchanged hash is not rewritten");
        Assert.True(await store.UpsertAsync(Src(4, "h4", "isi versi empat")), "a newer version replaces it");

        var none = await store.SearchAsync("acme", "empat", ["Vendor"], [], 10);
        Assert.Equal(0, none.Count, "a DocType the caller cannot read is not a candidate");
        var shared = await store.SearchAsync("acme", "empat", ["Vendor"], [("FinanceNote", "FN-1")], 10);
        Assert.Equal(1, shared.Count, "a document shared with the caller is a candidate");
        Assert.Equal(0, (await store.SearchAsync("globex", "empat", ["FinanceNote"], [], 10)).Count, "tenants are separate");

        await store.RenameAsync("acme", "FinanceNote", "FN-1", "FN-2");
        Assert.Equal("FN-2", (await store.SearchAsync("acme", "empat", ["FinanceNote"], [], 10))[0].Name, "rename keeps the entry under the new name");
        await store.DeleteAsync("acme", "FinanceNote", "FN-2");
        Assert.Equal(0, await store.CountSourcesAsync("acme"), "delete removes the source");

        // A rename followed by an update must still remember the old name.
        await store.EnqueueAsync("acme", "FinanceNote", "FN-9", AiIndexActions.Rename, "FN-8");
        clock.Now += TimeSpan.FromSeconds(1);
        await store.EnqueueAsync("acme", "FinanceNote", "FN-9", AiIndexActions.Upsert);
        var q = (await store.DequeueDueAsync(10, DateTimeOffset.UtcNow)).Single();
        Assert.True(q.Action == AiIndexActions.Rename && q.OldName == "FN-8", "an update after a rename keeps the rename");
        clock.Now += TimeSpan.FromSeconds(1);
        await store.EnqueueAsync("acme", "FinanceNote", "FN-9", AiIndexActions.Upsert); // newer event arrives while q is processed
        await store.CompleteAsync(q);
        Assert.Equal(1, (await store.DequeueDueAsync(10, DateTimeOffset.UtcNow)).Count, "completing an old queue row does not drop a newer event");
    }
}
