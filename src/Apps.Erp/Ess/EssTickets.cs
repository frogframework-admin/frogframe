using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Ess;

/// <param name="Type"><c>hr</c> (Case), <c>it-incident</c> or <c>it-request</c>.</param>
/// <param name="CaseType">HR only: the kind of question (Case Type for employees).</param>
/// <param name="CatalogItem">IT request only: the catalog item asked for.</param>
public sealed record EssTicketRequest(string? Type, string? Subject, string? Description, string? CaseType, string? Category, string? Urgency,
    string? CatalogItem, int? Quantity, string? RequiredBy, string? AttachmentFileId);

public sealed record EssTicketMessage(string? At, string? Author, bool Mine, string Text, string? AttachmentUrl);

/// <summary>
/// Help tickets of the ESS app: HR cases, IT incidents and IT service requests behind one list. Everything runs as the employee
/// through DocumentService, so row permissions, hooks and workflows are those of the desk; internal notes are never returned.
/// </summary>
public sealed partial class EssTicketService(DocumentService docs, IDocumentStore store, IMetadataProvider metadata, TimeProvider clock)
{
    public const int MaxText = 4000;

    public static readonly IReadOnlyDictionary<string, string> Types = new Dictionary<string, string>
    {
        ["hr"] = "Case", ["it-incident"] = "ITIncident", ["it-request"] = "ITServiceRequest",
    };

    /// <summary>Workflow actions the requester takes in the app; the others belong to the people who handle the ticket.</summary>
    private static readonly IReadOnlyDictionary<string, string> RequesterActions = new Dictionary<string, string>
    {
        ["close"] = "Close", ["reopen"] = "Reopen", ["cancel"] = "Cancel", ["withdraw"] = "Withdraw",
    };

    // ------------------------------------------------------------------ choices

    /// <summary>What the app offers when a ticket is made: HR case types with categories, IT categories, the IT catalog.</summary>
    public async Task<object> OptionsAsync(UserContext user, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        static bool On(Document d) => !d.Data.ContainsKey("is_active") || d.Data.Bool("is_active");
        var types = (await m.QueryAsync("CaseType", [], ct, "name", "asc", 500)).Where(t => On(t) && t.Data.Str("requester_kind") is "Employee" or "Customer or employee").ToList();
        var categories = (await m.QueryAsync("CaseCategory", [], ct, "name", "asc", 500)).Where(On).ToList();
        var it = (await m.QueryAsync("ITServiceCategory", [], ct, "name", "asc", 500))
            .Where(c => On(c) && !c.Data.Bool("is_group") && c.Data.Str("applies_to") is null or "All" or "Incident").ToList();
        var catalog = (await m.QueryAsync("ITServiceCatalogItem", [], ct, "sort_order", "asc", 500)).Where(On).ToList();
        return new
        {
            hr = types.Select(t => new
            {
                caseType = t.Name, description = t.Data.Str("description"),
                categories = categories.Where(c => c.Data.Str("case_type") is null || c.Data.Str("case_type") == t.Name).Select(c => c.Name),
            }),
            itIncident = new
            {
                categories = it.Select(c => new { category = c.Name, name = c.Data.Str("category_name") }),
                urgencies = metadata.Current.TryGet("ITIncident", out var inc) ? inc.ByName["urgency"].Def.Options : null,
            },
            itRequest = catalog.Select(i => new
            {
                catalogItem = i.Name, name = i.Data.Str("item_name"), description = i.Data.Str("short_description"), category = i.Data.Str("category"),
                questions = i.Data.Str("request_template"), requiresApproval = i.Data.Bool("requires_approval"),
                deliveryDays = i.Data.Dec("delivery_days") is > 0 and var days ? days : (decimal?)null,
            }),
        };
    }

    // ------------------------------------------------------------------ list and detail

