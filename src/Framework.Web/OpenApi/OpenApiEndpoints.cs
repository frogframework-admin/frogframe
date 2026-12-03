using System.Text.Json;
using Framework.Metadata;
using Framework.Security;
using Framework.Web.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Framework.Web.OpenApi;

/// <summary>
/// OpenAPI document and interactive API explorer (docs/guides/openapi.md):
/// <list type="bullet">
/// <item><c>GET /openapi/v1.json</c>: OpenAPI 3.0.3 for the signed-in caller; <c>?doctypes=Customer,UOM</c> or <c>*</c> adds typed DocType paths.</item>
/// <item><c>GET /api-docs</c>: explorer to read the operations and send requests (bearer token or browser session).</item>
/// <item><c>GET /swagger</c>: redirects to /api-docs.</item>
/// </list>
/// Settings: <c>OpenApi:Enabled</c> (default true), <c>OpenApi:AllowAnonymous</c> (default false: sign-in required,
/// because the document lists the DocTypes and fields of the caller).
/// </summary>
public static class OpenApiEndpoints
{
    public const string DocumentPath = "/openapi/v1.json";
    public const string ExplorerPath = "/api-docs";
    public const string LoginPath = "/account/login";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static IEndpointRouteBuilder MapFrogFrameOpenApi(this IEndpointRouteBuilder app)
    {
        var config = app.ServiceProvider.GetService<IConfiguration>();
        if (config?.GetValue("OpenApi:Enabled", true) == false) return app;
        var allowAnonymous = config?.GetValue("OpenApi:AllowAnonymous", false) == true;

        var document = app.MapGet(DocumentPath, (HttpContext http, string? doctypes) =>
        {
            var user = ClaimsUserMapper.ToUserContext(http.User);
            if (user is null && !allowAnonymous)
                return Results.Json(new { type = "https://httpstatuses.io/401", title = "Not authenticated", status = 401,
                    detail = "Sign in (browser session or Authorization: Bearer <token>) to read the API description." },
                    statusCode: 401, contentType: "application/problem+json");

            var sp = http.RequestServices;
            var context = new OpenApiBuildContext(
                sp.GetRequiredService<EndpointDataSource>().Endpoints,
                sp.GetRequiredService<IMetadataProvider>().Current,
                sp.GetRequiredService<IPermissionService>(),
                user ?? Anonymous,
                sp.GetService<IServiceProviderIsService>(),
                ServerUrl(http, config),
                ParseDocTypes(doctypes));
            var json = OpenApiDocumentBuilder.Build(context).ToJsonString(Indented);
            // The document depends on the caller's permissions: never shared through a cache.
            http.Response.Headers.CacheControl = "no-store";
            return Results.Text(json, "application/json; charset=utf-8");
        }).ExcludeFromDescription();
        if (allowAnonymous) document.AllowAnonymous();

        app.MapGet(ExplorerPath, (HttpContext http) =>
        {
            if (!allowAnonymous && ClaimsUserMapper.ToUserContext(http.User) is null)
                return Results.Redirect($"{LoginPath}?ReturnUrl={Uri.EscapeDataString(ExplorerPath)}");
            http.Response.Headers.CacheControl = "no-store";
            return Results.Content(ApiExplorerPage.Html(DocumentPath), "text/html; charset=utf-8");
        }).ExcludeFromDescription();

        app.MapGet("/swagger", () => Results.Redirect(ExplorerPath)).ExcludeFromDescription();
        app.MapGet("/swagger/index.html", () => Results.Redirect(ExplorerPath)).ExcludeFromDescription();
        return app;
    }

    private static readonly UserContext Anonymous =
        new("anonymous", "Anonymous", "", new HashSet<string>(), new Dictionary<string, string>());

    /// <summary>"Customer, UOM" → [Customer, UOM]; "*" → all. At most 50 names.</summary>
    public static IReadOnlyCollection<string> ParseDocTypes(string? value) =>
        string.IsNullOrWhiteSpace(value) ? [] :
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(50).ToArray();

    private static string ServerUrl(HttpContext http, IConfiguration? config)
    {
        var configured = config?[PublicUrlOptions.ConfigKey];
        if (!string.IsNullOrWhiteSpace(configured) && Uri.TryCreate(configured, UriKind.Absolute, out _)) return configured.TrimEnd('/');
        return $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";
    }
}
