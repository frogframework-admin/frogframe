using Framework.Assistant;
using Framework.Web.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;

/// <summary>Verification for AI Assistant plan Rev. 3, milestone M7: embeddings, hybrid RRF retrieval, model switch.</summary>
sealed partial class Tests
{
    /// <summary>Deterministic embedder: words of one concept share an axis, so "password" and "kata sandi" are close without sharing a word.</summary>
    private sealed class ConceptEmbedder(int dims) : IEmbeddingGenerator<string, Embedding<float>>
    {
        private static readonly string[][] Concepts =
        [
            ["password", "sandi", "kredensial", "login"],
            ["printer", "cetak", "kertas", "macet"],
            ["cuti", "leave", "libur"],
        ];
        public int Calls { get; private set; }

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            var result = new GeneratedEmbeddings<Embedding<float>>();
            foreach (var text in values)
            {
                var v = new float[dims];
                foreach (var word in AiChunker.Terms(text))
                {
                    var axis = Array.FindIndex(Concepts, c => c.Contains(word));
                    v[axis >= 0 ? axis : 8 + Math.Abs(word.GetHashCode() % (dims - 8))] += 1;
                }
                result.Add(new Embedding<float>(v));
            }
            return Task.FromResult(result);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class EmbeddingOnlyProvider(IEmbeddingGenerator<string, Embedding<float>>? generator) : IAiChatClientProvider
    {
        public IChatClient GetChatClient() => throw new AiUnavailableException("chat is not used here");
        public IEmbeddingGenerator<string, Embedding<float>>? GetEmbeddingGenerator() => generator;
    }

