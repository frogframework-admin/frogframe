using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Framework.Documents;
using Framework.Expressions;
using Framework.Metadata;
using Framework.Printing;
using Framework.Security;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Framework.Web.Printing;

// ---------- Model cetak (hasil olahan; komponen hanya menampilkan) ----------

public sealed record Letterhead(string CompanyName, string? Address = null, string? Contact = null, string? TaxId = null, string? LogoSvg = null)
{
    /// <summary>Logo image from the letterhead designer (data URI), printed as &lt;img&gt;.</summary>
    public string? LogoDataUri { get; init; }
    /// <summary>left, center or right.</summary>
    public string Align { get; init; } = "left";
    /// <summary>Colour of the company name and rule (#rrggbb); null = default ink.</summary>
    public string? Accent { get; init; }
    public bool Rule { get; init; } = true;
    /// <summary>Printed at the bottom of every page.</summary>
    public string? FooterText { get; init; }

    public static Letterhead From(Framework.Printing.LetterheadDesign d) =>
        new(d.CompanyName, d.Address, d.Contact, d.TaxId)
        { LogoDataUri = d.LogoDataUri, Align = d.Align, Accent = d.Accent, Rule = d.Rule, FooterText = d.FooterText };
}

public sealed record PrintField(string Label, string Value, bool Wide = false, bool Strong = false);
public sealed record PrintSection(string? Title, IReadOnlyList<PrintField> Fields);
public sealed record PrintColumn(string Label, bool Numeric);
public sealed record PrintTable(string Title, IReadOnlyList<PrintColumn> Columns, IReadOnlyList<IReadOnlyList<string>> Rows);
public sealed record PrintSignature(string Label, string? Name, DateTimeOffset? At, string? Code);

public sealed record PrintModel
{
    public required Letterhead Letterhead { get; init; }
    public required string Title { get; init; }
    public required string DocName { get; init; }
    public required string DocType { get; init; }
    public string? StateLabel { get; init; }
    public required string StateTone { get; init; }
    public string? Watermark { get; init; }
    public required DateTimeOffset Created { get; init; }
    public required IReadOnlyList<PrintSection> Sections { get; init; }
    public required IReadOnlyList<PrintTable> Tables { get; init; }
    public required IReadOnlyList<PrintField> Totals { get; init; }
    public string? AmountInWords { get; init; }
    public required IReadOnlyList<PrintSignature> Signatures { get; init; }
    public string? FooterNote { get; init; }
    public required string PrintedBy { get; init; }
    public required DateTimeOffset PrintedAt { get; init; }
    /// <summary>Kode verifikasi dokumen: berubah bila isi/versi dokumen berubah.</summary>
    public required string VerificationCode { get; init; }
    public int Version { get; init; }

    // ---- page design (print format designer); defaults reproduce the built-in layout ----
    public bool ShowLetterhead { get; init; } = true;
    /// <summary>A4, A5, Letter or Legal.</summary>
    public string Paper { get; init; } = "A4";
    public bool Landscape { get; init; }
    /// <summary>Accent colour (#rrggbb) for the title and highlights; null = built-in colours.</summary>
    public string? Accent { get; init; }
    /// <summary>Label/value pairs per row in field blocks.</summary>
    public int FieldColumns { get; init; } = 2;
    /// <summary>Field blocks print each label above its value.</summary>
    public bool TwoLineFields { get; init; }
    /// <summary>Child tables print one block per row (label/value lines) instead of columns.</summary>
    public bool TablesAsRecords { get; init; }
    /// <summary>Plain business layout (<see cref="PrintFormatDef.Compact"/>).</summary>
    public bool Compact { get; init; }
    /// <summary>Compact layout: name, address, phone and tax ID of the party, one text per line.</summary>
    public IReadOnlyList<string> Party { get; init; } = [];
    /// <summary>Compact layout: key data in one row under the title.</summary>
    public IReadOnlyList<PrintField> Info { get; init; } = [];
    /// <summary>Compact layout: places for a handwritten signature.</summary>
    public IReadOnlyList<string> SignLines { get; init; } = [];
    /// <summary>Language of the paper ("id"/"en"); null = texts as written in the metadata.</summary>
    public string? Language { get; init; }
    /// <summary>Translates the fixed texts of the layout.</summary>
    public Func<string, string> Text { get; init; } = s => s;
    public CultureInfo Culture => Language == Framework.Localization.Languages.Indonesian ? Fmt.Id : CultureInfo.InvariantCulture;
    /// <summary>Name of the designed print format used, if any.</summary>
    public string? FormatName { get; init; }
    /// <summary>Rendered HTML body when <see cref="PrintFormatDesign.UseCustomHtml"/> is active.</summary>
    public string? CustomHtmlRendered { get; init; }
    /// <summary>Validated custom CSS rules accompanying <see cref="CustomHtmlRendered"/>.</summary>
    public string? CustomCss { get; init; }
}

/// <summary>Kop surat per tenant. Ganti implementasinya untuk membaca dari pengaturan/database.</summary>
public interface ILetterheadProvider
{
    Letterhead For(string tenantId);
}

public sealed class ConfigLetterheadProvider(IConfiguration config) : ILetterheadProvider
{
    public Letterhead For(string tenantId)
    {
        var s = config.GetSection($"Print:Letterheads:{tenantId}");
        return new Letterhead(s["CompanyName"] ?? tenantId, s["Address"], s["Contact"], s["TaxId"], s["LogoSvg"]);
    }
}

// ---------- Penyusun model cetak ----------

