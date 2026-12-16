using System.Globalization;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Persistence;
using Framework.Security;
using Framework.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Apps.Erp.Ess;

/// <param name="Token">FCM registration token (Android) or APNs device token in hex (iOS).</param>
/// <param name="Platform"><c>android</c>, <c>ios</c> or <c>windows</c>.</param>
public sealed record EssDeviceRequest(string? Token, string? Platform, string? AppVersion, string? DeviceModel);

/// <summary>
/// ESS endpoints for the in-app notification inbox, push devices and expense claims (<c>/api/ess/v1</c>, same group,
/// authentication and rate limits as <see cref="EssEndpoints"/>). Documentation: docs/guides/ess-mobile-api.md sections 14–16.
/// </summary>
public static class EssMobileEndpoints
{
    private static readonly string[] Platforms = ["android", "ios", "windows"];

    public static IEndpointRouteBuilder MapEssMobileApi(this IEndpointRouteBuilder g)
    {
        // ---------------- Announcements ----------------
        g.MapGet("/announcements", (Func<HttpContext, Task<IResult>>)(http => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var tz = sp.GetService<TimeProvider>() ?? TimeProvider.System;
            var m = new Masters(sp.GetRequiredService<IDocumentStore>(), user.TenantId);
            var today = DateOnly.FromDateTime(tz.GetLocalNow().DateTime);
            var items = await Announcements.VisibleAsync(m, emp, today, ct);
            return Results.Ok(new
            {
                items = items.Select(a => new
                {
                    name = a.Name,
                    title = a.Data.Str("title"),
                    body = a.Data.Str("body"),
                    publishFrom = a.Data.Str("publish_from"),
                    publishTo = a.Data.Str("publish_to"),
                    requireAcknowledgment = a.Data.Bool("require_acknowledgment"),
                    acknowledged = Announcements.Acknowledged(a, emp),
                }),
            });
        })));

        g.MapPost("/announcements/{name}/acknowledge", (HttpContext http, string name) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var m = new Masters(sp.GetRequiredService<IDocumentStore>(), user.TenantId);
            var today = DateOnly.FromDateTime((sp.GetService<TimeProvider>() ?? TimeProvider.System).GetLocalNow().DateTime);
            // Only announcements this employee can actually see may be acknowledged.
            var visible = (await Announcements.VisibleAsync(m, emp, today, ct)).FirstOrDefault(a => a.Name == name)
                          ?? throw new DocumentNotFoundException("Announcement", name);
            if (!visible.Data.Bool("require_acknowledgment"))
                throw new ValidationFailedException([new FieldError("name", "This announcement does not need acknowledgment")]);
            var ok = await Announcements.AcknowledgeAsync(sp.GetRequiredService<DocumentService>(), sp.GetRequiredService<IDocumentStore>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System, user.TenantId, name, emp, ct);
            return ok ? Results.Ok(new { name, acknowledged = true }) : Results.Conflict(new { error = "Please try again." });
        }));

        // ---------------- Notifications (inbox of the signed-in user) ----------------
        g.MapGet("/notifications", (HttpContext http, bool? unreadOnly, bool? includeArchived, int? take) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var store = sp.GetRequiredService<INotificationStore>();
            var all = store.ForUser(user.TenantId, user.Id).OrderByDescending(n => n.At).ToList();
            var active = all.Where(n => !n.IsArchived).ToList();
            var pool = includeArchived == true ? all : active;

            var pendingKeys = new HashSet<(string DocType, string DocName)>();
            var hasQueue = false;
            if (sp.GetService<Framework.Documents.DocumentService>() is { } docSvc)
            {
                try
                {
                    var queue = await docSvc.DecisionQueueAsync(user, ct: ct);
                    hasQueue = true;
                    foreach (var (meta, doc, _) in queue)
                        pendingKeys.Add((meta.Def.Name, doc.Name));
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { }
            }

            bool IsActionRequired(Notification n) =>
                !n.IsArchived
                && !string.IsNullOrWhiteSpace(n.DocType)
                && !string.IsNullOrWhiteSpace(n.DocName)
                && (Framework.Web.Inbox.InboxSenderHelpers.IsApprovalPrompt(n)
                    || EssPushDispatcher.TypeOf(n) is "leave_approval" or "claim_approval" or "approval")
                && (!hasQueue || pendingKeys.Contains((n.DocType!, n.DocName!)));

            var selected = pool
                .Where(n => unreadOnly != true || !n.Read)
                .Take(Math.Clamp(take ?? 50, 1, 200))
                .ToList();

            IReadOnlyDictionary<Guid, Framework.Web.Inbox.InboxSender> senders =
                sp.GetService<Framework.Web.Inbox.IInboxSenderResolver>() is { } resolver && selected.Count > 0
                    ? await resolver.ResolveNotificationsAsync(user, selected, ct)
                    : new Dictionary<Guid, Framework.Web.Inbox.InboxSender>();

            var items = selected
                .Select(n => NotificationDto(
                    n,
                    IsActionRequired(n),
                    senders.GetValueOrDefault(n.Id) ?? Framework.Web.Inbox.InboxSenderHelpers.SystemSender))
                .ToList();

            return Results.Ok(new
            {
                unread = active.Count(n => !n.Read),
                actionRequiredCount = active.Count(IsActionRequired),
                archivedCount = all.Count(n => n.IsArchived),
                supportsArchive = store.SupportsArchive,
                items
            });
        }));

        g.MapGet("/notifications/unread-count", (Func<HttpContext, Task<IResult>>)(http => EssEndpoints.Ess(http, (user, emp, sp, ct) =>
            Task.FromResult(Results.Ok(new { count = Inbox(sp, user).Count(n => !n.Read) })))));

        g.MapPost("/notifications/read-all", (Func<HttpContext, Task<IResult>>)(http => EssEndpoints.Ess(http, (user, emp, sp, ct) =>
        {
            var store = sp.GetRequiredService<INotificationStore>();
            foreach (var n in Inbox(sp, user).Where(n => !n.Read)) store.MarkRead(user.TenantId, user.Id, n.Id);
            return Task.FromResult(Results.NoContent());
        })));

        g.MapPost("/notifications/{id:guid}/read", (HttpContext http, Guid id) => EssEndpoints.Ess(http, (user, emp, sp, ct) =>
        {
            var store = sp.GetRequiredService<INotificationStore>();
            if (store.ForUser(user.TenantId, user.Id).All(n => n.Id != id))
                return Task.FromResult(DocApi.ProblemResult(404, "Notification not found", $"No notification {id} in your inbox."));
            store.MarkRead(user.TenantId, user.Id, id);
            return Task.FromResult(Results.NoContent());
        }));

        g.MapPost("/notifications/{id:guid}/unread", (HttpContext http, Guid id) => EssEndpoints.Ess(http, (user, emp, sp, ct) =>
        {
            var store = sp.GetRequiredService<INotificationStore>();
            if (store.ForUser(user.TenantId, user.Id).All(n => n.Id != id))
                return Task.FromResult(DocApi.ProblemResult(404, "Notification not found", $"No notification {id} in your inbox."));
            store.MarkUnread(user.TenantId, user.Id, id);
            return Task.FromResult(Results.NoContent());
        }));

        g.MapPost("/notifications/{id:guid}/archive", (HttpContext http, Guid id) => EssEndpoints.Ess(http, (user, emp, sp, ct) =>
        {
            var store = sp.GetRequiredService<INotificationStore>();
            if (!store.SupportsArchive)
                return Task.FromResult(DocApi.ProblemResult(501, "Archive not supported", "This notification store does not support archiving."));
            if (store.ForUser(user.TenantId, user.Id).All(n => n.Id != id))
                return Task.FromResult(DocApi.ProblemResult(404, "Notification not found", $"No notification {id} in your inbox."));
            var now = sp.GetService<TimeProvider>()?.GetUtcNow() ?? DateTimeOffset.UtcNow;
            store.SetArchived(user.TenantId, user.Id, id, now);
            return Task.FromResult(Results.NoContent());
        }));

        g.MapPost("/notifications/{id:guid}/unarchive", (HttpContext http, Guid id) => EssEndpoints.Ess(http, (user, emp, sp, ct) =>
        {
            var store = sp.GetRequiredService<INotificationStore>();
            if (!store.SupportsArchive)
                return Task.FromResult(DocApi.ProblemResult(501, "Archive not supported", "This notification store does not support archiving."));
            if (store.ForUser(user.TenantId, user.Id).All(n => n.Id != id))
                return Task.FromResult(DocApi.ProblemResult(404, "Notification not found", $"No notification {id} in your inbox."));
            store.SetArchived(user.TenantId, user.Id, id, null);
            return Task.FromResult(Results.NoContent());
        }));

        // ---------------- Push devices ----------------
        g.MapPost("/devices", (HttpContext http, EssDeviceRequest body) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var token = body.Token?.Trim();
            var platform = body.Platform?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(token) || token.Length > 4096)
                throw new ValidationFailedException([new FieldError("token", "token is required (max 4096 characters)")]);
            if (platform is null || !Platforms.Contains(platform))
                throw new ValidationFailedException([new FieldError("platform", $"platform must be one of: {string.Join(", ", Platforms)}")]);
            var now = (sp.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
            await sp.GetRequiredService<IEssDeviceStore>().UpsertAsync(
                new EssDevice(user.TenantId, token, user.Id, emp, platform, Trim(body.AppVersion, 50), Trim(body.DeviceModel, 100), now, now), ct);
            return Results.NoContent();
        }));

        g.MapDelete("/devices/{token}", (HttpContext http, string token) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            // Idempotent: the app calls this on logout, also when the token was already removed or reassigned.
            await sp.GetRequiredService<IEssDeviceStore>().RemoveAsync(user.TenantId, user.Id, token, ct);
            return Results.NoContent();
        }));

        // ---------------- Expense claims ----------------
        g.MapGet("/expense-claims/types", (HttpContext http, int? year) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var y = year ?? (sp.GetService<TimeProvider>() ?? TimeProvider.System).GetLocalNow().Year;
            var types = await sp.GetRequiredService<EssClaimService>().TypesAsync(user, emp, y, ct);
            return Results.Ok(new
            {
                year = y,
                items = types.Select(t => new
                {
                    name = t.Name, requiresReceipt = t.RequiresReceipt,
                    maxAmountPerItem = t.MaxAmountPerItem > 0 ? (decimal?)t.MaxAmountPerItem : null, claimedThisYear = t.ClaimedThisYear,
                }),
            });
        }));

        g.MapGet("/expense-claims", (Func<HttpContext, Task<IResult>>)(http => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(new { items = (await sp.GetRequiredService<EssClaimService>().MineAsync(user, emp, 100, ct)).Select(ClaimDto) }))));

        g.MapGet("/expense-claims/{name}", (HttpContext http, string name) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(ClaimDto(await sp.GetRequiredService<EssClaimService>().GetOwnAsync(user, emp, name, ct)))));

        g.MapPost("/expense-claims", (HttpContext http, EssClaimRequest body) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
            Results.Json(ClaimDto(await sp.GetRequiredService<EssClaimService>().CreateAsync(user, emp, body, ct)), statusCode: StatusCodes.Status201Created)));

        g.MapPost("/expense-claims/{name}/withdraw", (HttpContext http, string name) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(ClaimDto(await sp.GetRequiredService<EssRequestService>().WithdrawAsync(user, "ExpenseClaim", "employee", emp, name, ct)))));

        g.MapPost("/expense-claims/receipts", (HttpContext http) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            if (!http.Request.HasFormContentType)
                throw new ValidationFailedException([new FieldError("file", "Send multipart/form-data with a 'file' field")]);
            var form = await http.Request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault()
                       ?? throw new ValidationFailedException([new FieldError("file", "Upload a file in the 'file' form field")]);
            await using var stream = file.OpenReadStream();
            var id = await sp.GetRequiredService<EssClaimService>().UploadReceiptAsync(user, file.FileName, stream, ct);
            return Results.Json(new { fileId = id, fileName = file.FileName, size = file.Length }, statusCode: StatusCodes.Status201Created);
        })).DisableAntiforgery();

        return g;
    }

    /// <summary>The user's non-archived notifications, newest first.</summary>
    private static List<Notification> Inbox(IServiceProvider sp, UserContext user) =>
        sp.GetRequiredService<INotificationStore>().ForUser(user.TenantId, user.Id)
            .Where(n => !n.IsArchived).OrderByDescending(n => n.At).ToList();

    private static object NotificationDto(Notification n, bool actionRequired, Framework.Web.Inbox.InboxSender sender) => new
    {
        id = n.Id,
        subject = n.Subject,
        body = n.Body,
        docType = n.DocType,
        docName = n.DocName,
        at = n.At,
        read = n.Read,
        category = NotificationCategories.Of(n),
        type = EssPushDispatcher.TypeOf(n),
        actionRequired,
        archived = n.IsArchived,
        archivedAt = n.ArchivedAt,
        senderName = sender.Name,
        senderInitials = sender.Initials,
        senderPhotoUrl = sender.PhotoUrl,
    };

    /// <summary>The claim with its expense rows; also the approver's view (<c>GET /approvals/ExpenseClaim/{name}</c> details).</summary>
    internal static object ClaimDto(Document d) => new
    {
        name = d.Name, purpose = d.Data.Str("purpose"), project = d.Data.Str("project"), postingDate = d.Data.Str("posting_date"),
        totalClaimed = d.Data.Dec("total_claimed"), advanceSettled = d.Data.Dec("advance_settled"), netPayable = d.Data.Dec("net_payable"),
        approver = d.Data.Str("expense_approver"), projectApprover = d.Data.Str("project_approver"), paymentStatus = d.Data.Str("payment_status"),
        state = d.WorkflowState ?? "Draft", docstatus = (int)d.DocStatus, created = d.Created, modified = d.Modified,
        items = d.Data.Rows("items").Select(r => new
        {
            expenseDate = r.Str("expense_date"), expenseType = r.Str("expense_type"), description = r.Str("description"), amount = r.Dec("amount"),
            receipt = r.Str("receipt"), receiptUrl = r.Str("receipt") is { } id ? $"/files/{Uri.EscapeDataString(id)}" : null,
        }),
    };

    private static string? Trim(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim() is var t && t.Length > max ? t[..max] : t;
}
