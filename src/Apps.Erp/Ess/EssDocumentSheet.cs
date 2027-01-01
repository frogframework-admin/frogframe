using System.Globalization;
using Framework.Documents;
using Framework.Expressions;
using Framework.Files;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Framework.Validation;
using Microsoft.Extensions.DependencyInjection;

namespace Apps.Erp.Ess;

/// <summary>
/// Builds a complete, metadata-driven read-only document sheet payload for mobile ESS clients (Android/iOS/Windows),
/// mirroring the Web Inbox reading pane: all visible tabs and sections stacked downward, empty optional fields as "—",
/// child tables with per-row attachment URLs, document-level attachments, workflow stepper, and approval/comment history.
/// </summary>
public static class EssDocumentSheet
{
    private static readonly string[] PartyFields =
    [
        "employee_name", "requester_name", "requested_for_name", "vendor_name",
        "customer_name", "applicant_name", "manager_name", "party_name", "employee", "requested_by",
    ];

    private static readonly string[] AmountFields =
    [
        "grand_total", "total_claimed", "advance_amount", "total_amount", "net_pay", "total", "amount",
    ];

    public static async Task<object> BuildAsync(IServiceProvider sp, UserContext user, string docType, string docName, CancellationToken ct)
    {
        var docs = sp.GetRequiredService<DocumentService>();
        var metadata = sp.GetRequiredService<IMetadataProvider>();
        var perms = sp.GetRequiredService<IPermissionService>();
        var evaluator = sp.GetRequiredService<DocumentEvaluator>();
        var fileStore = sp.GetService<IFileStore>();
        var attachmentSvc = sp.GetService<AttachmentService>();
        var usersRepo = sp.GetService<IUserAccountRepository>();

        var doc = await docs.GetAsync(user, docType, docName, ct);
        var meta = metadata.Current.Get(docType);
        var scope = DocumentService.ScopeData(doc);

        var party = PartyFields
            .Select(f => meta.ByName.ContainsKey(f) ? doc.Get(f)?.ToString() : null)
            .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));

        string? amount = null;
        foreach (var af in AmountFields)
        {
            if (meta.ByName.TryGetValue(af, out var field) && field.Def.Type == "Currency" && doc.Get(af) is { } av)
            {
                amount = FormatValue(field, av, doc.Data);
                break;
            }
        }

        // Resolve file names for Attach/Image fields (parent and child rows) in one pass.
        var fileInfoCache = new Dictionary<string, FileRecord?>(StringComparer.Ordinal);
        async Task<FileRecord?> GetFileInfoAsync(string? id)
        {
            if (string.IsNullOrWhiteSpace(id) || fileStore is null) return null;
            if (fileInfoCache.TryGetValue(id, out var cached)) return cached;
            var rec = await fileStore.GetInfoAsync(user.TenantId, id, ct);
            var ok = rec is not null && (rec.DocName is not null || rec.UploadedBy == user.Id) ? rec : null;
            fileInfoCache[id] = ok;
            return ok;
        }

        bool FieldVisible(CompiledField f) =>
            f.Type.Editor != "button"
            && !f.IsLayout
            && perms.CanReadField(user, meta, f)
            && evaluator.StateOf(f, scope, user).Visible;

        var sectionsOut = new List<object>();
        foreach (var tab in meta.Layout)
        {
            foreach (var sec in tab.Sections)
            {
                var visibleFields = sec.Columns.SelectMany(c => c.Fields).Where(FieldVisible).ToList();
                if (visibleFields.Count == 0) continue;

                var sectionTitle = sec.SubTab is { Length: > 0 } sub
                    ? (sec.ParentTitle is { Length: > 0 } pt && !string.Equals(pt, sub, StringComparison.OrdinalIgnoreCase) ? $"{pt} · {sub}" : sub)
                    : sec.Title;

                var scalarFields = new List<object>();
                var tables = new List<object>();

                foreach (var f in visibleFields)
                {
                    if (f.Def.Type == "Table" && f.Def.ChildDocType is { } childName && metadata.Current.TryGet(childName, out var childMeta))
                    {
                        var rows = doc.Data.GetValueOrDefault(f.Name) as IEnumerable<Dictionary<string, object?>>
                                   ?? [];
                        var rowList = rows.ToList();
                        var visibleCols = childMeta.Fields
                            .Where(cf => !cf.IsLayout && cf.Type.Editor != "button"
                                && (cf.VisibleWhen is null
                                    || (rowList.Count == 0
                                        ? evaluator.Bool(cf.VisibleWhen, true, new Dictionary<string, object?>(), user, scope)
                                        : rowList.Any(r => evaluator.Bool(cf.VisibleWhen, true, r, user, scope)))))
                            .ToList();

                        var rowsOut = new List<object>();
                        for (var rIdx = 0; rIdx < rowList.Count; rIdx++)
                        {
                            var row = rowList[rIdx];
                            var cells = new List<object>();
                            foreach (var cf in visibleCols)
                            {
                                var raw = row.GetValueOrDefault(cf.Name);
                                var isFile = cf.Type.Editor is "attach" or "image";
                                string? fileId = isFile ? raw as string : null;
                                var info = await GetFileInfoAsync(fileId);
                                cells.Add(new
                                {
                                    name = cf.Name,
                                    label = cf.Label,
                                    type = cf.Def.Type,
                                    value = isFile ? (info?.FileName ?? (fileId is not null ? "Attached file" : "—")) : FormatValue(cf, raw, row, doc.Data),
                                    fileUrl = fileId is not null ? $"/files/{Uri.EscapeDataString(fileId)}" : null,
                                    fileName = info?.FileName ?? (fileId is not null ? (cf.Type.Editor == "image" ? "image.jpg" : "attachment") : null),
                                    isImage = cf.Type.Editor == "image" || (info?.ContentType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true),
                                });
                            }
                            rowsOut.Add(new { rowNumber = rIdx + 1, cells });
                        }

                        tables.Add(new
                        {
                            name = f.Name,
                            label = f.Label,
                            columns = visibleCols.Select(cf => new { name = cf.Name, label = cf.Label, type = cf.Def.Type }),
                            rows = rowsOut,
                        });
                    }
                    else
                    {
                        var raw = doc.Data.GetValueOrDefault(f.Name);
                        var isFile = f.Type.Editor is "attach" or "image";
                        string? fileId = isFile ? raw as string : null;
                        var info = await GetFileInfoAsync(fileId);
                        var badge = f.Compute is not null
                            ? "computed"
                            : f.FetchFrom is { } ff ? $"from {ff.LinkField}" : null;

                        scalarFields.Add(new
                        {
                            name = f.Name,
                            label = f.Label,
                            type = f.Def.Type,
                            badge,
                            value = isFile
                                ? (info?.FileName ?? (fileId is not null ? "Attached file" : "—"))
                                : FormatValue(f, raw, doc.Data),
                            fileUrl = fileId is not null ? $"/files/{Uri.EscapeDataString(fileId)}" : null,
                            fileName = info?.FileName ?? (fileId is not null ? (f.Type.Editor == "image" ? "image.jpg" : "attachment") : null),
                            isImage = f.Type.Editor == "image" || (info?.ContentType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true),
                        });
                    }
                }

                sectionsOut.Add(new
                {
                    title = sectionTitle,
                    tabTitle = tab.Title,
                    fields = scalarFields,
                    tables,
                });
            }
        }

        // Workflow progress & waiting-on approvers
        PendingApprovalInfo? approval = null;
        if (meta.Workflow is not null)
        {
            try { approval = await docs.GetPendingApprovalAsync(user, doc, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { approval = null; }
        }

        // Document-level attachments
        IReadOnlyList<AttachmentRecord> docAttachments = [];
        if (attachmentSvc is not null && !meta.Def.IsSingle)
        {
            try { docAttachments = await attachmentSvc.ListAsync(user, docType, docName, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { docAttachments = []; }
        }

        // Approval & comment history
        var timelineOut = new List<object>();
        try
        {
            var audit = await docs.GetAuditAsync(user, docType, docName, ct);
            var entries = audit
                .Where(a => (a.Action == AuditActions.Comment && !string.IsNullOrWhiteSpace(a.Comment))
                    || (a.FromState is not null && a.ToState is not null))
                .OrderByDescending(a => a.At)
                .Take(12)
                .ToList();
            if (entries.Count > 0)
            {
                var names = usersRepo is null
                    ? new Dictionary<string, string>(StringComparer.Ordinal)
                    : (await usersRepo.ListAsync(user.TenantId, ct)).ToDictionary(u => u.Id, u => u.FullName, StringComparer.Ordinal);
                foreach (var a in entries)
                {
                    var actorName = names.GetValueOrDefault(a.Actor) is { Length: > 0 } n ? n : a.Actor;
                    timelineOut.Add(new
                    {
                        actor = actorName,
                        action = a.Action,
                        fromState = a.FromState,
                        toState = a.ToState,
                        text = string.IsNullOrWhiteSpace(a.Comment) ? null : a.Comment,
                        at = a.At,
                        isWorkflowStep = a.FromState is not null && a.ToState is not null,
                    });
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { }

        // Available workflow actions
        IReadOnlyList<ActionView> availableActions = [];
        try { availableActions = await docs.AvailableActionsAsync(user, doc, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { availableActions = []; }

        var tone = meta.Workflow is { } wf && doc.WorkflowState is { } ws && wf.States.TryGetValue(ws, out var st)
            ? st.Tone
            : doc.DocStatus == DocStatus.Submitted ? "positive" : doc.DocStatus == DocStatus.Cancelled ? "negative" : "neutral";

        return new
        {
            docType = meta.Name,
            docTypeTitle = meta.Title,
            name = doc.Name,
            state = doc.WorkflowState ?? DocStatus.Label(doc.DocStatus),
            docStatus = (int)doc.DocStatus,
            tone,
            party,
            amount,
            owner = doc.Owner,
            created = doc.Created,
            modified = doc.Modified,
            workflow = approval is { HasWorkflow: true } wfInfo
                ? new
                {
                    isFinalized = wfInfo.IsFinalized,
                    steps = wfInfo.Steps.Select(s => new
                    {
                        state = s.State,
                        isCurrent = s.IsCurrent,
                        isCompleted = s.IsCompleted,
                        isNegative = s.IsNegative,
                        isFinalDone = s.IsCurrent && wfInfo.IsFinalized && !s.IsNegative,
                    }),
                    waitingOn = wfInfo.WaitingOn.Select(w => new
                    {
                        displayName = w.DisplayName,
                        detail = w.Detail,
                        kind = w.Kind,
                    }),
                }
                : null,
            sections = sectionsOut,
            attachments = docAttachments.Select(a => new
            {
                id = a.Id,
                fileName = a.FileName,
                contentType = a.ContentType,
                size = a.Size,
                uploadedBy = a.UploadedBy,
                createdAt = a.CreatedAt,
                url = Framework.Web.Services.FileAccessService.Url(Framework.Web.Services.FileSource.Attachment, a.Id),
            }),
            timeline = timelineOut,
            actions = availableActions.Select(a => new
            {
                action = a.Action,
                toState = a.ToState,
                requireComment = a.RequireComment,
                tone = a.Tone,
                kind = a.Tone == "negative" ? "reject" : a.Tone == "positive" ? "approve" : "neutral",
            }),
        };
    }

    private static string FormatValue(CompiledField field, object? raw, IReadOnlyDictionary<string, object?>? data = null, IReadOnlyDictionary<string, object?>? parent = null)
    {
        if (raw is null) return "—";
        var idCulture = CultureInfo.GetCultureInfo("id-ID");
        switch (field.Def.Type)
        {
            case "Currency":
                return string.IsNullOrEmpty(field.Def.CurrencyField) && Values.ToDecimal(raw) is { } cur ? $"Rp{cur.ToString("#,0", idCulture)}" : Framework.Web.Fmt.Value(field, raw, data, parent);
            case "Percent":
                return Values.ToDecimal(raw) is { } pct ? $"{pct.ToString("0.##", idCulture)}%" : "—";
            case "Float" or "Int":
                return Values.ToDecimal(raw) is { } num ? num.ToString("#,0.##", idCulture) : "—";
            case "Check":
                return raw is true ? "Yes" : "No";
            case "Date":
                return raw is string ds && DateOnly.TryParseExact(ds, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                    ? d.ToString("dd MMM yyyy", CultureInfo.InvariantCulture)
                    : raw.ToString() ?? "—";
            case "Datetime":
                return DatetimeFieldType.ToZone(raw) is { } dt
                    ? dt.ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture)
                    : raw.ToString() ?? "—";
            case "TextEditor":
                var html = raw.ToString() ?? "";
                var plain = System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", " ").Trim();
                return string.IsNullOrWhiteSpace(plain) ? "—" : plain;
            default:
                var text = raw.ToString()?.Trim();
                return string.IsNullOrEmpty(text) ? "—" : text;
        }
    }
}
