using Framework.Documents;
using Framework.Observability;
using Framework.Persistence;

namespace Framework.Jobs;

public interface IEventHandler
{
    bool CanHandle(string eventType);
    /// <summary>Must be idempotent because the same message may be retried after a failure.</summary>
    Task HandleAsync(OutboxMessage message, CancellationToken ct);
}

public sealed record OutboxRunResult(int Processed, int Failed, int DeadLettered);

/// <summary>Wakes the background outbox worker immediately when new outbox events are committed.</summary>
public sealed class OutboxWakeSignal
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Wake()
    {
        if (_signal.CurrentCount == 0)
        {
            try { _signal.Release(); }
            catch (SemaphoreFullException) { }
        }
    }

    public async Task WaitAsync(TimeSpan timeout, CancellationToken ct)
    {
        try { await _signal.WaitAsync(timeout, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    }
}

/// <summary>
/// Processes the outbox after commit, retrying with exponential backoff and dead-lettering after MaxAttempts.
/// It runs as a hosted service in the web application and can be replaced by a separate worker or broker.
/// </summary>
public sealed class OutboxProcessor(IOutboxStore outbox, IEnumerable<IEventHandler> handlers, TimeProvider clock)
{
    /// <summary>Deletes processed messages older than <paramref name="retention"/>, in batches.</summary>
    public async Task<int> PruneAsync(TimeSpan retention, CancellationToken ct = default)
    {
        var cutoff = clock.GetUtcNow() - retention;
        var total = 0;
        int n;
        do { n = await outbox.PruneAsync(cutoff, 5_000, ct); total += n; } while (n == 5_000 && !ct.IsCancellationRequested);
        return total;
    }

    public const int MaxAttempts = 5;

    public async Task<OutboxRunResult> ProcessDueAsync(CancellationToken ct = default)
    {
        int ok = 0, failed = 0, dead = 0;
        foreach (var msg in await outbox.FetchDueAsync(clock.GetUtcNow(), 50, ct))
        {
            using var activity = FrogFrameTelemetry.ActivitySource.StartActivity("frogframe.outbox.process");
            activity?.SetTag("frogframe.event_type", msg.Type);
            activity?.SetTag("frogframe.event_id", msg.Id);
            activity?.SetTag("frogframe.tenant", msg.TenantId);

            try
            {
                foreach (var h in handlers.Where(h => h.CanHandle(msg.Type)))
                    await h.HandleAsync(msg, ct);
                msg.ProcessedAt = clock.GetUtcNow();
                ok++;
                FrogFrameTelemetry.OutboxEventsProcessed.Add(1, new KeyValuePair<string, object?>("type", msg.Type));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                msg.Attempts++;
                msg.LastError = ex.Message;
                FrogFrameTelemetry.OutboxEventsFailed.Add(1, new KeyValuePair<string, object?>("type", msg.Type));
                if (msg.Attempts >= MaxAttempts) { msg.DeadLettered = true; dead++; }
                else { msg.NextAttemptAt = clock.GetUtcNow().AddSeconds(Math.Pow(2, msg.Attempts)); failed++; }
            }
            await outbox.UpdateAsync(msg, ct);
        }
        return new OutboxRunResult(ok, failed, dead);
    }
}

