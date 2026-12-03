namespace Framework.Observability;

/// <summary>
/// Meters exported over OTLP by <c>AddFrogFrameOpenTelemetry</c>. The alert rules and the reference dashboard in
/// deploy/observability are written against the Prometheus names of these instruments
/// (docs/guides/observability-alerting.md lists them).
/// </summary>
public static class TelemetryMeters
{
    /// <summary>OpenTelemetry service.name when neither OpenTelemetry:ServiceName nor OTEL_SERVICE_NAME is set.</summary>
    public const string DefaultServiceName = "frogframe";

    /// <summary>http.server.request.duration (seconds, with http.response.status_code and http.route) and http.server.active_requests.</summary>
    public const string AspNetCoreHosting = "Microsoft.AspNetCore.Hosting";

    /// <summary>kestrel.active_connections, kestrel.queued_connections, kestrel.rejected_connections.</summary>
    public const string Kestrel = "Microsoft.AspNetCore.Server.Kestrel";

    /// <summary>
    /// Npgsql 10: db.client.connection.count (state = idle | used), db.client.connection.max,
    /// db.client.connection.npgsql.pending_requests, db.client.connection.npgsql.timeouts, db.client.operation.duration.
    /// Also the name of Npgsql's ActivitySource (database spans).
    /// </summary>
    public const string Npgsql = "Npgsql";

    public static readonly string[] All = [FrogFrameTelemetry.SourceName, AspNetCoreHosting, Kestrel, Npgsql];
}
