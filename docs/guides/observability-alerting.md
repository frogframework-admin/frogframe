# Observability: Alerting & Reference Dashboard

FrogFrame exports traces and metrics over OTLP ([Observability & Telemetry](../observability.md)). This guide covers
what to do with them in production: a ready-to-run stack with **alert rules** for the thresholds of the production
readiness plan and a **Grafana dashboard**.

| Signal | Alert | Threshold |
|---|---|---|
| HTTP 5xx error rate | `FrogFrameHighErrorRate` / `…Critical` | > 1% (warning), > 5% (critical) for 5 min |
| p95 latency | `FrogFrameHighLatencyP95` / `…Critical` | > 500 ms (warning), > 1.5 s (critical) for 10 min |
| Deadlocks | `FrogFrameDatabaseDeadlocks`, `FrogFramePostgresDeadlocks` | any in 10 min |
| Connection pool exhaustion | `FrogFrameDbPoolExhausted` (critical), `FrogFrameDbPoolSaturated`, `FrogFrameDbPoolWaiting` | any timeout; > 90% used for 5 min; requests queuing for 2 min |
| Failing health probes | `FrogFrameLivenessProbeFailing`, `FrogFrameReadinessProbeFailing` (critical), `FrogFrameReadinessFailing` | `/health/live` down 2 min, `/health/ready` down 3 min, > 3 failed readiness answers in 5 min |
| Monitoring itself | `FrogFrameTelemetryMissing`, `FrogFrameCollectorDown`, `FrogFramePostgresDown` | no HTTP metrics for 10 min, collector or exporter down |

The error and latency alerts ignore quiet periods (fewer than 3 requests per minute), Blazor circuits (`/_blazor`) and
SignalR hubs (`/hubs/...`), which report one long "request" per connection. Health endpoints are left out of the error
rate; the probe alerts cover them.

---

## 1. Run the stack

Everything lives in `deploy/observability/`:

| File | What it is |
|---|---|
| `docker-compose.observability.yml` | Overlay for the application compose file: collector, Prometheus, Alertmanager, blackbox exporter, PostgreSQL exporter, Grafana. Also points the app at the collector. |
| `otel-collector/config.yaml` | OTLP in (gRPC 4317, HTTP 4318), Prometheus format out (8889). Traces go to the debug exporter until you point them at Jaeger or Tempo. |
| `prometheus/prometheus.yml` | Scrapes the collector, probes `/health/live` and `/health/ready`, scrapes the PostgreSQL exporter. |
| `prometheus/alerts/frogframe.rules.yml` | The alert rules (and recording rules `job:frogframe_http_*`). |
| `prometheus/alerts/frogframe.rules.test.yml` | `promtool` unit tests for the rules (run in CI). |
| `alertmanager/alertmanager.yml` | Routing example. **Replace the receiver** with your e-mail, Teams/Slack webhook or pager. |
| `grafana/` | Data source and the *FrogFrame Overview* dashboard, provisioned on start. |

```bash
# .env: FROGFRAME_GRAFANA_ADMIN_PASSWORD=<long password>   (FROGFRAME_RO_PASSWORD is reused by the PostgreSQL exporter)
docker compose -f docker-compose.yml -f deploy/observability/docker-compose.observability.yml up -d
```

| UI | URL (published on 127.0.0.1 only) |
|---|---|
| Grafana | `http://localhost:3000` (`FROGFRAME_GRAFANA_PORT`), user `admin` |
| Prometheus (Alerts tab) | `http://localhost:9090` (`FROGFRAME_PROMETHEUS_PORT`) |
| Alertmanager | `http://localhost:9093` (`FROGFRAME_ALERTMANAGER_PORT`) |

Put them behind your reverse proxy with authentication or a VPN; do not publish them as they are.

The overlay sets on the app:

```text
OpenTelemetry__OtlpEndpoint=http://otel-collector:4317
OpenTelemetry__ServiceName=frogframe          # becomes the Prometheus "job" label
OTEL_METRIC_EXPORT_INTERVAL=15000             # 15 s instead of the SDK default of 60 s
```

Add your public URL (through the reverse proxy) as a third target of the `frogframe-health` job in
`prometheus/prometheus.yml` to also catch TLS, DNS and proxy problems.

