using System.Collections.Concurrent;
using Framework.Documents;
using Framework.Persistence;
using Microsoft.Extensions.Logging;

namespace Apps.Erp.Ess;

/// <summary>
/// Sends every new inbox notification to the recipient's phones as well. The inbox store reports a notification once,
/// right after it is stored; the push itself runs in the background, in batches, so saving a document never waits for
/// Firebase or Apple. Best effort: pushes that are still queued when the server stops are lost, the inbox message is not.
/// Changes of followed documents are not pushed (<see cref="ShouldPush"/>); they stay in the inbox.
/// </summary>
public sealed class EssPushQueue(EssPushDispatcher dispatcher, ILogger<EssPushQueue> log) : INotificationListener
{
    /// <summary>Above this many waiting pushes new ones are dropped (and logged): the inbox still has them.</summary>
    public const int MaxQueued = 50_000;
    public const int BatchSize = 500;

    private readonly ConcurrentQueue<Notification> _queue = new();
    private readonly object _gate = new();
    private Task _pump = Task.CompletedTask;
    private bool _running;

    public static bool ShouldPush(Notification n) => NotificationCategories.Of(n) != NotificationCategories.Following;

    public void Added(Notification notification)
    {
        if (!ShouldPush(notification)) return;
        if (_queue.Count >= MaxQueued)
        {
            log.LogWarning("ESS push queue is full; '{Subject}' is only in the inbox", notification.Subject);
            return;
        }
        _queue.Enqueue(notification);
        lock (_gate)
        {
            if (_running) return;
            _running = true;
            // A new flow without the caller's transaction or request context.
            using (ExecutionContext.SuppressFlow()) _pump = Task.Run(PumpAsync);
        }
    }

    private async Task PumpAsync()
    {
        var batch = new List<Notification>(BatchSize);
        while (true)
        {
            batch.Clear();
            while (batch.Count < BatchSize && _queue.TryDequeue(out var n)) batch.Add(n);
            if (batch.Count == 0)
            {
                lock (_gate)
                {
                    if (!_queue.IsEmpty) continue; // added between the last read and the lock
                    _running = false;
                    return;
                }
            }
            try { await dispatcher.DispatchAsync(batch); }
            catch (Exception ex) { log.LogWarning(ex, "ESS push batch of {Count} failed", batch.Count); }
        }
    }

    /// <summary>Waits until everything queued so far has been handed to the push services (tests, shutdown).</summary>
    public async Task DrainAsync()
    {
        while (true)
        {
            Task pump;
            lock (_gate)
            {
                if (!_running) return;
                pump = _pump;
            }
            await pump;
        }
    }
}