public sealed partial class PrintService(DocumentService docs, IMetadataProvider metadata, IPermissionService permissions,
    ILetterheadProvider letterheads, TimeProvider clock, Framework.Printing.PrintDesignService? designs = null,
    IEnumerable<IPrintContextEnricher>? enrichers = null, Framework.Localization.TranslationCatalog? translations = null, IConfiguration? config = null)
{
    public IPrintContextEnricher? GetEnricher(string docType) =>
        enrichers?.FirstOrDefault(e => string.Equals(e.DocType, docType, StringComparison.OrdinalIgnoreCase));
    /// <summary>
    /// Columns of a child table when the print format names none: the value fields in form order, without yes/no flags
    /// (rarely useful on paper) and without a "{link}_name" copy next to its Link column (the Link prints its title).
    /// Keeps wide item tables on the page; a print format can still list any columns.
    /// </summary>
    public static List<string> DefaultTableColumns(CompiledDocType child) =>
        child.Fields
            .Where(c => c.Def.Visible) // columns hidden on the form (accounts, cost prices, …) are not for paper either
            .Where(c => !c.IsLayout && c.Def.Type is not ("Check" or "Table" or "Password" or "Image" or "Attach" or "Signature"))
            .Where(c => !(c.Name.EndsWith("_name", StringComparison.Ordinal)
                          && child.ByName.TryGetValue(c.Name[..^5], out var link) && link.Def.Type == "Link"))
            .Select(c => c.Name)
            .ToList();

    /// <summary>Print with the DocType's default designed format (or its metadata print format).</summary>
    public Task<PrintModel> BuildAsync(UserContext user, string docType, string name, CancellationToken ct = default) =>
        BuildAsync(user, docType, name, (string?)null, ct);

    /// <summary>Print with a designed format by name; unknown or null names use the default format.</summary>
    public Task<PrintModel> BuildAsync(UserContext user, string docType, string name, string? format, CancellationToken ct = default) =>
        BuildAsync(user, docType, name, format, null, ct);

    /// <summary>Print in a chosen language; null = the language of the party, then <c>Print:Language</c> (compact formats only).</summary>
    public async Task<PrintModel> BuildAsync(UserContext user, string docType, string name, string? format, string? language, CancellationToken ct = default)
    {
        var design = designs is null ? null : await designs.FormatAsync(user.TenantId, docType, format, ct);
        return await BuildCoreAsync(user, docType, name, design, ct, language);
    }

    /// <summary>Configuration key: language of compact documents whose party has none. Default Indonesian.</summary>
    public const string LanguageConfigKey = "Print:Language";

    /// <summary>"en", "en-US" or the English name of the language ("English") → "en".</summary>
    private static string? LanguageCode(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null
        : Framework.Localization.Languages.Supported.Select(l => l.Code).FirstOrDefault(c => string.Equals(new CultureInfo(c).EnglishName, value.Trim(), StringComparison.OrdinalIgnoreCase))
          ?? Framework.Localization.Languages.Normalize(value);

    private async Task<string?> LanguageAsync(UserContext user, Document doc, CompiledDocType meta, PrintFormatDef pf, string? requested, CancellationToken ct)
    {
        if (translations is null) return null;
        if (LanguageCode(requested) is { } chosen) return chosen;
        if (!pf.Compact) return null; // other layouts keep the texts of their metadata
        foreach (var p in pf.Party)
        {
            if (!meta.ByName.TryGetValue(p.Field, out var f) || doc.Data.GetValueOrDefault(p.Field) is not string { Length: > 0 } name) continue;
            if (p.LanguageField is not null && (p.DocType ?? f.Def.LinkTo ?? (f.Def.LinkToField is { } tf ? doc.Data.GetValueOrDefault(tf) as string : null)) is { } type && metadata.Current.TryGet(type, out _))
                try { if (LanguageCode((await docs.GetAsync(user, type, name, ct)).Data.GetValueOrDefault(p.LanguageField) as string) is { } own) return own; }
                catch (Exception ex) when (ex is DocumentNotFoundException or PermissionDeniedException) { }
            break;
        }
        return LanguageCode(config?[LanguageConfigKey]) ?? Framework.Localization.Languages.Indonesian;
    }

    /// <summary>
    /// Translation for paper. Keys that start with "print:" apply to print only, so a document can say "Tanggal faktur"
    /// while the form keeps its own label: "print:SalesInvoice.posting_date", then "print:Posting date", then "Posting date".
    /// </summary>
    private string Translate(string tenant, string? language, string text, string? key = null)
    {
        if (language is null || translations is null || text.Length == 0) return text;
        return (key is not null && translations.TryExact(tenant, language, "print:" + key, out var t)) || translations.TryExact(tenant, language, "print:" + text, out t) || translations.TryExact(tenant, language, text, out t) ? t : text;
    }

    /// <summary>Live preview of an unsaved format in the designer (the document is still read with the user's permissions).</summary>
    public Task<PrintModel> BuildPreviewAsync(UserContext user, string docType, string name, Framework.Printing.PrintFormatDesign draft, CancellationToken ct = default) =>
        BuildCoreAsync(user, docType, name, draft, ct);

    /// <summary>
    /// Live preview using synthetic sample data when the designer user has no readable document of <paramref name="docType"/>
    /// (for example when <c>restrictAdmin</c> is enabled on <c>Payslip</c>, or before the first record is created).
    /// </summary>
    public async Task<PrintModel> BuildSamplePreviewAsync(UserContext user, string docType, Framework.Printing.PrintFormatDesign draft, CancellationToken ct = default)
    {
        var meta = metadata.Current.Get(docType);
        var pf = draft.Format ?? meta.Def.PrintFormat ?? new PrintFormatDef();
        var lh = await LetterheadAsync(user, draft.Letterhead, ct);
        var now = clock.GetUtcNow();
        var verCode = "0000-0000-0000";

        string? customHtmlRendered = null;
        string? customCss = null;
        if (draft.UseCustomHtml && !string.IsNullOrWhiteSpace(draft.CustomHtml))
        {
            var ctx = BuildSampleTemplateContext(meta, lh, user, now, verCode, GetEnricher(docType));
            customHtmlRendered = PrintTemplateEngine.Render(draft.CustomHtml, ctx);
            customCss = PrintTemplateEngine.SanitizeCss(draft.CustomCss);
        }

        var sampleSections = (pf.Sections ?? meta.Layout.SelectMany(t => t.Sections)
            .Select(s => new PrintSectionDef
            {
                Title = s.SubTab is null ? s.Title : string.IsNullOrWhiteSpace(s.ParentTitle) ? s.SubTab : $"{s.ParentTitle} · {s.SubTab}",
                Fields = s.Columns.SelectMany(c => c.Fields).Where(f => f.Def.Type != "Table" && !f.IsLayout).Select(f => f.Name).ToList()
            }).Where(s => s.Fields.Count > 0))
            .Select(sd => new PrintSection(sd.Title, sd.Fields
                .Where(fn => meta.ByName.TryGetValue(fn, out var cf) && !cf.IsLayout && cf.Def.Type is not ("Table" or "Password") && !pf.TotalFields.Contains(fn))
                .Select(fn => new PrintField(meta.ByName[fn].Label, $"[{meta.ByName[fn].Label}]"))
                .ToList()))
            .Where(s => s.Fields.Count > 0)
            .ToList();

        return new PrintModel
        {
            Letterhead = lh,
            ShowLetterhead = draft.ShowLetterhead,
            Paper = draft.Paper,
            Landscape = draft.Landscape,
            Accent = draft.Accent,
            FieldColumns = draft.FieldColumns,
            TwoLineFields = draft.TwoLineFields,
            TablesAsRecords = draft.TablesAsRecords,
            FormatName = draft.Name,
            Compact = pf.Compact,
            Party = pf.Party.Count > 0 && meta.ByName.TryGetValue(pf.Party[0].Field, out var partyField) ? [$"[{partyField.Label}]", "[Address]"] : [],
            Info = pf.Compact ? pf.InfoFields.Where(meta.ByName.ContainsKey).Select(n => new PrintField(meta.ByName[n].Label, $"[{meta.ByName[n].Label}]")).ToList() : [],
            SignLines = pf.SignLines,
            CustomHtmlRendered = customHtmlRendered,
            CustomCss = customCss,
            Title = pf.Title ?? meta.Title,
            DocName = $"{docType.ToUpperInvariant()}-SAMPLE",
            DocType = docType,
            StateLabel = "Sample",
            StateTone = "neutral",
            Watermark = pf.Watermark ? "SAMPLE" : null,
            Created = now,
            Sections = sampleSections,
            Tables = [],
            Totals = pf.TotalFields.Where(meta.ByName.ContainsKey).Select(t => new PrintField(meta.ByName[t].Label, "Rp0")).ToList(),
            AmountInWords = pf.AmountInWordsField is not null ? "Nol rupiah" : null,
            Signatures = [],
            FooterNote = pf.FooterNote,
            PrintedBy = user.FullName,
            PrintedAt = now,
            VerificationCode = verCode,
            Version = 1,
        };
    }

    private async Task<Letterhead> LetterheadAsync(UserContext user, string? name, CancellationToken ct)
    {
        if (designs is not null && await designs.LetterheadAsync(user.TenantId, name, ct) is { } d) return Letterhead.From(d);
        return letterheads.For(user.TenantId);
    }

    private async Task<PrintModel> BuildCoreAsync(UserContext user, string docType, string name, Framework.Printing.PrintFormatDesign? design, CancellationToken ct, string? language = null)
    {
        // GetAsync menegakkan permission, scope, tenant, dan redaksi field — field terbatas tidak ikut tercetak.
        var doc = await docs.GetAsync(user, docType, name, ct);
        var meta = metadata.Current.Get(docType);
        var pf = design?.Format ?? meta.Def.PrintFormat ?? new PrintFormatDef();
        var titles = new Dictionary<(string, string), string?>();
        var lang = await LanguageAsync(user, doc, meta, pf, language, ct);
        string L(string text, string? key = null) => Translate(user.TenantId, lang, text, key);

        async Task<string> Display(CompiledField f, object? v, IReadOnlyDictionary<string, object?>? row = null)
        {
            if (f.Def.Type == "Link" && v is string link)
            {
                var key = (f.Def.LinkTo!, link);
                if (!titles.TryGetValue(key, out var title))
                {
                    try
                    {
                        var target = await docs.GetAsync(user, f.Def.LinkTo!, link, ct);
                        var tm = metadata.Current.Get(f.Def.LinkTo!);
                        title = tm.Def.ListView.TitleField is { } tf ? target.Data.GetValueOrDefault(tf) as string : null;
                    }
                    catch (Exception ex) when (ex is DocumentNotFoundException or PermissionDeniedException) { title = null; }
                    titles[key] = title;
                }
                return title is null ? link : $"{title} ({link})";
            }
            return row is null ? Fmt.Value(f, v, doc.Data) : Fmt.Value(f, v, row, doc.Data);
        }

        bool Readable(CompiledField f) => permissions.CanReadField(user, meta, f);

        var compact = pf.Compact ? await BuildCompactAsync(user, doc, meta, pf, Readable, lang, ct) : null;

        // Blok isian
        var sectionDefs = compact is not null ? [] : pf.Sections ?? meta.Layout.SelectMany(t => t.Sections)
            .Select(s => new PrintSectionDef
            {
                // Tabs inside a section are printed one after the other: "Section · Tab".
                Title = s.SubTab is null ? s.Title : string.IsNullOrWhiteSpace(s.ParentTitle) ? s.SubTab : $"{s.ParentTitle} · {s.SubTab}",
                Fields = s.Columns.SelectMany(c => c.Fields).Where(f => f.Def.Type != "Table" && !f.IsLayout).Select(f => f.Name).ToList()
            }).Where(s => s.Fields.Count > 0).ToList();

        var sections = new List<PrintSection>();
        foreach (var sd in sectionDefs)
        {
            var fields = new List<PrintField>();
            foreach (var fname in sd.Fields)
            {
                if (meta.ByName.TryGetValue(fname, out var f))
                {
                    if (!Readable(f) || pf.TotalFields.Contains(fname) || f.IsLayout || f.Def.Type == "Password") continue;
                    var v = doc.Data.GetValueOrDefault(fname);
                    fields.Add(new PrintField(L(f.Label, $"{docType}.{fname}"), await Display(f, v), f.Def.Type is "Text" or "TextEditor" or "Markdown"));
                }
                else fields.Add(new PrintField(fname, Fmt.Value(null, doc.Get(fname))));
            }
            if (fields.Count > 0) sections.Add(new PrintSection(sd.Title is null ? null : L(sd.Title), fields));
        }

        // Child table
        var tables = new List<PrintTable>();
        foreach (var tf in meta.TableFields.Where(t => compact is null && Readable(t)).Where(t => design is null || !design.HiddenTables.Contains(t.Name)))
        {
            var child = metadata.Current.Get(tf.Def.ChildDocType!);
            var colNames = pf.TableColumns?.GetValueOrDefault(tf.Name) ?? DefaultTableColumns(child);
            // A designed format may name a column that was removed from the DocType later: skip it.
            var cols = colNames.Where(child.ByName.ContainsKey).Select(n => child.ByName[n]).ToList();
            var rows = new List<IReadOnlyList<string>>();
            foreach (var r in doc.Data.GetValueOrDefault(tf.Name) as List<Dictionary<string, object?>> ?? [])
            {
                var cells = new List<string>();
                foreach (var c in cols) cells.Add(await Display(c, r.GetValueOrDefault(c.Name), r));
                rows.Add(cells);
            }
            tables.Add(new PrintTable(L(tf.Label, $"{docType}.{tf.Name}"), cols.Select(c => new PrintColumn(L(c.Label, $"{child.Name}.{c.Name}"), c.Type.Editor == "number")).ToList(), rows));
        }

        var totals = pf.TotalFields.Where(t => meta.ByName.TryGetValue(t, out var f) && Readable(f))
            .Select(t => new PrintField(L(meta.ByName[t].Label, $"{docType}.{t}"), Fmt.Value(meta.ByName[t], doc.Data.GetValueOrDefault(t), doc.Data))).ToList();

        string? words = null;
        if (pf.AmountInWordsField is { } aw && meta.ByName.TryGetValue(aw, out var awf) && Readable(awf) && Values.ToDecimal(doc.Data.GetValueOrDefault(aw)) is { } amount
            && lang != Framework.Localization.Languages.English // the words are Indonesian and say "rupiah"
            && (awf.Def.CurrencyField is not { Length: > 0 } code || doc.Data.GetValueOrDefault(code) is null or "" or "IDR"))
            words = Terbilang.Rupiah(amount);

        // Tanda tangan elektronik dari riwayat workflow
        var audit = await docs.GetAuditAsync(user, docType, name, ct);
        var tone = Fmt.Tone(meta, doc);
        var stillPending = doc.DocStatus == DocStatus.Draft || tone == "pending";
        var signatures = new List<PrintSignature>();
        foreach (var sg in pf.Signatures)
        {
            var entry = audit.Where(a => a.ToState is not null && sg.ToStates.Contains(a.ToState) && (sg.FromState is null || a.FromState == sg.FromState))
                .OrderByDescending(a => a.Id).FirstOrDefault();
            if (entry is null && sg.Optional && !stillPending) continue;
            signatures.Add(entry is null
                ? new PrintSignature(sg.Label, null, null, null)
                : new PrintSignature(sg.Label, entry.Actor, entry.At, Code($"{doc.TenantId}|{doc.Name}|{entry.Id}|{entry.Actor}|{entry.At:O}", 8)));
        }

        var hasStatus = meta.Workflow is not null || meta.Def.Document.AllowSubmit;
        var stateLabel = hasStatus ? Fmt.StateLabel(doc.WorkflowState, doc.DocStatus) : null;
        string? watermark = !pf.Watermark || !hasStatus ? null
            : doc.DocStatus == DocStatus.Draft ? "DRAFT"
            : doc.DocStatus == DocStatus.Cancelled ? (stateLabel ?? "CANCELLED").ToUpperInvariant()
            : tone == "pending" ? (lang == Framework.Localization.Languages.English ? "NOT APPROVED" : "BELUM DISETUJUI") : null;

        var lh = await LetterheadAsync(user, design?.Letterhead, ct);
        var now = clock.GetUtcNow();
        var verCode = Code($"{doc.TenantId}|{doc.DocType}|{doc.Name}|{doc.Version}|{doc.Modified:O}", 12);

        string? customHtmlRendered = null;
        string? customCss = null;
        if (design is { UseCustomHtml: true } && !string.IsNullOrWhiteSpace(design.CustomHtml))
        {
            var ctx = await BuildTemplateContextAsync(user, doc, meta, Readable, lh, stateLabel, now, verCode, ct);
            customHtmlRendered = PrintTemplateEngine.Render(design.CustomHtml, ctx);
            customCss = PrintTemplateEngine.SanitizeCss(design.CustomCss);
        }

        return new PrintModel
        {
            Letterhead = lh,
            ShowLetterhead = design?.ShowLetterhead ?? true,
            Paper = design?.Paper ?? "A4",
            Landscape = design?.Landscape ?? false,
            Accent = design?.Accent,
            FieldColumns = design?.FieldColumns ?? 2,
            TwoLineFields = design?.TwoLineFields ?? false,
            TablesAsRecords = design?.TablesAsRecords ?? false,
            FormatName = design?.Name,
            Compact = compact is not null,
            Party = compact?.Party ?? [],
            Info = compact?.Info ?? [],
            SignLines = pf.SignLines.Select(s => L(s)).ToList(),
            Language = lang,
            Text = s => L(s),
            CustomHtmlRendered = customHtmlRendered,
            CustomCss = customCss,
            Title = L(pf.Title ?? meta.Title),
            DocName = doc.Name,
            DocType = docType,
            StateLabel = stateLabel,
            StateTone = tone,
            Watermark = watermark,
            Created = doc.Created,
            Sections = compact?.Notes ?? sections,
            Tables = compact?.Tables.Where(t => design is null || !design.HiddenTables.Contains(t.Field)).Select(t => t.Table).ToList() ?? tables,
            Totals = compact?.Totals ?? totals,
            AmountInWords = words,
            Signatures = signatures,
            FooterNote = pf.FooterNote is null ? null : L(pf.FooterNote),
            PrintedBy = user.FullName,
            PrintedAt = now,
            VerificationCode = verCode,
            Version = doc.Version,
        };
    }

    /// <summary>Amount, date or number in the language of the paper; amounts with the currency of the document.</summary>
    private static string PlainValue(CompiledField f, object? v, IReadOnlyDictionary<string, object?> document, bool english, bool withCurrency)
    {
        var culture = english ? CultureInfo.GetCultureInfo("en-US") : Fmt.Id;
        if (f.Def.Type == "Currency" && Values.ToDecimal(v) is { } amount)
        {
            // Rows of a child table name the field of this document as "parent.currency".
            var source = f.Def.CurrencyField is { } cf && cf.StartsWith("parent.", StringComparison.Ordinal) ? cf["parent.".Length..] : f.Def.CurrencyField;
            var currency = string.IsNullOrEmpty(source) ? null : document.GetValueOrDefault(source) as string;
            var rupiah = string.IsNullOrEmpty(currency) || currency == "IDR";
            var number = amount.ToString(rupiah ? "#,0.##" : "#,0.00", culture);
            return !withCurrency ? number : rupiah ? "Rp" + number : $"{currency} {number}";
        }
        if (english)
        {
            if (f.Def.Type == "Date" && v is string day && DateOnly.TryParse(day, CultureInfo.InvariantCulture, out var date)) return date.ToString("d MMM yyyy", culture);
            if (f.Def.Type is "Float" or "Int" or "Percent" && Values.ToDecimal(v) is { } n) return n.ToString("#,0.######", culture) + (f.Def.Type == "Percent" ? "%" : "");
        }
        return Fmt.Value(f, v);
    }

    // ---------------- Compact layout ----------------

    private sealed record CompactParts(IReadOnlyList<string> Party, IReadOnlyList<PrintField> Info, IReadOnlyList<(string Field, PrintTable Table)> Tables,
        IReadOnlyList<PrintField> Totals, IReadOnlyList<PrintSection> Notes);

    private async Task<CompactParts> BuildCompactAsync(UserContext user, Document doc, CompiledDocType meta, PrintFormatDef pf, Func<CompiledField, bool> readable, string? lang, CancellationToken ct)
    {
        string L(string text, string? key = null) => Translate(user.TenantId, lang, text, key);
        var english = lang == Framework.Localization.Languages.English;
        var loaded = new Dictionary<(string, string), Document?>();
        async Task<Document?> LoadAsync(string docType, string name)
        {
            if (loaded.TryGetValue((docType, name), out var hit)) return hit;
            Document? d = null;
            try { if (metadata.Current.TryGet(docType, out _)) d = await docs.GetAsync(user, docType, name, ct); }
            catch (Exception ex) when (ex is DocumentNotFoundException or PermissionDeniedException) { } // prints the plain name
            return loaded[(docType, name)] = d;
        }
        async Task<string> LinkTextAsync(string docType, string name)
        {
            if (!metadata.Current.TryGet(docType, out var tm)) return name;
            // Documents are known by their number, master data by their name.
            if (tm.Def.Document.AllowSubmit || tm.Workflow is not null || tm.Def.ListView.TitleField is not { } titleField) return name;
            return (await LoadAsync(docType, name))?.Data.GetValueOrDefault(titleField) as string is { Length: > 0 } title ? title : name;
        }
        async Task<string> TextAsync(CompiledField f, object? v, bool withCurrency)
        {
            if (Values.IsEmpty(v)) return "";
            if (f.Def.Type == "Link" && v is string link) return await LinkTextAsync(f.Def.LinkTo!, link);
            if (f.Def.Type == "Select" && v is string option) return L(option);
            if (f.Def.Type is "TextEditor" or "HTML" && v is string html) return Paragraphs(html);
            return PlainValue(f, v, doc.Data, english, withCurrency);
        }

        // Party: name, address, then phone, tax ID, …
        var party = new List<string>();
        foreach (var p in pf.Party)
        {
            if (!meta.ByName.TryGetValue(p.Field, out var pfield) || !readable(pfield) || doc.Data.GetValueOrDefault(p.Field) is not string { Length: > 0 } name) continue;
            var type = p.DocType ?? pfield.Def.LinkTo ?? (pfield.Def.LinkToField is { } tf ? doc.Data.GetValueOrDefault(tf) as string : null);
            party.Add(type is null ? name : await LinkTextAsync(type, name));
            if (type is not null && await LoadAsync(type, name) is { } who)
            {
                var whoMeta = metadata.Current.Get(type);
                var (address, addressMeta) = (who, whoMeta);
                if (p.AddressLink is { } al && whoMeta.ByName.GetValueOrDefault(al)?.Def.LinkTo is { } addressType)
                {
                    address = who.Data.GetValueOrDefault(al) is string { Length: > 0 } a ? await LoadAsync(addressType, a) : null;
                    addressMeta = metadata.Current.Get(addressType);
                }
                if (address is not null)
                    foreach (var line in p.AddressLines)
                    {
                        var parts = new List<string>();
                        foreach (var n in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                            if (addressMeta.ByName.TryGetValue(n, out var af) && await TextAsync(af, address.Data.GetValueOrDefault(n), false) is { Length: > 0 } text) parts.Add(text);
                        if (parts.Count > 0) party.Add(string.Join(' ', parts));
                    }
                foreach (var n in p.Fields)
                    if (whoMeta.ByName.TryGetValue(n, out var wf) && permissions.CanReadField(user, whoMeta, wf) && await TextAsync(wf, who.Data.GetValueOrDefault(n), false) is { Length: > 0 } text)
                        party.Add($"{L(wf.Label, $"{type}.{n}")}: {text}");
            }
            break;
        }

        async Task<List<PrintField>> FieldsAsync(IEnumerable<string> names, bool withCurrency)
        {
            var list = new List<PrintField>();
            foreach (var n in names)
                if (meta.ByName.TryGetValue(n, out var f) && !f.IsLayout && f.Def.Type is not ("Table" or "Password") && readable(f)
                    && await TextAsync(f, doc.Data.GetValueOrDefault(n), withCurrency) is { Length: > 0 } text)
                    list.Add(new(L(f.Label, $"{meta.Name}.{n}"), text));
            return list;
        }

        var tables = new List<(string, PrintTable)>();
        foreach (var tf in meta.TableFields.Where(readable))
        {
            if (pf.TableColumns?.GetValueOrDefault(tf.Name) is not { Count: > 0 } names) continue; // only named tables
            var child = metadata.Current.Get(tf.Def.ChildDocType!);
            var rows = doc.Data.GetValueOrDefault(tf.Name) as List<Dictionary<string, object?>> ?? [];
            if (rows.Count == 0 || (rows.Count == 1 && pf.OnlyWhenSeveralRows.Contains(tf.Name))) continue;
            var text = pf.LineText?.GetValueOrDefault(tf.Name);
            // A column in which no line has a value (batch, discount, …) says nothing: leave it out.
            var columns = names.Where(child.ByName.ContainsKey).Select(n => child.ByName[n]).Where(c => rows.Any(r => r.GetValueOrDefault(c.Name) is var v
                && !Values.IsEmpty(v) && !(c.Def.Type == "Percent" && Values.ToDecimal(v) == 0m))).ToList();
            var cells = new List<IReadOnlyList<string>>();
            foreach (var r in rows)
            {
                var row = new List<string>();
                if (text is not null)
                {
                    var title = r.GetValueOrDefault(text.Title) as string ?? "";
                    var code = text.Code is null ? null : r.GetValueOrDefault(text.Code) as string;
                    var detail = text.Detail is null ? null : r.GetValueOrDefault(text.Detail) as string;
                    var first = string.IsNullOrEmpty(code) || code == title ? title : $"[{code}] {title}".TrimEnd();
                    row.Add(string.IsNullOrWhiteSpace(detail) || detail == title ? first : $"{first}\n{detail}");
                }
                foreach (var c in columns) row.Add(await TextAsync(c, r.GetValueOrDefault(c.Name), false));
                cells.Add(row);
            }
            var heads = columns.Select(c => new PrintColumn(L(c.Label, $"{child.Name}.{c.Name}"), c.Type.Editor is "number" or "percent")).ToList();
            if (text is not null) heads.Insert(0, new PrintColumn(L(text.Label ?? "Description"), false));
            tables.Add((tf.Name, new PrintTable(L(tf.Label, $"{meta.Name}.{tf.Name}"), heads, cells)));
        }

        var totals = new List<PrintField>();
        foreach (var n in pf.TotalFields)
        {
            if (!meta.ByName.TryGetValue(n, out var f) || !readable(f) || doc.Data.GetValueOrDefault(n) is not { } v || Values.IsEmpty(v)) continue;
            var strong = f.Def.Summary == "total" || pf.TotalFields.Count == 1;
            if (!strong && Values.ToDecimal(v) == 0m) continue;
            totals.Add(new(L(f.Label, $"{meta.Name}.{n}"), await TextAsync(f, v, true), Strong: strong));
        }
        var notes = new List<PrintSection>();
        foreach (var s in pf.Sections ?? [])
            if (await FieldsAsync(s.Fields, true) is { Count: > 0 } fields) notes.Add(new(s.Title is null ? null : L(s.Title), fields));
        return new(party, await FieldsAsync(pf.InfoFields, true), tables, totals, notes);
    }

    /// <summary>Text of an HTML fragment that keeps its line breaks and list items.</summary>
    private static string Paragraphs(string html)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(html, @"<li[^>]*>", "• ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        text = System.Text.RegularExpressions.Regex.Replace(text, @"<br\s*/?>|</(p|div|li|h[1-6]|tr)>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        text = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(text, "<[^>]+>", ""));
        return System.Text.RegularExpressions.Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
    }

    private async Task<Dictionary<string, object?>> BuildTemplateContextAsync(
        UserContext user,
        Document doc,
        CompiledDocType meta,
        Func<CompiledField, bool> readable,
        Letterhead lh,
        string? stateLabel,
        DateTimeOffset now,
        string verCode,
        CancellationToken ct)
    {
        var docMap = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = doc.Name,
            ["owner"] = doc.Owner,
            ["version"] = doc.Version,
            ["created"] = doc.Created,
            ["modified"] = doc.Modified,
        };
        foreach (var f in meta.Fields)
        {
            if (f.IsLayout || f.Def.Type is "Table" or "Password" || !readable(f)) continue;
            docMap[f.Name] = doc.Data.GetValueOrDefault(f.Name);
        }

        var tablesMap = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var tf in meta.TableFields.Where(readable))
        {
            var child = metadata.Current.Get(tf.Def.ChildDocType!);
            var allowedCols = child.Fields.Where(c => !c.IsLayout && c.Def.Type != "Password").Select(c => c.Name).ToList();
            var rows = new List<Dictionary<string, object?>>();
            foreach (var r in doc.Data.GetValueOrDefault(tf.Name) as List<Dictionary<string, object?>> ?? [])
            {
                var copy = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var col in allowedCols)
                    copy[col] = r.GetValueOrDefault(col);
                rows.Add(copy);
            }
            tablesMap[tf.Name] = rows;
            docMap[tf.Name] = rows;
        }

        var root = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["doc"] = docMap,
            ["tables"] = tablesMap,
            ["letterhead"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["companyName"] = lh.CompanyName,
                ["address"] = lh.Address ?? "",
                ["contact"] = lh.Contact ?? "",
                ["taxId"] = lh.TaxId ?? "",
                ["logoDataUri"] = lh.LogoDataUri ?? "",
            },
            ["meta"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["docType"] = meta.Name,
                ["title"] = meta.Title,
                ["docName"] = doc.Name,
                ["state"] = stateLabel ?? "",
                ["version"] = doc.Version,
                ["printedBy"] = user.FullName,
                ["printedAt"] = now,
                ["verificationCode"] = verCode,
            }
        };

        if (GetEnricher(meta.Name) is { } enricher)
        {
            foreach (var kv in await enricher.EnrichAsync(user, doc, ct))
                root[kv.Key] = kv.Value;
            ApplyLetterheadFallback(root, lh);
        }
        return root;
    }

    private static Dictionary<string, object?> BuildSampleTemplateContext(
        CompiledDocType meta,
        Letterhead lh,
        UserContext user,
        DateTimeOffset now,
        string verCode,
        IPrintContextEnricher? enricher)
    {
        var docMap = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = $"{meta.Name.ToUpperInvariant()}-SAMPLE",
            ["owner"] = user.Id,
            ["version"] = 1,
            ["created"] = now,
            ["modified"] = now,
        };
        foreach (var f in meta.Fields.Where(f => !f.IsLayout && f.Def.Type is not ("Table" or "Password")))
            docMap[f.Name] = f.Type.Editor == "number" ? 100_000m : $"[{f.Label}]";

        var tablesMap = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var tf in meta.TableFields)
            tablesMap[tf.Name] = new List<Dictionary<string, object?>>();

        var root = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["doc"] = docMap,
            ["tables"] = tablesMap,
            ["letterhead"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["companyName"] = lh.CompanyName,
                ["address"] = lh.Address ?? "",
                ["contact"] = lh.Contact ?? "",
                ["taxId"] = lh.TaxId ?? "",
                ["logoDataUri"] = lh.LogoDataUri ?? "",
            },
            ["meta"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["docType"] = meta.Name,
                ["title"] = meta.Title,
                ["docName"] = $"{meta.Name.ToUpperInvariant()}-SAMPLE",
                ["state"] = "Sample",
                ["version"] = 1,
                ["printedBy"] = user.FullName,
                ["printedAt"] = now,
                ["verificationCode"] = verCode,
            }
        };

        if (enricher is not null)
        {
            foreach (var kv in enricher.SampleContext())
                root[kv.Key] = kv.Value;
            ApplyLetterheadFallback(root, lh);
        }
        return root;
    }

    private static void ApplyLetterheadFallback(Dictionary<string, object?> root, Letterhead lh)
    {
        if (root.TryGetValue("company", out var coObj) && coObj is IDictionary<string, object?> co)
        {
            if (string.IsNullOrWhiteSpace(co.TryGetValue("name", out var n) ? n as string : null) && !string.IsNullOrWhiteSpace(lh.CompanyName))
                co["name"] = lh.CompanyName;
            if (string.IsNullOrWhiteSpace(co.TryGetValue("address", out var a) ? a as string : null) && !string.IsNullOrWhiteSpace(lh.Address))
                co["address"] = lh.Address!;
        }
    }

    private static string Code(string input, int length)
    {
        var hex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)))[..length];
        return string.Join('-', Enumerable.Range(0, length / 4).Select(i => hex.Substring(i * 4, 4)));
    }
}

