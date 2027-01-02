using System.Net;
using System.Text.Json;
using Framework.Documents;
using Framework.Email;
using Framework.Jobs;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Framework.Web.Printing;
using Framework.Web.Identity;
using Framework.Web.Services;
using Framework.Web.OpenApi;
using Microsoft.AspNetCore.Identity;
using Framework.Files;
using Framework.Reports;
using Framework.Api;
using Microsoft.Extensions.Logging;
using System.Security.Claims;
using Framework.Observability;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Framework.Web;

public static class DocApi
{
    public static IEndpointRouteBuilder MapFrogFrameworkApi(this IEndpointRouteBuilder app)
    {
        app.MapHub<Framework.Web.Notifications.NotificationHub>(Framework.Web.Notifications.NotificationHub.Route);

        // ---------- File (gambar) ----------
        // Cookie browser diterima (dipakai <img>). Tertaut ke dokumen → hanya yang boleh membaca dokumen itu dan
        // dokumen masih memakai file tersebut; belum tertaut → hanya pengunggah. Selain itu 404 (tidak membocorkan keberadaan).
        // ?inline=true: gambar dan PDF ditampilkan di browser (dialog pratinjau); tipe lain tetap diunduh.
        app.MapGet("/files/{id}", (HttpContext http, string id, bool? inline) => ServeFileAsync(http, FileSource.Field, id, inline == true));

        // ---------- File lampiran dokumen (PDF/Office/CSV/teks/gambar) ----------
        app.MapGet("/files/attachment/{id}", (HttpContext http, string id, bool? inline) => ServeFileAsync(http, FileSource.Attachment, id, inline == true));

        // ---------- Laporan file (Excel/Word) ----------
        // Unduhan dari halaman laporan: token sekali pakai yang terikat pengguna (cookie browser diterima, GET).
        app.MapGet("/report-downloads/{token}", (HttpContext http, string token) =>
        {
            var user = ClaimsUserMapper.ToUserContext(http.User);
            if (user is null) return Results.Unauthorized();
            var output = http.RequestServices.GetRequiredService<ReportDownloads>().Take(token, user.TenantId, user.Id);
            if (output is null) return Results.NotFound();
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            http.Response.Headers.CacheControl = "no-store";
            return Results.File(output.Content, output.ContentType, output.FileName);
        });

        // ---------- AI assistant staged files (converted templates, failure reports) ----------
        // Only the user who owns the staged file can download it (cookie accepted, GET); anything else is 404.
        app.MapGet("/api/ai/files/{id}", (HttpContext http, string id) => RunAuthenticated(http, (user, sp) =>
        {
            var store = sp.GetService<Framework.Web.AI.IChatFileStagingStore>();
            if (store?.Get(user, id) is not { } file) return Task.FromResult<IResult>(Results.NotFound());
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            http.Response.Headers.CacheControl = "no-store";
            return Task.FromResult<IResult>(Results.File(file.Content, file.ContentType, file.FileName));
        }));

        // ---------- AI assistant evaluation (System Manager only; tools/run_ai_eval.py) ----------
        // Body: { "cases": [ ...AiEvalDataset cases... ], "includeModel": false, "judge": false }. Offline cases cost nothing; includeModel
        // asks the configured model (at most 60 cases per request) and judge adds one grading call per case. Nothing is saved.
        app.MapPost("/api/ai/eval", (HttpContext http, Framework.Web.AI.AiEvalRequest body) => RunAuthenticated(http, async (user, sp) =>
        {
            if (!user.IsAdmin) return Problem(403, "Not allowed", "Only a System Manager can run the assistant evaluation.");
            if (body.Cases is null || body.Cases.Count == 0) return Problem(400, "No cases", "Send the cases of AiEvalDataset.json.");
            if (body.Cases.Count > Framework.Web.AI.AiEvalRunner.MaxCases)
                return Problem(400, "Too many cases", $"At most {Framework.Web.AI.AiEvalRunner.MaxCases} cases per request.");
            var report = await new Framework.Web.AI.AiEvalRunner(sp).RunAsync(user.TenantId, body.Cases, body.IncludeModel, body.Judge, http.RequestAborted);
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(report);
        }));

        Framework.Web.AI.AiChatApi.Map(app);

        var api = app.MapGroup("/api").RequireRateLimiting(ServiceCollectionExtensions.ApiRateLimit);

        // ---------- API dari query tersimpan: GET /api/query/{slug}?Param=nilai ----------
        api.MapGet("/query", (Delegate)((HttpContext http) => Run(http, AnyApiKeyScope, async (user, sp) =>
        {
            var granted = http.User.FindAll(Framework.Web.Identity.ApiKeyDefaults.ScopeClaim).Select(c => c.Value).ToList();
            var viaKey = http.User.FindFirst(Framework.Web.Identity.ApiKeyDefaults.KeyIdClaim) is not null;
            var list = (await sp.GetRequiredService<QueryApiService>().ListAsync(user, http.RequestAborted))
                .Where(d => d.Config.Enabled && QueryApiService.CanCall(user, d) && (!viaKey || ApiScopes.Allows(granted, $"query:{d.Slug}")))
                .Select(d => new
                {
                    slug = d.Slug, name = d.Name, description = d.Description, output = d.Config.Output, endpoint = $"/api/query/{d.Slug}",
                    parameters = d.Config.Parameters.Where(p => !QueryApiService.IsUserBound(p)).Select(p => new { name = p.Name, label = p.Label, type = p.Type, @default = p.DefaultValue }),
                });
            return Results.Ok(list);
        })));

        api.MapGet("/query/{slug}", (HttpContext http, string slug) => Run(http, $"query:{slug}", async (user, sp) =>
        {
            var args = http.Request.Query.ToDictionary(q => q.Key, q => (string?)q.Value.ToString(), StringComparer.OrdinalIgnoreCase);
            var r = await sp.GetRequiredService<QueryApiService>().ExecuteAsync(user, slug, args, http.RequestAborted);
            http.Response.Headers["X-Cache"] = r.FromCache ? "HIT" : "MISS";
            var cols = r.Data.Columns;
            Dictionary<string, object?> Row(object?[] row) => cols.Select((c, i) => (c.Name, row[i])).ToDictionary(x => x.Name, x => x.Item2);
            return r.Def.Config.Output switch
            {
                QueryApiOutputs.Object => Results.Ok(new { data = r.Data.Rows.Count > 0 ? Row(r.Data.Rows[0]) : null, columns = cols }),
                QueryApiOutputs.Csv => Results.File(Csv(cols, r.Data.Rows), "text/csv; charset=utf-8", $"{slug}.csv"),
                _ => Results.Ok(new { data = r.Data.Rows.Select(Row), columns = cols, count = r.Data.Rows.Count, truncated = r.Data.Truncated }),
            };
        }));

        // ---------- Method kustom (RPC /api/method) ----------
        api.MapGet("/method", (Delegate)((HttpContext http) => Run(http, AnyApiKeyScope, async (user, sp) =>
        {
            var granted = http.User.FindAll(Framework.Web.Identity.ApiKeyDefaults.ScopeClaim).Select(c => c.Value).ToList();
            var viaKey = http.User.FindFirst(Framework.Web.Identity.ApiKeyDefaults.KeyIdClaim) is not null;
            var staticList = sp.GetRequiredService<ApiMethodRegistry>().Visible(user)
                .Where(m => !viaKey || ApiScopes.Allows(granted, $"method:{m.Name}"))
                .Select(m => new { name = m.Name, description = m.Description, roles = m.Roles, parameters = m.Parameters, endpoint = $"/api/method/{m.Name}" });

            var scriptStore = sp.GetService<Framework.Scripting.IServerScriptStore>();
            var scriptService = sp.GetService<Framework.Scripting.ServerScriptExecutionService>();
            var scriptList = scriptStore is not null && scriptService is { IsEnabled: true }
                ? (await scriptStore.ListAsync(user.TenantId, http.RequestAborted))
                    .Where(s => s.IsActive && s.ScriptType == Framework.Scripting.Abstractions.ServerScriptType.Api && !string.IsNullOrEmpty(s.ApiMethod))
                    // Only list scripts this caller is allowed to invoke.
                    .Where(s => Framework.Scripting.ServerScriptExecutionService.CanInvoke(s, user))
                    .Where(s => !viaKey || ApiScopes.Allows(granted, $"method:{s.ApiMethod}"))
                    .Select(s => new { name = s.ApiMethod!, description = s.Name, roles = s.AllowedRoles, parameters = (IReadOnlyList<Framework.Api.ApiMethodParam>)[], endpoint = $"/api/method/{s.ApiMethod}" })
                : [];

            return Results.Ok(staticList.Concat(scriptList));
        })));

        api.MapPost("/method/{name}", (HttpContext http, string name) => Run(http, $"method:{name}", async (user, sp) =>
        {
            JsonElement? body = null;
            if (http.Request.ContentLength is > 0 || http.Request.Headers.TransferEncoding.Count > 0)
            {
                using var doc = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted);
                body = doc.RootElement.Clone();
            }

            var registry = sp.GetRequiredService<ApiMethodRegistry>();
            if (registry.Find(name) is not null)
            {
                var result = await registry.InvokeAsync(user, name, body, sp, http.RequestAborted);
                return Results.Ok(new { data = result });
            }

            var scriptService = sp.GetService<Framework.Scripting.ServerScriptExecutionService>();
            if (scriptService is not null)
            {
                // Found = an active script with this name exists (its result may legitimately be null).
                // The script's AllowedRoles are enforced inside ExecuteApiAsync (403 via PermissionDeniedException).
                var scriptResult = await scriptService.ExecuteApiAsync(user, name, body, http.RequestAborted);
                if (scriptResult.Found)
                {
                    return Results.Ok(new { data = scriptResult.Data });
                }
            }

            throw new KeyNotFoundException($"API method '{name}' not found.");
        }));

