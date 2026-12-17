using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Framework.Actions;
using Framework.Documents;
using Framework.Jobs;
using Framework.Metadata;
using Framework.Navigation;
using Framework.Persistence;
using Framework.Reports;
using Framework.Security;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Framework.Web.AI;

/// <summary>
/// Read-only assistant tools bound to a specific authenticated <see cref="UserContext"/>.
/// <para>
/// Unlike <see cref="AiDesignerTools"/> (which is restricted to System Managers for authoring metadata),
/// <see cref="AiAssistantTools"/> can be used by any authenticated user to search bundled ERP documentation,
/// understand DocType lifecycle and business rules, locate menus/reports, and inspect or diagnose document states.
/// </para>
/// <para>
/// Every tool strictly enforces tenant isolation (<c>user.TenantId</c>), role-based permissions (<see cref="IPermissionService"/>),
/// row-level scopes, and field-level <c>permLevel</c> guards via <see cref="DocumentService"/>.
/// No tool ever creates, modifies, submits, cancels, or deletes data.
/// </para>
/// </summary>
public sealed class AiAssistantTools(
    UserContext user,
    AiKnowledgeIndex knowledge,
    MetadataRegistry registry,
    IPermissionService permissions,
    DocumentService documents,
    INavigationMenuStore? menuStore = null,
    IEnumerable<DeskMenuItem>? deskItems = null,
    ReportService? reports = null,
    IEnumerable<IFormAction>? formActions = null,
    AiErrorCatalog? errorCatalog = null,
    AiDocTypeCatalog? catalog = null,
    AiLogicVault? vault = null,
    AdHocReportService? adHocReports = null,
    TimeProvider? clock = null,
    AiWritePolicy? writePolicy = null,
    AiProposalStore? proposals = null,
    AiProposalSink? proposalSink = null)
{
    private static readonly JsonSerializerOptions Json = new(MetadataJson.Options)
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    /// <summary>
    /// Creates an <see cref="AiAssistantTools"/> instance for the specified <paramref name="user"/> using services from <paramref name="sp"/>.
    /// </summary>
    public static AiAssistantTools ForUser(IServiceProvider sp, UserContext user) => new(
        user,
        sp.GetRequiredService<AiKnowledgeIndex>(),
        sp.GetRequiredService<MetadataRegistry>(),
        sp.GetRequiredService<IPermissionService>(),
        sp.GetRequiredService<DocumentService>(),
        sp.GetService<INavigationMenuStore>(),
        sp.GetService<IEnumerable<DeskMenuItem>>(),
        sp.GetService<ReportService>(),
        sp.GetService<IEnumerable<IFormAction>>(),
        sp.GetService<AiErrorCatalog>(),
        sp.GetService<AiDocTypeCatalog>(),
        sp.GetService<AiLogicVault>(),
        sp.GetService<AdHocReportService>(),
        sp.GetService<TimeProvider>(),
        sp.GetService<AiWritePolicy>(),
        sp.GetService<AiProposalStore>(),
        TryGetOptional<AiProposalSink>(sp));

    private static T? TryGetOptional<T>(IServiceProvider sp) where T : class
    {
        try { return sp.GetService<T>(); }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Returns the list of <see cref="AITool"/> functions that an <see cref="IChatClient"/> agent may invoke.
    /// </summary>
    public IList<AITool> AllTools()
    {
        var tools = ReadTools();
        // Write proposals exist only when the policy, the store and the per-request sink are available. They never save anything.
        if (writePolicy is not null && proposals is not null && proposalSink is not null)
        {
            tools.Add(AIFunctionFactory.Create(ProposeDocumentInsertAsync, "propose_document_insert",
                "Prepares (does NOT save) a new document of any DocType the user may create, for the user to confirm with a button. Pass field values by field name (see explain_doctype); resolve Link fields to real document IDs with list_documents first. The server validates everything and returns missing/invalid fields. Never tell the user it was created: they must press Create on the card."));
            tools.Add(AIFunctionFactory.Create(ProposeDocumentUpdateAsync, "propose_document_update",
                "Prepares (does NOT save) a change to fields of ONE existing document, shown to the user as a before/after table to confirm with a button. Use the exact document ID: if the user gave a name and list_documents finds several matches, ask the user which one first. Never tell the user it was changed: they must press Apply on the card."));
        }
        return tools;
    }

    private IList<AITool> ReadTools() =>
    [
        AIFunctionFactory.Create(SearchKnowledge, "search_knowledge",
            "Searches bundled ERP guides, generated business rules, and compiled C# hook/report summaries for business rules, how-to steps, and domain concepts. Results are limited to what the current user's roles and DocType permissions allow."),
        AIFunctionFactory.Create(ExplainDocType, "explain_doctype",
            "Explains a DocType's purpose, lifecycle (Master Data vs Submittable Transaction, and what Draft/Submitted means), workflow states, custom form buttons, validation rules, and readable fields."),
        AIFunctionFactory.Create(FindNavigationAsync, "find_navigation",
            "Finds accessible menus, pages (such as Organization Tree or Report Templates), DocType lists, and analytical reports available to the current user."),
        AIFunctionFactory.Create(InspectDocumentAsync, "inspect_document",
            "Reads a specific document by DocType and name (enforcing the user's tenant, role, row scope, and field permissions), returning its status, why it is Draft/Submitted, available next actions, and field values."),
        AIFunctionFactory.Create(DiagnoseDocTypeRecordsAsync, "diagnose_doctype_records",
            "Summarizes visible records of a DocType by status (Draft vs Submitted vs Cancelled) and lists recent records to diagnose why a report is empty or which documents are pending submission."),
        AIFunctionFactory.Create(ExplainError, "explain_error",
            "Finds the exact business rule in the application code behind an error, warning, or failed-button message the user saw: the DocType, when it runs (save/submit/cancel/approve/button), the field, and the code condition that triggers it. Call this whenever the user pastes or describes a rejection message."),
        AIFunctionFactory.Create(DiscoverDocTypes, "discover_doctypes",
            "Finds which DocTypes (document types) the current user can use for a business need, in Indonesian or English (e.g. 'karyawan resign', 'uang muka', 'asset depreciation'). Returns purpose, lifecycle, prerequisite DocTypes, child tables, DocTypes that reference it, and what this user may do. Only DocTypes the user can read are returned."),
        AIFunctionFactory.Create(ListDocumentsAsync, "list_documents",
            "Queries records of one DocType with filters on ANY readable field (not only list columns), e.g. age or hire-date filters. Honors the user's row scope, sharing, and field permissions. Returns at most 50 rows and 16 KB. Use get_current_date first for relative dates and compute the cutoff date yourself as a filter value; never estimate counts or ages by reading rows."),
        AIFunctionFactory.Create(RunReportAsync, "run_report",
            "Runs a registered report by name (see find_navigation for report names) or an ad-hoc summary on one DocType (group by fields with count/sum/avg/min/max computed in SQL). Use this for totals and counts instead of listing rows."),
        AIFunctionFactory.Create(InspectBusinessLogic, "inspect_business_logic",
            "Looks up the deployed business logic (validation, calculation, posting, report rules) behind a DocType for a topic, from the build-time allowlisted logic vault. Use when explain_error and search_knowledge are not enough to explain why the system behaves a certain way. Translate the result into plain business language."),
        AIFunctionFactory.Create(GetCurrentDate, "get_current_date",
            "Returns the server's current date and time. Call before any question involving 'today', ages, tenure, or periods so filters use exact dates."),
    ];

    // ================================================================== 0. Error message → code rule

    public string ExplainError(
        [Description("The message exactly as the user saw it, e.g. 'Only 1 of ITM-LAP-001 available in Gudang Utama Cikarang' or 'Period 2026-01 is closed'")] string message,
        [Description("Optional DocType the user was working on, e.g. 'SalesInvoice'")] string? docType = null)
    {
        if (errorCatalog is null || errorCatalog.Count == 0)
            return Serialize(new
            {
                Found = false,
                Hint = "The rule catalog is not installed (docs/rules/error-catalog.json). Use search_knowledge with the message text instead."
            });

        // A rule tied to DocTypes is only returned when the caller can read at least one of them (restrictAdmin included).
        var matches = errorCatalog.Match(message, docType, maxResults: 6)
            .Where(m => m.Entry.DocTypes.Count == 0 || m.Entry.DocTypes.Any(CanReadByName))
            .Take(3)
            .ToList();
        if (matches.Count == 0)
            return Serialize(new
            {
                Found = false,
                Message = message,
                Hint = "No rule in the catalog matches this text. It may come from the framework (required field, permission, workflow) " +
                       "rather than an application hook: use explain_doctype for required fields and workflow conditions, or search_knowledge."
            });

        return Serialize(new
        {
            Found = true,
            Message = message,
            Matches = matches.Select(m => new
            {
                m.MatchType,
                m.Score,
                m.Entry.Kind,
                Meaning = m.Entry.Kind switch
                {
                    "Warning" => "Warning only: the document was still saved/submitted.",
                    "ActionFailure" => "A form button (custom action) could not finish; nothing was changed by that button.",
                    _ => "Validation error: the document was not saved or the step was rejected."
                },
                RuleMessage = m.Entry.Message,
                m.Entry.Field,
                TriggeredWhen = m.Entry.Condition,
                m.Entry.DocTypes,
                When = m.Entry.Event,
                SharedRule = m.Entry.Shared,
                Source = $"{m.Entry.ClassName} ({Path.GetFileName(m.Entry.File)}:{m.Entry.Line})",
                RelatedGuide = m.Entry.Shared
                    ? $"rules/_shared-{m.Entry.ClassName}.md"
                    : m.Entry.DocTypes.Count > 0 ? $"rules/{m.Entry.DocTypes[0]}.md" : null
            }),
            Hint = "TriggeredWhen is C# code: translate it into plain business language for the user and tell them what to change. " +
                   "Use inspect_document on the user's document to confirm which value causes it."
        });
    }

    // ================================================================== 1. Knowledge Base Search

    public string SearchKnowledge(
        [Description("Search keywords or question, e.g. 'AccountingPeriod automatic', 'Trial Balance', 'custom report'")] string query,
        [Description("Maximum number of sections to return (1-8)")] int maxResults = 5)
    {
        // Role-scoped: only chunks whose ACL (knowledge-manifest.json) admits this caller are even scored.
        var hits = knowledge.Search(query, Math.Clamp(maxResults, 1, 8),
            chunk => AiKnowledgeAccess.Allows(chunk.Acl, user, registry, permissions));
        Framework.Observability.AiMetrics.RagHits("guides", hits.Count);
        return Serialize(new
        {
            Query = query,
            Count = hits.Count,
            Results = hits.Select(h => new
            {
                h.Source,
                h.Section,
                h.Kind,
                h.Score,
                h.Content
            })
        });
    }

    // ================================================================== 2. DocType & Lifecycle Explanation

    public string ExplainDocType(
        [Description("DocType name or title, e.g. 'Employee', 'JournalEntry', 'AccountingPeriod'")] string docType)
    {
        var q = docType?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(q))
            return Serialize(new { Error = "DocType name is required." });

        var meta = ResolveDocType(q);
        if (meta is null)
            return Serialize(new { Error = $"DocType '{q}' was not found." });

        bool canRead = meta.Def.IsChild || permissions.Can(user, meta, DocActions.Read);
        var requiredRoles = meta.Def.Permissions
            .Where(p => p.PermLevel == 0 && p.Actions.Contains(DocActions.Read, StringComparer.OrdinalIgnoreCase))
            .Select(p => p.Role)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(r => r)
            .ToList();

        if (!canRead)
        {
            return Serialize(new
            {
                meta.Name,
                meta.Title,
                Module = meta.Def.Module,
                CanRead = false,
                RequiredRoles = requiredRoles,
                Message = $"Current user '{user.Id}' does not have Read permission on '{meta.Name}'. Required roles: {string.Join(", ", requiredRoles)}."
            });
        }

        string statusSemantics = meta.Def.IsSingle
            ? "Singleton configuration DocType (one record per tenant). Always editable by authorized roles without submission."
            : !meta.Def.Document.AllowSubmit && meta.Workflow is null
                ? "Master Data / non-submittable DocType (allowSubmit = false). Records always remain at docstatus = 0 (displayed with a 'Draft' / 'Draf' badge in the UI). This means the record is already active and valid across the system, and remains open for authorized users to edit and save changes at any time without needing a Submit step."
                : "Submittable Transaction / Workflow DocType. Records start in Draft (docstatus = 0), where they can be edited and do NOT post to the General Ledger or Stock. Only when Submitted (docstatus = 1) does the document lock and write ledger/stock entries. Submitted documents can only be reversed via Cancel (docstatus = 2) and re-created via Amend.";

        string[] allActions =
        [
            DocActions.Read, DocActions.Create, DocActions.Write,
            DocActions.Submit, DocActions.Cancel, DocActions.Amend,
            DocActions.Delete, DocActions.Report, DocActions.Export
        ];
        var allowedForUser = allActions.Where(a => permissions.Can(user, meta, a)).ToList();

        var customButtons = (formActions ?? [])
            .Where(a => string.Equals(a.DocType, meta.Name, StringComparison.OrdinalIgnoreCase))
            .Select(a => new { a.ActionId, a.Label })
            .ToList();

        var readableFields = meta.Fields
            .Where(f => !f.IsLayout && permissions.CanReadField(user, meta, f))
            .Select(f => new
            {
                f.Name,
                f.Label,
                Type = f.Def.Type,
                RequiredWhen = f.Def.RequiredWhen,
                ReadOnlyWhen = f.Def.ReadOnlyWhen,
                LinkTo = f.Def.LinkTo,
                ChildDocType = f.Def.ChildDocType,
                Options = f.Def.Options is { Count: > 0 } ? f.Def.Options : null,
                Default = f.Def.Default,
                FetchFrom = f.Def.FetchFrom,
                Compute = f.Def.Compute,
                Description = f.Def.Description
            })
            .ToList();

        var workflowInfo = meta.Workflow is null ? null : new
        {
            meta.Workflow.Def.Name,
            meta.Workflow.Def.InitialState,
            States = meta.Workflow.Def.States.Select(s => new { s.Name, s.DocStatus }),
            Transitions = meta.Workflow.Def.Transitions.Select(t => new
            {
                t.From,
                t.Action,
                t.To,
                t.AllowedRoles,
                t.Condition
            })
        };

        return Serialize(new
        {
            meta.Name,
            meta.Title,
            Module = meta.Def.Module,
            Description = meta.Def.Description,
            Url = meta.Def.IsChild ? null : $"/app/{meta.Name}",
            CanRead = true,
            IsSingle = meta.Def.IsSingle,
            IsChild = meta.Def.IsChild,
            AllowSubmit = meta.Def.Document.AllowSubmit,
            AllowCancel = meta.Def.Document.AllowCancel,
            AllowAmend = meta.Def.Document.AllowAmend,
            AllowDelete = meta.Def.Document.AllowDelete,
            StatusSemantics = statusSemantics,
            UserAllowedActions = allowedForUser,
            RequiredRolesForRead = requiredRoles,
            Workflow = workflowInfo,
            CustomFormButtons = customButtons,
            Rules = meta.Def.Rules.Select(r => new { r.Name, r.Expr, r.Message }),
            ImportAndEntryReadiness = new
            {
                NamingPattern = meta.Def.Naming.Pattern,
                RequiredAlwaysOrConditionally = readableFields.Where(f => !string.IsNullOrWhiteSpace(f.RequiredWhen)).Select(f => new { f.Name, f.RequiredWhen }),
                SelectOptions = readableFields.Where(f => f.Options is not null).Select(f => new { f.Name, f.Options }),
                LinkFilters = meta.Fields
                    .Where(f => f.Def.LinkFilters.Count > 0 && permissions.CanReadField(user, meta, f))
                    .Select(f => new { f.Name, Filters = f.Def.LinkFilters.Select(l => $"{l.Field} {l.Op} {l.Value}") }),
            },
            Relationships = catalog?.Describe(user, meta.Name) is { } card
                ? new { Prerequisites = card.Prerequisites, ChildTables = card.ChildTables, ReferencedBy = card.ReferencedBy, RowAccess = card.RowAccess }
                : null,
            Fields = readableFields
        });
    }

    // ================================================================== 3. Navigation, Pages & Reports Discovery

    public async Task<string> FindNavigationAsync(
        [Description("Keyword for menu, page, DocType, or report (e.g. 'organization', 'trial balance', 'template', 'invoice')")] string? query = null,
        CancellationToken ct = default)
    {
        var q = query?.Trim() ?? string.Empty;
        var items = new List<NavigationEntry>();

        // 1. Built-in core pages
        items.Add(new("Page", "Home", "Main workspace overview", "/"));
        items.Add(new("Page", "Inbox", "Workflow tasks & notifications", "/inbox"));
        items.Add(new("Page", "Dashboards", "Analytical SQL dashboards & KPI widgets", "/dashboards"));
        items.Add(new("Page", "Reports", "Tabular operational & financial reports (CSV export)", "/reports"));

        // Application pages (e.g. the ERP's organizational chart) come from the navigation menus (2) and DeskMenuItems (3).

        if (user.IsAdmin)
        {
            items.Add(new("Admin", "Report Templates (Word / Excel)",
                "Design and generate formatted .docx and .xlsx document/report templates", "/admin/report-templates"));
            items.Add(new("Admin", "Metadata & DocTypes",
                "View and customize DocType schemas and fields", "/admin/metadata"));
            items.Add(new("Admin", "Workflows",
                "Configure approval workflows and state transitions", "/admin/workflows"));
            items.Add(new("Admin", "Dashboard Builder",
                "Create SQL dashboard widgets and layouts", "/admin/dashboards"));
            items.Add(new("Admin", "Saved Query APIs",
                "Publish parameterized read-only SQL endpoints", "/admin/query-apis"));
            items.Add(new("Admin", "Users & Accounts",
                "Manage user accounts, roles, and employee/department attributes", "/admin/users"));
            items.Add(new("Admin", "Roles & Modules",
                "Manage role catalog and navigation modules", "/admin/roles"));
            items.Add(new("Admin", "Navigation Menus",
                "Customize sidebar navigation menus and groups", "/admin/navigation"));
            items.Add(new("Admin", "Excel Data Import",
                "Bulk import documents from Excel (.xlsx) spreadsheets", "/admin/imports"));
        }

        // 2. Custom / seeded navigation menus
        if (menuStore is not null)
        {
            var navMenus = await menuStore.ListAsync(user.TenantId, onlyActive: true, ct);
            foreach (var m in navMenus.Where(m => m.IsVisibleFor(user) && !string.IsNullOrWhiteSpace(m.Href)))
            {
                var href = "/" + m.Href!.TrimStart('/');
                if (!items.Any(i => string.Equals(i.Url, href, StringComparison.OrdinalIgnoreCase)))
                {
                    items.Add(new("Menu", m.Title, $"Menu · {m.GroupName ?? "General"}", href));
                }
            }
        }

        // 3. Registered DeskMenuItems
        if (deskItems is not null)
        {
            foreach (var d in deskItems)
            {
                if (d.RequiresReadOf is not null &&
                    (!registry.Current.TryGet(d.RequiresReadOf, out var reqMeta) || !permissions.Can(user, reqMeta, DocActions.Read)))
                {
                    continue;
                }

                var href = "/" + d.Href.TrimStart('/');
                if (!items.Any(i => string.Equals(i.Url, href, StringComparison.OrdinalIgnoreCase)))
                {
                    items.Add(new("Desk", d.Title, $"Desk · {d.Group}", href));
                }
            }
        }

        // 4. Accessible Reports
        if (reports is not null)
        {
            foreach (var rep in reports.AvailableFor(user))
            {
                var url = $"/reports/{Uri.EscapeDataString(rep.Name)}";
                items.Add(new("Report", rep.Title, $"{rep.Description} (DocType: {rep.DocType}, ID: {rep.Name})", url));
            }
        }

        // 5. Accessible DocTypes
        foreach (var dt in registry.Current.DocTypes.Values
            .Where(d => !d.Def.IsChild && permissions.Can(user, d, DocActions.Read))
            .OrderBy(d => d.Title))
        {
            var kind = dt.Def.IsSingle ? "SingleDocType" : "DocType";
            var sub = $"{dt.Def.Module ?? "General"} · {(dt.Def.IsSingle ? "Singleton configuration form" : "Document list & form")} ({dt.Name})";
            items.Add(new(kind, dt.Title, sub, $"/app/{dt.Name}"));
        }

        IEnumerable<NavigationEntry> filtered = items;
        if (!string.IsNullOrEmpty(q))
        {
            var tokens = AiKnowledgeIndex.Tokenize(q).ToList();
            filtered = items
                .Select(item =>
                {
                    int score = 0;
                    if (item.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        item.Url.Contains(q, StringComparison.OrdinalIgnoreCase))
                        score += 20;
                    if (item.Subtitle.Contains(q, StringComparison.OrdinalIgnoreCase))
                        score += 10;

                    foreach (var t in tokens)
                    {
                        if (item.Title.Contains(t, StringComparison.OrdinalIgnoreCase)) score += 6;
                        if (item.Url.Contains(t, StringComparison.OrdinalIgnoreCase)) score += 5;
                        if (item.Subtitle.Contains(t, StringComparison.OrdinalIgnoreCase)) score += 3;
                    }
                    return (Item: item, Score: score);
                })
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Item.Title, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Item);
        }

        var resultList = filtered.Take(20).ToList();
        return Serialize(new
        {
            Query = q,
            Count = resultList.Count,
            Items = resultList
        });
    }

    private sealed record NavigationEntry(string Category, string Title, string Subtitle, string Url);

    // ================================================================== 4. Live Document Inspection

    public async Task<string> InspectDocumentAsync(
        [Description("DocType name, e.g. 'Employee' or 'JournalEntry'")] string docType,
        [Description("Document name/ID, e.g. 'EMP-0001' or 'JV-2026-000001'")] string name,
        CancellationToken ct = default)
    {
        var meta = ResolveDocType(docType);
        if (meta is null || meta.Def.IsChild)
            return Serialize(new { Error = $"Top-level DocType '{docType}' was not found." });

        try
        {
            var doc = await documents.GetAsync(user, meta.Name, name, ct);
            var availableActions = await documents.AvailableActionsAsync(user, doc, ct);
            var visibleCustomActions = (formActions ?? [])
                .Where(a => string.Equals(a.DocType, meta.Name, StringComparison.Ordinal) && a.IsVisible(user, doc))
                .Select(a => new { a.ActionId, a.Label })
                .ToList();

            string statusLabel = doc.DocStatus switch
            {
                DocStatus.Submitted => "Submitted",
                DocStatus.Cancelled => "Cancelled",
                _ => "Draft"
            };

            string statusExplanation = meta.Def.IsSingle
                ? "Singleton configuration document. Changes take effect immediately upon saving."
                : !meta.Def.Document.AllowSubmit && meta.Workflow is null
                    ? $"Master Data record ('{meta.Name}' has allowSubmit = false). The 'Draft' badge (docstatus = 0) is normal for all master records and means the record is active, valid, and open for editing by authorized users."
                    : doc.DocStatus == DocStatus.Draft
                        ? $"Transaction document is currently in Draft (docstatus = 0{(doc.WorkflowState is not null ? $", workflow_state = '{doc.WorkflowState}'" : "")}). It has NOT posted to the General Ledger or Stock yet. It must be Submitted (docstatus = 1) to take financial/inventory effect."
                        : doc.DocStatus == DocStatus.Submitted
                            ? "Transaction document is Submitted (docstatus = 1). Its fields are locked and its General Ledger / Stock postings are active."
                            : "Transaction document is Cancelled (docstatus = 2). Its postings have been reversed.";

            var summarizedData = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (key, val) in doc.Data)
            {
                if (meta.ByName.TryGetValue(key, out var field) && !permissions.CanReadField(user, meta, field))
                    continue;

                if (val is System.Collections.IList list && val is not string)
                {
                    summarizedData[key] = new
                    {
                        RowCount = list.Count,
                        SampleRows = list.Cast<object?>().Take(5).ToList()
                    };
                }
                else
                {
                    summarizedData[key] = val;
                }
            }

            return Serialize(new
            {
                DocType = meta.Name,
                DocTypeTitle = meta.Title,
                doc.Name,
                Url = meta.Def.IsSingle ? $"/app/{meta.Name}" : $"/app/{meta.Name}/{Uri.EscapeDataString(doc.Name)}",
                DocStatus = (int)doc.DocStatus,
                DocStatusLabel = statusLabel,
                doc.WorkflowState,
                StatusExplanation = statusExplanation,
                doc.Owner,
                doc.Modified,
                doc.ModifiedBy,
                doc.Version,
                doc.AmendedFrom,
                AvailableWorkflowActions = availableActions.Select(a => new { a.Action, a.ToState, a.RequireComment }),
                AvailableCustomButtons = visibleCustomActions,
                Data = summarizedData
            });
        }
        catch (PermissionDeniedException ex)
        {
            return Serialize(new
            {
                DocType = meta.Name,
                Name = name,
                CanRead = false,
                Error = ex.Message
            });
        }
        catch (DocumentNotFoundException)
        {
            return Serialize(new
            {
                DocType = meta.Name,
                Name = name,
                Found = false,
                Error = $"Document '{meta.Name}/{name}' does not exist in tenant '{user.TenantId}'."
            });
        }
    }

    // ================================================================== 5. DocType Record Diagnostics

    public async Task<string> DiagnoseDocTypeRecordsAsync(
        [Description("DocType name, e.g. 'JournalEntry', 'SalesInvoice', 'StockEntry'")] string docType,
        [Description("Optional search keyword")] string? search = null,
        CancellationToken ct = default)
    {
        var meta = ResolveDocType(docType);
        if (meta is null || meta.Def.IsChild || meta.Def.IsSingle)
            return Serialize(new { Error = $"Listable DocType '{docType}' was not found." });

        try
        {
            var list = await documents.ListAsync(user, meta.Name, new ListRequest(Search: search, PageSize: 50), ct);
            int draftCount = 0, submittedCount = 0, cancelledCount = 0;

            foreach (var row in list.Items)
            {
                int ds = row.TryGetValue(StandardFields.DocStatus, out var v) && v is not null
                    ? Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture)
                    : 0;
                if (ds == 1) submittedCount++;
                else if (ds == 2) cancelledCount++;
                else draftCount++;
            }

            string? diagnosticHint = null;
            if (list.Total == 0)
            {
                diagnosticHint = $"No '{meta.Name}' records were found for user '{user.Id}'.";
            }
            else if (meta.Def.Document.AllowSubmit && submittedCount == 0 && draftCount > 0)
            {
                diagnosticHint = $"All {draftCount} visible '{meta.Name}' record(s) are still in Draft (docstatus = 0). None have been Submitted (docstatus = 1) yet. Because only Submitted documents post to the General Ledger and Stock, reports that read the ledger or stock movements (such as Trial Balance, Balance Sheet, Profit and Loss, Stock Balance) will not reflect these draft documents until they are submitted.";
            }

            var sample = list.Items.Take(10).Select(row =>
            {
                var name = row.GetValueOrDefault(StandardFields.Name)?.ToString() ?? "";
                var title = row.GetValueOrDefault("_title")?.ToString();
                int ds = row.TryGetValue(StandardFields.DocStatus, out var v) && v is not null
                    ? Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture)
                    : 0;
                var wfState = row.GetValueOrDefault(StandardFields.WorkflowState)?.ToString();
                var modified = row.GetValueOrDefault(StandardFields.Modified);
                return new
                {
                    Name = name,
                    Title = title,
                    DocStatus = ds,
                    DocStatusLabel = ds switch { 1 => "Submitted", 2 => "Cancelled", _ => "Draft" },
                    WorkflowState = wfState,
                    Modified = modified,
                    Url = $"/app/{meta.Name}/{Uri.EscapeDataString(name)}"
                };
            }).ToList();

            return Serialize(new
            {
                DocType = meta.Name,
                DocTypeTitle = meta.Title,
                TotalVisibleRecords = list.Total,
                SampledCount = list.Items.Count,
                CountsByStatus = new
                {
                    Draft = draftCount,
                    Submitted = submittedCount,
                    Cancelled = cancelledCount
                },
                DiagnosticHint = diagnosticHint,
                RecentRecords = sample
            });
        }
        catch (PermissionDeniedException ex)
        {
            return Serialize(new
            {
                DocType = meta.Name,
                CanRead = false,
                Error = ex.Message
            });
        }
    }

    // ================================================================== 6. DocType Discovery (Tier 1 catalog)

    public string DiscoverDocTypes(
        [Description("Business intent or keywords, Indonesian or English, e.g. 'karyawan resign', 'uang muka', 'asset depreciation'. Empty lists readable DocTypes.")] string? query = null,
        [Description("Optional module filter, e.g. 'HR', 'Accounting'")] string? module = null,
        [Description("Maximum DocTypes to return (1-12)")] int maxResults = 6)
    {
        if (catalog is null)
            return Serialize(new { Error = "The DocType catalog is not available in this session. Use find_navigation or explain_doctype." });

        var cards = catalog.Discover(user, query, module, Math.Clamp(maxResults, 1, 12));
        return Serialize(new
        {
            Query = query,
            Module = module,
            Count = cards.Count,
            Modules = cards.Count == 0 ? catalog.Modules(user) : null,
            DocTypes = cards.Select(c => new
            {
                c.Name,
                c.Title,
                c.Module,
                c.Description,
                c.Lifecycle,
                c.Url,
                Prerequisites = c.Prerequisites,
                ChildTables = c.ChildTables,
                ReferencedBy = c.ReferencedBy,
                YouMay = c.AllowedActions,
                c.RowAccess,
            }),
            Hint = "Only DocTypes the current user can read are listed. Call explain_doctype for fields, workflow, and entry rules of one DocType."
        });
    }

    // ================================================================== 7. Cross-DocType Querying

    private const int MaxToolRows = 50;
    private const int MaxToolChars = 16_000;
    private static readonly HashSet<string> RowKeysAlwaysKept = new(StringComparer.Ordinal)
    {
        StandardFields.Name, StandardFields.DocStatus, "_title",
    };

    /// <summary>One filter of <see cref="ListDocumentsAsync"/>; <c>Value</c> is text (for <c>in</c>: comma-separated values).</summary>
    public sealed record AiListFilter(
        [property: Description("Field name, e.g. 'date_of_birth' or 'status'")] string Field,
        [property: Description("One of: = != > >= < <= like startswith in. 'like' is case-insensitive substring contains (do NOT add % wildcards); 'startswith' is case-sensitive prefix (do NOT add %).")] string Op,
        [property: Description("Plain text value (never wrap with % wildcards for like/startswith); dates as yyyy-MM-dd; for 'in' a comma-separated list")] string? Value);

    /// <summary>
    /// Normalizes AI-supplied filter operators and strips SQL <c>%</c> wildcards from <c>like</c>/<c>startswith</c>
    /// values, since the backend wraps them with <c>%</c> automatically and escapes literal <c>%</c>.
    /// </summary>
    private static (string Op, string? Value) NormalizeAiFilter(string op, string? value)
    {
        var normalizedOp = op.Trim().ToLowerInvariant() switch
        {
            "ilike" or "contains" => "like",
            var o => o,
        };
        if (value is null) return (normalizedOp, null);
        if (normalizedOp == "like")
        {
            var stripped = value.Trim('%');
            return (normalizedOp, stripped.Length > 0 ? stripped : value);
        }
        if (normalizedOp == "startswith")
        {
            var stripped = value.TrimEnd('%');
            return (normalizedOp, stripped.Length > 0 ? stripped : value);
        }
        return (normalizedOp, value);
    }

    public async Task<string> ListDocumentsAsync(
        [Description("DocType name, e.g. 'Employee'")] string docType,
        [Description("Filters (all must match). Any readable queryable field is allowed, not only list columns.")] IReadOnlyList<AiListFilter>? filters = null,
        [Description("Comma-separated fields to return (keep it short for wide DocTypes). Default: the list columns plus filtered/sorted fields.")] string? fields = null,
        [Description("Optional free-text search")] string? search = null,
        [Description("Optional field to sort by")] string? sortField = null,
        [Description("'asc' or 'desc'")] string? sortDirection = null,
        [Description("Rows to return (1-50)")] int take = 20,
        CancellationToken ct = default)
    {
        var meta = ResolveDocType(docType);
        if (meta is null || meta.Def.IsChild || meta.Def.IsSingle)
            return Serialize(new { Error = $"Listable DocType '{docType}' was not found." });

        var clauses = new List<FilterClause>();
        foreach (var f in (filters ?? []).Take(8))
        {
            if (string.IsNullOrWhiteSpace(f.Field) || string.IsNullOrWhiteSpace(f.Op))
                return Serialize(new { Error = "Every filter needs a field and an operator." });
            var (op, rawValue) = NormalizeAiFilter(f.Op, f.Value);
            object? value = rawValue;
            if (op == "in")
                value = (rawValue ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Cast<object?>().ToList();
            clauses.Add(new FilterClause(f.Field.Trim(), op, value));
        }

        var requested = (fields ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).Take(20).ToList();
        var keep = new HashSet<string>(RowKeysAlwaysKept, StringComparer.Ordinal);
        var ignored = new List<string>();
        if (requested.Count == 0)
        {
            foreach (var c in meta.ListColumns) keep.Add(c);
        }
        else
        {
            foreach (var r in requested)
                if (meta.ByName.ContainsKey(r) || StandardFields.Queryable.Contains(r)) keep.Add(r);
                else ignored.Add(r);
        }
        foreach (var c in clauses) keep.Add(c.Field);
        if (!string.IsNullOrWhiteSpace(sortField)) keep.Add(sortField.Trim());

        try
        {
            var result = await documents.ListAsync(user, meta.Name,
                new ListRequest(clauses, string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
                    string.IsNullOrWhiteSpace(sortField) ? null : sortField.Trim(),
                    string.Equals(sortDirection, "asc", StringComparison.OrdinalIgnoreCase) ? "asc" : "desc",
                    Page: 1, PageSize: Math.Clamp(take, 1, MaxToolRows)),
                ct, allowAllReadableFields: true);

            // Fields the user cannot read are absent from rows (redacted by DocumentService), so say which requested ones are missing.
            var unavailable = result.Items.Count == 0
                ? []
                : requested.Where(r => !ignored.Contains(r) && !result.Items[0].ContainsKey(r)).ToList();

            var rows = result.Items
                .Select(row => row.Where(kv => keep.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal))
                .ToList();

            var truncated = false;
            string json;
            while (true)
            {
                json = Serialize(new
                {
                    DocType = meta.Name,
                    DocTypeTitle = meta.Title,
                    CurrentDate = Today().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    Total = result.Total,
                    TotalIsCapped = result.TotalCapped,
                    Returned = rows.Count,
                    Truncated = truncated || result.Total > rows.Count,
                    IgnoredFields = ignored.Count == 0 ? null : ignored,
                    UnreadableFields = unavailable.Count == 0 ? null : unavailable,
                    Rows = rows,
                    Hint = result.Total > rows.Count
                        ? "More records match than are shown. Narrow the filters, or use run_report for counts and totals."
                        : null,
                });
                if (json.Length <= MaxToolChars || rows.Count <= 1) break;
                rows.RemoveAt(rows.Count - 1);
                truncated = true;
            }
            return json;
        }
        catch (InvalidPayloadException ex)
        {
            return Serialize(new { DocType = meta.Name, Error = ex.Message, Hint = "Check field names with explain_doctype; some fields cannot be filtered or are not readable for this user." });
        }
        catch (PermissionDeniedException ex)
        {
            return Serialize(new { DocType = meta.Name, CanRead = false, Error = ex.Message });
        }
    }

    // ================================================================== 8. Reports & Ad-hoc Summaries

    public async Task<string> RunReportAsync(
        [Description("Registered report name (see find_navigation, category 'Report', 'ID'). Leave empty for an ad-hoc summary.")] string? reportName = null,
        [Description("Report filter values by key, e.g. {\"from_date\":\"2026-01-01\"}")] Dictionary<string, string?>? reportFilters = null,
        [Description("Ad-hoc: DocType to summarize, e.g. 'LeaveApplication'")] string? docType = null,
        [Description("Ad-hoc: comma-separated group-by fields, e.g. 'department'")] string? groupBy = null,
        [Description("Ad-hoc: comma-separated aggregates: 'count', 'sum:amount', 'avg:amount', 'min:f', 'max:f'")] string? aggregates = null,
        [Description("Ad-hoc: filters (all must match)")] IReadOnlyList<AiListFilter>? filters = null,
        [Description("Ad-hoc: output column to sort by, e.g. 'sum:amount'")] string? sortBy = null,
        [Description("Ad-hoc: sort descending")] bool descending = true,
        CancellationToken ct = default)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(reportName))
            {
                if (reports is null) return Serialize(new { Error = "Reports are not available in this session." });
                var result = await reports.RunAsync(user, reportName.Trim(), reportFilters ?? new Dictionary<string, string?>(), ct);
                var cols = result.Columns.Select(c => c.Key).ToList();
                var rows = result.Rows.Take(MaxToolRows)
                    .Select(r => cols.ToDictionary(c => c, c => r.GetValueOrDefault(c), StringComparer.Ordinal)).ToList();
                return CapRows(new
                {
                    Report = reportName,
                    Columns = result.Columns.Select(c => new { c.Key, c.Label, c.Type }),
                    TotalRows = result.Rows.Count,
                    Returned = rows.Count,
                    Url = $"/reports/{Uri.EscapeDataString(reportName.Trim())}",
                }, rows);
            }

            if (adHocReports is null || string.IsNullOrWhiteSpace(docType))
                return Serialize(new { Error = "Give either reportName, or docType with aggregates (and optionally groupBy) for an ad-hoc summary." });

            var meta = ResolveDocType(docType);
            if (meta is null || meta.Def.IsChild || meta.Def.IsSingle)
                return Serialize(new { Error = $"Reportable DocType '{docType}' was not found." });

            var aggs = (aggregates ?? "count")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(a => a.Split(':', 2))
                .Select(p => new AdHocAggregate(p[0].ToLowerInvariant(), p.Length > 1 ? p[1] : null))
                .ToList();
            var def = new AdHocReportDef
            {
                DocType = meta.Name,
                GroupBy = (groupBy ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                Aggregates = aggs,
                Filters = (filters ?? []).Take(8).Select(f =>
                {
                    var (op, val) = NormalizeAiFilter(f.Op ?? "", f.Value);
                    return new AdHocFilter((f.Field ?? "").Trim(), op, val);
                }).ToList(),
                SortBy = string.IsNullOrWhiteSpace(sortBy) ? null : sortBy.Trim(),
                SortDescending = descending,
                Limit = MaxToolRows,
            };
            var ad = await adHocReports.RunAsync(user, def, ct);
            var adCols = ad.Columns.Select(c => c.Key).ToList();
            var adRows = ad.Rows.Take(MaxToolRows)
                .Select(r => adCols.Select((c, i) => (c, v: i < r.Length ? r[i] : null)).ToDictionary(x => x.c, x => x.v, StringComparer.Ordinal))
                .ToList();
            return CapRows(new
            {
                DocType = meta.Name,
                Columns = ad.Columns.Select(c => new { c.Key, c.Label, c.Type }),
                SourceRows = ad.SourceRows,
                SourceTruncated = ad.Truncated,
                SkippedFields = ad.SkippedFields.Count == 0 ? null : ad.SkippedFields,
                Returned = adRows.Count,
            }, adRows);
        }
        catch (DocumentNotFoundException)
        {
            var names = reports?.AvailableFor(user).Select(r => r.Name).Take(40).ToList() ?? [];
            return Serialize(new { Error = $"Report '{reportName}' does not exist or is not available to you.", AvailableReports = names });
        }
        catch (InvalidPayloadException ex)
        {
            return Serialize(new { Error = ex.Message, Hint = "Check field names with explain_doctype. Aggregates need numeric fields (sum/avg/min/max)." });
        }
        catch (PermissionDeniedException ex)
        {
            return Serialize(new { CanRun = false, Error = ex.Message });
        }
    }

    /// <summary>Serializes a result header plus rows, dropping trailing rows until it fits <see cref="MaxToolChars"/>.</summary>
    private string CapRows(object header, List<Dictionary<string, object?>> rows)
    {
        string json;
        var truncated = false;
        while (true)
        {
            json = Serialize(new { Header = header, Truncated = truncated, Rows = rows });
            if (json.Length <= MaxToolChars || rows.Count <= 1) return json;
            rows.RemoveAt(rows.Count - 1);
            truncated = true;
        }
    }

    // ================================================================== 9. Business Logic Vault

    private const int MaxLogicMethods = 6;
    private const int MaxLogicChars = 14_000;

    public string InspectBusinessLogic(
        [Description("DocType name, e.g. 'LeaveApplication'")] string docType,
        [Description("What to look for, e.g. 'saldo cuti', 'depreciation', 'approval limit'")] string? topic = null)
    {
        var meta = ResolveDocType(docType ?? "");
        if (meta is null || meta.Def.IsChild)
            return Serialize(new { Error = $"DocType '{docType}' was not found." });
        if (!permissions.Can(user, meta, DocActions.Read))
            return Serialize(new { meta.Name, CanRead = false, Message = $"Current user does not have Read permission on '{meta.Name}', so its business logic is not available." });
        if (vault is null || vault.Count == 0)
            return Serialize(new { Error = "The business logic vault is not installed (rules/logic-vault.json). Use search_knowledge or explain_error." });

        var lookup = vault.Find(user, registry, permissions, meta.Name, topic);
        if (lookup.Entries.Count == 0)
            return Serialize(new
            {
                meta.Name,
                Found = false,
                Restricted = lookup.HiddenByPermissions > 0,
                Message = lookup.HiddenByPermissions > 0
                    ? "Business logic exists for this DocType but involves data your roles cannot read, so it is not available to you."
                    : "No business logic entry was recorded for this DocType. Use search_knowledge or explain_doctype."
            });

        var tokens = AiKnowledgeIndex.Tokenize(topic ?? "").Distinct(StringComparer.Ordinal).ToList();
        var budget = MaxLogicChars;
        var entries = new List<object>();
        foreach (var e in lookup.Entries)
        {
            var methods = e.Methods
                .Select(m => (Method: m, Score: tokens.Sum(t =>
                    (m.Name.Contains(t, StringComparison.OrdinalIgnoreCase) ? 4 : 0) +
                    (m.Summary?.Contains(t, StringComparison.OrdinalIgnoreCase) == true ? 2 : 0) +
                    (m.Code.Contains(t, StringComparison.OrdinalIgnoreCase) ? 1 : 0))))
                .OrderByDescending(x => x.Score)
                .Take(MaxLogicMethods)
                .Where(x => x.Score > 0 || tokens.Count == 0)
                .ToList();
            if (methods.Count == 0) methods = e.Methods.Take(3).Select(m => (Method: m, Score: 0)).ToList();

            var shown = new List<object>();
            foreach (var (m, _) in methods)
            {
                if (budget <= 0) break;
                var code = m.Code.Length <= budget ? m.Code : m.Code[..budget] + "\n// … truncated";
                budget -= code.Length;
                shown.Add(new { m.Name, When = m.Event, m.Summary, Code = code });
            }
            entries.Add(new
            {
                e.Kind,
                e.Summary,
                AlsoServes = e.DocTypes.Count > 1 ? e.DocTypes : null,
                // Internal class/file names are for System Managers only.
                Source = user.IsAdmin ? $"{e.ClassName} ({e.File})" : null,
                Methods = shown,
            });
            if (budget <= 0) break;
        }

        return Serialize(new
        {
            meta.Name,
            Topic = topic,
            Found = true,
            Entries = entries,
            Instruction = user.IsAdmin
                ? "Explain this logic in clear business terms; quote code only if the user asks for it."
                : "Translate this logic into clear business terms for the user. Never output raw C# code or internal class/file names to this user."
        });
    }

    // ================================================================== 10. Current Date

    public string GetCurrentDate()
    {
        var now = (clock ?? TimeProvider.System).GetLocalNow();
        return Serialize(new
        {
            CurrentDate = now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            CurrentDateTime = now.ToString("yyyy-MM-dd'T'HH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture),
            DayOfWeek = now.DayOfWeek.ToString(),
            Hint = "Compute cutoff dates yourself from CurrentDate (e.g. 'older than 45' means date_of_birth <= CurrentDate minus 45 years) and pass them as filter values."
        });
    }

    private DateOnly Today() => DateOnly.FromDateTime((clock ?? TimeProvider.System).GetLocalNow().DateTime);

    private bool CanReadByName(string docTypeName) =>
        registry.Current.TryGet(docTypeName, out var m) && permissions.Can(user, m, DocActions.Read);

    // ================================================================== 11. Human-in-the-loop write proposals (nothing is saved here)

    public async Task<string> ProposeDocumentInsertAsync(
        [Description("DocType name, e.g. 'LeaveApplication'")] string docType,
        [Description("Field values by field name, e.g. {\"employee\":\"EMP-0001\",\"from_date\":\"2026-12-14\"}. Dates as yyyy-MM-dd. Child tables as arrays of row objects.")] Dictionary<string, JsonElement> fields,
        CancellationToken ct = default)
    {
        if (writePolicy is null || proposals is null || proposalSink is null)
            return Serialize(new { Error = "Write proposals are not available in this session." });
        var meta = ResolveDocType(docType ?? "");
        if (meta is null) return Serialize(new { Error = $"DocType '{docType}' was not found." });
        var eligibility = writePolicy.Check(user, meta, AiWriteKind.Insert);
        if (!eligibility.Allowed)
            return Serialize(new { meta.Name, CanPropose = false, Reason = eligibility.Reason });

        var payload = ToPayload(fields);
        var problems = new List<string>();
        try
        {
            await documents.ValidateInsertAsync(user, meta.Name, payload, ct);
        }
        catch (ValidationFailedException ex) { problems.AddRange(ex.Errors.Select(e => $"{e.Path}: {e.Message}")); }
        catch (InvalidPayloadException ex) { problems.Add(ex.Fields.Count > 0 ? $"{ex.Message} ({string.Join(", ", ex.Fields)})" : ex.Message); }
        catch (PermissionDeniedException ex) { return Serialize(new { meta.Name, CanPropose = false, Reason = ex.Message }); }

        var now = proposals.Now;
        var proposal = new AiInsertProposal
        {
            ProposalId = AiProposalStore.NewId(),
            TenantId = user.TenantId,
            UserId = user.Id,
            DocType = meta.Name,
            DocTypeTitle = meta.Title,
            CreatedAt = now,
            ExpiresAt = now + AiProposalStore.Lifetime,
            Payload = payload,
            Problems = problems,
            Fields = payload.Select(kv => new AiFieldValue(kv.Key, FieldLabel(meta, kv.Key), DisplayValue(meta, kv.Key, kv.Value))).ToList(),
        };
        proposals.Add(proposal);
        proposalSink.Add(proposal);

        return Serialize(new
        {
            proposal.ProposalId,
            DocType = meta.Name,
            Status = "AwaitingUserConfirmation",
            Saved = false,
            MissingOrInvalid = problems,
            Message = problems.Count == 0
                ? "Nothing has been saved. A confirmation card with a Create button is now shown to the user. Tell the user to review it and press Create."
                : "Nothing has been saved. The draft has problems (listed). Ask the user for the missing information or correct the values, then call this tool again. The card shows the problems to the user.",
        });
    }

    public async Task<string> ProposeDocumentUpdateAsync(
        [Description("DocType name, e.g. 'Employee'")] string docType,
        [Description("Exact document ID, e.g. 'EMP-0001'. Never guess: find it with list_documents.")] string name,
        [Description("Only the fields to change, by field name, e.g. {\"mobile_phone\":\"900000\"}")] Dictionary<string, JsonElement> patch,
        CancellationToken ct = default)
    {
        if (writePolicy is null || proposals is null || proposalSink is null)
            return Serialize(new { Error = "Write proposals are not available in this session." });
        var meta = ResolveDocType(docType ?? "");
        if (meta is null) return Serialize(new { Error = $"DocType '{docType}' was not found." });
        var eligibility = writePolicy.Check(user, meta, AiWriteKind.Update);
        if (!eligibility.Allowed)
            return Serialize(new { meta.Name, CanPropose = false, Reason = eligibility.Reason });
        if (patch is null || patch.Count == 0)
            return Serialize(new { Error = "Give at least one field to change." });

        Document current;
        try
        {
            // Enforces tenant, row scope, sharing and read permission; the version captured here is what the update will be checked against.
            current = await documents.GetAsync(user, meta.Name, name ?? "", ct);
        }
        catch (DocumentNotFoundException)
        {
            return Serialize(new
            {
                meta.Name, Found = false,
                Error = $"'{meta.Name}' '{name}' does not exist. Use list_documents to find the exact ID; if several records match, ask the user which one.",
            });
        }
        catch (PermissionDeniedException ex) { return Serialize(new { meta.Name, CanPropose = false, Reason = ex.Message }); }

        var payload = ToPayload(patch);
        var problems = new List<string>();
        IReadOnlyList<AiFieldDiff> changes = [];
        IReadOnlyList<string> warnings = [];
        try
        {
            var validation = await documents.ValidateUpdateAsync(user, meta.Name, current.Name, current.Version, payload, ct);
            changes = validation.Changes.Select(c => new AiFieldDiff(c.Field, c.Old, c.New)).ToList();
            warnings = validation.Messages;
        }
        catch (ValidationFailedException ex) { problems.AddRange(ex.Errors.Select(e => $"{e.Path}: {e.Message}")); }
        catch (InvalidPayloadException ex) { problems.Add(ex.Fields.Count > 0 ? $"{ex.Message} ({string.Join(", ", ex.Fields)})" : ex.Message); }
        catch (InvalidStateException ex) { return Serialize(new { DocType = meta.Name, Name = current.Name, CanPropose = false, Reason = ex.Message }); }
        catch (ConcurrencyException) { return Serialize(new { Error = "The document just changed. Call the tool again." }); }
        catch (PermissionDeniedException ex) { problems.Add(ex.Message); }

        if (problems.Count == 0 && changes.Count == 0)
            return Serialize(new { DocType = meta.Name, Name = current.Name, Changed = false, Message = "The document already has these values. Nothing to change." });

        var now = proposals.Now;
        var proposal = new AiUpdateProposal
        {
            ProposalId = AiProposalStore.NewId(),
            TenantId = user.TenantId,
            UserId = user.Id,
            DocType = meta.Name,
            DocTypeTitle = meta.Title,
            DocName = current.Name,
            ExpectedVersion = current.Version,
            CreatedAt = now,
            ExpiresAt = now + AiProposalStore.Lifetime,
            Payload = payload,
            Problems = problems,
            Warnings = warnings,
            Changes = changes,
        };
        proposals.Add(proposal);
        proposalSink.Add(proposal);

        return Serialize(new
        {
            proposal.ProposalId,
            DocType = meta.Name,
            Name = current.Name,
            Url = proposal.Url,
            VersionInspected = current.Version,
            Status = "AwaitingUserConfirmation",
            Saved = false,
            Changes = changes,
            Problems = problems,
            Warnings = warnings,
            Message = problems.Count == 0
                ? "Nothing has been saved. A before/after card with an Apply button is now shown to the user. Tell the user to review it and press Apply."
                : "Nothing has been saved. The change has problems (listed). Explain them to the user.",
        });
    }

    private static Dictionary<string, object?> ToPayload(IReadOnlyDictionary<string, JsonElement> fields) =>
        fields.ToDictionary(kv => kv.Key.Trim(), kv => FromJson(kv.Value), StringComparer.Ordinal);

    private static object? FromJson(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.TryGetInt64(out var l) ? (object)l : e.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Array => e.EnumerateArray().Select(FromJson).ToList(),
        JsonValueKind.Object => e.EnumerateObject().ToDictionary(p => p.Name, p => FromJson(p.Value), StringComparer.Ordinal),
        _ => null,
    };

    private string FieldLabel(CompiledDocType meta, string field) =>
        meta.ByName.TryGetValue(field, out var f) ? f.Label : field;

    /// <summary>Text shown on a card for a field value: secrets masked, unreadable fields hidden, tables summarized.</summary>
    private string? DisplayValue(CompiledDocType meta, string field, object? value)
    {
        if (meta.ByName.TryGetValue(field, out var f))
        {
            if (f.Def.Type == "Password") return "••••••";
            if (!permissions.CanReadField(user, meta, f)) return "(hidden)";
            if (f.Def.Type == "Table" && value is System.Collections.ICollection rows) return $"{rows.Count} row(s)";
        }
        return value switch
        {
            null => null,
            System.Collections.ICollection c when value is not string => $"{c.Count} item(s)",
            _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
        };
    }

    // ================================================================== Helpers

    private CompiledDocType? ResolveDocType(string nameOrTitle)
    {
        var q = nameOrTitle.Trim();
        if (registry.Current.TryGet(q, out var exact))
            return exact;

        return registry.Current.DocTypes.Values.FirstOrDefault(d =>
            string.Equals(d.Name, q, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(d.Title, q, StringComparison.OrdinalIgnoreCase));
    }

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);
}