// ---------- HTML → PDF ----------

public sealed class PdfUnavailableException(string message) : Exception(message);

public interface IPdfRenderer
{
    Task<byte[]> RenderAsync(string html, CancellationToken ct = default);
}

/// <summary>
/// Membuat PDF memakai Chrome/Edge headless yang terpasang di server (tanpa paket NuGet tambahan).
/// Path browser: konfigurasi "Print:BrowserPath", atau dicari otomatis di lokasi umum Windows/Linux/macOS.
/// Alternatif: ganti implementasi IPdfRenderer dengan Microsoft.Playwright atau layanan Gotenberg.
/// </summary>
public sealed class ChromiumPdfRenderer(IConfiguration config, ILogger<ChromiumPdfRenderer> log) : IPdfRenderer
{
    private static readonly SemaphoreSlim Gate = new(2);

    private static readonly string[] Candidates =
    [
        @"C:\Program Files\Google\Chrome\Application\chrome.exe",
        @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
        @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
        @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
        "/usr/bin/google-chrome", "/usr/bin/google-chrome-stable", "/usr/bin/chromium", "/usr/bin/chromium-browser",
        "/usr/bin/microsoft-edge", "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
        "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
    ];

    private string? BrowserPath => config["Print:BrowserPath"] is { Length: > 0 } p && File.Exists(p) ? p : Candidates.FirstOrDefault(File.Exists);

