using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Framework.Metadata;
using Framework.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;

namespace Framework.Web.OpenApi;

/// <summary>Input of <see cref="OpenApiDocumentBuilder.Build"/>.</summary>
/// <param name="Endpoints">All endpoints of the application (only those under /api are documented).</param>
/// <param name="Metadata">Current metadata snapshot (DocType names, fields, workflows).</param>
/// <param name="Permissions">Permission service: DocTypes and fields are limited to what <paramref name="User"/> may read.</param>
/// <param name="User">The caller. The document describes what this caller may use.</param>
/// <param name="Services">Tells DI-injected handler parameters apart from query parameters. Optional.</param>
/// <param name="ServerUrl">Absolute base URL for the "servers" entry. Optional.</param>
/// <param name="ExpandDocTypes">DocTypes to document with their own typed paths and schemas; "*" = every API DocType the caller may read.</param>
public sealed record OpenApiBuildContext(
    IEnumerable<Endpoint> Endpoints,
    MetadataSnapshot Metadata,
    IPermissionService Permissions,
    UserContext User,
    IServiceProviderIsService? Services = null,
    string? ServerUrl = null,
    IReadOnlyCollection<string>? ExpandDocTypes = null);

/// <summary>
/// Builds an OpenAPI 3.0.3 document for the REST API without extra packages: paths and parameters come from the
/// routing endpoints and the handlers' signatures, wording from <see cref="OpenApiCatalog"/>, and DocType names,
/// fields and workflow actions from the metadata, limited to what the caller may read.
/// </summary>
public static class OpenApiDocumentBuilder
{
    public const string OpenApiVersion = "3.0.3";
    public const string ApiVersion = "v1";

