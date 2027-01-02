using System.Text.Json;
using System.Text.Json.Serialization;

namespace Framework.Metadata;

// Model metadata dipisah per tanggung jawab (RFC §5): dokumen, field, list view, permission, API, workflow.

public sealed class DocTypeDef
{
    public string Name { get; set; } = "";
    public int Version { get; set; } = 1;
    public string Title { get; set; } = "";
    public string? Module { get; set; }
    public string? Description { get; set; }
    public bool IsChild { get; set; }
    /// <summary>Single DocType: tepat satu dokumen per tenant (mis. pengaturan). Nama dokumen = nama DocType; tidak bisa dihapus.</summary>
    public bool IsSingle { get; set; }
    /// <summary>Auto Repeat: controls whether this DocType supports recurring schedule automation.</summary>
    public bool AllowAutoRepeat { get; set; }
    public StorageDef Storage { get; set; } = new();
    public DocumentDef Document { get; set; } = new();
    public NamingDef Naming { get; set; } = new();
    public List<FieldDef> Fields { get; set; } = [];
    public List<RuleDef> Rules { get; set; } = [];
    public List<DocHookDef> Hooks { get; set; } = [];
    public DataMigrationPlanDef? DataMigration { get; set; }
    public ListViewDef ListView { get; set; } = new();
    /// <summary>
    /// Extra database indexes for queries that list view settings do not describe, e.g. hooks that look up by two
    /// fields together. Single fields used in list filters, sorting and search are indexed automatically.
    /// </summary>
    public List<IndexDef>? Indexes { get; set; }
    public List<PermissionDef> Permissions { get; set; } = [];
    public ApiDef Api { get; set; } = new();
    /// <summary>Impor Excel/CSV. Default aktif untuk DocType yang bukan child table.</summary>
    public ImportDef Import { get; set; } = new();
    public string? Workflow { get; set; }
    /// <summary>Format cetak (A4). Bila null, dipakai format default dari layout form.</summary>
    public PrintFormatDef? PrintFormat { get; set; }
    /// <summary>AI assistant settings for this DocType. Null = defaults.</summary>
    public AiDef? Ai { get; set; }
}

/// <summary>
/// Per-DocType AI assistant settings (<c>"ai": { "allowWriteProposal": false }</c>).
/// </summary>
public sealed class AiDef
{
    /// <summary>
    /// <c>false</c>: the assistant never prepares inserts, updates or imports for this DocType (use for engine-generated
    /// documents such as payslips or ledger entries). <c>null</c> (default): allowed when the caller's permissions allow it,
    /// except DocTypes with <c>restrictAdmin</c>, which require an explicit <c>true</c>.
    /// </summary>
    public bool? AllowWriteProposal { get; set; }

    /// <summary>
    /// <c>true</c>: documents of this DocType are indexed (PostgreSQL full text) so the assistant can answer questions from them
    /// (<c>"ai": { "index": true, "titleField": "title", "fields": ["summary", "content"] }</c>). Opt-in per DocType; never for
    /// DocTypes with <c>restrictAdmin</c>. Fields above permission level 0 are never indexed.
    /// </summary>
    public bool Index { get; set; }

    /// <summary>Fields whose text is indexed. Only Data, Small Text, Text, Long Text and Text Editor fields at permission level 0 count.</summary>
    public List<string> Fields { get; set; } = [];

    /// <summary>Field shown as the title of a search hit (default: the document name).</summary>
    public string? TitleField { get; set; }

    /// <summary>Optional Check field that must be set for a document to be indexed (e.g. <c>is_published</c>). Submittable DocTypes are indexed only when submitted.</summary>
    public string? PublishedField { get; set; }
}