    public async Task<byte[]> RenderAsync(string html, CancellationToken ct = default)
    {
        var browser = BrowserPath ?? throw new PdfUnavailableException(
            "Chrome/Edge was not found on the server. Configure 'Print:BrowserPath' in appsettings, or use the Print button → Save as PDF.");

        await Gate.WaitAsync(ct);
        var work = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "frogframe-pdf-" + Guid.NewGuid().ToString("N")));
        try
        {
            var htmlPath = Path.Combine(work.FullName, "doc.html");
            var pdfPath = Path.Combine(work.FullName, "doc.pdf");
            await File.WriteAllTextAsync(htmlPath, html, Encoding.UTF8, ct);

            var psi = new ProcessStartInfo(browser) { RedirectStandardError = true, RedirectStandardOutput = false, UseShellExecute = false };
            foreach (var a in new[]
            {
                "--headless=new", "--disable-gpu", "--disable-dev-shm-usage", "--no-first-run", "--no-default-browser-check", "--disable-extensions",
                "--disable-background-networking", "--hide-scrollbars", $"--user-data-dir={Path.Combine(work.FullName, "profile")}",
                "--no-pdf-header-footer", "--run-all-compositor-stages-before-draw",
                $"--print-to-pdf={pdfPath}", new Uri(htmlPath).AbsoluteUri,
            }) psi.ArgumentList.Add(a);
            if (config.GetValue("Print:NoSandbox", OperatingSystem.IsLinux())) psi.ArgumentList.Insert(0, "--no-sandbox");

            using var proc = Process.Start(psi) ?? throw new PdfUnavailableException("Failed to launch browser for PDF rendering.");
            var stderr = proc.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(config.GetValue("Print:TimeoutSeconds", 60)));
            try { await proc.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { proc.Kill(true); } catch { }
                try
                {
                    var err = await stderr.WaitAsync(TimeSpan.FromSeconds(1));
                    if (!string.IsNullOrWhiteSpace(err))
                        log.LogWarning("Chrome PDF rendering timed out: {Err}", err);
                }
                catch { }
                throw new PdfUnavailableException("PDF rendering timed out.");
            }

            if (!File.Exists(pdfPath))
            {
                log.LogError("Chrome failed to generate PDF (exit {Code}): {Err}", proc.ExitCode, await stderr);
                throw new PdfUnavailableException("Browser failed to generate PDF.");
            }
            return await File.ReadAllBytesAsync(pdfPath, ct);
        }
        finally
        {
            Gate.Release();
            try { work.Delete(true); } catch { /* profil Chrome kadang masih terkunci sesaat */ }
        }
    }
}