        // Klien API (bearer token): POST /api/report-templates/{id}/generate  { "parameters": { "Periode": "2026-10-01" } }
        api.MapPost("/report-templates/{id}/generate", (HttpContext http, string id, GenerateReportBody? body) => Run(http, $"report:{id}", async (user, sp) =>
        {
            try
            {
                var output = await sp.GetRequiredService<ReportTemplateService>().GenerateAsync(user, id, body?.Parameters ?? new Dictionary<string, string?>(), http.RequestAborted);
                return Results.File(output.Content, output.ContentType, output.FileName);
            }
            catch (Exception ex) when (ex is TemplateException or Framework.Dashboards.QueryRejectedException or Framework.Dashboards.ReportingUnavailableException)
            {
                return Problem(400, "Laporan tidak bisa dibuat", ex.Message);
            }
        }));

        // ---------- Autentikasi API ----------
        api.MapPost("/auth/login", async (LoginBody body, SignInManager<UserAccount> signIn) =>
        {
            // Respons token (access_token, expires_in, refresh_token) ditulis langsung oleh handler bearer token.
            signIn.AuthenticationScheme = IdentityConstants.BearerScheme;
            var result = await signIn.PasswordSignInAsync(body.UserName ?? "", body.Password ?? "", isPersistent: false, lockoutOnFailure: true);
            if (result.RequiresTwoFactor)
            {
                // Same request, second factor: an authenticator code or a recovery code (the Identity API convention).
                if (!string.IsNullOrWhiteSpace(body.TwoFactorCode))
                    result = await signIn.TwoFactorAuthenticatorSignInAsync(Framework.Web.Identity.TwoFactorSetup.Normalize(body.TwoFactorCode), isPersistent: false, rememberClient: false);
                else if (!string.IsNullOrWhiteSpace(body.TwoFactorRecoveryCode))
                    result = await signIn.TwoFactorRecoveryCodeSignInAsync(body.TwoFactorRecoveryCode);
                else
                    return Results.Problem(statusCode: 401, title: "Two-factor code required",
                        detail: "This account uses two-factor authentication. Send the password again with twoFactorCode (6 digits from the authenticator app) or twoFactorRecoveryCode.",
                        extensions: new Dictionary<string, object?> { ["requiresTwoFactor"] = true });
            }
            if (result.Succeeded) return Results.Empty;
            return result.IsLockedOut ? Problem(423, "Account locked", "Too many failed attempts. Try again later.")
                : Problem(401, "Login failed", "Invalid username or password, or account is disabled.");
        }).AllowAnonymous();

        // Access tokens expire after 1 hour. Clients (e.g., ESS mobile app) exchange refresh_token for a new token pair without a password.
        // Refresh tokens are automatically invalidated when the password changes (security stamp) or the account is disabled/locked.
        api.MapPost("/auth/refresh", async (RefreshBody body, SignInManager<UserAccount> signIn,
            Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.BearerToken.BearerTokenOptions> bearer, TimeProvider clock) =>
        {
            var protector = bearer.Get(IdentityConstants.BearerScheme).RefreshTokenProtector;
            var ticket = string.IsNullOrWhiteSpace(body.RefreshToken) ? null : protector.Unprotect(body.RefreshToken);
            if (ticket?.Properties?.ExpiresUtc is not { } expires || clock.GetUtcNow() >= expires
                || await signIn.ValidateSecurityStampAsync(ticket.Principal) is not { } account
                || !await signIn.CanSignInAsync(account)
                || await signIn.UserManager.IsLockedOutAsync(account))
                return Problem(401, "Refresh failed", "The refresh token is invalid or expired. Log in again.");
            var principal = await signIn.CreateUserPrincipalAsync(account);
            return Results.SignIn(principal, authenticationScheme: IdentityConstants.BearerScheme);
        }).AllowAnonymous();

        api.MapPost("/auth/forgot-password", async (ForgotPasswordBody body, IServiceProvider sp, HttpContext http) =>
        {
            var identifier = (body.Identifier ?? body.Email ?? "").Trim();
            if (string.IsNullOrWhiteSpace(identifier))
                return Problem(400, "Validation error", "Username or email is required.");

            var repo = sp.GetRequiredService<IUserAccountRepository>();
            var users = sp.GetRequiredService<UserManager<UserAccount>>();
            var queue = sp.GetRequiredService<IEmailQueue>();
            // Sourced before looking up user: if configuration is invalid, all requests fail consistently,
            // preventing responses from leaking whether an account exists.
            var baseUrl = sp.GetRequiredService<PublicUrlResolver>().GetBaseUrl(http.Request);

            var user = await repo.FindByNormalizedEmailAsync(identifier.ToUpperInvariant(), http.RequestAborted)
                       ?? await repo.FindByNormalizedUserNameAsync(identifier.ToUpperInvariant(), http.RequestAborted);

            if (user is not null && user.IsActive && !string.IsNullOrWhiteSpace(user.Email))
            {
                var token = await users.GeneratePasswordResetTokenAsync(user);
                var resetLink = PasswordResetLink.Build(baseUrl, user.Id, token);

                var template = "Hello {{FullName}},\n\nA password reset was requested for your account ({{UserName}}).\nClick the link below to set a new password:\n\n{{ResetLink}}\n\nThis single-use link is valid for 24 hours. If you did not request this, please ignore this email.";
                var bodyText = EmailTemplateEngine.Render(template, new Dictionary<string, string?>
                {
                    ["FullName"] = user.FullName,
                    ["UserName"] = user.UserName,
                    ["ResetLink"] = resetLink
                });

                var emailMsg = new EmailMessage
                {
                    To = [user.Email],
                    Subject = "Reset Your FrogFrame Password",
                    BodyHtml = $"<p>Hello <b>{WebUtility.HtmlEncode(user.FullName)}</b>,</p><p>A password reset was requested for your account (<code>{WebUtility.HtmlEncode(user.UserName)}</code>).</p><p><a href=\"{WebUtility.HtmlEncode(resetLink)}\" style=\"display:inline-block;padding:10px 16px;background:#2563eb;color:#ffffff;text-decoration:none;border-radius:6px;\">Reset Password</a></p><p>Or copy this URL into your browser:<br/><a href=\"{WebUtility.HtmlEncode(resetLink)}\">{WebUtility.HtmlEncode(resetLink)}</a></p><p><small>This single-use link is valid for 24 hours. If you did not request this, please ignore this email.</small></p>",
                    BodyText = bodyText
                };

                await queue.QueueAsync(user.TenantId, emailMsg, idempotencyKey: PasswordResetLink.IdempotencyKey(user.Id, token), ct: http.RequestAborted);
            }

            return Results.Ok(new { message = "If the account exists and has a valid email address, password reset instructions have been sent." });
        }).AllowAnonymous();