/// <summary>
/// A PostgreSQL index on fields of one DocType, built in the background like the list view indexes.
/// <c>{ "fields": ["employee", "work_date"] }</c> serves filters on employee, or employee and work_date together
/// (equality or range), sorted by work_date. <c>{ "fields": ["materialized_path"], "prefix": true }</c> serves the
/// "startswith" filter on the last field (case-sensitive prefix, e.g. every unit under "/HQ/FIN/").
/// </summary>
public sealed class IndexDef
{
    /// <summary>1–4 fields, most selective equality filters first.</summary>
    public List<string> Fields { get; set; } = [];
    /// <summary>The last field is a text field queried with "startswith".</summary>
    public bool Prefix { get; set; }
}

public sealed class DataMigrationPlanDef
{
    public int FromVersion { get; set; }
    public List<DataMigrationOperationDef> Operations { get; set; } = [];
}

public sealed class DataMigrationOperationDef
{
    public string Type { get; set; } = "RenameField";
    public string? FromField { get; set; }
    public string? ToField { get; set; }
    public string? Field { get; set; }
    public JsonElement? Value { get; set; }
}

public sealed class DocHookDef
{
    public string Name { get; set; } = "";
    public string Event { get; set; } = "BeforeValidate";
    public bool Enabled { get; set; } = true;
    public DocHookConditionDef? When { get; set; }
    public List<DocHookActionDef> Actions { get; set; } = [];
}

public sealed class DocHookConditionDef
{
    public string Field { get; set; } = "";
    public string Operator { get; set; } = "Equals";
    public JsonElement? Value { get; set; }
}

public sealed class DocHookActionDef
{
    public string Type { get; set; } = "Reject";
    public string? Message { get; set; }
    public string? Field { get; set; }
    public string? EventType { get; set; }
}

/// <summary>Format cetak dokumen (RFC: generic views). Hanya deklaratif — tidak ada template berisi kode.</summary>
public sealed class PrintFormatDef
{
    /// <summary>Judul dokumen di kertas, mis. "Pengajuan Pembelian".</summary>
    public string? Title { get; set; }
    /// <summary>Blok isian. Bila null, diambil dari section form (field yang boleh dibaca user).</summary>
    public List<PrintSectionDef>? Sections { get; set; }
    /// <summary>Kolom per child table, mis. { "items": ["item_name", "qty", "rate", "amount"] }. Default: semua kolom.</summary>
    public Dictionary<string, List<string>>? TableColumns { get; set; }
    /// <summary>Field yang ditampilkan di blok total, mis. ["total"].</summary>
    public List<string> TotalFields { get; set; } = [];
    /// <summary>Field angka yang ditulis terbilang (Rupiah), mis. "total".</summary>
    public string? AmountInWordsField { get; set; }
    /// <summary>Kotak tanda tangan elektronik, diisi otomatis dari riwayat workflow.</summary>
    public List<PrintSignatureDef> Signatures { get; set; } = [];
    public string? FooterNote { get; set; }
    /// <summary>Tanda air DRAFT / BELUM DISETUJUI / DITOLAK untuk dokumen yang belum final.</summary>
    public bool Watermark { get; set; } = true;

    // ---- compact layout (docs/guides/compact-print.md) ----

    /// <summary>
    /// Plain business layout: party at the right, title with number, one row of key data, items, totals. Prints only
    /// what is named here: tables without <see cref="TableColumns"/> and fields outside the lists never reach the paper.
    /// </summary>
    public bool Compact { get; set; }
    /// <summary>Who the document is for; the first entry whose field has a value is printed.</summary>
    public List<PrintPartyDef> Party { get; set; } = [];
    /// <summary>Key data in one row under the title (dates, references). Empty values are left out.</summary>
    public List<string> InfoFields { get; set; } = [];
    /// <summary>Per table: code, name and description of a line in one first column.</summary>
    public Dictionary<string, PrintLineTextDef>? LineText { get; set; }
    /// <summary>Tables printed only when they have more than one row, such as a payment schedule.</summary>
    public List<string> OnlyWhenSeveralRows { get; set; } = [];
    /// <summary>Empty places for a handwritten signature, e.g. ["Delivered by", "Received by"].</summary>
    public List<string> SignLines { get; set; } = [];