    private static IConfiguration RagConfig(string? deployment, int dims = 64, bool enabled = true) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:RagEnabled"] = enabled.ToString(), ["AI:EmbeddingDeployment"] = deployment, ["AI:EmbeddingDimensions"] = dims.ToString(),
        }).Build();

    private static AiIndexedSource Note(string name, string title, string text, int version = 1, string docType = "KnowledgeNote") =>
        new("acme", docType, name, title, $"/app/{docType}/{name}", version, AiChunker.Hash(title + text), "admin", AiChunker.Chunk(title, text));

    private static async Task FillAsync(AiEmbeddingIndexer indexer)
    {
        for (var i = 0; i < 20; i++)
            if ((await indexer.RunOnceAsync()).Outcome != AiEmbeddingIndexer.Outcome.Embedded) break;
    }

    [Test]
    public async Task Embeddings_are_filled_in_and_hybrid_search_finds_meaning_without_shared_words()
    {
        var store = new InMemoryAiKnowledgeStore();
        await store.UpsertAsync(Note("KN-1", "Pemulihan akses", "Lupa kata sandi? Hubungi helpdesk untuk reset."));
        await store.UpsertAsync(Note("KN-2", "Printer", "Kertas macet pada printer lantai dua."));
        var indexer = new AiEmbeddingIndexer(store, new EmbeddingOnlyProvider(new ConceptEmbedder(64)), RagConfig("emb-a"));
        await FillAsync(indexer);
        var (embedded, total) = await store.EmbeddingCoverageAsync("emb-a:64");
        Assert.True(total == 2 && embedded == 2, "every chunk has a vector for the active model");

        var vector = (await new ConceptEmbedder(64).GenerateAsync(["password"]))[0].Vector.ToArray();
        var lexical = await store.SearchAsync("acme", "password", ["KnowledgeNote"], [], 5);
        Assert.Equal(0, lexical.Count, "full text alone finds nothing: the words differ");
        var hybrid = await store.SearchHybridAsync("acme", "password", vector, "emb-a:64", ["KnowledgeNote"], [], 5);
        Assert.True(hybrid.Count > 0 && hybrid[0].Name == "KN-1", "the semantic leg finds the document about 'kata sandi'");

        var both = await store.SearchHybridAsync("acme", "kertas macet", (await new ConceptEmbedder(64).GenerateAsync(["kertas macet"]))[0].Vector.ToArray(),
            "emb-a:64", ["KnowledgeNote"], [], 5);
        Assert.True(both[0].Name == "KN-2" && both[0].Score > hybrid[0].Score, "a hit on both rankings scores higher than a hit on one");
    }

    [Test]
    public async Task Hybrid_search_keeps_the_access_limits_of_lexical_search()
    {
        var store = new InMemoryAiKnowledgeStore();
        await store.UpsertAsync(Note("FN-1", "Rahasia keuangan", "Kata sandi brankas dipegang bendahara.", docType: "FinanceNote"));
        await FillAsync(new AiEmbeddingIndexer(store, new EmbeddingOnlyProvider(new ConceptEmbedder(64)), RagConfig("emb-a")));
        var q = (await new ConceptEmbedder(64).GenerateAsync(["password"]))[0].Vector.ToArray();

        Assert.Equal(0, (await store.SearchHybridAsync("acme", "password", q, "emb-a:64", ["KnowledgeNote"], [], 5)).Count,
            "a DocType the caller cannot read is not a candidate on the semantic leg either");
        Assert.Equal(1, (await store.SearchHybridAsync("acme", "password", q, "emb-a:64", ["KnowledgeNote"], [("FinanceNote", "FN-1")], 5)).Count,
            "a document shared with the caller is");
        Assert.Equal(0, (await store.SearchHybridAsync("globex", "password", q, "emb-a:64", ["FinanceNote"], [], 5)).Count, "tenants are separate");
    }

    [Test]
    public async Task Changing_the_embedding_model_switches_without_a_gap_and_only_then_drops_the_old_vectors()
    {
        var store = new InMemoryAiKnowledgeStore();
        await store.UpsertAsync(Note("KN-1", "Akses", "Lupa kata sandi."));
        var provider = new EmbeddingOnlyProvider(new ConceptEmbedder(64));
        await FillAsync(new AiEmbeddingIndexer(store, provider, RagConfig("emb-a")));
        Assert.Equal(1, (await store.EmbeddingCoverageAsync("emb-a:64")).Embedded, "model A is complete");

        // A second document arrives, then the deployment is switched to model B.
        await store.UpsertAsync(Note("KN-2", "Cetak", "Kertas macet."));
        var b = new AiEmbeddingIndexer(store, provider, RagConfig("emb-b"));
        Assert.Equal(0, await store.PurgeOtherModelsAsync("emb-b:64"), "nothing is removed while model B covers no chunk");
        Assert.Equal(1, (await store.EmbeddingCoverageAsync("emb-a:64")).Embedded, "model A vectors still serve search during the switch");

        await FillAsync(b);
        Assert.Equal(2, (await store.EmbeddingCoverageAsync("emb-b:64")).Embedded, "model B now covers every chunk");
        await b.RunOnceAsync(); // idle pass removes the old model
        Assert.Equal(0, (await store.EmbeddingCoverageAsync("emb-a:64")).Embedded, "model A vectors are gone once B is complete");
    }

    [Test]
    public async Task Unchanged_chunks_keep_their_vectors_and_only_changed_ones_are_embedded_again()
    {
        var store = new InMemoryAiKnowledgeStore();
        var generator = new ConceptEmbedder(64);
        var indexer = new AiEmbeddingIndexer(store, new EmbeddingOnlyProvider(generator), RagConfig("emb-a"));
        await store.UpsertAsync(Note("KN-1", "Akses", "Lupa kata sandi.", 1));
        await FillAsync(indexer);
        var calls = generator.Calls;

        await store.UpsertAsync(Note("KN-1", "Akses", "Lupa kata sandi.", 2) with { SourceHash = "other" }); // same text, new version
        Assert.Equal(0, (await store.NextUnembeddedAsync("emb-a:64", 10)).Count, "identical content needs no new embedding");
        await store.UpsertAsync(Note("KN-1", "Akses", "Teks baru tentang cuti.", 3));
        Assert.Equal(1, (await store.NextUnembeddedAsync("emb-a:64", 10)).Count, "changed content is queued for embedding");
        await FillAsync(indexer);
        Assert.True(generator.Calls > calls, "only then is the model called again");
    }

    [Test]
    public async Task Embedding_indexer_stays_off_when_not_configured_and_refuses_vectors_of_the_wrong_size()
    {
        var store = new InMemoryAiKnowledgeStore();
        await store.UpsertAsync(Note("KN-1", "Akses", "Lupa kata sandi."));

        Assert.Equal(AiEmbeddingIndexer.Outcome.Disabled, (await new AiEmbeddingIndexer(store, new EmbeddingOnlyProvider(new ConceptEmbedder(64)), RagConfig("emb-a", enabled: false)).RunOnceAsync()).Outcome, "RagEnabled = false");
        Assert.Equal(AiEmbeddingIndexer.Outcome.Disabled, (await new AiEmbeddingIndexer(store, new EmbeddingOnlyProvider(new ConceptEmbedder(64)), RagConfig(null)).RunOnceAsync()).Outcome, "no embedding deployment");
        Assert.Equal(AiEmbeddingIndexer.Outcome.Disabled, (await new AiEmbeddingIndexer(store, new EmbeddingOnlyProvider(null), RagConfig("emb-a")).RunOnceAsync()).Outcome, "provider has no generator");

        // The deployment returns 32 numbers although 64 were requested: nothing is stored.
        var wrong = new AiEmbeddingIndexer(store, new EmbeddingOnlyProvider(new ConceptEmbedder(32)), RagConfig("emb-a", 64));
        Assert.Equal(AiEmbeddingIndexer.Outcome.Failed, (await wrong.RunOnceAsync()).Outcome, "wrong vector size is refused");
        Assert.Equal(0, (await store.EmbeddingCoverageAsync("emb-a:64")).Embedded, "and nothing was stored");
    }
}
