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

        g.MapGet("/expense-claims/settleable-advances", (Func<HttpContext, Task<IResult>>)(http => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var open = await sp.GetRequiredService<EssClaimService>().SettleableAdvancesAsync(user, emp, ct);
            return Results.Ok(new
            {
                items = open.Select(a => new
                {
                    name = a.Name, purpose = a.Purpose, postingDate = a.PostingDate, settleByDate = a.SettleByDate,
                    advanceAmount = a.AdvanceAmount, paidAmount = a.PaidAmount, settledAmount = a.SettledAmount,
                    returnedAmount = a.ReturnedAmount, openBalance = a.OpenBalance,
                }),
            });
        })));

        g.MapGet("/expense-claims/{name}", (HttpContext http, string name) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var doc = await sp.GetRequiredService<EssClaimService>().GetOwnAsync(user, emp, name, ct);
            var tracking = await sp.GetRequiredService<EssPaymentTrackerService>().TrackClaimAsync(user, doc, ct);
            return Results.Ok(ClaimDetailDto(doc, tracking));
        }));

        g.MapGet("/expense-claims/{name}/payments", (HttpContext http, string name) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var doc = await sp.GetRequiredService<EssClaimService>().GetOwnAsync(user, emp, name, ct);
            return Results.Ok(PaymentTrackingDto(await sp.GetRequiredService<EssPaymentTrackerService>().TrackClaimAsync(user, doc, ct)));
        }));

        g.MapPost("/expense-claims", (HttpContext http, EssClaimRequest body) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
            Results.Json(ClaimDto(await sp.GetRequiredService<EssClaimService>().CreateAsync(user, emp, body, ct)), statusCode: StatusCodes.Status201Created)));

        g.MapPost("/expense-claims/{name}/withdraw", (HttpContext http, string name) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(ClaimDto(await sp.GetRequiredService<EssRequestService>().WithdrawAsync(user, "ExpenseClaim", "employee", emp, name, ct)))));

        g.MapPost("/expense-claims/receipts", (HttpContext http, bool? scan) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            if (!http.Request.HasFormContentType)
                throw new ValidationFailedException([new FieldError("file", "Send multipart/form-data with a 'file' field")]);
            var form = await http.Request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault()
                       ?? throw new ValidationFailedException([new FieldError("file", "Upload a file in the 'file' form field")]);
            await using var rawStream = file.OpenReadStream();
            using var ms = new MemoryStream();
            await rawStream.CopyToAsync(ms, ct);
            var bytes = ms.ToArray();
            ms.Position = 0;
            var id = await sp.GetRequiredService<EssClaimService>().UploadReceiptAsync(user, file.FileName, ms, ct);
            var scanner = sp.GetService<EssReceiptScannerService>();
            var outcome = scanner is not null
                ? await scanner.ScanAndCheckAsync(user, emp, file.FileName, bytes, runOcr: scan ?? true, ct)
                : null;
            return Results.Json(new
            {
                fileId = id,
                fileName = file.FileName,
                size = bytes.Length,
                ocr = outcome is null ? null : new
                {
                    status = outcome.Ocr.Status,
                    expenseDate = outcome.Ocr.ExpenseDate,
                    amount = outcome.Ocr.Amount,
                    merchant = outcome.Ocr.Merchant,
                    suggestedExpenseType = outcome.Ocr.SuggestedExpenseType,
                    description = outcome.Ocr.Description,
                    confidence = outcome.Ocr.Confidence,
                    error = outcome.Ocr.Error,
                },
                duplicateCheck = outcome is null ? null : new
                {
                    isExactFileDuplicate = outcome.DuplicateCheck.IsExactFileDuplicate,
                    possibleDuplicate = outcome.DuplicateCheck.PossibleDuplicate,
                    matchedClaim = outcome.DuplicateCheck.MatchedClaim,
                    reason = outcome.DuplicateCheck.Reason,
                },
            }, statusCode: StatusCodes.Status201Created);
        })).DisableAntiforgery();

        // ---------------- Employee advances ----------------
        g.MapGet("/advances", (Func<HttpContext, Task<IResult>>)(http => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var mine = await sp.GetRequiredService<EssAdvanceService>().MineAsync(user, emp, 100, ct);
            var summary = EssAdvanceService.Summarise(mine);
            return Results.Ok(new
            {
                outstanding = summary.Outstanding, openAdvances = summary.OpenAdvances, pending = summary.Pending,
                items = mine.Select(AdvanceDto),
            });
        })));

        g.MapGet("/advances/{name}", (HttpContext http, string name) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var doc = await sp.GetRequiredService<EssAdvanceService>().GetOwnAsync(user, emp, name, ct);
            var tracking = await sp.GetRequiredService<EssPaymentTrackerService>().TrackAdvanceAsync(user, doc, ct);
            return Results.Ok(AdvanceDetailDto(doc, tracking));
        }));

        g.MapGet("/advances/{name}/payments", (HttpContext http, string name) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var doc = await sp.GetRequiredService<EssAdvanceService>().GetOwnAsync(user, emp, name, ct);
            return Results.Ok(PaymentTrackingDto(await sp.GetRequiredService<EssPaymentTrackerService>().TrackAdvanceAsync(user, doc, ct)));
        }));

        g.MapPost("/advances", (HttpContext http, EssAdvanceRequest body) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
            Results.Json(AdvanceDto(await sp.GetRequiredService<EssAdvanceService>().CreateAsync(user, emp, body, ct)), statusCode: StatusCodes.Status201Created)));

        g.MapPost("/advances/{name}/withdraw", (HttpContext http, string name) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(AdvanceDto(await sp.GetRequiredService<EssRequestService>().WithdrawAsync(user, "EmployeeAdvance", "employee", emp, name, ct)))));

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
        totalClaimed = d.Data.Dec("total_claimed"), employeeAdvance = d.Data.Str("employee_advance"), advanceSettled = d.Data.Dec("advance_settled"), netPayable = d.Data.Dec("net_payable"),
        approver = d.Data.Str("expense_approver"), projectApprover = d.Data.Str("project_approver"), paymentStatus = d.Data.Str("payment_status"),
        state = d.WorkflowState ?? "Draft", docstatus = (int)d.DocStatus, created = d.Created, modified = d.Modified,
        items = d.Data.Rows("items").Select(r => new
        {
            expenseDate = r.Str("expense_date"), expenseType = r.Str("expense_type"), description = r.Str("description"), amount = r.Dec("amount"),
            receipt = r.Str("receipt"), receiptUrl = r.Str("receipt") is { } id ? $"/files/{Uri.EscapeDataString(id)}" : null,
        }),
    };

    /// <summary>The advance; also the approver's view (<c>GET /approvals/EmployeeAdvance/{name}</c> details).</summary>
    internal static object AdvanceDto(Document d) => new
    {
        name = d.Name, purpose = d.Data.Str("purpose"), postingDate = d.Data.Str("posting_date"), settleByDate = d.Data.Str("settle_by_date"),
        amount = d.Data.Dec("advance_amount"), paidAmount = d.Data.Dec("paid_amount"), settledAmount = d.Data.Dec("settled_amount"),
        returnedAmount = d.Data.Dec("returned_amount"), outstanding = EssAdvanceService.Outstanding(d), advanceStatus = d.Data.Str("advance_status"),
        approver = d.Data.Str("expense_approver"), state = d.WorkflowState ?? "Draft", docstatus = (int)d.DocStatus, created = d.Created, modified = d.Modified,
    };

    private static object ClaimDetailDto(Document d, EssPaymentTracking tracking) => new
    {
        name = d.Name, purpose = d.Data.Str("purpose"), project = d.Data.Str("project"), postingDate = d.Data.Str("posting_date"),
        totalClaimed = d.Data.Dec("total_claimed"), employeeAdvance = d.Data.Str("employee_advance"), advanceSettled = d.Data.Dec("advance_settled"), netPayable = d.Data.Dec("net_payable"),
        approver = d.Data.Str("expense_approver"), projectApprover = d.Data.Str("project_approver"), paymentStatus = tracking.PaymentStatus,
        state = d.WorkflowState ?? "Draft", docstatus = (int)d.DocStatus, created = d.Created, modified = d.Modified,
        items = d.Data.Rows("items").Select(r => new
        {
            expenseDate = r.Str("expense_date"), expenseType = r.Str("expense_type"), description = r.Str("description"), amount = r.Dec("amount"),
            receipt = r.Str("receipt"), receiptUrl = r.Str("receipt") is { } id ? $"/files/{Uri.EscapeDataString(id)}" : null,
        }),
        paymentTracking = PaymentTrackingDto(tracking),
    };

    private static object AdvanceDetailDto(Document d, EssPaymentTracking tracking) => new
    {
        name = d.Name, purpose = d.Data.Str("purpose"), postingDate = d.Data.Str("posting_date"), settleByDate = d.Data.Str("settle_by_date"),
        amount = d.Data.Dec("advance_amount"), paidAmount = tracking.PaidAmount, settledAmount = tracking.SettledAmount,
        returnedAmount = tracking.ReturnedAmount, outstanding = tracking.RemainingAmount, advanceStatus = tracking.PaymentStatus,
        approver = d.Data.Str("expense_approver"), state = d.WorkflowState ?? "Draft", docstatus = (int)d.DocStatus, created = d.Created, modified = d.Modified,
        paymentTracking = PaymentTrackingDto(tracking),
    };

    private static object PaymentTrackingDto(EssPaymentTracking t) => new
    {
        docType = t.DocType,
        docName = t.DocName,
        paymentStatus = t.PaymentStatus,
        totalAmount = t.TotalAmount,
        paidAmount = t.PaidAmount,
        settledAmount = t.SettledAmount,
        returnedAmount = t.ReturnedAmount,
        remainingAmount = t.RemainingAmount,
        payments = t.Payments.Select(p => new
        {
            paymentEntry = p.PaymentEntry,
            paymentType = p.PaymentType,
            postingDate = p.PostingDate,
            amount = p.Amount,
            modeOfPayment = p.ModeOfPayment,
            referenceNo = p.ReferenceNo,
            referenceDate = p.ReferenceDate,
            remarks = p.Remarks,
        }),
        timeline = t.Timeline.Select(s => new
        {
            key = s.Key,
            label = s.Label,
            completed = s.Completed,
            date = s.Date,
            detail = s.Detail,
        }),
    };

    private static string? Trim(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim() is var t && t.Length > max ? t[..max] : t;
}