    /// <summary>
    /// Message to send with the PDF over WhatsApp; the form shows the button when this is set. Placeholders: {name}, {title},
    /// {party} and every field of the document. A line with an empty placeholder is left out. Translated like the paper, with
    /// the key "print:&lt;DocType&gt;.chatMessage" (docs/guides/whatsapp.md).
    /// </summary>
    public string? ChatMessage { get; set; }
}

public sealed class PrintPartyDef
{
    /// <summary>Link or DynamicLink field that holds the party.</summary>
    public string Field { get; set; } = "";
    /// <summary>DocType of the party when <see cref="Field"/> is a text field that holds its name; null for Link and DynamicLink.</summary>
    public string? DocType { get; set; }
    /// <summary>Link field of the party that holds its address; null = the address fields are on the party itself.</summary>
    public string? AddressLink { get; set; }
    /// <summary>Address lines; several fields on one line are separated by a space, e.g. "city province postal_code".</summary>
    public List<string> AddressLines { get; set; } = [];
    /// <summary>Field of the party with the language of its documents ("en", "English", …); null or empty = Print:Language.</summary>
    public string? LanguageField { get; set; }
    /// <summary>
    /// Phone numbers for WhatsApp, the best one first: a field of the party ("phone"), a field of a document the party links to
    /// ("primary_contact.mobile"), or the same from the printed document ("document.contact.mobile").
    /// </summary>
    public List<string> PhoneFields { get; set; } = [];
    /// <summary>Further fields of the party, printed with their label (phone, tax ID).</summary>
    public List<string> Fields { get; set; } = [];
}

public sealed class PrintLineTextDef
{
    public string? Code { get; set; }
    public string Title { get; set; } = "";
    public string? Detail { get; set; }
    public string? Label { get; set; }
}

public sealed class PrintSectionDef
{
    public string? Title { get; set; }
    public List<string> Fields { get; set; } = [];
}

public sealed class PrintSignatureDef
{
    public string Label { get; set; } = "";
    /// <summary>Ditandatangani oleh actor yang memindahkan dokumen dari state ini (opsional)…</summary>
    public string? FromState { get; set; }
    /// <summary>…ke salah satu state ini, mis. ["Disetujui", "Menunggu Finance"].</summary>
    public List<string> ToStates { get; set; } = [];
    /// <summary>Sembunyikan kotak bila tidak pernah ditandatangani dan dokumen sudah tidak menunggu proses.</summary>
    public bool Optional { get; set; }
}

public sealed class StorageDef
{
    /// <summary>"document" (tabel generik + payload JSON) atau "relational" (tabel per DocType).</summary>
    public string Strategy { get; set; } = "document";
    public string? Table { get; set; }
}

public sealed class DocumentDef
{
    public bool TrackChanges { get; set; } = true;
    public bool AllowSubmit { get; set; }
    public bool AllowCancel { get; set; }
    public bool AllowAmend { get; set; }
    public bool AllowDelete { get; set; } = true;
    /// <summary>
    /// Allows <c>DocumentService.RenameAsync</c> to change a document's name and rewrite every reference to it.
    /// Off by default: renaming rewrites rows across the whole tenant and cannot be undone by a second rename
    /// once other systems have seen the new name, so a DocType opts in deliberately.
    /// </summary>
    public bool AllowRename { get; set; }
    /// <summary>
    /// When true, Administrator and System Manager do not automatically bypass DocType permissions;
    /// access is granted only through explicit role rules (e.g. HR-Payroll for Payslip).
    /// </summary>
    public bool RestrictAdmin { get; set; }
}

/// <summary>
/// Filter statis untuk field Link: dokumen tujuan harus memenuhi semua filter (mis. is_group = false).
/// Diterapkan di pencarian/lookup DAN diperiksa ulang server saat dokumen disimpan.
/// </summary>
public sealed class LinkFilterDef
{
    public string Field { get; set; } = "";
    /// <summary>"=", "!=", atau "in" (Value berupa array).</summary>
    public string Op { get; set; } = "=";
    public System.Text.Json.JsonElement Value { get; set; }
}