        api.MapPost("/auth/reset-password", async (ResetPasswordBody body, UserManager<UserAccount> users) =>
        {
            if (string.IsNullOrWhiteSpace(body.UserId) || string.IsNullOrWhiteSpace(body.Token) || string.IsNullOrWhiteSpace(body.NewPassword))
                return Problem(400, "Validation error", "UserId, token, and newPassword are required.");

            var user = await users.FindByIdAsync(body.UserId);
            if (user is null || !user.IsActive)
                return Problem(400, "Reset failed", "Invalid user or reset token has expired.");

            var result = await users.ResetPasswordAsync(user, body.Token, body.NewPassword);
            if (result.Succeeded)
                return Results.Ok(new { success = true, message = "Password has been successfully reset. You may now log in with your new password." });

            var errors = string.Join("; ", result.Errors.Select(e => e.Description));
            return Problem(400, "Reset failed", errors);
        }).AllowAnonymous();

        // Changing one's own password from an app. New accounts with a default password can do nothing else first: every other
        // API answers 403 with code "password_change_required". Returns a new token pair; refresh tokens issued before stop working.
        api.MapPost("/auth/change-password", (HttpContext http, ChangePasswordBody body) => Run(http, async (user, sp) =>
        {
            var signIn = sp.GetRequiredService<SignInManager<UserAccount>>();
            var account = await signIn.UserManager.FindByIdAsync(user.Id);
            if (account is null || !account.IsActive) return Problem(401, "Not authenticated", "Log in again.");
            var problems = await PasswordChange.ChangeAsync(signIn.UserManager, sp.GetRequiredService<IConfiguration>(), account, body.CurrentPassword, body.NewPassword);
            if (problems.Count > 0) throw new ValidationFailedException(problems);
            return Results.SignIn(await signIn.CreateUserPrincipalAsync(account), authenticationScheme: IdentityConstants.BearerScheme);
        }));

        api.MapGet("/auth/me", (HttpContext http) => ClaimsUserMapper.ToUserContext(http.User) is { } u
            ? Results.Ok(u) : Problem(401, "Not authenticated", "No valid session or token found."));

        // ---------- Metadata ----------
        api.MapGet("/meta/{doctype}", (HttpContext http, string doctype) => Run(http, $"doc:{doctype}:read", (user, sp) =>
        {
            var meta = sp.GetRequiredService<IMetadataProvider>().Current.Get(doctype);
            var perms = sp.GetRequiredService<IPermissionService>();
            perms.Demand(user, meta, DocActions.Read);
            return Task.FromResult(Results.Ok(new
            {
                meta.Name, meta.Version, meta.Title, meta.Def.IsChild, meta.Def.Workflow,
                fields = meta.Fields.Where(f => perms.CanReadField(user, meta, f)).Select(f => f.Def),
                meta.Def.ListView, meta.Def.Rules,
                can = DocActions.All.Where(a => perms.Can(user, meta, a)),
            }));
        }));

        api.MapGet("/meta/{doctype}/versions", (HttpContext http, string doctype) => Run(http, (user, sp) =>
        {
            RequireRole(user, UserContext.SystemManager);
            return Task.FromResult(Results.Ok(sp.GetRequiredService<IMetadataProvider>().History(doctype)
                .Select(v => new { v.Version, status = v.Status.ToString(), v.PublishedBy, v.PublishedAt, v.Changes })));
        }));

        api.MapGet("/meta/{doctype}/versions/{version:int}", (HttpContext http, string doctype, int version) => Run(http, (user, sp) =>
        {
            RequireRole(user, UserContext.SystemManager);
            var v = sp.GetRequiredService<IMetadataProvider>().History(doctype).FirstOrDefault(x => x.Version == version)
                ?? throw new DocumentNotFoundException("Metadata version", $"{doctype} v{version}");
            return Task.FromResult(Results.Ok(v.Def));
        }));

        api.MapPost("/admin/metadata/preview", (HttpContext http, JsonElement body) => Run(http, (user, sp) =>
        {
            RequireRole(user, UserContext.SystemManager);
            var def = MetadataJson.ParseDocType(body.GetRawText());
            return Task.FromResult(Results.Ok(sp.GetRequiredService<MetadataRegistry>().Preview(def, sp.GetRequiredService<RoleCatalog>().Scope(user.TenantId))));
        }));

        api.MapPost("/admin/metadata/publish", (HttpContext http, JsonElement body, bool acknowledgeRisk, int? expectedCustomizationVersion) => Run(http, async (user, sp) =>
        {
            RequireRole(user, UserContext.SystemManager);
            // Metadata is shared by all tenants: with several tenants only platform administrators may change it.
            if (sp.GetService<Framework.Web.Tenancy.MetadataEditPolicy>() is { } policy) await policy.DemandAsync(user, http.RequestAborted);
            var def = MetadataJson.ParseDocType(body.GetRawText());
            var registry = sp.GetRequiredService<MetadataRegistry>();
            var v = registry.Publish(def, user.Id, acknowledgeRisk, sp.GetRequiredService<RoleCatalog>().Scope(user.TenantId), expectedCustomizationVersion);
            return Results.Ok(new { v.DocType, v.Version, v.Changes, customizationVersion = registry.IsAppOwned(v.DocType) ? registry.CustomizationVersion(v.DocType) : (int?)null });
        }));

        // ---------- Add-ons (docs/guides/add-ons.md) ----------
        // Access is checked in AddonService: metadata editors install and remove, System Managers switch on for their tenant.
        api.MapGet("/admin/addons", (Delegate)((HttpContext http) => Run(http, async (user, sp) =>
            Results.Ok((await sp.GetRequiredService<Framework.Addons.AddonService>().ListAsync(user, http.RequestAborted)).Select(a => new
            {
                a.Addon.Id, a.Addon.Package.Name, a.Addon.Version, a.Addon.Status, active = a.Here?.Active == true, tenantVersion = a.Here?.Version, error = a.Here?.Error, a.ActiveTenants,
            })))));

        api.MapGet("/admin/addons/{id}/package", (HttpContext http, string id) => Run(http, async (user, sp) =>
        {
            var addon = await sp.GetRequiredService<Framework.Addons.AddonService>().GetAsync(user, id, http.RequestAborted);
            return Results.File(Framework.Addons.AddonJson.Write(addon.Package), "application/json", $"{addon.Id}-{addon.Version}{Framework.Addons.AddonPackage.FileExtension}");
        }));

