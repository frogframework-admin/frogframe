using Framework.Assistant;
using Framework.Persistence;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Framework.Web.AI;

/// <summary>
/// Fills in embeddings for chunks that have none for the active model (<c>AI:EmbeddingDeployment</c> + dimensions). Changing the
/// deployment is a zero-downtime switch: the new model's vectors are added in the background while search keeps using whatever
/// vectors of the new model exist plus full-text search; the old model's vectors are removed only when every chunk is covered.
/// </summary>
public sealed class AiEmbeddingIndexer(IAiKnowledgeStore store, IAiChatClientProvider clients, IConfiguration? configuration,
    ILogger<AiEmbeddingIndexer>? log = null)
{
    public const int BatchSize = 32;
    private const int MaxTextChars = 6000;

    public enum Outcome { Idle, Embedded, Disabled, Failed }

    public async Task<(Outcome Outcome, int Count)> RunOnceAsync(CancellationToken ct = default)
    {
        var o = AiOptions.From(configuration);
        if (!AiEmbeddingModel.Configured(o) || !store.SupportsVectors) return (Outcome.Disabled, 0);
        var generator = clients.GetEmbeddingGenerator();
        if (generator is null) return (Outcome.Disabled, 0);

        var model = AiEmbeddingModel.Id(o);
        var batch = await store.NextUnembeddedAsync(model, BatchSize, ct);
        if (batch.Count == 0)
        {
            var removed = await store.PurgeOtherModelsAsync(model, ct);
            if (removed > 0) log?.LogInformation("AI embeddings: {Count} vectors of older models removed; {Model} covers every chunk.", removed, model);
            return (Outcome.Idle, 0);
        }

        var texts = batch.Select(b => b.Text.Length > MaxTextChars ? b.Text[..MaxTextChars] : b.Text).ToList();
        var result = await generator.GenerateAsync(texts, new EmbeddingGenerationOptions { Dimensions = o.EmbeddingDimensions }, ct);
        if (result.Count != batch.Count)
        {
            log?.LogError("AI embeddings: asked for {Wanted} vectors, got {Got}.", batch.Count, result.Count);
            return (Outcome.Failed, 0);
        }

        var vectors = new List<AiEmbeddingVector>();
        for (var i = 0; i < batch.Count; i++)
        {
            var v = result[i].Vector.ToArray();
            // A wrong size would poison the index (the column is fixed-size): refuse the whole batch and say why.
            if (v.Length != o.EmbeddingDimensions)
            {
                log?.LogError("AI embeddings: deployment {Deployment} returned {Got} numbers, AI:EmbeddingDimensions is {Want}.",
                    o.EmbeddingDeployment, v.Length, o.EmbeddingDimensions);
                return (Outcome.Failed, 0);
            }
            vectors.Add(new AiEmbeddingVector(batch[i].ChunkId, batch[i].TenantId, v));
        }
        await store.SaveEmbeddingsAsync(model, vectors, ct);
        return (Outcome.Embedded, vectors.Count);
    }
}

public sealed class AiEmbeddingWorker(AiEmbeddingIndexer indexer, ILogger<AiEmbeddingWorker> log, StartupReadiness? startup = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (startup is not null && !await startup.WaitForDatabaseReadyAsync(stoppingToken)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan wait;
            try
            {
                var (outcome, _) = await indexer.RunOnceAsync(stoppingToken);
                wait = outcome switch
                {
                    AiEmbeddingIndexer.Outcome.Embedded => TimeSpan.FromMilliseconds(200),
                    AiEmbeddingIndexer.Outcome.Idle => TimeSpan.FromSeconds(30),
                    AiEmbeddingIndexer.Outcome.Failed => TimeSpan.FromMinutes(5),
                    _ => TimeSpan.FromMinutes(1), // semantic search is off or not installed: look again later, so enabling it needs no restart
                };
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                log.LogWarning(ex, "AI embedding worker iteration failed");
                wait = TimeSpan.FromMinutes(2);
            }
            try { await Task.Delay(wait, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