public sealed class ImportDef
{
    public bool Enabled { get; set; } = true;
}

public sealed class NamingDef
{
    /// <summary>Pola nama, mis. "PR-{YYYY}-{#####}". Token: {YYYY}, {MM}, {#..#}.</summary>
    public string Pattern { get; set; } = "{doctype}-{#####}";
}

public sealed class FieldDef
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "Data";
    public string Label { get; set; } = "";
    public string? Description { get; set; }
    public string? Tab { get; set; }
    public string? Section { get; set; }
    /// <summary>
    /// Optional tab INSIDE the section ("tab in section"): fields of one section with the same subTab are shown
    /// together in that inner tab; fields without subTab are shown above the inner tabs.
    /// </summary>
    public string? SubTab { get; set; }
    public int Column { get; set; } = 1;
    public string? RequiredWhen { get; set; }
    public string? VisibleWhen { get; set; }
    public string? ReadOnlyWhen { get; set; }
    /// <summary>
    /// The value is kept from a reader for whom this is true (checked by the server on every read: form, list, export, report, print,
    /// API, history). Unlike <see cref="VisibleWhen"/>, which only hides the input on the form. For a column of a child DocType,
    /// <c>parent.x</c> is a field of the document. Such a reader cannot change the value either; saving keeps what is stored.
    /// </summary>
    public string? HiddenWhen { get; set; }
    public JsonElement? Default { get; set; }
    public string? Compute { get; set; }
    /// <summary>"linkField.targetField" — nilai diambil server dari dokumen tertaut.</summary>
    public string? FetchFrom { get; set; }
    public string? LinkTo { get; set; }
    /// <summary>DynamicLink: name of the field in the same DocType that holds the target DocType name.</summary>
    public string? LinkToField { get; set; }
    /// <summary>HTML field: static content (sanitized when rendered). Heading: optional subtitle.</summary>
    public string? Content { get; set; }
    /// <summary>Button field: ActionId of a registered form action (IFormAction) for this DocType.</summary>
    public string? ButtonAction { get; set; }
    /// <summary>Filter statis untuk Link (lihat LinkFilterDef).</summary>
    public List<LinkFilterDef> LinkFilters { get; set; } = [];
    public string? ChildDocType { get; set; }
    public List<string>? Options { get; set; }
    public decimal? Min { get; set; }
    public decimal? Max { get; set; }
    public int? MaxLength { get; set; }
    public string? Pattern { get; set; }
    public string? PatternMessage { get; set; }
    public List<string>? Validators { get; set; }
    public bool InListView { get; set; }
    /// <summary>Kolom di list view dapat difilter per kolom (Filterable di BbDataGrid). Default: true.</summary>
    public bool Filterable { get; set; } = true;
    /// <summary>
    /// Visibilitas bawaan kolom di list view (BbDataGridColumnVisibility). Default: true.
    /// In a child DocType: false hides the column of the table on the form until the user switches it on (Columns button).
    /// </summary>
    public bool Visible { get; set; } = true;
    /// <summary>Pinning kolom di list view: "None", "Left", atau "Right". Default: "None".</summary>
    public string Pinned { get; set; } = "None";
    /// <summary>Kelompokkan baris berdasarkan field ini saat render DataGrid (BbDataGridGroupColumn). Default: false.</summary>
    public bool RowGrouping { get; set; } = false;
    /// <summary>Bila RowGrouping aktif, kelompok ditutup (collapsed) secara bawaan saat pertama kali dimuat. Default: false.</summary>
    public bool GroupCollapsedByDefault { get; set; } = false;
    public int PermLevel { get; set; }
    /// <summary>Field Link: tampilkan tombol untuk memilih dari tabel dalam dialog.</summary>
    public bool LookupDialog { get; set; }
    /// <summary>Field Link: abaikan pengecekan tautan saat dokumen target hendak dihapus atau dibatalkan.</summary>
    public bool IgnoreLinks { get; set; }
    /// <summary>Field Table: tombol "Tambah dari daftar" yang mengisi baris dari DocType lain.</summary>
    public LookupAddDef? AddFromLookup { get; set; }
    /// <summary>Auto Repeat / Duplicate: excludes this field from being copied into recurring documents.</summary>
    public bool NoCopy { get; set; }
    /// <summary>View/filter selector field that remains interactive even when the document is read-only (does not mark the form dirty when changed).</summary>
    public bool InteractiveWhenReadOnly { get; set; }
    /// <summary>
    /// "row" or "total": the field belongs to a summary block (label left, value right, aligned to the right of the form;
    /// "total" is emphasized). Applies when every field of the section has it.
    /// </summary>
    public string? Summary { get; set; }
    /// <summary>
    /// Link field: when the user can choose only one document (for example a single Company), it is filled in on new
    /// documents and not shown. Display only: the server still checks the value.
    /// </summary>
    public bool HideWhenSingleChoice { get; set; }
    /// <summary>
    /// Currency field: the field that holds the currency code of the amount, e.g. "currency", or "parent.currency" in a
    /// child table. Null = rupiah.
    /// </summary>
    public string? CurrencyField { get; set; }
}