        api.MapPost("/admin/addons/check", (HttpContext http) => Run(http, async (user, sp) =>
        {
            RequireRole(user, UserContext.SystemManager);
            var check = await sp.GetRequiredService<Framework.Addons.AddonService>().CheckAsync(user, await ReadAddonAsync(http), http.RequestAborted);
            return Results.Ok(new { check.Package.Id, check.Package.Version, installedVersion = check.Current?.Version, check.Ok, check.NeedsConfirmation, check.Errors, check.Warnings, check.Changes });
        }));

        // Body: the package file. For build pipelines: check, install on staging, then the same file on production.
        api.MapPost("/admin/addons/install", (HttpContext http, bool? confirm) => Run(http, async (user, sp) =>
        {
            RequireRole(user, UserContext.SystemManager);
            var package = await ReadAddonAsync(http);
            var tenants = await sp.GetRequiredService<Framework.Addons.AddonService>().InstallAsync(user, package, confirm == true, http.RequestAborted);
            return Results.Ok(new { package.Id, package.Version, tenants = tenants.Select(AddonResult) });
        }));

        api.MapPost("/admin/addons/{id}/activate", (HttpContext http, string id, bool? overwrite) => Run(http, async (user, sp) =>
            Results.Ok(AddonResult(new(user.TenantId, await sp.GetRequiredService<Framework.Addons.AddonService>().ActivateAsync(user, id, overwrite == true, http.RequestAborted))))));

        api.MapPost("/admin/addons/{id}/deactivate", (HttpContext http, string id) => Run(http, async (user, sp) =>
        {
            await sp.GetRequiredService<Framework.Addons.AddonService>().DeactivateAsync(user, id, http.RequestAborted);
            return Results.NoContent();
        }));

        api.MapDelete("/admin/addons/{id}", (HttpContext http, string id) => Run(http, async (user, sp) =>
            Results.Ok(new { id, tenants = (await sp.GetRequiredService<Framework.Addons.AddonService>().RemoveAsync(user, id, http.RequestAborted)).Select(AddonResult) })));

        // ---------- Data ----------
        api.MapGet("/data/{doctype}", (HttpContext http, string doctype, string? search, string? sort, string? dir, int? page, int? pageSize, string? filters) =>
            Run(http, $"doc:{doctype}:list", async (user, sp) =>
            {
                RequireApi(sp, doctype, "list");
                var parsed = ParseFilters(filters);
                var cappedPageSize = pageSize is > 0 ? Math.Min(pageSize.Value, 100) : 0;
                var res = await Docs(sp).ListAsync(user, doctype, new ListRequest(parsed, search, sort, dir, page ?? 1, cappedPageSize), http.RequestAborted);
                return Results.Ok(res);
            }));

        api.MapGet("/data/{doctype}/export.{format:regex(^(xlsx|csv)$)}", (HttpContext http, string doctype, string format, string? search, string? sort, string? dir, string? filters) =>
            Run(http, $"doc:{doctype}:list", async (user, sp) =>
            {
                var parsed = ParseFilters(filters);
                var output = await Docs(sp).ExportListAsync(user, doctype, format, new ListRequest(parsed, search, sort, dir), ct: http.RequestAborted);
                http.Response.Headers["X-Content-Type-Options"] = "nosniff";
                http.Response.Headers.CacheControl = "no-store";
                return Results.File(output.Content, output.ContentType, output.FileName);
            }));

        api.MapGet("/data/{doctype}/{name}", (HttpContext http, string doctype, string name) => Run(http, $"doc:{doctype}:read", async (user, sp) =>
        {
            RequireApi(sp, doctype, "read");
            var doc = await Docs(sp).GetAsync(user, doctype, name, http.RequestAborted);
            http.Response.Headers.ETag = $"\"{doc.Version}\"";
            return Results.Ok(ToDto(doc));
        }));

        api.MapPost("/data/{doctype}", (HttpContext http, string doctype, Dictionary<string, JsonElement> body) => Run(http, $"doc:{doctype}:create", async (user, sp) =>
        {
            RequireApi(sp, doctype, "create");
            var doc = await Docs(sp).InsertAsync(user, doctype, ToPayload(body), http.RequestAborted);
            return Results.Created($"/api/data/{doctype}/{doc.Name}", ToDto(doc));
        }));

        api.MapMethods("/data/{doctype}/{name}", ["PATCH"], (HttpContext http, string doctype, string name, Dictionary<string, JsonElement> body) => Run(http, $"doc:{doctype}:update", async (user, sp) =>
        {
            RequireApi(sp, doctype, "update");
            var doc = await Docs(sp).UpdateAsync(user, doctype, name, IfMatch(http), ToPayload(body), http.RequestAborted);
            http.Response.Headers.ETag = $"\"{doc.Version}\"";
            return Results.Ok(ToDto(doc));
        }));

        api.MapDelete("/data/{doctype}/{name}", (HttpContext http, string doctype, string name) => Run(http, $"doc:{doctype}:delete", async (user, sp) =>
        {
            RequireApi(sp, doctype, "delete");
            await Docs(sp).DeleteAsync(user, doctype, name, IfMatch(http), http.RequestAborted);
            return Results.NoContent();
        }));

        api.MapGet("/trash", (HttpContext http, string? doctype, string? search, int? skip, int? take) =>
            Run(http, string.IsNullOrWhiteSpace(doctype) ? "doc:*:list" : $"doc:{doctype}:list", async (user, sp) =>
            {
                if (!string.IsNullOrWhiteSpace(doctype)) RequireApi(sp, doctype, "list");
                var res = await Docs(sp).ListDeletedAsync(user, doctype, search, skip ?? 0, take ?? 50, http.RequestAborted);
                return Results.Ok(new
                {
                    items = res.Items.Select(d => new
                    {
                        name = d.Name,
                        doctype = d.DocType,
                        owner = d.Owner,
                        version = d.Version,
                        deleted_at = d.DeletedAt,
                        deleted_by = d.DeletedBy
                    }),
                    total = res.Total,
                    capped = res.TotalCapped
                });
            }));

        api.MapPost("/trash/{doctype}/{name}/restore", (HttpContext http, string doctype, string name) =>
            Run(http, $"doc:{doctype}:delete", async (user, sp) =>
            {
                RequireApi(sp, doctype, "delete");
                var doc = await Docs(sp).RestoreAsync(user, doctype, name, IfMatch(http), http.RequestAborted);
                http.Response.Headers.ETag = $"\"{doc.Version}\"";
                return Results.Ok(ToDto(doc));
            }));

        api.MapDelete("/trash/{doctype}/{name}", (HttpContext http, string doctype, string name) =>
            Run(http, $"doc:{doctype}:delete", async (user, sp) =>
            {
                RequireApi(sp, doctype, "delete");
                await Docs(sp).PurgeAsync(user, doctype, name, IfMatch(http), http.RequestAborted);
                return Results.NoContent();
            }));

        api.MapPost("/data/{doctype}/{name}/actions/{action}", (HttpContext http, string doctype, string name, string action, ActionBody? body) => Run(http, $"doc:{doctype}:action", async (user, sp) =>
        {
            RequireApi(sp, doctype, "action");
            var doc = await Docs(sp).RunActionAsync(user, doctype, name, action, IfMatch(http), body?.Comment, http.RequestAborted);
            http.Response.Headers.ETag = $"\"{doc.Version}\"";
            return Results.Ok(ToDto(doc));
        }));

