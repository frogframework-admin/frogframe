namespace Framework.Web.OpenApi;

/// <summary>Kind of request body an operation takes, when the handler signature does not say it.</summary>
public enum OpenApiBody
{
    /// <summary>Inferred from the handler's parameters.</summary>
    Inferred,
    /// <summary>A document payload: field name → value (schema <c>DocumentInput</c>).</summary>
    Document,
    /// <summary>Any JSON object (method arguments, metadata definitions).</summary>
    JsonObject,
    /// <summary>multipart/form-data with one file, or the raw bytes with an X-File-Name header.</summary>
    FileUpload,
}

/// <summary>Kind of successful response.</summary>
public enum OpenApiResult
{
    Json,
    File,
    Pdf,
    Empty,
}

/// <summary>
/// Hand-written documentation for one operation (summary, API key scope, headers, status codes) that the handler
/// signature cannot express. Operations without an entry are still documented from their route and parameters.
/// </summary>
public sealed record OpenApiOperationDoc(
    string Method,
    string Path,
    string Summary,
    string? Description = null,
    string? Scope = null,
    bool IfMatch = false,
    string Success = "200",
    string? SuccessSchema = null,
    OpenApiResult Result = OpenApiResult.Json,
    OpenApiBody Body = OpenApiBody.Inferred,
    bool ETag = false,
    IReadOnlyDictionary<string, string>? Parameters = null);

/// <summary>Documentation of the framework's REST endpoints (Api.cs). Paths use the OpenAPI form: <c>{name}</c>, no constraints.</summary>
public static class OpenApiCatalog
{
    private static readonly IReadOnlyDictionary<string, string> ListParameterDocs = new Dictionary<string, string>
    {
        ["search"] = "Full-text search over the DocType's searchable fields.",
        ["sort"] = "Field to sort by (a list-view, filterable or standard field such as modified).",
        ["dir"] = "Sort direction: asc or desc.",
        ["page"] = "Page number, starting at 1.",
        ["pageSize"] = "Rows per page (at most 100).",
        ["filters"] = "JSON array of [field, operator, value] clauses, e.g. [[\"status\",\"=\",\"Open\"],[\"amount\",\">\",1000]]. " +
                      "Operators: =, !=, <, <=, >, >=, like (contains, case-insensitive), startswith, in (value is an array).",
    };

