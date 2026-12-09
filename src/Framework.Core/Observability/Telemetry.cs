using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Framework.Observability;

/// <summary>
/// FrogFrame OpenTelemetry-compatible metrics and activity tracing sources.
/// Compatible with standard .NET OpenTelemetry collectors without external dependencies.
/// </summary>
public static class FrogFrameTelemetry
{
    public const string SourceName = "FrogFrame";
    public const string Version = "1.0.0";

    public static readonly ActivitySource ActivitySource = new(SourceName, Version);
    public static readonly Meter Meter = new(SourceName, Version);

    // Meters and Counters
    public static readonly Counter<long> DocumentOperations =
        Meter.CreateCounter<long>("frogframe.documents.operations", "operations", "Count of document lifecycle operations (insert, update, submit, cancel, delete)");

    public static readonly Counter<long> HttpRequests =
        Meter.CreateCounter<long>("frogframe.http.requests", "requests", "Count of incoming HTTP requests");

    public static readonly Counter<long> ScheduledJobRuns =
        Meter.CreateCounter<long>("frogframe.scheduled_jobs.runs", "runs", "Count of scheduled job runs executed");

    public static readonly Counter<long> OutboxEventsProcessed =
        Meter.CreateCounter<long>("frogframe.outbox.processed", "events", "Count of transactional outbox events processed");

    public static readonly Counter<long> OutboxEventsFailed =
        Meter.CreateCounter<long>("frogframe.outbox.failed", "events", "Count of transactional outbox events that failed or dead-lettered");

    public static readonly Counter<long> HttpErrors =
        Meter.CreateCounter<long>("frogframe.http.errors", "errors", "Count of unhandled HTTP server exceptions captured");

    // Automation & Integration Metrics (Phase 3)
    public static readonly Counter<long> WebhooksDispatched =
        Meter.CreateCounter<long>("frogframe.webhooks.dispatched", "deliveries", "Count of outgoing webhook deliveries attempted");

    public static readonly Counter<long> WebhooksFailed =
        Meter.CreateCounter<long>("frogframe.webhooks.failed", "failures", "Count of outgoing webhook delivery failures");

    public static readonly Counter<long> AutoRepeatRuns =
        Meter.CreateCounter<long>("frogframe.autorepeat.runs", "runs", "Count of recurring document auto-repeat executions");

    public static readonly Counter<long> ServerScriptRuns =
        Meter.CreateCounter<long>("frogframe.scripts.runs", "runs", "Count of dynamic C# server scripts executed");

    // Database and health signals used by the alert rules in deploy/observability (docs/guides/observability-alerting.md).
    // Units in braces are annotations: the Prometheus names are frogframe_db_deadlocks_total and so on.
    public static readonly Counter<long> DbDeadlocks =
        Meter.CreateCounter<long>("frogframe.db.deadlocks", "{deadlock}", "Requests that failed because PostgreSQL detected a deadlock (SQLSTATE 40P01)");

    public static readonly Counter<long> DbPoolExhausted =
        Meter.CreateCounter<long>("frogframe.db.pool_exhausted", "{event}", "Requests that failed because no database connection was free in the pool in time");

    public static readonly Counter<long> HealthCheckFailures =
        Meter.CreateCounter<long>("frogframe.health.failures", "{failure}", "Readiness probe answers that were not ready (tags: probe, dependency)");

    // AI assistant (docs/ai-assistant-mcp-rag-plan.md, Step 5.1). Tags stay low-cardinality: never user, tenant or document ids.
    public static readonly Counter<long> AiRequests =
        Meter.CreateCounter<long>("frogframe.ai.requests", "{request}", "Assistant requests (tags: feature, slot=fast|heavy, status=ok|error|cancelled|rejected)");

    public static readonly Histogram<double> AiDuration =
        Meter.CreateHistogram<double>("frogframe.ai.duration", "ms", "Assistant request duration (tags: feature, model)");

    public static readonly Counter<long> AiTokens =
        Meter.CreateCounter<long>("frogframe.ai.tokens", "{token}", "Model tokens used (tags: direction=input|output, model)");

    public static readonly Counter<long> AiToolCalls =
        Meter.CreateCounter<long>("frogframe.ai.tool_calls", "{call}", "Assistant tool calls (tags: tool, source=builtin|mcp, status=ok|error)");

    public static readonly Counter<long> AiProposals =
        Meter.CreateCounter<long>("frogframe.ai.proposals", "{proposal}", "Write proposals (tags: kind=insert|update|bulk-import|file, outcome=proposed|applied|cancelled|failed)");

    public static readonly Histogram<long> AiRagHits =
        Meter.CreateHistogram<long>("frogframe.ai.rag_hits", "{chunk}", "Knowledge passages returned per search (tags: source=guides|company)");

    public static readonly Counter<long> AiFeedback =
        Meter.CreateCounter<long>("frogframe.ai.feedback", "{rating}", "Thumbs on assistant answers (tags: rating=up|down)");
}