        // Rename is gated by the DocType's document.allowRename and needs both write and delete permission;
        // "write" here is only the API-surface gate, matching the other data-modifying endpoints.
        api.MapPost("/data/{doctype}/{name}/rename", (HttpContext http, string doctype, string name, RenameBody body) => Run(http, $"doc:{doctype}:write", async (user, sp) =>
        {
            RequireApi(sp, doctype, "write");
            var doc = await Docs(sp).RenameAsync(user, doctype, name, body.NewName ?? "", IfMatch(http), http.RequestAborted);
            http.Response.Headers.ETag = $"\"{doc.Version}\"";
            // The document now lives at a different URL, and a client holding the old one has to follow it.
            http.Response.Headers.Location = $"/api/data/{Uri.EscapeDataString(doctype)}/{Uri.EscapeDataString(doc.Name)}";
            return Results.Ok(ToDto(doc));
        }));

        api.MapGet("/data/{doctype}/{name}/audit", (HttpContext http, string doctype, string name) => Run(http, $"doc:{doctype}:read", async (user, sp) =>
        {
            RequireApi(sp, doctype, "read");
            return Results.Ok(await Docs(sp).GetAuditAsync(user, doctype, name, http.RequestAborted));
        }));

        api.MapPost("/data/{doctype}/{name}/comments", (HttpContext http, string doctype, string name, ActionBody body) => Run(http, $"doc:{doctype}:comment", async (user, sp) =>
        {
            RequireApi(sp, doctype, "read");
            var entry = await Docs(sp).AddCommentAsync(user, doctype, name, body.Comment ?? "", http.RequestAborted);
            return Results.Created($"/api/data/{doctype}/{name}/audit", entry);
        }));

        // ---------- Background jobs (long imports, bulk actions) ----------
        api.MapGet("/jobs/me", (HttpContext http, bool? all) => Run(http, async (user, sp) =>
            Results.Ok(await Jobs(sp).ListAsync(user, all ?? false, ct: http.RequestAborted))));
        api.MapGet("/jobs/{id:guid}", (HttpContext http, Guid id) => Run(http, async (user, sp) =>
            Results.Ok(await Jobs(sp).GetAsync(user, id, http.RequestAborted))));
        api.MapPost("/jobs/{id:guid}/cancel", (HttpContext http, Guid id) => Run(http, async (user, sp) =>
            Results.Ok(new { cancelled = await Jobs(sp).CancelAsync(user, id, http.RequestAborted) })));
        api.MapPost("/jobs/{id:guid}/run-again", (HttpContext http, Guid id) => Run(http, async (user, sp) =>
        {
            var task = await Jobs(sp).RunAgainAsync(user, id, http.RequestAborted);
            return Results.Accepted($"/api/jobs/{task.Id}", task);
        }));
        api.MapGet("/jobs/{id:guid}/output", (HttpContext http, Guid id) => Run(http, async (user, sp) =>
        {
            var (content, name) = await Jobs(sp).OutputAsync(user, id, http.RequestAborted);
            var type = name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
                : name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? "text/csv" : "application/octet-stream";
            return Results.File(content, type, name);
        }));
        // Submit / cancel / delete many documents in the background; returns 202 with the job.
        api.MapPost("/data/{doctype}/bulk", (HttpContext http, string doctype, BulkJobBody body) => Run(http, $"doc:{doctype}:action", async (user, sp) =>
        {
            RequireApi(sp, doctype, "action");
            var task = await Framework.Tasks.BulkActionTaskHandler.EnqueueAsync(Jobs(sp), user,
                new Framework.Tasks.BulkActionTaskPayload(doctype, body.Action ?? "", body.Names?.ToList() ?? [], body.Comment), http.RequestAborted);
            return Results.Accepted($"/api/jobs/{task.Id}", task);
        }));

        // ---------- Tags, bookmarks, follow ----------
        api.MapGet("/data/{doctype}/{name}/social", (HttpContext http, string doctype, string name) => Run(http, $"doc:{doctype}:read", async (user, sp) =>
        {
            RequireApi(sp, doctype, "read");
            return Results.Ok(await Social(sp).StateAsync(user, doctype, name, http.RequestAborted));
        }));
        api.MapPost("/data/{doctype}/{name}/tags", (HttpContext http, string doctype, string name, TagBody body) => Run(http, $"doc:{doctype}:update", async (user, sp) =>
        {
            RequireApi(sp, doctype, "read");
            return Results.Ok(await Social(sp).AddTagAsync(user, doctype, name, body.Tag ?? "", http.RequestAborted));
        }));
        api.MapDelete("/data/{doctype}/{name}/tags/{tag}", (HttpContext http, string doctype, string name, string tag) => Run(http, $"doc:{doctype}:update", async (user, sp) =>
        {
            RequireApi(sp, doctype, "read");
            return Results.Ok(await Social(sp).RemoveTagAsync(user, doctype, name, tag, http.RequestAborted));
        }));
        api.MapGet("/tags/{doctype}", (HttpContext http, string doctype, string? prefix) => Run(http, $"doc:{doctype}:list", async (user, sp) =>
        {
            RequireApi(sp, doctype, "list");
            return Results.Ok(await Social(sp).TagSuggestionsAsync(user, doctype, prefix, ct: http.RequestAborted));
        }));
        foreach (var (path, bookmark) in new[] { ("bookmark", true), ("follow", false) })
        {
            api.MapPut($"/data/{{doctype}}/{{name}}/{path}", (HttpContext http, string doctype, string name) => Run(http, $"doc:{doctype}:read", async (user, sp) =>
            {
                RequireApi(sp, doctype, "read");
                var on = bookmark ? await Social(sp).SetBookmarkAsync(user, doctype, name, true, http.RequestAborted)
                                  : await Social(sp).SetFollowAsync(user, doctype, name, true, http.RequestAborted);
                return Results.Ok(new { on });
            }));
            api.MapDelete($"/data/{{doctype}}/{{name}}/{path}", (HttpContext http, string doctype, string name) => Run(http, $"doc:{doctype}:read", async (user, sp) =>
            {
                RequireApi(sp, doctype, "read");
                var on = bookmark ? await Social(sp).SetBookmarkAsync(user, doctype, name, false, http.RequestAborted)
                                  : await Social(sp).SetFollowAsync(user, doctype, name, false, http.RequestAborted);
                return Results.Ok(new { on });
            }));
        }
        // Explicit Func<HttpContext, Task<IResult>> casts: a bare (HttpContext) => Task<IResult> lambda binds as a
        // RequestDelegate, which discards the IResult (empty 200 response).
        api.MapGet("/bookmarks/me", (Func<HttpContext, Task<IResult>>)(http => Run(http, async (user, sp) =>
            Results.Ok(await Social(sp).BookmarksAsync(user, http.RequestAborted)))));
        api.MapGet("/following/me", (Func<HttpContext, Task<IResult>>)(http => Run(http, async (user, sp) =>
            Results.Ok(await Social(sp).FollowingAsync(user, http.RequestAborted)))));