/// <summary>Merender PrintModel menjadi dokumen HTML lengkap (dipakai untuk PDF).</summary>
public sealed class PrintHtmlRenderer(IServiceScopeFactory scopes, ILoggerFactory loggers)
{
    public async Task<string> RenderAsync(PrintModel model)
    {
        // HtmlRenderer membutuhkan service ber-scope (mis. ComponentsActivitySource di .NET 10), jadi dibuat
        // di dalam scope DI sendiri, bukan dari root provider.
        await using var scope = scopes.CreateAsyncScope();
        await using var renderer = new HtmlRenderer(scope.ServiceProvider, loggers);
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await renderer.RenderComponentAsync<PrintHtmlDocument>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(PrintHtmlDocument.Model)] = model }));
            return "<!DOCTYPE html>" + output.ToHtmlString();
        });
    }
}

/// <summary>
/// Pre-warms <see cref="PrintHtmlRenderer"/> (Blazor HtmlRenderer JIT) and <see cref="IPdfRenderer"/>
/// (Chrome/Edge OS page cache) in the background after startup so the first user PDF request is fast.
/// </summary>
public sealed class PrintWarmupWorker(
    PrintHtmlRenderer htmlRenderer,
    IPdfRenderer pdfRenderer,
    IConfiguration config,
    IHostEnvironment env,
    ILogger<PrintWarmupWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (env.IsEnvironment("Testing") || !config.GetValue("Print:WarmupOnStartup", true))
            return;

        try
        {
            // Yield briefly so Kestrel finishes binding before spawning headless Chrome.
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);

            var sw = Stopwatch.StartNew();
            var warmupModel = new PrintModel
            {
                Letterhead = new Letterhead("Warmup"),
                Title = "Warmup",
                DocName = "WARMUP-0001",
                DocType = "Warmup",
                StateTone = "neutral",
                Created = DateTimeOffset.UtcNow,
                Sections = [],
                Tables = [],
                Totals = [],
                Signatures = [],
                PrintedBy = "system",
                PrintedAt = DateTimeOffset.UtcNow,
                VerificationCode = "0000",
                Version = 1,
            };

            var html = await htmlRenderer.RenderAsync(warmupModel);
            await pdfRenderer.RenderAsync(html, stoppingToken);
            log.LogInformation("Print PDF engine warmed up in {ElapsedMs} ms", sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (PdfUnavailableException ex)
        {
            log.LogDebug("Skipping PDF warm-up: {Message}", ex.Message);
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Print PDF warm-up failed (non-fatal)");
        }
    }
}