/// <summary>
/// Konfigurasi "tambah baris dari daftar" pada child table.
/// Contoh: pilih beberapa Product → setiap produk menjadi satu baris item.
/// </summary>
public sealed class LookupAddDef
{
    /// <summary>Field Link di child DocType yang diisi dengan nama dokumen terpilih, mis. "product".</summary>
    public string LinkField { get; set; } = "";
    /// <summary>Pemetaan field child ← field dokumen sumber, mis. { "item_name": "product_name", "rate": "price" }.</summary>
    public Dictionary<string, string> Map { get; set; } = new();
    public bool Multiple { get; set; } = true;
    public string? ButtonLabel { get; set; }
}

public sealed class RuleDef
{
    public string Name { get; set; } = "";
    /// <summary>Kondisi yang harus bernilai true.</summary>
    public string Expr { get; set; } = "";
    public string Message { get; set; } = "";
    public string? Field { get; set; }
}

public sealed class ListViewDef
{
    public string? TitleField { get; set; }
    public List<string>? Columns { get; set; }
    public List<SortDef> DefaultSort { get; set; } = [new() { Field = "modified", Direction = "desc" }];
    public List<string> SearchFields { get; set; } = ["name"];
    public List<string> Filters { get; set; } = [];
    public int PageSize { get; set; } = 20;
    /// <summary>Whether the Calendar view toggle is shown on the list page (default true).</summary>
    public bool ShowCalendar { get; set; } = true;
    /// <summary>Optional Select field name used to group the Kanban board (e.g. "status", "stage").</summary>
    public string? BoardField { get; set; }
    /// <summary>
    /// Calendar view of the list. Optional: without it the calendar uses the first Date/Datetime list column
    /// (or the first Date/Datetime field) and colours entries by status.
    /// </summary>
    public CalendarViewDef? Calendar { get; set; }
    /// <summary>
    /// Tree view of the list for parent–child masters. Optional: without it the tree uses a Link field to the same
    /// DocType (preferring one whose name starts with "parent") and a Check field named is_group.
    /// </summary>
    public TreeViewDef? Tree { get; set; }
}

/// <summary>Tree view settings of a self-referencing DocType (chart of accounts, cost centers, organization units).</summary>
public sealed class TreeViewDef
{
    /// <summary>Link field to the same DocType that holds the parent document.</summary>
    public string ParentField { get; set; } = "";
    /// <summary>Optional Check field marking nodes that can have children (only those offer "add child").</summary>
    public string? GroupField { get; set; }
}