    public static readonly IReadOnlyList<OpenApiOperationDoc> Operations =
    [
        // ---------- Authentication ----------
        new("POST", "/api/auth/login", "Sign in and receive a bearer token",
            "Returns an access token (1 hour) and a refresh token. Send the access token as `Authorization: Bearer <token>`. " +
            "Accounts with two-factor authentication answer 401 with `requiresTwoFactor: true`: send the password again with " +
            "`twoFactorCode` or `twoFactorRecoveryCode`. Repeated failures lock the account (423).",
            SuccessSchema: "TokenResponse"),
        new("POST", "/api/auth/refresh", "Exchange a refresh token for a new token pair",
            "Refresh tokens stop working when the password changes or the account is disabled or locked.", SuccessSchema: "TokenResponse"),
        new("POST", "/api/auth/forgot-password", "Request a password reset e-mail",
            "Always answers the same way, whether or not the account exists."),
        new("POST", "/api/auth/reset-password", "Set a new password with the token from the reset e-mail"),
        new("POST", "/api/auth/change-password", "Change your own password",
            "Body: `currentPassword`, `newPassword`. Answers a new token pair; refresh tokens issued before stop working. While an account " +
            "still has its default password, every other endpoint answers 403 with `code: \"password_change_required\"`.",
            SuccessSchema: "TokenResponse"),
        new("GET", "/api/auth/me", "The signed-in account", SuccessSchema: "UserContext"),

        // ---------- Metadata ----------
        new("GET", "/api/meta/{doctype}", "DocType metadata visible to the caller",
            "Fields the caller may read, list view, rules, workflow name and the actions the caller may perform (`can`).",
            Scope: "doc:{doctype}:read"),
        new("GET", "/api/meta/{doctype}/versions", "Published metadata versions of a DocType", "System Manager only."),
        new("GET", "/api/meta/{doctype}/versions/{version}", "One published metadata version", "System Manager only."),
        new("POST", "/api/admin/metadata/preview", "Compile a DocType definition without publishing it",
            "System Manager only. Returns the compile errors and the change summary.", Body: OpenApiBody.JsonObject),
        new("POST", "/api/admin/metadata/publish", "Publish a DocType definition",
            "System Manager only (platform administrators when there are several tenants). `acknowledgeRisk=true` confirms destructive changes.",
            Body: OpenApiBody.JsonObject),

        // ---------- Documents ----------
        new("GET", "/api/data/{doctype}", "List documents",
            "Only DocTypes whose metadata enables the API with the `list` operation. Rows are limited to what the caller may read.",
            Scope: "doc:{doctype}:list", SuccessSchema: "ListResponse", Parameters: ListParameterDocs),
        new("GET", "/api/data/{doctype}/export.{format}", "Export the list as xlsx or csv",
            "Same filters as the list. Values starting with = + - @ are prefixed with an apostrophe (formula injection).",
            Scope: "doc:{doctype}:list", Result: OpenApiResult.File, Parameters: ListParameterDocs),
        new("GET", "/api/data/{doctype}/{name}", "Read a document",
            "The ETag response header holds the document version; send it back as If-Match when changing the document.",
            Scope: "doc:{doctype}:read", SuccessSchema: "Document", ETag: true),
        new("POST", "/api/data/{doctype}", "Create a document",
            "Body: field name → value. Child tables are arrays of row objects. Computed and fetched fields are ignored.",
            Scope: "doc:{doctype}:create", Success: "201", SuccessSchema: "Document", Body: OpenApiBody.Document),
        new("PATCH", "/api/data/{doctype}/{name}", "Update a document",
            "Only the fields sent are changed. Answers 409 when If-Match is not the current version.",
            Scope: "doc:{doctype}:update", IfMatch: true, SuccessSchema: "Document", Body: OpenApiBody.Document, ETag: true),
        new("DELETE", "/api/data/{doctype}/{name}", "Delete a document (moves it to the trash)",
            Scope: "doc:{doctype}:delete", IfMatch: true, Success: "204", Result: OpenApiResult.Empty),
        new("POST", "/api/data/{doctype}/{name}/actions/{action}", "Run a workflow action, submit, cancel or amend",
            "`action` is a workflow transition action available to the caller in the current state (see the DocType's workflow), " +
            "or submit / cancel / amend for DocTypes without a workflow. Answers 403 when the action is not available.",
            Scope: "doc:{doctype}:action", IfMatch: true, SuccessSchema: "Document", ETag: true),
        new("POST", "/api/data/{doctype}/{name}/rename", "Rename a document",
            "Needs document.allowRename, and write and delete permission. The Location header points to the new URL.",
            Scope: "doc:{doctype}:write", IfMatch: true, SuccessSchema: "Document", ETag: true),
        new("GET", "/api/data/{doctype}/{name}/audit", "Audit trail of a document",
            "Field changes, workflow transitions (fromState / toState) and comments, newest first.", Scope: "doc:{doctype}:read"),
        new("POST", "/api/data/{doctype}/{name}/comments", "Add a comment", Scope: "doc:{doctype}:comment", Success: "201"),
        new("POST", "/api/data/{doctype}/bulk", "Run an action on many documents in the background",
            "Answers 202 with the background job; follow it at /api/jobs/{id}.", Scope: "doc:{doctype}:action", Success: "202"),
        new("GET", "/api/trash", "List deleted documents", Scope: "doc:{doctype}:list"),
        new("POST", "/api/trash/{doctype}/{name}/restore", "Restore a deleted document",
            Scope: "doc:{doctype}:delete", IfMatch: true, SuccessSchema: "Document", ETag: true),
        new("DELETE", "/api/trash/{doctype}/{name}", "Delete a document permanently",
            Scope: "doc:{doctype}:delete", IfMatch: true, Success: "204", Result: OpenApiResult.Empty),
        new("GET", "/api/data/{doctype}/{name}/attachments", "List the attachments of a document", Scope: "doc:{doctype}:read"),
        new("POST", "/api/data/{doctype}/{name}/attachments", "Upload an attachment",
            "multipart/form-data with one file, or the raw bytes with the file name in the X-File-Name header.",
            Scope: "doc:{doctype}:write", Success: "201", Body: OpenApiBody.FileUpload),
        new("DELETE", "/api/data/{doctype}/{name}/attachments/{id}", "Remove an attachment",
            Scope: "doc:{doctype}:write", Success: "204", Result: OpenApiResult.Empty),
        new("GET", "/api/print/{doctype}/{name}/pdf", "Print a document as PDF",
            "`format` picks a print design; `inline=true` displays instead of downloading.", Scope: "doc:{doctype}:read", Result: OpenApiResult.Pdf),

        // ---------- Query APIs, methods, reports ----------
        new("GET", "/api/query", "List the query APIs the caller may call"),
        new("GET", "/api/query/{slug}", "Run a query API",
            "Pass the query's own parameters in the query string (GET /api/query lists them). The X-Cache header says HIT or MISS.",
            Scope: "query:{slug}"),
        new("GET", "/api/method", "List the methods the caller may call"),
        new("POST", "/api/method/{name}", "Call a method",
            "Body: the method's arguments as a JSON object (GET /api/method lists them). Unknown arguments are rejected. " +
            "Answers `{ \"data\": <result> }`.", Scope: "method:{name}", Body: OpenApiBody.JsonObject),
        new("POST", "/api/report-templates/{id}/generate", "Generate a report from a template",
            Scope: "report:{id}", Result: OpenApiResult.File),
        new("GET", "/api/reports/{name}", "Run a report"),
        new("GET", "/api/reports/{name}/export.csv", "Export a report as CSV", Result: OpenApiResult.File),
    ];