    private static readonly string[] MethodOrder = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];

    public static JsonObject Build(OpenApiBuildContext ctx)
    {
        var schemas = BaseSchemas();
        var schemaTypes = new Dictionary<string, Type>(StringComparer.Ordinal);
        var paths = new JsonObject();
        var operationIds = new HashSet<string>(StringComparer.Ordinal);
        var apiDocTypes = ApiDocTypes(ctx).Select(m => m.Name).ToList();

        var endpoints = ctx.Endpoints.OfType<RouteEndpoint>()
            .Select(e => (Endpoint: e, Path: ToOpenApiPath(e.RoutePattern)))
            .Where(x => x.Path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            .Where(x => x.Endpoint.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>() is not { ExcludeFromDescription: true })
            .OrderBy(x => x.Path, StringComparer.Ordinal)
            .ToList();

        foreach (var (endpoint, path) in endpoints)
        {
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
            if (methods is null || methods.Count == 0) continue;
            var item = paths[path] as JsonObject ?? new JsonObject();
            foreach (var method in methods.OrderBy(m => Array.IndexOf(MethodOrder, m.ToUpperInvariant())))
            {
                var key = method.ToLowerInvariant();
                if (item.ContainsKey(key)) continue;
                item[key] = Operation(ctx, endpoint, path, method.ToUpperInvariant(), apiDocTypes, schemas, schemaTypes, operationIds);
            }
            if (item.Count > 0 && item.Parent is null) paths[path] = item;
        }

        var tags = new List<string>();
        foreach (var meta in ExpandedDocTypes(ctx))
            tags.Add(AddDocTypePaths(ctx, meta, paths, schemas, operationIds));

        var doc = new JsonObject
        {
            ["openapi"] = OpenApiVersion,
            ["info"] = new JsonObject
            {
                ["title"] = "FrogFrame REST API",
                ["version"] = ApiVersion,
                ["description"] =
                    "REST API of this FrogFrame instance, generated from its routes and metadata for the signed-in account " +
                    "(DocTypes and fields it may read). Errors are RFC 7807 `application/problem+json`. " +
                    "Requests that change data must use `Authorization: Bearer <token>` (POST /api/auth/login) or an API key " +
                    "(`Authorization: ApiKey <key>`); browser cookies are only accepted for reads. " +
                    "Add `?doctypes=Customer,UOM` (or `*`) to the document URL for typed paths and schemas per DocType.",
            },
        };
        if (!string.IsNullOrWhiteSpace(ctx.ServerUrl))
            doc["servers"] = new JsonArray(new JsonObject { ["url"] = ctx.ServerUrl!.TrimEnd('/') });
        doc["security"] = DefaultSecurity(apiKeys: true);
        doc["tags"] = Tags(paths, tags);
        doc["paths"] = paths;
        doc["components"] = new JsonObject
        {
            ["schemas"] = schemas,
            ["responses"] = ProblemResponses(),
            ["securitySchemes"] = new JsonObject
            {
                ["bearerAuth"] = new JsonObject
                {
                    ["type"] = "http", ["scheme"] = "bearer",
                    ["description"] = "Access token from POST /api/auth/login (valid 1 hour; renew with POST /api/auth/refresh).",
                },
                ["apiKeyAuth"] = new JsonObject
                {
                    ["type"] = "apiKey", ["in"] = "header", ["name"] = "Authorization",
                    ["description"] = "Integration API key, sent as `Authorization: ApiKey <key>`. Only covers the scopes granted to the key (x-frogframe-scope).",
                },
            },
        };
        return doc;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Operations from endpoints
    // ---------------------------------------------------------------------------------------------------------------

    private static JsonObject Operation(OpenApiBuildContext ctx, RouteEndpoint endpoint, string path, string method,
        IReadOnlyList<string> apiDocTypes, JsonObject schemas, Dictionary<string, Type> schemaTypes, HashSet<string> operationIds)
    {
        var doc = OpenApiCatalog.Find(method, path);
        var anonymous = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
        var essPath = path.StartsWith("/api/ess/", StringComparison.OrdinalIgnoreCase);
        var tags = endpoint.Metadata.GetMetadata<ITagsMetadata>()?.Tags is { Count: > 0 } explicitTags
            ? explicitTags.ToList() : new List<string> { OpenApiCatalog.TagFor(path) };

        var op = new JsonObject
        {
            ["tags"] = new JsonArray(tags.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()),
            ["summary"] = endpoint.Metadata.GetMetadata<IEndpointSummaryMetadata>()?.Summary ?? doc?.Summary ?? DefaultSummary(method, path),
            ["operationId"] = UniqueId(endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName ?? OperationId(method, path), operationIds),
        };

        var description = endpoint.Metadata.GetMetadata<IEndpointDescriptionMetadata>()?.Description ?? doc?.Description;
        if (doc?.Scope is { } scope)
        {
            description = (description is null ? "" : description + "\n\n") + $"API key scope: `{scope}`.";
            op["x-frogframe-scope"] = scope;
        }
        if (description is not null) op["description"] = description;

        // Parameters: route, then query / header from the handler signature, then the If-Match header.
        var parameters = new JsonArray();
        var routeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in endpoint.RoutePattern.Parameters)
        {
            routeNames.Add(part.Name);
            var schema = RouteParameterSchema(part);
            if (part.Name == "doctype" && apiDocTypes.Count > 0 && IsGenericDataPath(path))
                schema["enum"] = new JsonArray(apiDocTypes.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
            parameters.Add(new JsonObject
            {
                ["name"] = part.Name, ["in"] = "path", ["required"] = true,
                ["description"] = ParameterDescription(part.Name, doc),
                ["schema"] = schema,
            });
        }

        JsonObject? requestBody = null;
        var handler = endpoint.Metadata.GetMetadata<MethodInfo>();
        if (handler is not null)
        {
            foreach (var p in handler.GetParameters())
            {
                if (p.Name is null || routeNames.Contains(p.Name) || IsInfrastructure(p.ParameterType)) continue;
                var attributes = p.GetCustomAttributes(true);
                if (attributes.OfType<IFromServiceMetadata>().Any()) continue;
                if (!attributes.OfType<IFromBodyMetadata>().Any() && !attributes.OfType<IFromQueryMetadata>().Any() &&
                    !attributes.OfType<IFromHeaderMetadata>().Any() && ctx.Services?.IsService(p.ParameterType) == true) continue;

                var required = !IsNullable(p);
                if (attributes.OfType<IFromHeaderMetadata>().FirstOrDefault() is { } header)
                {
                    parameters.Add(new JsonObject
                    {
                        ["name"] = header.Name ?? p.Name, ["in"] = "header", ["required"] = required,
                        ["schema"] = SchemaFor(p.ParameterType, schemas, schemaTypes),
                    });
                }
                else if (attributes.OfType<IFromBodyMetadata>().Any() || !IsSimple(p.ParameterType))
                {
                    if (method is "GET" or "HEAD" or "DELETE") continue;
                    requestBody = JsonBody(SchemaFor(p.ParameterType, schemas, schemaTypes), required);
                }
                else
                {
                    var name = attributes.OfType<IFromQueryMetadata>().FirstOrDefault()?.Name ?? p.Name;
                    var q = new JsonObject
                    {
                        ["name"] = name, ["in"] = "query", ["required"] = required,
                        ["schema"] = SchemaFor(p.ParameterType, schemas, schemaTypes),
                    };
                    if (doc?.Parameters?.GetValueOrDefault(name) is { } text) q["description"] = text;
                    parameters.Add(q);
                }
            }
        }

        if (doc?.IfMatch == true)
            parameters.Add(new JsonObject
            {
                ["name"] = "If-Match", ["in"] = "header", ["required"] = true,
                ["description"] = "Current document version (the ETag of the last read), e.g. \"3\". A stale version answers 409.",
                ["schema"] = new JsonObject { ["type"] = "string" },
            });

        if (parameters.Count > 0) op["parameters"] = parameters;

        requestBody = doc?.Body switch
        {
            OpenApiBody.Document => JsonBody(Ref("DocumentInput"), required: true),
            OpenApiBody.JsonObject => JsonBody(new JsonObject { ["type"] = "object", ["additionalProperties"] = true }, required: false),
            OpenApiBody.FileUpload => FileUploadBody(),
            _ => requestBody,
        };
        if (requestBody is not null) op["requestBody"] = requestBody;

        op["responses"] = Responses(doc, method, anonymous);
        if (anonymous) op["security"] = new JsonArray();
        else if (essPath) op["security"] = DefaultSecurity(apiKeys: false);
        return op;
    }

    private static JsonObject Responses(OpenApiOperationDoc? doc, string method, bool anonymous)
    {
        var status = doc?.Success ?? "200";
        var success = new JsonObject { ["description"] = SuccessDescription(status) };
        switch (doc?.Result ?? OpenApiResult.Json)
        {
            case OpenApiResult.Empty:
                break;
            case OpenApiResult.File:
                success["content"] = new JsonObject
                {
                    ["application/octet-stream"] = new JsonObject { ["schema"] = new JsonObject { ["type"] = "string", ["format"] = "binary" } },
                };
                break;
            case OpenApiResult.Pdf:
                success["content"] = new JsonObject
                {
                    ["application/pdf"] = new JsonObject { ["schema"] = new JsonObject { ["type"] = "string", ["format"] = "binary" } },
                };
                break;
            default:
                success["content"] = new JsonObject
                {
                    ["application/json"] = new JsonObject
                    {
                        ["schema"] = doc?.SuccessSchema is { } schema ? Ref(schema) : new JsonObject(),
                    },
                };
                break;
        }
        if (doc?.ETag == true)
            success["headers"] = new JsonObject
            {
                ["ETag"] = new JsonObject
                {
                    ["description"] = "Document version, quoted. Send it as If-Match on the next change.",
                    ["schema"] = new JsonObject { ["type"] = "string" },
                },
            };

        var responses = new JsonObject { [status] = success };
        var codes = anonymous ? new[] { "400", "429", "500" } : new[] { "400", "401", "403", "404", "409", "422", "429", "500" };
        foreach (var code in codes)
            responses[code] = new JsonObject { ["$ref"] = "#/components/responses/Problem" + code };
        return responses;
    }

    private static string SuccessDescription(string status) => status switch
    {
        "201" => "Created",
        "202" => "Accepted: running in the background",
        "204" => "No content",
        _ => "OK",
    };

    private static JsonObject JsonBody(JsonNode schema, bool required) => new()
    {
        ["required"] = required,
        ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = schema } },
    };

    private static JsonObject FileUploadBody() => new()
    {
        ["required"] = true,
        ["content"] = new JsonObject
        {
            ["multipart/form-data"] = new JsonObject
            {
                ["schema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject { ["file"] = new JsonObject { ["type"] = "string", ["format"] = "binary" } },
                    ["required"] = new JsonArray("file"),
                },
            },
            ["application/octet-stream"] = new JsonObject { ["schema"] = new JsonObject { ["type"] = "string", ["format"] = "binary" } },
        },
    };

    private static string ParameterDescription(string name, OpenApiOperationDoc? doc) =>
        doc?.Parameters?.GetValueOrDefault(name) ?? name switch
        {
            "doctype" => "DocType name, e.g. Customer.",
            "name" => "Document name (its ID), e.g. CUST-0001.",
            "action" => "Workflow action (transition) or submit / cancel / amend.",
            "format" => "File format.",
            "slug" => "Query API slug.",
            "id" => "Identifier.",
            "version" => "Metadata version number.",
            _ => name,
        };

    private static bool IsGenericDataPath(string path) =>
        path.StartsWith("/api/data/{doctype}", StringComparison.Ordinal) || path.StartsWith("/api/trash/{doctype}", StringComparison.Ordinal);

    private static JsonArray DefaultSecurity(bool apiKeys)
    {
        var security = new JsonArray(new JsonObject { ["bearerAuth"] = new JsonArray() });
        if (apiKeys) security.Add(new JsonObject { ["apiKeyAuth"] = new JsonArray() });
        return security;
    }

    private static JsonArray Tags(JsonObject paths, IEnumerable<string> docTypeTags)
    {
        var used = new List<string>();
        foreach (var (_, item) in paths)
            foreach (var (_, op) in item!.AsObject())
                foreach (var tag in op!["tags"]!.AsArray())
                    if (tag?.GetValue<string>() is { } t && !used.Contains(t)) used.Add(t);

        var known = OpenApiCatalog.TagDescriptions.Select(t => t.Name).ToList();
        var ordered = known.Where(used.Contains)
            .Concat(used.Where(t => !known.Contains(t) && !docTypeTags.Contains(t)).OrderBy(t => t, StringComparer.Ordinal))
            .Concat(docTypeTags.Where(used.Contains));
        var result = new JsonArray();
        foreach (var name in ordered)
        {
            var tag = new JsonObject { ["name"] = name };
            if (OpenApiCatalog.TagDescriptions.FirstOrDefault(t => t.Name == name).Description is { } text) tag["description"] = text;
            result.Add(tag);
        }
        return result;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Typed DocType paths (?doctypes=...)
    // ---------------------------------------------------------------------------------------------------------------

    private static IEnumerable<CompiledDocType> ApiDocTypes(OpenApiBuildContext ctx) =>
        ctx.Metadata.DocTypes.Values
            .Where(m => !m.Def.IsChild && m.Def.Api.Enabled && m.Def.Api.Operations.Count > 0)
            .Where(m => ctx.Permissions.Can(ctx.User, m, DocActions.Read))
            .OrderBy(m => m.Name, StringComparer.Ordinal);

    private static IEnumerable<CompiledDocType> ExpandedDocTypes(OpenApiBuildContext ctx)
    {
        if (ctx.ExpandDocTypes is not { Count: > 0 } wanted) return [];
        var all = ApiDocTypes(ctx).ToList();
        return wanted.Contains("*") ? all : all.Where(m => wanted.Contains(m.Name, StringComparer.OrdinalIgnoreCase));
    }

    private static string AddDocTypePaths(OpenApiBuildContext ctx, CompiledDocType meta, JsonObject paths, JsonObject schemas, HashSet<string> ids)
    {
        var tag = $"DocType: {meta.Name}";
        var docSchema = DocTypeSchemas(ctx, meta, schemas);
        var ops = meta.Def.Api.Operations;
        bool Can(string action) => ctx.Permissions.Can(ctx.User, meta, action);
        var basePath = "/api/data/" + meta.Name;
        var itemPath = basePath + "/{name}";
        var scopePrefix = $"doc:{meta.Name}:";

        JsonObject Op(string method, string idPath, string summary, string scope, JsonObject responses, JsonArray? parameters = null, JsonObject? body = null)
        {
            var op = new JsonObject
            {
                ["tags"] = new JsonArray(tag),
                ["summary"] = summary,
                ["operationId"] = UniqueId(OperationId(method, idPath.Replace("{name}", "name")), ids),
                ["description"] = $"API key scope: `{scopePrefix}{scope}`.",
                ["x-frogframe-scope"] = scopePrefix + scope,
            };
            if (parameters is not null) op["parameters"] = parameters;
            if (body is not null) op["requestBody"] = body;
            op["responses"] = responses;
            return op;
        }
        JsonObject Ok(string status, JsonNode? schema, bool etag = false)
        {
            var r = new JsonObject { ["description"] = SuccessDescription(status) };
            if (schema is not null) r["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = schema } };
            if (etag) r["headers"] = new JsonObject { ["ETag"] = new JsonObject { ["schema"] = new JsonObject { ["type"] = "string" } } };
            var all = new JsonObject { [status] = r };
            foreach (var code in new[] { "400", "401", "403", "404", "409", "422", "429", "500" })
                all[code] = new JsonObject { ["$ref"] = "#/components/responses/Problem" + code };
            return all;
        }
        JsonObject NameParam() => new()
        {
            ["name"] = "name", ["in"] = "path", ["required"] = true,
            ["description"] = $"{meta.Title} name (ID).", ["schema"] = new JsonObject { ["type"] = "string" },
        };
        JsonObject IfMatch() => new()
        {
            ["name"] = "If-Match", ["in"] = "header", ["required"] = true,
            ["description"] = "Current document version (ETag), e.g. \"3\".", ["schema"] = new JsonObject { ["type"] = "string" },
        };

        var collection = new JsonObject();
        var item = new JsonObject();
        if (ops.Contains("list") && Can(DocActions.Read))
        {
            var listSchema = new JsonObject
            {
                ["allOf"] = new JsonArray(
                    Ref("ListResponse"),
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject { ["items"] = new JsonObject { ["type"] = "array", ["items"] = Ref(docSchema) } },
                    }),
            };
            var listParams = new JsonArray();
            foreach (var (name, type) in new[] { ("search", "string"), ("sort", "string"), ("dir", "string"), ("page", "integer"), ("pageSize", "integer"), ("filters", "string") })
                listParams.Add(new JsonObject
                {
                    ["name"] = name, ["in"] = "query", ["required"] = false,
                    ["description"] = OpenApiCatalog.Find("GET", "/api/data/{doctype}")?.Parameters?.GetValueOrDefault(name) ?? name,
                    ["schema"] = new JsonObject { ["type"] = type },
                });
            collection["get"] = Op("GET", basePath, $"List {meta.Title}", "list", Ok("200", listSchema), listParams);
        }
        if (ops.Contains("create") && Can(DocActions.Create))
            collection["post"] = Op("POST", basePath, $"Create {meta.Title}", "create", Ok("201", Ref(docSchema)),
                body: JsonBody(Ref(docSchema + "Input"), required: true));
        if (ops.Contains("read") && Can(DocActions.Read))
            item["get"] = Op("GET", itemPath, $"Read {meta.Title}", "read", Ok("200", Ref(docSchema), etag: true), new JsonArray(NameParam()));
        if (ops.Contains("update") && Can(DocActions.Write))
            item["patch"] = Op("PATCH", itemPath, $"Update {meta.Title}", "update", Ok("200", Ref(docSchema), etag: true),
                new JsonArray(NameParam(), IfMatch()), JsonBody(Ref(docSchema + "Update"), required: true));
        if (ops.Contains("delete") && Can(DocActions.Delete))
            item["delete"] = Op("DELETE", itemPath, $"Delete {meta.Title}", "delete", Ok("204", null), new JsonArray(NameParam(), IfMatch()));
        if (collection.Count > 0) paths[basePath] = collection;
        if (item.Count > 0) paths[itemPath] = item;

        if (ops.Contains("action"))
        {
            var actions = Actions(meta);
            if (actions.Count > 0)
            {
                var actionParam = new JsonObject
                {
                    ["name"] = "action", ["in"] = "path", ["required"] = true,
                    ["description"] = meta.Workflow is null
                        ? "Document action."
                        : $"Workflow action of {meta.Workflow.Def.Name}. Which ones the caller may run depends on the document's state and the caller's roles.",
                    ["schema"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(actions.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray()) },
                };
                var body = JsonBody(new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject { ["comment"] = new JsonObject { ["type"] = "string", ["nullable"] = true } },
                }, required: false);
                var op = Op("POST", itemPath + "/actions", $"Run an action on {meta.Title}", "action", Ok("200", Ref(docSchema), etag: true),
                    new JsonArray(NameParam(), actionParam, IfMatch()), body);
                if (meta.Workflow is not null) op["description"] = op["description"]!.GetValue<string>() + "\n\n" + Transitions(meta.Workflow);
                paths[itemPath + "/actions/{action}"] = new JsonObject { ["post"] = op };
            }
        }
        return tag;
    }

    private static List<string> Actions(CompiledDocType meta)
    {
        var actions = new List<string>();
        if (meta.Workflow is not null)
            actions.AddRange(meta.Workflow.Def.Transitions.Select(t => t.Action).Where(a => !string.IsNullOrWhiteSpace(a)));
        else
        {
            if (meta.Def.Document.AllowSubmit) actions.Add(DocActions.Submit);
            if (meta.Def.Document.AllowCancel) actions.Add(DocActions.Cancel);
        }
        if (meta.Def.Document.AllowAmend) actions.Add(DocActions.Amend);
        return actions.Distinct(StringComparer.Ordinal).ToList();
    }

    private static string Transitions(CompiledWorkflow workflow) =>
        "Transitions:\n" + string.Join("\n", workflow.Def.Transitions.Select(t =>
            $"- `{t.Action}`: {t.From} → {t.To}" + (t.AllowedRoles.Count > 0 ? $" ({string.Join(", ", t.AllowedRoles)})" : "") +
            (t.RequireComment ? ", comment required" : "")));

    /// <summary>Adds Doc_X (read), Doc_XInput (create) and Doc_XUpdate (update) schemas. Returns the read schema name.</summary>
    private static string DocTypeSchemas(OpenApiBuildContext ctx, CompiledDocType meta, JsonObject schemas)
    {
        var name = "Doc_" + meta.Name;
        if (schemas.ContainsKey(name)) return name;

        var read = new JsonObject();
        var input = new JsonObject();
        var required = new JsonArray();
        foreach (var (key, schema) in StandardFieldSchemas()) read[key] = schema;
        foreach (var field in meta.Fields)
        {
            if (field.Type.ClrType == typeof(void) || !ctx.Permissions.CanReadField(ctx.User, meta, field)) continue;
            var writable = !field.IsDerived && ctx.Permissions.CanWriteField(ctx.User, meta, field);
            var schema = FieldSchema(ctx, field, schemas);
            if (!writable) schema["readOnly"] = true;
            read[field.Name] = schema;
            if (!writable) continue;
            input[field.Name] = schema.DeepClone();
            if (string.Equals(field.Def.RequiredWhen?.Trim(), "true", StringComparison.OrdinalIgnoreCase)) required.Add(field.Name);
        }

        var description = string.IsNullOrWhiteSpace(meta.Def.Description) ? meta.Title : $"{meta.Title}: {meta.Def.Description}";
        schemas[name] = new JsonObject { ["type"] = "object", ["description"] = description, ["properties"] = read, ["additionalProperties"] = true };
        var inputSchema = new JsonObject { ["type"] = "object", ["description"] = $"New {meta.Title}.", ["properties"] = input };
        if (required.Count > 0) inputSchema["required"] = required;
        schemas[name + "Input"] = inputSchema;
        schemas[name + "Update"] = new JsonObject
        {
            ["type"] = "object", ["description"] = $"Fields of {meta.Title} to change (only those sent are changed).",
            ["properties"] = input.DeepClone(),
        };
        return name;
    }

    private static IEnumerable<(string Key, JsonObject Schema)> StandardFieldSchemas()
    {
        yield return ("name", new JsonObject { ["type"] = "string", ["readOnly"] = true, ["description"] = "Document name (ID)" });
        yield return ("doctype", new JsonObject { ["type"] = "string", ["readOnly"] = true });
        yield return ("docstatus", new JsonObject { ["type"] = "integer", ["readOnly"] = true, ["description"] = "0 draft, 1 submitted, 2 cancelled" });
        yield return ("workflow_state", new JsonObject { ["type"] = "string", ["nullable"] = true, ["readOnly"] = true });
        yield return ("owner", new JsonObject { ["type"] = "string", ["readOnly"] = true });
        yield return ("created", new JsonObject { ["type"] = "string", ["format"] = "date-time", ["readOnly"] = true });
        yield return ("modified", new JsonObject { ["type"] = "string", ["format"] = "date-time", ["readOnly"] = true });
        yield return ("modified_by", new JsonObject { ["type"] = "string", ["nullable"] = true, ["readOnly"] = true });
        yield return ("version", new JsonObject { ["type"] = "integer", ["readOnly"] = true, ["description"] = "Optimistic-concurrency version (ETag / If-Match)" });
    }

    private static JsonObject FieldSchema(OpenApiBuildContext ctx, CompiledField field, JsonObject schemas)
    {
        var def = field.Def;
        var schema = def.Type switch
        {
            "Check" => new JsonObject { ["type"] = "boolean" },
            "Date" => new JsonObject { ["type"] = "string", ["format"] = "date" },
            "Datetime" => new JsonObject { ["type"] = "string", ["format"] = "date-time" },
            "Time" => new JsonObject { ["type"] = "string", ["format"] = "time", ["example"] = "08:30" },
            "Password" => new JsonObject { ["type"] = "string", ["format"] = "password", ["writeOnly"] = true },
            "Email" => new JsonObject { ["type"] = "string", ["format"] = "email" },
            "JSON" or "Geolocation" => new JsonObject(),
            "Table" => ChildTableSchema(ctx, def, schemas),
            "TableMultiSelect" => new JsonObject { ["type"] = "array", ["items"] = new JsonObject() },
            "Select" when def.Options is { Count: > 0 } options =>
                new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(options.Select(o => (JsonNode?)JsonValue.Create(o)).ToArray()) },
            _ => ClrSchema(field.Type.ClrType),
        };

        var text = string.IsNullOrWhiteSpace(def.Description) ? field.Label : $"{field.Label}. {def.Description}";
        if (def.Type is "Link" && !string.IsNullOrWhiteSpace(def.LinkTo)) text += $" (name of a {def.LinkTo})";
        if (def.Type is "DynamicLink" && !string.IsNullOrWhiteSpace(def.LinkToField)) text += $" (name of a document of the DocType in {def.LinkToField})";
        schema["description"] = text;
        if (def.Type != "Table") schema["nullable"] = true;
        if (def.MaxLength is { } maxLength && schema["type"]?.GetValue<string>() == "string") schema["maxLength"] = maxLength;
        if (def.Min is { } min) schema["minimum"] = min;
        if (def.Max is { } max) schema["maximum"] = max;
        if (!string.IsNullOrWhiteSpace(def.Pattern)) schema["pattern"] = def.Pattern;
        return schema;
    }

    private static JsonObject ChildTableSchema(OpenApiBuildContext ctx, FieldDef def, JsonObject schemas)
    {
        if (string.IsNullOrWhiteSpace(def.ChildDocType) || !ctx.Metadata.TryGet(def.ChildDocType, out var child))
            return new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = true } };
        var name = "Row_" + child.Name;
        if (!schemas.ContainsKey(name))
        {
            schemas[name] = new JsonObject(); // placeholder: stops recursion
            var properties = new JsonObject
            {
                ["name"] = new JsonObject { ["type"] = "string", ["readOnly"] = true, ["description"] = "Row ID" },
                ["idx"] = new JsonObject { ["type"] = "integer", ["description"] = "Row position, from 1" },
            };
            foreach (var field in child.Fields.Where(f => f.Type.ClrType != typeof(void)))
            {
                var schema = FieldSchema(ctx, field, schemas);
                if (field.IsDerived) schema["readOnly"] = true;
                properties[field.Name] = schema;
            }
            schemas[name] = new JsonObject { ["type"] = "object", ["description"] = $"Row of {child.Title}", ["properties"] = properties };
        }
        return new JsonObject { ["type"] = "array", ["items"] = Ref(name) };
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Schemas from CLR types
    // ---------------------------------------------------------------------------------------------------------------

    private static JsonObject ClrSchema(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        if (t == typeof(string) || t == typeof(char)) return new JsonObject { ["type"] = "string" };
        if (t == typeof(bool)) return new JsonObject { ["type"] = "boolean" };
        if (t == typeof(int) || t == typeof(short) || t == typeof(byte) || t == typeof(sbyte) || t == typeof(ushort))
            return new JsonObject { ["type"] = "integer", ["format"] = "int32" };
        if (t == typeof(long) || t == typeof(uint) || t == typeof(ulong)) return new JsonObject { ["type"] = "integer", ["format"] = "int64" };
        if (t == typeof(decimal)) return new JsonObject { ["type"] = "number" };
        if (t == typeof(double)) return new JsonObject { ["type"] = "number", ["format"] = "double" };
        if (t == typeof(float)) return new JsonObject { ["type"] = "number", ["format"] = "float" };
        if (t == typeof(DateTime) || t == typeof(DateTimeOffset)) return new JsonObject { ["type"] = "string", ["format"] = "date-time" };
        if (t == typeof(DateOnly)) return new JsonObject { ["type"] = "string", ["format"] = "date" };
        if (t == typeof(TimeOnly) || t == typeof(TimeSpan)) return new JsonObject { ["type"] = "string" };
        if (t == typeof(Guid)) return new JsonObject { ["type"] = "string", ["format"] = "uuid" };
        if (t == typeof(Uri)) return new JsonObject { ["type"] = "string", ["format"] = "uri" };
        if (t.IsEnum) return new JsonObject { ["type"] = "integer", ["description"] = string.Join(", ", Enum.GetNames(t)) };
        return new JsonObject { ["type"] = "string" };
    }

    internal static JsonObject SchemaFor(Type type, JsonObject schemas, Dictionary<string, Type> schemaTypes)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        if (IsSimple(t)) return ClrSchema(t);
        if (t == typeof(object) || t == typeof(JsonElement) || typeof(JsonNode).IsAssignableFrom(t) || t == typeof(JsonDocument))
            return new JsonObject();
        if (DictionaryValueType(t) is { } valueType)
            return new JsonObject { ["type"] = "object", ["additionalProperties"] = SchemaForAny(valueType, schemas, schemaTypes) };
        if (ElementType(t) is { } element)
            return new JsonObject { ["type"] = "array", ["items"] = SchemaFor(element, schemas, schemaTypes) };

        var name = SchemaName(t);
        if (schemaTypes.TryGetValue(name, out var existing) && existing != t) name = SchemaName(t, full: true);
        if (!schemaTypes.ContainsKey(name))
        {
            schemaTypes[name] = t;
            schemas[name] = new JsonObject(); // placeholder: stops recursion
            var properties = new JsonObject();
            foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (p.GetIndexParameters().Length > 0 || p.GetMethod is null) continue;
                if (p.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always }) continue;
                var jsonName = p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(p.Name);
                var schema = SchemaFor(p.PropertyType, schemas, schemaTypes);
                if (IsNullable(p) && schema["$ref"] is null) schema["nullable"] = true;
                properties[jsonName] = schema;
            }
            schemas[name] = new JsonObject { ["type"] = "object", ["properties"] = properties };
        }
        return Ref(name);
    }

    // additionalProperties needs a schema; true when the values are free-form.
    private static JsonNode SchemaForAny(Type type, JsonObject schemas, Dictionary<string, Type> schemaTypes)
    {
        var schema = SchemaFor(type, schemas, schemaTypes);
        return schema.Count == 0 ? JsonValue.Create(true)! : schema;
    }

    private static Type? DictionaryValueType(Type t)
    {
        foreach (var i in t.GetInterfaces().Append(t))
        {
            if (!i.IsGenericType) continue;
            var def = i.GetGenericTypeDefinition();
            if ((def == typeof(IDictionary<,>) || def == typeof(IReadOnlyDictionary<,>)) && i.GetGenericArguments()[0] == typeof(string))
                return i.GetGenericArguments()[1];
        }
        return null;
    }

    private static Type? ElementType(Type t)
    {
        if (t == typeof(string)) return null;
        if (t.IsArray) return t.GetElementType();
        foreach (var i in t.GetInterfaces().Append(t))
            if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                return i.GetGenericArguments()[0];
        return null;
    }

    private static string SchemaName(Type t, bool full = false)
    {
        var name = full ? (t.FullName ?? t.Name).Replace('+', '.') : t.Name;
        var tick = name.IndexOf('`');
        if (tick >= 0) name = name[..tick] + "Of" + string.Join("And", t.GetGenericArguments().Select(a => SchemaName(a)));
        return new string(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '_').ToArray());
    }

    private static JsonObject Ref(string schema) => new() { ["$ref"] = "#/components/schemas/" + schema };

    internal static bool IsSimple(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(DateTime) ||
               t == typeof(DateTimeOffset) || t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(TimeSpan) ||
               t == typeof(Guid) || t == typeof(Uri);
    }

    private static bool IsInfrastructure(Type t) =>
        t == typeof(HttpContext) || t == typeof(HttpRequest) || t == typeof(HttpResponse) || t == typeof(CancellationToken) ||
        t == typeof(ClaimsPrincipal) || t == typeof(IServiceProvider) || t == typeof(Stream) || t == typeof(IFormFile) ||
        t == typeof(IFormFileCollection) || t == typeof(IFormCollection) || (t.IsInterface && !IsCollectionInterface(t));

    private static bool IsCollectionInterface(Type t) =>
        t.IsGenericType && (t.GetGenericTypeDefinition() == typeof(IEnumerable<>) || t.GetGenericTypeDefinition() == typeof(IReadOnlyList<>) ||
                            t.GetGenericTypeDefinition() == typeof(IList<>) || t.GetGenericTypeDefinition() == typeof(IReadOnlyCollection<>) ||
                            t.GetGenericTypeDefinition() == typeof(IDictionary<,>) || t.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>));

    private static bool IsNullable(ParameterInfo p)
    {
        if (p.ParameterType.IsValueType) return Nullable.GetUnderlyingType(p.ParameterType) is not null || p.HasDefaultValue;
        // NullabilityInfoContext is not thread-safe: one per call.
        try { return new NullabilityInfoContext().Create(p).WriteState != NullabilityState.NotNull || p.HasDefaultValue; }
        catch (Exception) { return true; }
    }

    private static bool IsNullable(PropertyInfo p)
    {
        if (p.PropertyType.IsValueType) return Nullable.GetUnderlyingType(p.PropertyType) is not null;
        try { return new NullabilityInfoContext().Create(p).ReadState != NullabilityState.NotNull; }
        catch (Exception) { return true; }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Routes and names
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>"/api/data/{doctype}/export.{format:regex(...)}" → "/api/data/{doctype}/export.{format}".</summary>
    public static string ToOpenApiPath(RoutePattern pattern)
    {
        var segments = pattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part => part switch
        {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternParameterPart parameter => "{" + parameter.Name + "}",
            RoutePatternSeparatorPart separator => separator.Content,
            _ => "",
        })));
        return "/" + string.Join("/", segments);
    }

    private static JsonObject RouteParameterSchema(RoutePatternParameterPart part)
    {
        var schema = new JsonObject { ["type"] = "string" };
        foreach (var policy in part.ParameterPolicies)
        {
            var content = policy.Content ?? "";
            if (content is "int") { schema["type"] = "integer"; schema["format"] = "int32"; }
            else if (content is "long") { schema["type"] = "integer"; schema["format"] = "int64"; }
            else if (content is "bool") schema["type"] = "boolean";
            else if (content is "guid") schema["format"] = "uuid";
            else if (content.StartsWith("regex(", StringComparison.Ordinal) && content.EndsWith(')'))
                schema["pattern"] = content[6..^1];
        }
        return schema;
    }

    private static string OperationId(string method, string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Skip(1)
            .Select(s => new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray()))
            .Where(s => s.Length > 0);
        return method.ToLowerInvariant() + "_" + string.Join("_", parts);
    }

    private static string UniqueId(string id, HashSet<string> used)
    {
        var candidate = id;
        for (var i = 2; !used.Add(candidate); i++) candidate = id + "_" + i;
        return candidate;
    }

    private static string DefaultSummary(string method, string path)
    {
        var last = path.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault(s => !s.StartsWith('{')) ?? path;
        var verb = method switch { "GET" => "Get", "POST" => "Post", "PUT" => "Put", "PATCH" => "Update", "DELETE" => "Delete", _ => method };
        return $"{verb} {last.Replace('-', ' ')}";
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Shared components
    // ---------------------------------------------------------------------------------------------------------------

    private static JsonObject BaseSchemas() => new()
    {
        ["Problem"] = new JsonObject
        {
            ["type"] = "object",
            ["description"] = "RFC 7807 problem details (application/problem+json).",
            ["properties"] = new JsonObject
            {
                ["type"] = new JsonObject { ["type"] = "string" },
                ["title"] = new JsonObject { ["type"] = "string" },
                ["status"] = new JsonObject { ["type"] = "integer" },
                ["detail"] = new JsonObject { ["type"] = "string" },
                ["errors"] = new JsonObject { ["type"] = "array", ["items"] = Ref("FieldError") },
            },
        },
        ["FieldError"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["path"] = new JsonObject { ["type"] = "string", ["description"] = "Field (or row.field) the message is about" },
                ["message"] = new JsonObject { ["type"] = "string" },
            },
        },
        ["Document"] = new JsonObject
        {
            ["type"] = "object",
            ["description"] = "A document: the standard fields below plus the DocType's own fields (see GET /api/meta/{doctype}).",
            ["properties"] = new JsonObject(StandardFieldSchemas().Select(s => KeyValuePair.Create(s.Key, (JsonNode?)s.Schema))),
            ["additionalProperties"] = true,
        },
        ["DocumentInput"] = new JsonObject
        {
            ["type"] = "object",
            ["description"] = "Field name → value. Child tables are arrays of row objects. Standard and computed fields are ignored; unknown fields are rejected (400).",
            ["additionalProperties"] = true,
            ["example"] = new JsonObject { ["customer_name"] = "PT Contoh", ["territory"] = "Jakarta" },
        },
        ["ListResponse"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["items"] = new JsonObject { ["type"] = "array", ["items"] = Ref("Document") },
                ["total"] = new JsonObject { ["type"] = "integer" },
                ["page"] = new JsonObject { ["type"] = "integer" },
                ["pageSize"] = new JsonObject { ["type"] = "integer" },
                ["columns"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
                ["totalCapped"] = new JsonObject { ["type"] = "boolean", ["description"] = "true when total stopped counting at the cap" },
            },
        },
        ["TokenResponse"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["tokenType"] = new JsonObject { ["type"] = "string", ["example"] = "Bearer" },
                ["accessToken"] = new JsonObject { ["type"] = "string" },
                ["expiresIn"] = new JsonObject { ["type"] = "integer", ["description"] = "Seconds" },
                ["refreshToken"] = new JsonObject { ["type"] = "string" },
            },
        },
        ["UserContext"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["id"] = new JsonObject { ["type"] = "string" },
                ["fullName"] = new JsonObject { ["type"] = "string" },
                ["tenantId"] = new JsonObject { ["type"] = "string" },
                ["roles"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
                ["attributes"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = new JsonObject { ["type"] = "string" } },
            },
        },
    };

    private static JsonObject ProblemResponses()
    {
        var responses = new JsonObject();
        foreach (var (code, text) in new[]
        {
            ("400", "Invalid request (payload, JSON, filters)"),
            ("401", "Not signed in, or the token expired"),
            ("403", "Not allowed (permission, API key scope, or a cookie used for a change)"),
            ("404", "Not found, or the DocType does not expose this API operation"),
            ("409", "Version conflict (If-Match), invalid state, or the document is linked"),
            ("422", "Validation failed (errors lists the fields)"),
            ("429", "Rate limit reached; retry after the Retry-After header"),
            ("500", "Internal error (details are in the server log, not in the response)"),
        })
        {
            responses["Problem" + code] = new JsonObject
            {
                ["description"] = text,
                ["content"] = new JsonObject { ["application/problem+json"] = new JsonObject { ["schema"] = Ref("Problem") } },
            };
        }
        return responses;
    }
}