        // ---------- Assignments (ToDo / My Tasks) ----------
        api.MapGet("/assignments/me", (HttpContext http, string? status, bool? overdue, bool? dueToday, string? search, int? skip, int? take) =>
            Run(http, async (user, sp) =>
            {
                Framework.Assignments.AssignmentStatus? parsedStatus = Framework.Assignments.AssignmentStatus.Open;
                if (!string.IsNullOrWhiteSpace(status))
                {
                    if (string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
                        parsedStatus = null;
                    else if (Enum.TryParse<Framework.Assignments.AssignmentStatus>(status, true, out var s))
                        parsedStatus = s;
                    else
                        throw new InvalidPayloadException($"Unknown assignment status '{status}'.");
                }
                var items = await Assignments(sp).ListMyTasksAsync(user, parsedStatus, overdue ?? false, dueToday ?? false, search, skip ?? 0, take ?? 50, http.RequestAborted);
                return Results.Ok(items);
            }));

        api.MapGet("/assignments/me/counts", (Func<HttpContext, Task<IResult>>)(http => Run(http, async (user, sp) =>
            Results.Ok(await Assignments(sp).CountMyTasksAsync(user, http.RequestAborted)))));

        api.MapGet("/data/{doctype}/{name}/assignments", (HttpContext http, string doctype, string name) => Run(http, $"doc:{doctype}:read", async (user, sp) =>
        {
            RequireApi(sp, doctype, "read");
            return Results.Ok(await Assignments(sp).ListForDocumentAsync(user, doctype, name, http.RequestAborted));
        }));

        api.MapPost("/data/{doctype}/{name}/assignments", (HttpContext http, string doctype, string name, AssignBody body) => Run(http, $"doc:{doctype}:read", async (user, sp) =>
        {
            RequireApi(sp, doctype, "read");
            DateOnly? dueDate = null;
            if (!string.IsNullOrWhiteSpace(body.DueDate))
                dueDate = Framework.Assignments.AssignmentFormat.ParseDate(body.DueDate) ?? throw new InvalidPayloadException("dueDate must be yyyy-MM-dd.");
            var priority = Framework.Assignments.AssignmentPriority.Medium;
            if (!string.IsNullOrWhiteSpace(body.Priority) && !Enum.TryParse(body.Priority, true, out priority))
                throw new InvalidPayloadException($"Unknown priority '{body.Priority}'.");
            var created = await Assignments(sp).AssignAsync(user, doctype, name, body.Assignees ?? [], dueDate, priority, body.Description, http.RequestAborted);
            return Results.Created($"/api/data/{doctype}/{name}/assignments", created);
        }));

        api.MapPost("/assignments/{id:guid}/complete", (HttpContext http, Guid id, AssignmentCloseBody? body) => Run(http, async (user, sp) =>
            Results.Ok(await Assignments(sp).CompleteAsync(user, id, body?.Note, http.RequestAborted))));

        api.MapPost("/assignments/{id:guid}/cancel", (HttpContext http, Guid id, AssignmentCloseBody? body) => Run(http, async (user, sp) =>
            Results.Ok(await Assignments(sp).CancelAsync(user, id, body?.Note, http.RequestAborted))));

        api.MapMethods("/assignments/{id:guid}", ["PATCH"], (HttpContext http, Guid id, AssignmentPatchBody body) => Run(http, async (user, sp) =>
        {
            DateOnly? dueDate = null;
            if (body.UpdateDueDate && !string.IsNullOrWhiteSpace(body.DueDate))
                dueDate = Framework.Assignments.AssignmentFormat.ParseDate(body.DueDate) ?? throw new InvalidPayloadException("dueDate must be yyyy-MM-dd.");
            Framework.Assignments.AssignmentPriority? priority = null;
            if (!string.IsNullOrWhiteSpace(body.Priority))
            {
                if (!Enum.TryParse<Framework.Assignments.AssignmentPriority>(body.Priority, true, out var p))
                    throw new InvalidPayloadException($"Unknown priority '{body.Priority}'.");
                priority = p;
            }
            var req = new Framework.Assignments.UpdateAssignmentRequest(dueDate, body.UpdateDueDate, priority, body.AssignedTo, body.Description, body.UpdateDescription);
            return Results.Ok(await Assignments(sp).UpdateAsync(user, id, req, http.RequestAborted));
        }));

        // ?doctype=…&field=… (opsional): terapkan filter Link dari field asal, mis. hanya akun daun untuk baris jurnal.
        api.MapGet("/links/{target}", (HttpContext http, string target, string? q, string? doctype, string? field) => Run(http, $"doc:{target}:list", async (user, sp) =>
            Results.Ok(await Docs(sp).SearchLinkAsync(user, target, q, http.RequestAborted, doctype, field))));

        // ---------- Report ----------
        api.MapGet("/reports/{name}", (HttpContext http, string name) => Run(http, async (user, sp) =>
            Results.Ok(await sp.GetRequiredService<ReportService>().RunAsync(user, name, QueryDict(http), http.RequestAborted))));

        api.MapGet("/reports/{name}/export.csv", (HttpContext http, string name) => Run(http, async (user, sp) =>
        {
            var csv = await sp.GetRequiredService<ReportService>().ExportCsvAsync(user, name, QueryDict(http), http.RequestAborted);
            return Results.File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv", $"{name}.csv");
        }));

        // ---------- Cetak ----------
        api.MapGet("/print/{doctype}/{name}/pdf", (HttpContext http, string doctype, string name, bool? inline, string? format, string? lang) => Run(http, $"doc:{doctype}:read", async (user, sp) =>
        {
            var model = await sp.GetRequiredService<PrintService>().BuildAsync(user, doctype, name, format, lang, http.RequestAborted);
            var cache = sp.GetService<IMemoryCache>();
            var cacheKey = ("print-pdf", user.TenantId, doctype, name, model.Version, model.VerificationCode, format ?? "", model.FormatName ?? "", model.Language ?? "");
            if (cache is null || !cache.TryGetValue(cacheKey, out byte[]? pdf) || pdf is null)
            {
                var html = await sp.GetRequiredService<PrintHtmlRenderer>().RenderAsync(model);
                pdf = await sp.GetRequiredService<IPdfRenderer>().RenderAsync(html, http.RequestAborted);
                cache?.Set(cacheKey, pdf, TimeSpan.FromMinutes(5));
            }
            await Docs(sp).LogPrintAsync(user, doctype, name, "PDF", http.RequestAborted);
            return inline == true ? Results.File(pdf, "application/pdf") : Results.File(pdf, "application/pdf", $"{name}.pdf");
        }));

        // Browser extension that attaches the PDF in WhatsApp Web, packed for the address the user works on. Behind a proxy
        // only the scheme can differ from what the server sees, so only that is taken from the page.
        api.MapGet("/whatsapp-extension.zip", (HttpContext http, string? scheme) => Run(http, AnyApiKeyScope, (user, sp) =>
            Task.FromResult(Results.File(Framework.Web.BrowserExtension.ExtensionPackage.Build(
                $"{(scheme is "http" or "https" ? scheme : http.Request.Scheme)}://{http.Request.Host.ToUriComponent()}"), "application/zip", Framework.Web.BrowserExtension.ExtensionPackage.FileName))));

        // ---------- Lampiran Dokumen (Attachments) ----------
        api.MapGet("/data/{doctype}/{name}/attachments", (HttpContext http, string doctype, string name) =>
            Run(http, $"doc:{doctype}:read", async (user, sp) =>
            {
                var attService = sp.GetRequiredService<AttachmentService>();
                var list = await attService.ListAsync(user, doctype, name, http.RequestAborted);
                return Results.Ok(list);
            }));

        api.MapPost("/data/{doctype}/{name}/attachments", async (HttpContext http, string doctype, string name) =>
            await Run(http, $"doc:{doctype}:write", async (user, sp) =>
            {
                var attService = sp.GetRequiredService<AttachmentService>();
                string fileName = "";
                Stream stream;

                if (http.Request.HasFormContentType)
                {
                    var form = await http.Request.ReadFormAsync(http.RequestAborted);
                    var file = form.Files.FirstOrDefault();
                    if (file is null) return Problem(400, "Validation error", "No file found in multipart upload.");
                    fileName = file.FileName;
                    stream = file.OpenReadStream();
                }
                else
                {
                    fileName = http.Request.Headers["X-File-Name"].FirstOrDefault()
                               ?? http.Request.Query["fileName"].FirstOrDefault()
                               ?? "attachment";
                    stream = http.Request.Body;
                }

                var isPrivate = true;
                if (bool.TryParse(http.Request.Query["isPrivate"], out var p)) isPrivate = p;

                var record = await attService.UploadAsync(user, doctype, name, fileName, stream, isPrivate, http.RequestAborted);
                return Results.Created($"/files/attachment/{record.Id}", record);
            }));

        api.MapDelete("/data/{doctype}/{name}/attachments/{id}", (HttpContext http, string doctype, string name, string id) =>
            Run(http, $"doc:{doctype}:write", async (user, sp) =>
            {
                var attService = sp.GetRequiredService<AttachmentService>();
                await attService.DeleteAsync(user, id, http.RequestAborted);
                return Results.NoContent();
            }));

        // ---------- OpenAPI document (/openapi/v1.json) and API explorer (/api-docs) ----------
        app.MapFrogFrameOpenApi();

        return app;
    }