/// <summary>Calendar view settings of a DocType list (month / week / day).</summary>
public sealed class CalendarViewDef
{
    /// <summary>Date or Datetime field where an entry starts (e.g. due_date, delivery_date, work_date).</summary>
    public string StartField { get; set; } = "";
    /// <summary>Optional Date or Datetime field where it ends (inclusive for Date fields).</summary>
    public string? EndField { get; set; }
    /// <summary>Optional field whose value picks the entry colour (e.g. a Select such as priority or shift type).</summary>
    public string? ColorField { get; set; }
}

public sealed class SortDef
{
    public string Field { get; set; } = "modified";
    public string Direction { get; set; } = "desc";
}

public sealed class PermissionDef
{
    public string Role { get; set; } = "";
    public List<string> Actions { get; set; } = [];
    /// <summary>"all", "owner", atau "match:{field}={atributUser}".</summary>
    public string Scope { get; set; } = "all";
    public int PermLevel { get; set; }
}

public sealed class ApiDef
{
    public bool Enabled { get; set; }
    public List<string> Operations { get; set; } = [];
}

public sealed class WorkflowDef
{
    public string Name { get; set; } = "";
    public string? DocType { get; set; }
    public int Version { get; set; } = 1;
    public string InitialState { get; set; } = "";
    public List<WorkflowStateDef> States { get; set; } = [];
    public List<WorkflowTransitionDef> Transitions { get; set; } = [];
}

public sealed class WorkflowStateDef
{
    public string Name { get; set; } = "";
    /// <summary>0 = Draft (dapat diubah), 1 = Submitted (terkunci), 2 = Cancelled.</summary>
    public int DocStatus { get; set; }
    public string Tone { get; set; } = "neutral";
    /// <summary>
    /// Position of the state in the visual workflow editor (diagram units). Layout only: ignored by the workflow
    /// engine. Without positions the diagram is laid out automatically.
    /// </summary>
    public double? X { get; set; }
    public double? Y { get; set; }
}

public sealed class WorkflowTransitionDef
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Action { get; set; } = "";
    public List<string> AllowedRoles { get; set; } = [];
    public string? Condition { get; set; }
    public bool RequireComment { get; set; }
}

public static class MetadataJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static DocTypeDef ParseDocType(string json) =>
        JsonSerializer.Deserialize<DocTypeDef>(json, Options) ?? throw new JsonException("Metadata is empty");

    public static WorkflowDef ParseWorkflow(string json) =>
        JsonSerializer.Deserialize<WorkflowDef>(json, Options) ?? throw new JsonException("Workflow is empty");

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>JSON with sorted property names, for comparing definitions: PostgreSQL's jsonb does not keep their order.</summary>
    public static string Canonical<T>(T value, JsonSerializerOptions? options = null)
    {
        static System.Text.Json.Nodes.JsonNode? Sort(System.Text.Json.Nodes.JsonNode? node) => node switch
        {
            System.Text.Json.Nodes.JsonObject o => new System.Text.Json.Nodes.JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => KeyValuePair.Create(p.Key, Sort(p.Value)))),
            System.Text.Json.Nodes.JsonArray a => new System.Text.Json.Nodes.JsonArray(a.Select(Sort).ToArray()),
            _ => node?.DeepClone(),
        };
        return Sort(JsonSerializer.SerializeToNode(value, options ?? Options))?.ToJsonString() ?? "null";
    }
}

/// <summary>Definisi field Link atau child table Link yang menunjuk ke DocType tertentu.</summary>
public sealed record DocTypeLinkDef(
    string LinkingDocType,
    string FieldName,
    string FieldLabel,
    bool IsChildTable,
    string? TableFieldName);

/// <summary>Referensi dokumen nyata yang menaut ke dokumen lain.</summary>
public sealed record DocumentLinkReference(
    string LinkingDocType,
    string LinkingDocName,
    string FieldName,
    string FieldLabel);
