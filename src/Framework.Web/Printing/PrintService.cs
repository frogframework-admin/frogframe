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

public sealed record PrintField(string Label, string Value, bool Wide = false);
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
    /// <summary>Name of the designed print format used, if any.</summary>
    public string? FormatName { get; init; }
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

public sealed class PrintService(DocumentService docs, IMetadataProvider metadata, IPermissionService permissions,
    ILetterheadProvider letterheads, TimeProvider clock, Framework.Printing.PrintDesignService? designs = null)
{
    /// <summary>
    /// Columns of a child table when the print format names none: the value fields in form order, without yes/no flags
    /// (rarely useful on paper) and without a "{link}_name" copy next to its Link column (the Link prints its title).
    /// Keeps wide item tables on the page; a print format can still list any columns.
    /// </summary>
    public static List<string> DefaultTableColumns(CompiledDocType child) =>
        child.Fields
            .Where(c => !c.IsLayout && c.Def.Type is not ("Check" or "Table" or "Password" or "Image" or "Attach" or "Signature"))
            .Where(c => !(c.Name.EndsWith("_name", StringComparison.Ordinal)
                          && child.ByName.TryGetValue(c.Name[..^5], out var link) && link.Def.Type == "Link"))
            .Select(c => c.Name)
            .ToList();

    /// <summary>Print with the DocType's default designed format (or its metadata print format).</summary>
    public Task<PrintModel> BuildAsync(UserContext user, string docType, string name, CancellationToken ct = default) =>
        BuildAsync(user, docType, name, (string?)null, ct);

    /// <summary>Print with a designed format by name; unknown or null names use the default format.</summary>
    public async Task<PrintModel> BuildAsync(UserContext user, string docType, string name, string? format, CancellationToken ct = default)
    {
        var design = designs is null ? null : await designs.FormatAsync(user.TenantId, docType, format, ct);
        return await BuildCoreAsync(user, docType, name, design, ct);
    }

    /// <summary>Live preview of an unsaved format in the designer (the document is still read with the user's permissions).</summary>
    public Task<PrintModel> BuildPreviewAsync(UserContext user, string docType, string name, Framework.Printing.PrintFormatDesign draft, CancellationToken ct = default) =>
        BuildCoreAsync(user, docType, name, draft, ct);

    private async Task<Letterhead> LetterheadAsync(UserContext user, string? name, CancellationToken ct)
    {
        if (designs is not null && await designs.LetterheadAsync(user.TenantId, name, ct) is { } d) return Letterhead.From(d);
        return letterheads.For(user.TenantId);
    }

    private async Task<PrintModel> BuildCoreAsync(UserContext user, string docType, string name, Framework.Printing.PrintFormatDesign? design, CancellationToken ct)
    {
        // GetAsync menegakkan permission, scope, tenant, dan redaksi field — field terbatas tidak ikut tercetak.
        var doc = await docs.GetAsync(user, docType, name, ct);
        var meta = metadata.Current.Get(docType);
        var pf = design?.Format ?? meta.Def.PrintFormat ?? new PrintFormatDef();
        var titles = new Dictionary<(string, string), string?>();

        async Task<string> Display(CompiledField f, object? v)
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
            return Fmt.Value(f, v);
        }

        bool Readable(CompiledField f) => permissions.CanReadField(user, meta, f);

        // Blok isian
        var sectionDefs = pf.Sections ?? meta.Layout.SelectMany(t => t.Sections)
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
                    fields.Add(new PrintField(f.Label, await Display(f, v), f.Def.Type is "Text" or "TextEditor" or "Markdown"));
                }
                else fields.Add(new PrintField(fname, Fmt.Value(null, doc.Get(fname))));
            }
            if (fields.Count > 0) sections.Add(new PrintSection(sd.Title, fields));
        }

        // Child table
        var tables = new List<PrintTable>();
        foreach (var tf in meta.TableFields.Where(Readable).Where(t => design is null || !design.HiddenTables.Contains(t.Name)))
        {
            var child = metadata.Current.Get(tf.Def.ChildDocType!);
            var colNames = pf.TableColumns?.GetValueOrDefault(tf.Name) ?? DefaultTableColumns(child);
            // A designed format may name a column that was removed from the DocType later: skip it.
            var cols = colNames.Where(child.ByName.ContainsKey).Select(n => child.ByName[n]).ToList();
            var rows = new List<IReadOnlyList<string>>();
            foreach (var r in doc.Data.GetValueOrDefault(tf.Name) as List<Dictionary<string, object?>> ?? [])
            {
                var cells = new List<string>();
                foreach (var c in cols) cells.Add(await Display(c, r.GetValueOrDefault(c.Name)));
                rows.Add(cells);
            }
            tables.Add(new PrintTable(tf.Label, cols.Select(c => new PrintColumn(c.Label, c.Type.Editor == "number")).ToList(), rows));
        }

        var totals = pf.TotalFields.Where(t => meta.ByName.TryGetValue(t, out var f) && Readable(f))
            .Select(t => new PrintField(meta.ByName[t].Label, Fmt.Value(meta.ByName[t], doc.Data.GetValueOrDefault(t)))).ToList();

        string? words = null;
        if (pf.AmountInWordsField is { } aw && meta.ByName.TryGetValue(aw, out var awf) && Readable(awf) && Values.ToDecimal(doc.Data.GetValueOrDefault(aw)) is { } amount)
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
            : tone == "pending" ? "BELUM DISETUJUI" : null;

        return new PrintModel
        {
            Letterhead = await LetterheadAsync(user, design?.Letterhead, ct),
            ShowLetterhead = design?.ShowLetterhead ?? true,
            Paper = design?.Paper ?? "A4",
            Landscape = design?.Landscape ?? false,
            Accent = design?.Accent,
            FieldColumns = design?.FieldColumns ?? 2,
            TwoLineFields = design?.TwoLineFields ?? false,
            TablesAsRecords = design?.TablesAsRecords ?? false,
            FormatName = design?.Name,
            Title = pf.Title ?? meta.Title,
            DocName = doc.Name,
            DocType = docType,
            StateLabel = stateLabel,
            StateTone = tone,
            Watermark = watermark,
            Created = doc.Created,
            Sections = sections,
            Tables = tables,
            Totals = totals,
            AmountInWords = words,
            Signatures = signatures,
            FooterNote = pf.FooterNote,
            PrintedBy = user.FullName,
            PrintedAt = clock.GetUtcNow(),
            VerificationCode = Code($"{doc.TenantId}|{doc.DocType}|{doc.Name}|{doc.Version}|{doc.Modified:O}", 12),
            Version = doc.Version,
        };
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
                "--no-pdf-header-footer", "--run-all-compositor-stages-before-draw", "--virtual-time-budget=5000",
                $"--print-to-pdf={pdfPath}", new Uri(htmlPath).AbsoluteUri,
            }) psi.ArgumentList.Add(a);
            if (config.GetValue("Print:NoSandbox", OperatingSystem.IsLinux())) psi.ArgumentList.Insert(0, "--no-sandbox");

            using var proc = Process.Start(psi) ?? throw new PdfUnavailableException("Failed to launch browser for PDF rendering.");
            var stderr = proc.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(config.GetValue("Print:TimeoutSeconds", 30)));
            try { await proc.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { proc.Kill(true); } catch { } throw new PdfUnavailableException("PDF rendering timed out."); }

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