    /// <summary>
    /// Sends a document file after the access checks of <see cref="FileAccessService"/>. Images are always shown
    /// inline (they are used in &lt;img&gt;); PDF only with <paramref name="inline"/> (preview dialog); everything else is a
    /// download with the original name. Files are sandboxed by CSP, except inline PDF: browsers refuse to run their
    /// PDF viewer in a sandboxed document. The bytes were type-checked from their content when uploaded.
    /// </summary>
    private static async Task<IResult> ServeFileAsync(HttpContext http, FileSource source, string id, bool inline)
    {
        var user = ClaimsUserMapper.ToUserContext(http.User);
        if (user is null) return Results.Unauthorized();
        var sp = http.RequestServices;
        FileAccessService.FileContent? file;
        try
        {
            file = await sp.GetRequiredService<FileAccessService>().GetAsync(user, source, id, http.RequestAborted);
        }
        catch (ObjectStorageUnavailableException ex)
        {
            sp.GetService<SystemConnectivityService>()?.ReportException(ex);
            return Problem(503, "SeaweedFS unavailable", SystemConnectivityService.WaitingForSeaweedFsMessage);
        }
        if (file is null) return Results.NotFound();

        var kind = FilePreviewBuilder.KindOf(file.ContentType, file.FileName);
        var showInline = kind == FilePreviewKind.Image || (inline && kind == FilePreviewKind.Pdf);
        var headers = http.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["Content-Security-Policy"] = kind == FilePreviewKind.Pdf && showInline
            ? "default-src 'none'; frame-ancestors 'self'"
            : "default-src 'none'; img-src 'self'; sandbox";
        headers.CacheControl = "private, max-age=300";
        if (!showInline) return Results.File(file.Content, file.ContentType, fileDownloadName: file.FileName);
        headers.ContentDisposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline")
        {
            FileNameStar = file.FileName,
        }.ToString();
        return Results.File(file.Content, file.ContentType);
    }

    public sealed record ActionBody(string? Comment);
    public sealed record RenameBody(string? NewName);
    public sealed record TagBody(string? Tag);
    public sealed record BulkJobBody(string? Action, IReadOnlyList<string>? Names, string? Comment);
    public sealed record AssignBody(IReadOnlyList<string>? Assignees, string? DueDate, string? Priority, string? Description);
    public sealed record AssignmentCloseBody(string? Note);
    public sealed record AssignmentPatchBody(string? DueDate, bool UpdateDueDate, string? Priority, string? AssignedTo, string? Description, bool UpdateDescription);
    public sealed record LoginBody(string? UserName, string? Password, string? TwoFactorCode = null, string? TwoFactorRecoveryCode = null);
    public sealed record RefreshBody(string? RefreshToken);
    public sealed record ForgotPasswordBody(string? Identifier, string? Email);
    public sealed record ChangePasswordBody(string? CurrentPassword, string? NewPassword);
    public sealed record ResetPasswordBody(string? UserId, string? Token, string? NewPassword);
    public sealed record GenerateReportBody(Dictionary<string, string?>? Parameters);

    private static DocumentService Docs(IServiceProvider sp) => sp.GetRequiredService<DocumentService>();
    private static Framework.Assignments.AssignmentService Assignments(IServiceProvider sp) => sp.GetRequiredService<Framework.Assignments.AssignmentService>();
    private static Framework.Social.DocSocialService Social(IServiceProvider sp) => sp.GetRequiredService<Framework.Social.DocSocialService>();
    private static Framework.Tasks.BackgroundTaskService Jobs(IServiceProvider sp) => sp.GetRequiredService<Framework.Tasks.BackgroundTaskService>();

    private static void RequireRole(UserContext user, string role)
    {
        if (!user.Roles.Contains(role)) throw new PermissionDeniedException($"Requires role '{role}'.");
    }

    /// <summary>API generik opt-in per DocType (RFC §13).</summary>
    private static void RequireApi(IServiceProvider sp, string doctype, string op)
    {
        if (!sp.GetRequiredService<IMetadataProvider>().Current.TryGet(doctype, out var meta) || meta.Def.IsChild)
            throw new DocumentNotFoundException("DocType", doctype);
        if (!meta.Def.Api.Enabled || !meta.Def.Api.Operations.Contains(op))
            throw new DocumentNotFoundException($"API operation '{op}' for", doctype);
    }

    private static int IfMatch(HttpContext http)
    {
        var raw = http.Request.Headers.IfMatch.FirstOrDefault()?.Trim('"', ' ');
        return int.TryParse(raw, out var v) ? v : throw new InvalidPayloadException("If-Match header containing document version is required");
    }

    private static Dictionary<string, object?> ToPayload(Dictionary<string, JsonElement> body) =>
        body.ToDictionary(kv => kv.Key, kv => (object?)kv.Value);

    private static Dictionary<string, string?> QueryDict(HttpContext http) =>
        http.Request.Query.ToDictionary(kv => kv.Key, kv => (string?)kv.Value.ToString());

    private static object AddonResult(Framework.Addons.AddonTenantResult r) => new { tenant = r.TenantId, r.Error, items = r.Items.Select(i => new { i.Kind, i.Name, outcome = i.Outcome.ToString(), i.Detail }) };