    /// <summary>The employee's tickets of all three kinds, newest change first. <paramref name="open"/>: null = all.</summary>
    public async Task<IReadOnlyList<object>> ListAsync(UserContext user, string employee, bool? open, int take, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var found = await Task.WhenAll(
            m.QueryAsync("Case", [new("employee", "=", employee)], ct, StandardFields.Modified, "desc", 200),
            m.QueryAsync("ITIncident", [new("requested_by", "=", employee)], ct, StandardFields.Modified, "desc", 200),
            m.QueryAsync("ITServiceRequest", [new("requested_by", "=", employee)], ct, StandardFields.Modified, "desc", 200),
            m.QueryAsync("ITServiceRequest", [new("requested_for", "=", employee)], ct, StandardFields.Modified, "desc", 200));
        return found.SelectMany(x => x).DistinctBy(d => (d.DocType, d.Name))
            .Where(d => open is not { } o || o == IsOpen(d))
            .OrderByDescending(d => d.Modified).Take(take).Select(Summary).ToList();
    }

    public async Task<object> GetAsync(UserContext user, string employee, string type, string name, CancellationToken ct)
    {
        var doc = await OwnAsync(user, employee, type, name, ct);
        var d = doc.Data;
        var actions = (await docs.AvailableActionsAsync(user, doc, ct))
            .Where(a => RequesterActions.Values.Contains(a.Action))
            .Select(a => new { action = RequesterActions.First(r => r.Value == a.Action).Key, requireComment = a.RequireComment }).ToList();
        return new
        {
            ticket = Summary(doc),
            description = d.Str("description") ?? d.Str("justification"),
            category = d.Str("category"), caseType = d.Str("case_type"), urgency = d.Str("urgency"),
            quantity = doc.DocType == "ITServiceRequest" ? d.Dec("quantity") : (decimal?)null, requiredBy = d.Str("required_by"),
            attachmentUrl = Url(d.Str("attachment")),
            resolution = Resolution(doc),
            messages = await MessagesAsync(user, employee, doc, ct),
            canReply = doc.DocStatus == DocStatus.Draft && doc.WorkflowState is not ("Resolved" or "Draft"),
            canRate = doc.DocType == "Case" && doc.WorkflowState == "Resolved",
            actions,
        };
    }

    // ------------------------------------------------------------------ create, reply, act

    public async Task<Document> CreateAsync(UserContext user, string employee, EssTicketRequest req, CancellationToken ct)
    {
        var docType = DocTypeOf(req.Type);
        var errors = new List<FieldError>();
        var subject = Clean(req.Subject, 140);
        var description = Clean(req.Description, MaxText);
        if (docType != "ITServiceRequest" && subject is null) errors.Add(new("subject", "Say in a few words what it is about"));
        if (description is null) errors.Add(new("description", docType == "ITServiceRequest" ? "Say why you need it" : "Describe the question or problem"));
        if (docType == "Case" && Clean(req.CaseType, 140) is null) errors.Add(new("caseType", "Choose the kind of question"));
        if (docType == "ITServiceRequest" && Clean(req.CatalogItem, 140) is null) errors.Add(new("catalogItem", "Choose an item"));
        if (req.Quantity is < 1) errors.Add(new("quantity", "At least 1"));
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        var payload = new Dictionary<string, object?>();
        void Put(string field, object? value) { if (value is not null) payload[field] = value; }
        if (docType == "Case")
        {
            payload["requester_type"] = "Employee"; payload["employee"] = employee; payload["channel"] = "Internal";
            payload["subject"] = subject; payload["description"] = description; payload["case_type"] = req.CaseType!.Trim();
            Put("category", Clean(req.Category, 140)); Put("attachment", Clean(req.AttachmentFileId, 200));
            return await docs.InsertAsync(user, docType, payload, "Created via ESS Mobile", ct);
        }
        payload["requested_by"] = employee;
        if (docType == "ITIncident")
        {
            payload["channel"] = "Self-service"; payload["short_description"] = subject; payload["description"] = description;
            Put("category", Clean(req.Category, 140)); Put("urgency", Clean(req.Urgency, 40)); Put("attachment", Clean(req.AttachmentFileId, 200));
            return await docs.InsertAsync(user, docType, payload, "Created via ESS Mobile", ct);
        }
        payload["requested_for"] = employee; payload["catalog_item"] = req.CatalogItem!.Trim(); payload["quantity"] = req.Quantity ?? 1;
        payload["justification"] = description;
        Put("request_details", subject); Put("required_by", Clean(req.RequiredBy, 10));
        var doc = await docs.InsertAsync(user, docType, payload, "Created via ESS Mobile", ct);
        return await docs.RunActionAsync(user, docType, doc.Name, doc.Data.Bool("requires_approval") ? "Submit for approval" : "Submit", doc.Version, null, ct);
    }

