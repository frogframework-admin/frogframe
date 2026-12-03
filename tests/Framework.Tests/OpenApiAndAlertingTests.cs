using System.Data.Common;
using System.Diagnostics.Metrics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Framework.Metadata;
using Framework.Observability;
using Framework.Security;
using Framework.Web;
using Framework.Web.OpenApi;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

/// <summary>Alert signals (deadlocks, pool exhaustion), alert rules vs. instruments, and the OpenAPI document.</summary>
sealed partial class Tests
{
    private sealed class FakeDbException(string sqlState) : DbException("database error")
    {
        public override string? SqlState => sqlState;
    }

    [Test]
    public Task DatabaseFaults_recognise_deadlocks_and_pool_exhaustion()
    {
        Assert.Equal(DatabaseFaultKind.Deadlock, DatabaseFaults.Classify(new FakeDbException("40P01")), "SQLSTATE 40P01");
        Assert.Equal(DatabaseFaultKind.Deadlock,
            DatabaseFaults.Classify(new InvalidOperationException("save failed", new FakeDbException("40P01"))), "deadlock as inner exception");
        Assert.Equal(DatabaseFaultKind.Deadlock,
            DatabaseFaults.Classify(new AggregateException(new TimeoutException("x"), new FakeDbException("40P01"))), "deadlock inside AggregateException");
        Assert.Equal(DatabaseFaultKind.PoolExhausted, DatabaseFaults.Classify(new InvalidOperationException(
            "The connection pool has been exhausted, either raise 'Max Pool Size' (currently 100) or 'Timeout' (currently 15 seconds)",
            new TimeoutException())), "Npgsql pool exhaustion message");
        Assert.Equal(DatabaseFaultKind.None, DatabaseFaults.Classify(new FakeDbException("23505")), "unique violation is not an alert signal");
        Assert.Equal(DatabaseFaultKind.None, DatabaseFaults.Classify(null), "no exception");

        long deadlocks = 0, exhausted = 0;
        _ = FrogFrameTelemetry.Meter; // creates the instruments (constants alone do not run the static initialiser)
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == FrogFrameTelemetry.SourceName && instrument.Name is "frogframe.db.deadlocks" or "frogframe.db.pool_exhausted")
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
        {
            if (instrument.Name == "frogframe.db.deadlocks") Interlocked.Add(ref deadlocks, value);
            else Interlocked.Add(ref exhausted, value);
        });
        listener.Start();
        DatabaseFaults.Record(new FakeDbException("40P01"));
        DatabaseFaults.Record(new Exception("The connection pool has been exhausted"));
        DatabaseFaults.Record(new Exception("something else"));
        Assert.True(Interlocked.Read(ref deadlocks) >= 1, "deadlock counted on frogframe.db.deadlocks");
        Assert.True(Interlocked.Read(ref exhausted) >= 1, "pool exhaustion counted on frogframe.db.pool_exhausted");
        return Task.CompletedTask;
    }

    /// <summary>
    /// Every frogframe_* metric used by the alert rules and the reference dashboard must exist on the FrogFrame meter,
    /// so a renamed counter cannot silently disable an alert. Prometheus names: dots → underscores, counters + _total.
    /// </summary>
    [Test]
    public Task Alert_rules_and_dashboard_only_use_existing_FrogFrame_metrics()
    {
        var root = FindRepoRoot();
        var rules = File.ReadAllText(Path.Combine(root, "deploy", "observability", "prometheus", "alerts", "frogframe.rules.yml"));
        var dashboard = File.ReadAllText(Path.Combine(root, "deploy", "observability", "grafana", "dashboards", "frogframe-overview.json"));
        JsonDocument.Parse(dashboard).Dispose();

        var published = new HashSet<string>();
        _ = FrogFrameTelemetry.Meter;
        using (var listener = new MeterListener())
        {
            listener.InstrumentPublished = (instrument, _) =>
            {
                if (instrument.Meter.Name == FrogFrameTelemetry.SourceName) published.Add(PrometheusName(instrument));
            };
            listener.Start();
        }
        Assert.True(published.Contains("frogframe_db_deadlocks_total") && published.Contains("frogframe_health_failures_total"),
            "new counters are published: " + string.Join(", ", published));

        var used = Regex.Matches(rules + dashboard, @"\bfrogframe_[a-z_]+_total\b").Select(m => m.Value).ToHashSet();
        var missing = used.Where(u => !published.Contains(u)).ToList();
        Assert.True(missing.Count == 0, "metrics used by alerts/dashboard but not published: " + string.Join(", ", missing));

        foreach (var threshold in new[] { "job:frogframe_http_error_ratio:rate5m > 0.01", "job:frogframe_http_latency_p95:5m > 0.5",
                     "frogframe_db_deadlocks_total", "frogframe_db_pool_exhausted_total", "probe_success" })
            Assert.True(rules.Contains(threshold, StringComparison.Ordinal), "alert rules cover: " + threshold);
        Assert.True(TelemetryMeters.All.Contains(TelemetryMeters.AspNetCoreHosting) && TelemetryMeters.All.Contains(TelemetryMeters.Npgsql),
            "HTTP duration and Npgsql pool meters are exported");
        return Task.CompletedTask;
    }

    /// <summary>
    /// Name the OpenTelemetry Collector's Prometheus exporter gives an instrument (add_metric_suffixes: true):
    /// dots → underscores, the unit appended unless it is an annotation ({...}) or already a word of the name,
    /// and _total for counters. frogframe.outbox.processed (unit "events") → frogframe_outbox_processed_events_total.
    /// </summary>
    private static string PrometheusName(Instrument instrument)
    {
        var tokens = instrument.Name.Replace('.', '_').Split('_', StringSplitOptions.RemoveEmptyEntries).ToList();
        var unit = instrument.Unit ?? "";
        if (unit.Length > 0 && !unit.StartsWith('{'))
        {
            var suffix = unit switch { "s" => "seconds", "ms" => "milliseconds", "By" => "bytes", "1" => "ratio", _ => unit };
            if (!tokens.Contains(suffix)) tokens.Add(suffix);
        }
        var name = string.Join("_", tokens);
        return instrument.GetType().Name.StartsWith("Counter", StringComparison.Ordinal) ? name + "_total" : name;
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "FrogFrame.sln"))) return dir.FullName;
        throw new AssertException("repository root (FrogFrame.sln) not found above " + AppContext.BaseDirectory);
    }

    /// <summary>Endpoints shaped like those in Api.cs (route constraints, query, body, anonymous) plus one outside /api.</summary>
    private static List<Endpoint> SampleEndpoints()
    {
        var app = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" }).Build();
        var api = app.MapGroup("/api");
        api.MapGet("/data/{doctype}", (HttpContext http, string doctype, string? search, int? page, string? filters) => Results.Ok());
        api.MapGet("/data/{doctype}/export.{format:regex(^(xlsx|csv)$)}", (HttpContext http, string doctype, string format) => Results.Ok());
        api.MapMethods("/data/{doctype}/{name}", ["PATCH"], (HttpContext http, string doctype, string name, Dictionary<string, JsonElement> body) => Results.Ok());
        api.MapGet("/data/{doctype}/{name}", (HttpContext http, string doctype, string name) => Results.Ok());
        api.MapPost("/auth/login", (DocApi.LoginBody body) => Results.Ok()).AllowAnonymous();
        api.MapGet("/jobs/{id:guid}", (HttpContext http, Guid id) => Results.Ok());
        api.MapPost("/admin/metadata/publish", (HttpContext http, JsonElement body, bool acknowledgeRisk, int? expectedCustomizationVersion) => Results.Ok());
        app.MapGet("/not-api", () => "x");
        return ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints).ToList();
    }

    private JsonObject BuildOpenApi(UserContext user, params string[] expand) => OpenApiDocumentBuilder.Build(new OpenApiBuildContext(
        SampleEndpoints(),
        sp.GetRequiredService<IMetadataProvider>().Current,
        sp.GetRequiredService<IPermissionService>(),
        user,
        null,
        "https://erp.example.com/",
        expand));

    private static JsonObject Op(JsonObject doc, string path, string method) =>
        doc["paths"]?[path]?[method] as JsonObject ?? throw new AssertException($"operation {method.ToUpperInvariant()} {path} missing");

    private static JsonObject Param(JsonObject op, string name) =>
        op["parameters"]!.AsArray().OfType<JsonObject>().FirstOrDefault(p => p["name"]!.GetValue<string>() == name)
        ?? throw new AssertException($"parameter {name} missing in {op["operationId"]}");

    [Test]
    public Task OpenApi_document_from_routes_handlers_and_catalog()
    {
        var doc = BuildOpenApi(U("admin"));
        Assert.Equal("3.0.3", doc["openapi"]!.GetValue<string>(), "OpenAPI version");
        Assert.Equal("https://erp.example.com", doc["servers"]![0]!["url"]!.GetValue<string>(), "server URL without trailing slash");
        Assert.True(doc["paths"]!["/not-api"] is null, "only /api endpoints are documented");

        var list = Op(doc, "/api/data/{doctype}", "get");
        var doctype = Param(list, "doctype");
        Assert.True(doctype["in"]!.GetValue<string>() == "path" && doctype["required"]!.GetValue<bool>(), "doctype is a required path parameter");
        var names = doctype["schema"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.True(names.Contains(PR) && names.Contains("Customer"), "doctype enum lists API DocTypes: " + string.Join(",", names));
        Assert.True(!names.Contains("JournalEntryItem"), "child DocTypes are not listed");
        var search = Param(list, "search");
        Assert.True(search["in"]!.GetValue<string>() == "query" && !search["required"]!.GetValue<bool>(), "string? search is an optional query parameter");
        Assert.Equal("integer", Param(list, "page")["schema"]!["type"]!.GetValue<string>(), "int? page is an integer");
        Assert.True(Param(list, "filters")["description"]!.GetValue<string>().Contains("[field, operator, value]"), "catalog describes filters");
        Assert.Equal("doc:{doctype}:list", list["x-frogframe-scope"]!.GetValue<string>(), "API key scope documented");
        Assert.True(list["responses"]!["401"] is not null && list["responses"]!["200"]!["content"]!["application/json"]!["schema"]!["$ref"]!
            .GetValue<string>().EndsWith("/ListResponse"), "list response and problem responses");

        var export = Op(doc, "/api/data/{doctype}/export.{format}", "get");
        Assert.Equal("^(xlsx|csv)$", Param(export, "format")["schema"]!["pattern"]!.GetValue<string>(), "regex constraint becomes a pattern");

        var patch = Op(doc, "/api/data/{doctype}/{name}", "patch");
        var ifMatch = Param(patch, "If-Match");
        Assert.True(ifMatch["in"]!.GetValue<string>() == "header" && ifMatch["required"]!.GetValue<bool>(), "If-Match header required for updates");
        Assert.True(patch["requestBody"]!["content"]!["application/json"]!["schema"]!["$ref"]!.GetValue<string>().EndsWith("/DocumentInput"),
            "update body is a document payload");
        Assert.True(Op(doc, "/api/data/{doctype}/{name}", "get")["responses"]!["200"]!["headers"]!["ETag"] is not null, "read documents the ETag");

        var login = Op(doc, "/api/auth/login", "post");
        Assert.True(login["security"]!.AsArray().Count == 0, "login needs no sign-in");
        var loginBody = login["requestBody"]!["content"]!["application/json"]!["schema"]!["$ref"]!.GetValue<string>().Split('/').Last();
        var loginProps = doc["components"]!["schemas"]![loginBody]!["properties"]!.AsObject();
        Assert.True(loginProps.ContainsKey("userName") && loginProps.ContainsKey("password") && loginProps.ContainsKey("twoFactorCode"),
            "body schema from the record, camelCase: " + string.Join(",", loginProps.Select(p => p.Key)));

        Assert.Equal("uuid", Param(Op(doc, "/api/jobs/{id}", "get"), "id")["schema"]!["format"]!.GetValue<string>(), "guid constraint");
        var publish = Op(doc, "/api/admin/metadata/publish", "post");
        Assert.True(Param(publish, "acknowledgeRisk")["required"]!.GetValue<bool>() && !Param(publish, "expectedCustomizationVersion")["required"]!.GetValue<bool>(),
            "bool is required, int? optional");
        Assert.True(doc["components"]!["securitySchemes"]!["bearerAuth"] is not null && doc["security"]!.AsArray().Count == 2, "bearer and API key security");

        var ids = doc["paths"]!.AsObject().SelectMany(p => p.Value!.AsObject().Select(o => o.Value!["operationId"]!.GetValue<string>())).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count(), "operationIds are unique");
        JsonDocument.Parse(doc.ToJsonString()).Dispose();
        return Task.CompletedTask;
    }

    [Test]
    public Task OpenApi_typed_DocType_paths_follow_metadata_and_permissions()
    {
        var meta = sp.GetRequiredService<IMetadataProvider>().Current.Get(PR);
        var doc = BuildOpenApi(U("admin"), PR);
        var schemas = doc["components"]!["schemas"]!;
        var read = schemas["Doc_" + PR]!["properties"]!.AsObject();
        Assert.True(read.ContainsKey("requester") && read.ContainsKey("workflow_state") && read.ContainsKey("version"), "document schema has fields and standard fields");
        Assert.True(schemas["Doc_" + PR + "Input"] is not null && schemas["Doc_" + PR + "Update"] is not null, "create and update schemas");

        var action = Op(doc, $"/api/data/{PR}/{{name}}/actions/{{action}}", "post");
        var actions = Param(action, "action")["schema"]!["enum"]!.AsArray().Select(a => a!.GetValue<string>()).ToList();
        Assert.True(meta.Workflow is not null && meta.Workflow.Def.Transitions.All(t => actions.Contains(t.Action)),
            "workflow actions are the enum: " + string.Join(", ", actions));
        Assert.True(action["description"]!.GetValue<string>().Contains("→"), "transitions listed in the description");
        Assert.Equal($"doc:{PR}:action", action["x-frogframe-scope"]!.GetValue<string>(), "typed scope");
        Assert.True(Op(doc, $"/api/data/{PR}", "post")["responses"]!["201"] is not null, "create answers 201");

        var tables = meta.Fields.Where(f => f.Def.Type == "Table" && f.Def.ChildDocType is not null).ToList();
        foreach (var table in tables)
            Assert.True(schemas["Row_" + table.Def.ChildDocType] is not null, "child table row schema " + table.Def.ChildDocType);

        // Another account sees only the DocTypes it may read.
        var perms = sp.GetRequiredService<IPermissionService>();
        var andi = U("andi");
        var andiDoc = BuildOpenApi(andi, "*");
        var listed = andiDoc["paths"]!["/api/data/{doctype}"]!["get"]!["parameters"]!.AsArray().OfType<JsonObject>()
            .First(p => p["name"]!.GetValue<string>() == "doctype")["schema"]!["enum"]?.AsArray().Select(n => n!.GetValue<string>()).ToList() ?? [];
        var snapshot = sp.GetRequiredService<IMetadataProvider>().Current;
        Assert.True(listed.All(n => perms.Can(andi, snapshot.Get(n), DocActions.Read)), "only readable DocTypes listed for andi");
        var hidden = snapshot.DocTypes.Values.FirstOrDefault(m => m.Def.Api.Enabled && !m.Def.IsChild && !perms.Can(andi, m, DocActions.Read));
        if (hidden is not null)
        {
            Assert.True(!listed.Contains(hidden.Name), $"{hidden.Name} is hidden from andi");
            Assert.True(andiDoc["paths"]![$"/api/data/{hidden.Name}"] is null, $"no typed path for {hidden.Name}");
        }
        return Task.CompletedTask;
    }

    [Test]
    public Task OpenApi_explorer_is_self_contained()
    {
        var html = ApiExplorerPage.Html(OpenApiEndpoints.DocumentPath);
        Assert.True(html.Contains("\"/openapi/v1.json\"") && !html.Contains("__SPEC_URL__"), "document URL filled in");
        Assert.True(!Regex.IsMatch(html, @"<script[^>]+src=|<link[^>]+href=""https?:"), "no external scripts or styles (CSP, offline)");
        Assert.True(!html.Contains(".innerHTML", StringComparison.Ordinal), "no innerHTML: API text is inserted as text");
        Assert.Equal(2, OpenApiEndpoints.ParseDocTypes(" Customer , UOM ,").Count, "doctypes parameter parsed");
        Assert.Equal(0, OpenApiEndpoints.ParseDocTypes(null).Count, "no doctypes");
        return Task.CompletedTask;
    }
}