    private static async Task<Framework.Addons.AddonPackage> ReadAddonAsync(HttpContext http)
    {
        using var body = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await http.Request.Body.ReadAsync(buffer, http.RequestAborted)) > 0)
        {
            if (body.Length + read > Framework.Addons.AddonPackage.MaxFileBytes) throw new Framework.Addons.AddonException("The add-on file is too large.");
            body.Write(buffer, 0, read);
        }
        return Framework.Addons.AddonJson.Read(body.ToArray());
    }

    private static List<FilterClause> ParseFilters(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateArray().Select(e =>
            {
                var a = e.EnumerateArray().ToArray();
                if (a.Length != 3) throw new InvalidPayloadException("Filter must be [field, operator, value]");
                object? value = a[2].ValueKind == JsonValueKind.Array
                    ? a[2].EnumerateArray().Select(Scalar).ToList()
                    : Scalar(a[2]);
                return new FilterClause(a[0].GetString()!, a[1].GetString()!, value);
            }).ToList();
        }
        catch (JsonException) { throw new InvalidPayloadException("Parameter filters is not valid JSON"); }
    }

    private static object? Scalar(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => null,
        _ => throw new InvalidPayloadException("Filter value must be a scalar or list of scalars")
    };

    public static Dictionary<string, object?> ToDto(Document d)
    {
        var dto = new Dictionary<string, object?>
        {
            ["name"] = d.Name, ["doctype"] = d.DocType, ["docstatus"] = d.DocStatus, ["workflow_state"] = d.WorkflowState,
            ["owner"] = d.Owner, ["created"] = d.Created, ["modified"] = d.Modified, ["modified_by"] = d.ModifiedBy,
            ["version"] = d.Version, ["schema_version"] = d.SchemaVersion, ["workflow_version"] = d.WorkflowVersion,
            ["amended_from"] = d.AmendedFrom,
        };
        foreach (var (k, v) in d.Data) dto[k] = v;
        return dto;
    }

    /// <summary>
    /// For application endpoints (e.g., an application's mobile API): enforces bearer/cookie authentication, rejects API keys,
    /// and applies standard problem+json exception mapping (422 validation, 403 forbidden, 404 not found, 409 conflict, 500 sanitized).
    /// </summary>
    public static Task<IResult> RunAuthenticated(HttpContext http, Func<UserContext, IServiceProvider, Task<IResult>> action) => Run(http, null, action);

    /// <summary>Returns a standard RFC 7807 (application/problem+json) error response for application endpoints.</summary>
    public static IResult ProblemResult(int status, string title, string detail, IReadOnlyList<FieldError>? errors = null) =>
        Problem(status, title, detail, errors);

    /// <summary>Pemetaan exception → response yang konsisten (application/problem+json).</summary>
    /// <summary>Endpoint tanpa deklarasi cakupan: kunci API ditolak (gagal tertutup).</summary>
    private static Task<IResult> Run(HttpContext http, Func<UserContext, IServiceProvider, Task<IResult>> action) => Run(http, null, action);

    /// <summary>Cakupan khusus: kunci API boleh masuk tanpa dicek di sini (endpoint menyaring sendiri, mis. daftar method).</summary>
    private const string AnyApiKeyScope = "*any";

    private static async Task<IResult> Run(HttpContext http, string? scope, Func<UserContext, IServiceProvider, Task<IResult>> action)
    {
        FrogFrameTelemetry.HttpRequests.Add(1,
            new KeyValuePair<string, object?>("method", http.Request.Method),
            new KeyValuePair<string, object?>("scope", scope ?? "none"));
        // Kunci API: hanya endpoint yang mendeklarasikan cakupan, dan cakupan itu harus diberikan pada kunci.
        if (http.User.FindFirst(Framework.Web.Identity.ApiKeyDefaults.KeyIdClaim) is not null && scope != AnyApiKeyScope)
        {
            if (scope is null) return Problem(403, "API key not allowed", "This endpoint cannot be accessed with an API key.");
            if (!ApiScopes.Allows(http.User.FindAll(Framework.Web.Identity.ApiKeyDefaults.ScopeClaim).Select(c => c.Value), scope))
                return Problem(403, "Out of API key scope", $"This key does not cover '{scope}'.");
        }
        // Identitas dari klaim (cookie atau bearer) yang sudah divalidasi middleware autentikasi.
        var user = ClaimsUserMapper.ToUserContext(http.User);
        if (user is null) return Problem(401, "Not authenticated", "Log in via POST /api/auth/login and send Authorization: Bearer <token> header.");
        // Cookie dikirim otomatis oleh browser → permintaan yang mengubah data wajib memakai bearer token (perlindungan CSRF).
        var authz = http.Request.Headers.Authorization.ToString();
        var viaBearer = authz.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || authz.StartsWith(Framework.Web.Identity.ApiKeyDefaults.Scheme + " ", StringComparison.OrdinalIgnoreCase);
        if (!viaBearer && !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method))
            return Problem(403, "Bearer token required", "Data-modifying APIs must use Authorization: Bearer <token> header, not browser cookies.");
        try { return await action(user, http.RequestServices); }
        catch (ValidationFailedException ex) { return Problem(422, "Validation failed", ex.Message, ex.Errors); }
        catch (PermissionDeniedException ex) { return Problem(403, "Access denied", ex.Message); }
        catch (DocumentNotFoundException ex) { return Problem(404, "Not found", ex.Message); }
        catch (KeyNotFoundException ex) { return Problem(404, "Not found", ex.Message); }
        catch (ConcurrencyException ex) { return Problem(409, "Version conflict", ex.Message); }
        catch (InvalidStateException ex) { return Problem(409, "Invalid document state", ex.Message); }
        catch (LinkedDocumentException ex) { return Problem(409, "Document is linked", ex.Message); }
        catch (InvalidPayloadException ex) { return Problem(400, "Invalid payload", ex.Message, ex.Fields.Select(f => new FieldError(f, "not allowed")).ToList()); }
        catch (MetadataCompilationException ex) { return Problem(422, "Invalid metadata", "Check error list", ex.Errors.Select(e => new FieldError(e.Path, e.Message)).ToList()); }
        catch (JsonException ex) { return Problem(400, "Invalid JSON", ex.Message); }
        catch (PdfUnavailableException ex) { return Problem(501, "PDF unavailable", ex.Message); }
        catch (ObjectStorageUnavailableException ex)
        {
            http.RequestServices.GetService<SystemConnectivityService>()?.ReportException(ex);
            return Problem(503, "SeaweedFS unavailable", SystemConnectivityService.WaitingForSeaweedFsMessage);
        }
        catch (InvalidOperationException ex) { return Problem(409, "Operation rejected", ex.Message); }
        catch (ApiMethodException ex) { return Problem(400, "Request rejected", ex.Message); }
        catch (Framework.Dashboards.QueryRejectedException ex) { return Problem(400, "Query rejected", ex.Message); }
        catch (Framework.Dashboards.ReportingUnavailableException ex) { return Problem(503, "Query feature unavailable", ex.Message); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Jangan bocorkan detail internal (stack, SQL) ke klien API; detail ada di log server.
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Framework.Api").LogError(ex, "API {Method} {Path} failed", http.Request.Method, http.Request.Path);
            FrogFrameTelemetry.HttpErrors.Add(1);
            DatabaseFaults.Record(ex); // deadlock / pool exhaustion counters for the alert rules
            try
            {
                if (http.RequestServices.GetService<IErrorLogStore>() is { } errorStore)
                {
                    var tenantId = user?.TenantId ?? http.Request.Headers["X-Tenant-ID"].FirstOrDefault() ?? "unknown";
                    await errorStore.LogAsync(new ErrorLogEntry
                    {
                        TenantId = tenantId,
                        Timestamp = DateTimeOffset.UtcNow,
                        Method = http.Request.Method,
                        Path = http.Request.Path.Value ?? "",
                        UserId = user?.Id ?? http.User.Identity?.Name,
                        ErrorType = ex.GetType().FullName ?? ex.GetType().Name,
                        Message = ex.Message,
                        StackTrace = ex.StackTrace,
                        Seen = false
                    });
                }
            }
            catch
            {
                // Ignore failure in error logging
            }
            return Problem(500, "Internal error", "An internal error occurred. Contact the administrator with timestamp.");
        }
    }

    /// <summary>CSV UTF-8 (BOM agar Excel membaca huruf dengan benar). Nilai berawalan = + - @ diberi apostrof:
    /// mencegah formula injection saat file dibuka di spreadsheet.</summary>
    private static byte[] Csv(IReadOnlyList<Framework.Dashboards.ResultColumn> cols, IReadOnlyList<object?[]> rows)
    {
        static string Cell(object? v)
        {
            var s = v switch { null => "", decimal d => d.ToString(System.Globalization.CultureInfo.InvariantCulture), bool b => b ? "true" : "false", _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "" };
            if (s.Length > 0 && v is string && "=+-@".Contains(s[0])) s = "'" + s;
            return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(string.Join(",", cols.Select(c => Cell(c.Name))));
        foreach (var r in rows) sb.AppendLine(string.Join(",", r.Select(Cell)));
        return [.. System.Text.Encoding.UTF8.GetPreamble(), .. System.Text.Encoding.UTF8.GetBytes(sb.ToString())];
    }

    private static IResult Problem(int status, string title, string detail, IReadOnlyList<FieldError>? errors = null) =>
        Results.Json(new { type = $"https://httpstatuses.io/{status}", title, status, detail, errors = errors ?? [] },
            statusCode: status, contentType: "application/problem+json");
}