### Other backends

The application only speaks OTLP. To use Azure Monitor, Grafana Cloud, Datadog or an existing Prometheus, point
`OpenTelemetry:OtlpEndpoint` at that backend's collector and copy the rules: they are plain PromQL and work in any
Prometheus-compatible system (Mimir, Thanos, Grafana Cloud, Azure Managed Prometheus), provided the metric names below
are kept (`add_metric_suffixes: true` in the collector's Prometheus exporter).

---

## 2. Metrics the rules use

`AddFrogFrameOpenTelemetry` exports these meters (`TelemetryMeters.All`):

| Meter | Instrument → Prometheus name | Used for |
|---|---|---|
| `Microsoft.AspNetCore.Hosting` | `http.server.request.duration` → `http_server_request_duration_seconds_{bucket,count,sum}` (labels `http_route`, `http_response_status_code`, `http_request_method`) | error rate, latency |
| `Microsoft.AspNetCore.Server.Kestrel` | `kestrel.active_connections`, `kestrel.queued_connections` | dashboard |
| `Npgsql` (10.x) | `db.client.connection.count` → `db_client_connection_count` (`db_client_connection_state` = idle/used, `db_client_connection_pool_name`) | pool saturation |
| | `db.client.connection.max` → `db_client_connection_max` | pool saturation |
| | `db.client.connection.npgsql.pending_requests` → `db_client_connection_npgsql_pending_requests` | requests waiting for a connection |
| | `db.client.connection.npgsql.timeouts` → `db_client_connection_npgsql_timeouts_total` | pool exhaustion |
| | `db.client.operation.duration` → `db_client_operation_duration_seconds_*` | dashboard |
| `FrogFrame` | `frogframe.db.deadlocks` → `frogframe_db_deadlocks_total` | requests that failed with SQLSTATE 40P01 |
| | `frogframe.db.pool_exhausted` → `frogframe_db_pool_exhausted_total` | requests that failed with "connection pool has been exhausted" |
| | `frogframe.health.failures` → `frogframe_health_failures_total` (labels `probe`, `dependency` = database / object_storage) | readiness failures seen by the app |
| | `frogframe.http.errors` → `frogframe_http_errors_total` | dashboard (unhandled exceptions) |
| | `frogframe.ai.requests` → `frogframe_ai_requests_total` (`feature`, `slot`, `status` = ok / error / cancelled) | assistant error rate |
| | `frogframe.ai.duration` → `frogframe_ai_duration_milliseconds_*` (`feature`, `model`) | assistant p95 latency |
| | `frogframe.ai.tokens` → `frogframe_ai_tokens_total` (`direction`, `model`) | token burn |
| | `frogframe.ai.tool_calls` → `frogframe_ai_tool_calls_total` (`tool`, `source`, `status`) | dashboard |
| | `frogframe.ai.proposals` → `frogframe_ai_proposals_total` (`kind`, `outcome` = proposed / applied / cancelled / failed) | proposal conversion |
| | `frogframe.ai.rag_hits` → `frogframe_ai_rag_hits_*` (`source` = guides / company) | passages per search |
| | `frogframe.ai.feedback` → `frogframe_ai_feedback_total` (`rating` = up / down) | thumbs-up ratio |

Deadlocks and pool exhaustion are recognised by `DatabaseFaults` on every request that fails with an unhandled
exception (API and pages), without a reference to the database driver. The PostgreSQL exporter adds the server's
view: `pg_stat_database_deadlocks` (also deadlocks in background jobs and other clients), `pg_up`,
`pg_stat_activity_count`.

The test `Alert_rules_and_dashboard_only_use_existing_FrogFrame_metrics` fails when a FrogFrame counter used by the
rules or the dashboard is renamed. Units that are not annotations become part of the name
(`frogframe.outbox.processed`, unit `events` → `frogframe_outbox_processed_events_total`).

---

## 3. Dashboard

*FrogFrame Overview* (`grafana/dashboards/frogframe-overview.json`, uid `frogframe-overview`) has five rows:

- **Overview**: requests/s, 5xx rate, p95 latency, readiness, busiest database pool, firing alerts. Colours follow
  the alert thresholds.
- **HTTP**: requests by status class, error rate with the 1% line, p50/p95/p99 latency with the 500 ms line, the ten
  slowest routes (p95, 15 min), 5xx by route, unhandled exceptions.
- **Database**: pool connections by state and maximum, requests waiting for a connection, deadlocks and pool
  exhaustion (app and PostgreSQL), database operation latency, PostgreSQL backends.
- **AI Assistant**: requests per minute by status, p95 answer time, token burn by model, top tools, share of proposals applied, thumbs-up share, tool errors.
- **Health & application**: probe results, readiness failures by dependency, Kestrel connections, document
  operations, outbox, scheduled job runs.

The *Service* variable filters by `job` (OpenTelemetry service name) when several instances or environments report to
the same Prometheus. The dashboard is provisioned read-only; save a copy to change it.

---

## 4. Runbook

### High error rate
1. *5xx by route* shows where. `/admin/error-logs` (`sys_error_logs`) has the exception and stack trace per request.
2. Right after a release: compare with the previous image; roll back with `deploy/scripts/deploy.sh rollback`
   ([Release pipeline](release.md)).
3. 503s with *SeaweedFS unavailable* or *Query feature unavailable* point to the object store or the read-only
   reporting connection.

### High latency
1. *Slowest routes* names the endpoint. Report, query and print endpoints are heavy by nature: check the filters used.
2. *Database operation latency* rising at the same time → slow queries: `pg_stat_statements`, missing indexes
   ([Performance](performance.md)).
3. Pool usage near the maximum at the same time → see *Connection pool*.

### Deadlocks
PostgreSQL resolves a deadlock by aborting one transaction; the request answers 500 and can simply be retried. A few
are harmless; a steady rate means two code paths lock the same rows in a different order. The PostgreSQL log
(`log_lock_waits = on`) shows both statements. Typical causes are hooks that update a parent document while another
request updates its children.

### Connection pool
`FrogFrameDbPoolExhausted` means requests waited the whole connection timeout and failed. Options, in order:
find what holds connections (long reports, `idle in transaction` sessions in `pg_stat_activity`); raise
`Maximum Pool Size` in the connection string (default set by `WithPoolDefaults`) together with PostgreSQL
`max_connections` (all app instances together must stay below it); add an app instance.

### Health probes
- `/health/live` failing: the process is down or hung. `docker compose ps`, `docker compose logs app`. Restarts are
  automatic (`restart: unless-stopped`).
- `/health/ready` failing: the database is unreachable, migrations are pending (the app waits for the `migrate`
  service), or it is still starting. The JSON answer of `/health/ready` names the failing dependency.
- `FrogFrameReadinessFailing` with `dependency="object_storage"`: the app is up but uploads and attachments fail;
  check SeaweedFS / S3.

### AI assistant
`FrogFrameAiHighErrorRate` (more than 10% of assistant requests failed over 10 minutes, at least 5 requests) or `FrogFrameAiHighLatency`
(p95 above 15 s). Check the model endpoint and deployment name (`AI:Endpoint`, `AI:Deployment`), the provider's rate limits and quota,
and the application logs ("AI assistant request failed"). A rise in `status="error"` right after a deployment change usually means a wrong
deployment name or key. Tool errors show on the dashboard (*Tool errors*). Metric tags never carry user, tenant or document ids.

### No metrics
`FrogFrameTelemetryMissing` or `FrogFrameCollectorDown`: the app no longer exports or the collector is down. Check
`OpenTelemetry__OtlpEndpoint` on the app, `docker compose logs otel-collector`, and `http://otel-collector:8889/metrics`
from inside the network. While this alert fires, the other application alerts cannot fire.

---

## 5. Testing the rules

```bash
cd deploy/observability/prometheus/alerts
docker run --rm -v "$PWD":/rules -w /rules --entrypoint promtool prom/prometheus:v2.55.1 check rules frogframe.rules.yml
docker run --rm -v "$PWD":/rules -w /rules --entrypoint promtool prom/prometheus:v2.55.1 test rules frogframe.rules.test.yml
```

CI runs both (job *Alert rules & dashboard* in `.github/workflows/ci.yml`). Add a test case to
`frogframe.rules.test.yml` when changing a threshold.