    /// <summary>
    /// The employee writes on an open ticket. An answer to a question of HR also hands the case back (state Awaiting Requester);
    /// a resolved ticket is reopened instead.
    /// </summary>
    public async Task ReplyAsync(UserContext user, string employee, string type, string name, string? text, CancellationToken ct)
    {
        var body = Clean(text, MaxText) ?? throw new ValidationFailedException([new FieldError("text", "Write a message")]);
        for (var attempt = 0; ; attempt++)
        {
            var doc = await OwnAsync(user, employee, type, name, ct);
            if (doc.DocStatus != DocStatus.Draft) throw new ValidationFailedException([new FieldError("text", "This ticket is closed. Make a new one.")]);
            if (doc.WorkflowState == "Resolved") throw new ValidationFailedException([new FieldError("text", "This ticket is resolved. Reopen it if the problem is still there.")]);
            var patch = new Dictionary<string, object?>();
            if (doc.DocType == "Case")
            {
                var local = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), FieldTypeSettings.DefaultTimeZone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                var sb = new StringBuilder(doc.Data.Str("additional_information"));
                if (sb.Length > 0) sb.Append("\n\n");
                patch["additional_information"] = sb.Append('[').Append(local).Append("] ").Append(body).ToString();
            }
            else
            {
                var rows = doc.Data.Rows("comments").Select(r => new Dictionary<string, object?>(r)).ToList();
                rows.Add(new() { ["note_date"] = D.Iso(Hr.Today(clock)), ["author"] = employee, ["note"] = body });
                patch["comments"] = rows;
            }
            try
            {
                doc = await docs.UpdateAsync(user, doc.DocType, name, doc.Version, patch, ct);
                if (doc.WorkflowState == "Awaiting Requester")
                    await docs.RunActionAsync(user, doc.DocType, name, "Requester replied", doc.Version, null, ct);
                return;
            }
            catch (ConcurrencyException) when (attempt < 2) { /* the other side wrote at the same moment: read again */ }
        }
    }

    /// <summary>Close, reopen, cancel or withdraw. <paramref name="rating"/> (HR cases, 0–5) is saved before closing.</summary>
    public async Task ActAsync(UserContext user, string employee, string type, string name, string action, string? comment, decimal? rating, CancellationToken ct)
    {
        if (!RequesterActions.TryGetValue(action.ToLowerInvariant(), out var step))
            throw new ValidationFailedException([new FieldError("action", $"Use one of: {string.Join(", ", RequesterActions.Keys)}")]);
        var doc = await OwnAsync(user, employee, type, name, ct);
        var available = (await docs.AvailableActionsAsync(user, doc, ct)).FirstOrDefault(a => a.Action == step)
            ?? throw new ValidationFailedException([new FieldError("action", $"This is not possible while the ticket is '{doc.WorkflowState}'")]);
        var text = Clean(comment, 1000);
        if (available.RequireComment && text is null) throw new ValidationFailedException([new FieldError("comment", "Say why")]);
        if (step == "Close" && doc.DocType == "Case" && (rating is not null || text is not null))
        {
            var patch = new Dictionary<string, object?>();
            if (rating is not null) patch["satisfaction"] = rating;
            if (text is not null) patch["satisfaction_comment"] = text;
            doc = await docs.UpdateAsync(user, doc.DocType, name, doc.Version, patch, ct);
        }
        await docs.RunActionAsync(user, doc.DocType, name, step, doc.Version, text, ct);
    }

    // ------------------------------------------------------------------ helpers

    private static string DocTypeOf(string? type) => Types.GetValueOrDefault(type?.Trim().ToLowerInvariant() ?? "")
        ?? throw new ValidationFailedException([new FieldError("type", $"Use one of: {string.Join(", ", Types.Keys)}")]);

    private async Task<Document> OwnAsync(UserContext user, string employee, string type, string name, CancellationToken ct)
    {
        if (!Types.TryGetValue(type.ToLowerInvariant(), out var docType)) throw new DocumentNotFoundException(type, name);
        var doc = await docs.GetAsync(user, docType, name, ct);
        var mine = docType == "Case" ? doc.Data.Str("employee") == employee
            : doc.Data.Str("requested_by") == employee || (docType == "ITServiceRequest" && doc.Data.Str("requested_for") == employee);
        return mine ? doc : throw new DocumentNotFoundException(docType, name);
    }

    private static bool IsOpen(Document d) => d.DocStatus == DocStatus.Draft;

    /// <summary>The four steps the app draws; <c>state</c> stays the workflow state.</summary>
    private static string Status(Document d) => d.WorkflowState switch
    {
        "Awaiting Requester" => "waiting_for_you",
        "Resolved" => "resolved",
        "Closed" or "Fulfilled" => "closed",
        "Cancelled" or "Rejected" => "cancelled",
        "New" or "Draft" or "Pending Approval" when d.DocType != "Case" || d.WorkflowState == "New" => "new",
        _ => "in_progress",
    };

    private static object Summary(Document d) => new
    {
        type = Types.First(t => t.Value == d.DocType).Key, doctype = d.DocType, name = d.Name,
        subject = d.Data.Str("subject") ?? d.Data.Str("short_description") ?? d.Data.Str("item_name") ?? d.Name,
        state = d.WorkflowState, status = Status(d), isOpen = IsOpen(d), created = d.Created, updated = d.Modified,
    };

    private static object? Resolution(Document doc)
    {
        // Shown once the work is done, not while HR is still drafting the answer.
        if (doc.WorkflowState is not ("Resolved" or "Closed" or "Fulfilled")) return null;
        var d = doc.Data;
        var text = d.Str("resolution_summary") ?? d.Str("resolution_notes") ?? d.Str("fulfillment_notes");
        return text is null ? null : new { kind = d.Str("resolution_type") ?? d.Str("resolution_code"), text };
    }

    [GeneratedRegex(@"^\[(\d{4}-\d\d-\d\d \d\d:\d\d)\] ", RegexOptions.Multiline)]
    private static partial Regex Stamped();

    /// <summary>
    /// The conversation. IT: the comments visible to the requester. HR: the question given with "Wait for requester", what the
    /// employee answered, and reopen reasons. The internal log of a case (updates) is not part of it.
    /// </summary>
    private async Task<IReadOnlyList<EssTicketMessage>> MessagesAsync(UserContext user, string employee, Document doc, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        if (doc.DocType != "Case")
        {
            var list = new List<EssTicketMessage>();
            foreach (var r in doc.Data.Rows("comments"))
                list.Add(new(r.Str("note_date"), await m.StrAsync("Employee", r.Str("author"), "full_name", ct), r.Str("author") == employee, r.Str("note") ?? "", Url(r.Str("attachment"))));
            return list;
        }

        string Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, FieldTypeSettings.DefaultTimeZone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var messages = new List<EssTicketMessage>();
        foreach (var a in await docs.GetAuditAsync(user, doc.DocType, doc.Name, ct))
            if (a.Action is "Wait for requester" or "Reopen" && !string.IsNullOrWhiteSpace(a.Comment))
                messages.Add(new(Local(a.At), null, a.Actor == user.Id, a.Comment.Trim(), null));
        var own = doc.Data.Str("additional_information") ?? "";
        var marks = Stamped().Matches(own);
        var typedOnDesk = marks.Count == 0 ? own : own[..marks[0].Index];
        for (var i = 0; i < marks.Count; i++)
        {
            var start = marks[i].Index + marks[i].Length;
            var end = i + 1 < marks.Count ? marks[i + 1].Index : own.Length;
            messages.Add(new(marks[i].Groups[1].Value, null, true, own[start..end].Trim(), null));
        }
        var ordered = messages.OrderBy(x => x.At, StringComparer.Ordinal).ToList();
        if (!string.IsNullOrWhiteSpace(typedOnDesk)) ordered.Insert(0, new(null, null, true, typedOnDesk.Trim(), null));
        return ordered;
    }

    private static string? Url(string? fileId) => fileId is null ? null : $"/files/{Uri.EscapeDataString(fileId)}";

    private static string? Clean(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim() is var t && t.Length > max ? t[..max] : value.Trim();
}