    private static readonly Dictionary<string, OpenApiOperationDoc> ByKey =
        Operations.ToDictionary(o => Key(o.Method, o.Path), StringComparer.OrdinalIgnoreCase);

    public static string Key(string method, string path) => method.ToUpperInvariant() + " " + path;

    public static OpenApiOperationDoc? Find(string method, string path) => ByKey.GetValueOrDefault(Key(method, path));

    /// <summary>Tag (group in the explorer) for a path under /api.</summary>
    public static string TagFor(string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var first = segments.Length > 1 ? segments[1] : "api";
        return first switch
        {
            "auth" => "Authentication",
            "meta" or "admin" => "Metadata",
            "data" when segments.Length > 4 && segments[4] is "attachments" => "Attachments",
            "data" when segments.Length > 4 && segments[4] is "assignments" => "Assignments",
            "data" when segments.Length > 4 && segments[4] is "tags" or "social" or "bookmark" or "follow" => "Tags, bookmarks & follow",
            "data" or "trash" or "links" => "Documents",
            "tags" or "bookmarks" or "following" => "Tags, bookmarks & follow",
            "assignments" => "Assignments",
            "jobs" => "Background jobs",
            "query" => "Query APIs",
            "method" => "Methods",
            "reports" or "report-templates" or "print" => "Reports & printing",
            "ess" => "ESS mobile",
            "careers" => "Careers portal",
            _ => char.ToUpperInvariant(first[0]) + first[1..].Replace('-', ' '),
        };
    }

    public static readonly IReadOnlyList<(string Name, string Description)> TagDescriptions =
    [
        ("Authentication", "Bearer tokens for API clients. Integrations can use API keys instead (Authorization: ApiKey <key>)."),
        ("Documents", "Generic CRUD for every DocType whose metadata enables the API (`api.enabled` and `api.operations`)."),
        ("Metadata", "DocType definitions."),
        ("Query APIs", "Saved SQL queries published as APIs (Query API Builder)."),
        ("Methods", "Custom server methods (IApiMethod) and API server scripts."),
        ("ESS mobile", "Employee Self-Service API for the mobile app (docs/guides/ess-mobile-api.md). Bearer tokens only."),
        ("Careers portal", "Public job board of a tenant (no sign-in)."),
    ];
}
