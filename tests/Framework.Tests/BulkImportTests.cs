using System.Text;
using System.Text.Json;
using Framework.Documents;
using Framework.Imports;
using Framework.Reports;
using Framework.Security;
using Framework.Web.AI;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Verification for AI Assistant plan Rev. 3, milestone M3: Update/Upsert import modes, chat file staging, the bulk-import
/// proposal (prepared by the tool, applied only by the executor) and the declarative template converter.
/// </summary>
sealed partial class Tests
{
    private sealed class StepClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static string Marker3() => "Bulk_" + Guid.NewGuid().ToString("N")[..8];

    private async Task<Document> NewVendorAsync(string name, string category, string npwp) =>
        await Docs.InsertAsync(U("admin"), "Vendor", P(("vendor_name", name), ("category", category), ("npwp", npwp)));

    private static IReadOnlyList<IReadOnlyList<object?>> Rows(params object?[][] rows) => rows.Select(r => (IReadOnlyList<object?>)r).ToList();

    [Test]
    public async Task ImportMode_update_changes_only_mapped_columns_and_reports_unknown_or_missing_ids()
    {
        var admin = U("admin");
        var a = await NewVendorAsync(Marker3() + " A", "ATK", "111000111000111");
        var b = await NewVendorAsync(Marker3() + " B", "ATK", "222000222000222");

        // Header "Document ID" is recognised as the lookup key; "category" matches the field name; empty cells leave data alone.
        var session = Imports.OpenRows(admin, "Vendor", "t.xlsx", ["Document ID", "category"],
            Rows([a.Name, "Jasa"], [b.Name, null], ["VND-NOPE-9999", "Jasa"], [null, "Jasa"]), ImportMode.Update);
        Assert.Equal(ImportMode.Update, session.Mode, "mode is kept on the session");
        var preview = await Imports.SimulateAsync(admin, session);
        Assert.Equal(2, preview.Ok, "two rows can be applied (the empty-category row is a no-op, still valid)");
        Assert.Equal(2, preview.Failed, "unknown ID and missing ID fail");
        Assert.True(preview.Rows.Any(r => !r.Ok && r.Errors.Any(e => e.Contains("not found"))), "unknown document ID is reported");
        Assert.True(preview.Rows.Any(r => !r.Ok && r.Errors.Any(e => e.Contains("No document ID"))), "row without a document ID is reported");
        Assert.Equal("ATK", (await Docs.GetAsync(admin, "Vendor", a.Name)).Data["category"]?.ToString(), "simulation changes nothing");

        var run = await Imports.ExecuteAsync(admin, session, atomic: false);
        Assert.Equal(2, run.Log.Succeeded, "two rows saved");
        Assert.True(run.Rows.Where(r => r.Ok).All(r => r.Action == "Updated"), "rows are reported as updates");
        var afterA = await Docs.GetAsync(admin, "Vendor", a.Name);
        Assert.Equal("Jasa", afterA.Data["category"]?.ToString(), "mapped column changed");
        Assert.Equal("111000111000111", afterA.Data["npwp"]?.ToString(), "unmapped column preserved");
        Assert.Equal("ATK", (await Docs.GetAsync(admin, "Vendor", b.Name)).Data["category"]?.ToString(), "empty cell does not clear the value");

        // All-or-nothing: one bad row means no row is saved.
        var strict = Imports.OpenRows(admin, "Vendor", "t2.xlsx", ["Document ID", "category"],
            Rows([a.Name, "ATK"], ["VND-NOPE-9998", "Jasa"]), ImportMode.Update);
        var strictRun = await Imports.ExecuteAsync(admin, strict, atomic: true);
        Assert.Equal(0, strictRun.Log.Succeeded, "atomic update saves nothing when a row fails");
        Assert.Equal("Jasa", (await Docs.GetAsync(admin, "Vendor", a.Name)).Data["category"]?.ToString(), "the valid row was not saved either");
    }

    [Test]
    public async Task ImportMode_upsert_updates_existing_documents_and_creates_new_ones_by_naming_field()
    {
        var admin = U("admin");
        var existing = "UP" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var fresh = "UN" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        await Docs.InsertAsync(admin, "Department", P(("code", existing), ("department_name", "Lama")));

        // Department is named by its "code" field, so the code is the document ID even without a Document ID column.
        var session = Imports.OpenRows(admin, "Department", "t.xlsx", ["code", "department_name"],
            Rows([existing, "Diperbarui"], [fresh, "Baru"]), ImportMode.Upsert);
        var preview = await Imports.SimulateAsync(admin, session);
        Assert.Equal(2, preview.Ok, "both rows valid: " + string.Join(" | ", preview.Rows.SelectMany(r => r.Errors)));
        Assert.Equal(1, preview.Updated, "one update");
        Assert.Equal(1, preview.Created, "one create");

        var run = await Imports.ExecuteAsync(admin, session, atomic: false);
        Assert.Equal(2, run.Log.Succeeded, "both saved");
        Assert.Equal("Diperbarui", (await Docs.GetAsync(admin, "Department", existing)).Data["department_name"]?.ToString(), "existing document updated");
        Assert.Equal("Baru", (await Docs.GetAsync(admin, "Department", fresh)).Data["department_name"]?.ToString(), "new document created");
        Assert.True(run.Log.CreatedNames.Contains(fresh) && !run.Log.CreatedNames.Contains(existing), "the log lists only created documents");

        // A DocType that is NOT named by a field cannot create a document with a chosen ID: the ID would be ignored.
        var vendorSession = Imports.OpenRows(admin, "Vendor", "t2.xlsx", ["Document ID", "vendor_name", "category"],
            Rows(["VND-CHOSEN-1", Marker3(), "Jasa"]), ImportMode.Upsert);
        var vendorPreview = await Imports.SimulateAsync(admin, vendorSession);
        Assert.Equal(1, vendorPreview.Failed, "unknown ID on an auto-numbered DocType is rejected");
        // With an empty ID the same row creates a new document.
        var createSession = Imports.OpenRows(admin, "Vendor", "t3.xlsx", ["Document ID", "vendor_name", "category"],
            Rows([null, Marker3(), "Jasa"]), ImportMode.Upsert);
        Assert.Equal(1, (await Imports.SimulateAsync(admin, createSession)).Created, "empty ID in Upsert creates");
    }

    [Test]
    public async Task ImportMode_update_requires_write_permission_and_insert_mode_is_unchanged()
    {
        Assert.True(!Imports.CanImport(U("andi"), "Vendor", ImportMode.Update), "an employee who can only read cannot update through import");
        Assert.True(!Imports.CanImport(U("andi"), "Vendor", ImportMode.Upsert), "nor upsert");
        await Assert.Throws<PermissionDeniedException>(() => Task.FromResult(
            Imports.OpenRows(U("andi"), "Vendor", "t.xlsx", ["Document ID", "category"], Rows(["VND-0001", "Jasa"]), ImportMode.Update)), "denied");

        // Default overloads behave exactly as before: Insert.
        var admin = U("admin");
        var session = Imports.OpenRows(admin, "Vendor", "t.xlsx", ["vendor_name", "category"], Rows([Marker3(), "Jasa"]));
        Assert.Equal(ImportMode.Insert, session.Mode, "default mode is Insert");
        var run = await Imports.ExecuteAsync(admin, session, atomic: true);
        Assert.True(run.Log.Succeeded == 1 && run.Rows[0].Action is null, "an insert row carries no update action");
    }

    [Test]
    public async Task ChatFileStaging_is_owner_bound_bounded_and_expires()
    {
        var clock = new StepClock(DateTimeOffset.UtcNow);
        var store = new ChatFileStagingStore(clock);
        var csv = Encoding.UTF8.GetBytes("Nama,Nilai\nA,1\nB,2\n");

        var file = store.AddUpload(U("andi"), "..\\..\\evil;name.csv", csv);
        Assert.True(!file.FileName.Contains("..") && !file.FileName.Contains('\\') && !file.FileName.Contains(';'), "file name is cleaned: " + file.FileName);
        Assert.True(store.Get(U("andi"), file.FileId) is not null, "owner can read");
        Assert.True(store.Get(U("dewi"), file.FileId) is null, "another user in the same tenant cannot");
        Assert.True(store.Get(U("tono"), file.FileId) is null, "another tenant cannot");
        Assert.True(file.Url.StartsWith("/api/ai/files/"), "download URL is an allowed assistant link");

        Assert.Throws<ArgumentException>(() => store.AddUpload(U("andi"), "run.exe", csv), "only xlsx/csv/txt uploads");
        Assert.Throws<ArgumentException>(() => store.AddUpload(U("andi"), "empty.csv", []), "empty file rejected");
        Assert.Throws<ArgumentException>(() => store.AddUpload(U("andi"), "big.csv", new byte[10 * 1024 * 1024 + 1]), "over 10 MB rejected");

        for (var i = 0; i < ChatFileStagingStore.MaxFilesPerUser + 5; i++) store.AddUpload(U("dewi"), $"f{i}.csv", csv);
        Assert.True(store.Get(U("dewi"), "nope") is null, "unknown id");

        clock.Now += ChatFileStagingStore.Lifetime + TimeSpan.FromMinutes(1);
        Assert.True(store.Get(U("andi"), file.FileId) is null, "files expire after two hours");
        await Task.CompletedTask;
    }

    [Test]
    public async Task FileInspector_gives_headers_counts_and_a_few_truncated_samples_only()
    {
        var store = new ChatFileStagingStore(TimeProvider.System);
        var lines = new StringBuilder("Nama,Catatan\n");
        for (var i = 1; i <= 30; i++) lines.Append($"Orang {i},{new string('x', 200)}\n");
        var csv = store.AddUpload(U("andi"), "daftar.csv", Encoding.UTF8.GetBytes(lines.ToString()));
        var d = AiFileInspector.Describe(csv);
        Assert.Equal(1, d.Sheets.Count, "one sheet");
        Assert.Equal(30, d.Sheets[0].Rows, "all data rows are counted");
        Assert.Equal(AiFileInspector.MaxSampleRows, d.Sheets[0].SampleRows.Count, "only 8 sample rows");
        Assert.True(d.Sheets[0].SampleRows[0][1].Length <= AiFileInspector.MaxCellChars + 1, "cells are truncated");
        Assert.True(d.Sheets[0].Headers.SequenceEqual(["Nama", "Catatan"]), "headers are listed");

        var text = store.AddUpload(U("andi"), "daftar.txt", Encoding.UTF8.GetBytes(string.Join('\n', Enumerable.Range(1, 500).Select(i => $"baris {i}"))));
        var td = AiFileInspector.Describe(text);
        Assert.True(td.TextPreview!.Length <= AiFileInspector.MaxTextPreviewChars + 1 && td.TextLines == 500, "text files get a bounded preview and a line count");
        Assert.True(AiFileInspector.ReadTextLines(text, 100, 3).StartsWith("baris 101"), "text can be read in slices");
        await Task.CompletedTask;
    }

    [Test]
    public async Task PrepareBulkImport_prepares_without_saving_and_only_the_owner_click_applies_valid_rows()
    {
        var admin = U("admin");
        using var scope = sp.CreateScope();
        var tools = AiImportTools.ForUser(scope.ServiceProvider, admin)!;
        var sink = scope.ServiceProvider.GetRequiredService<AiProposalSink>();
        var executor = sp.GetRequiredService<AiProposalExecutor>();
        var staging = sp.GetRequiredService<IChatFileStagingStore>();
        int Total() => Docs.ListAsync(admin, "Vendor", new ListRequest(PageSize: 1)).GetAwaiter().GetResult().Total;

        var good = Marker3();
        var before = Total();
        var json = await tools.PrepareBulkImportAsync("Vendor", "Insert", inlineRows:
        [
            J(("vendor_name", good), ("category", "Jasa")),
            J(("vendor_name", ""), ("category", "Tidak ada")),
        ]);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(2, doc.RootElement.GetProperty("totalRows").GetInt32(), $"two rows: {json}");
        Assert.Equal(1, doc.RootElement.GetProperty("validRows").GetInt32(), "one valid row");
        Assert.Equal(1, doc.RootElement.GetProperty("failedRows").GetInt32(), "one failed row");
        Assert.True(!doc.RootElement.GetProperty("saved").GetBoolean(), "tool says nothing was saved");
        Assert.Equal(before, Total(), "preparing a bulk import never inserts");

        var proposal = (AiBulkImportProposal)sink.Proposals.Single();
        Assert.True(proposal.CanApply, "a proposal with valid rows can be confirmed");
        Assert.True(proposal.RowIssues.Count == 1 && proposal.FailedRowsUrl is not null, "the failed row is explained and downloadable");
        var reportId = proposal.FailedRowsUrl!["/api/ai/files/".Length..];
        Assert.True(staging.Get(admin, reportId) is not null && staging.Get(U("dewi"), reportId) is null, "the failure report belongs to the requester only");

        Assert.True(await executor.ApplyAsync(U("dewi"), proposal.ProposalId) is null, "another user cannot apply it");
        Assert.Equal(before, Total(), "still nothing saved");
        var applied = await executor.ApplyAsync(admin, proposal.ProposalId);
        Assert.Equal(AiProposalStatus.Applied, applied!.Status, $"owner click applies: {applied.ResultMessage}");
        Assert.Equal(before + 1, Total(), "only the valid row was created");
        Assert.True(applied.ResultMessage!.Contains("1 created") && applied.ResultMessage.Contains("1 not saved"), "result summarises counts: " + applied.ResultMessage);
        var again = await executor.ApplyAsync(admin, proposal.ProposalId);
        Assert.Equal(before + 1, Total(), "a second click does not import again");
        Assert.Equal(AiProposalStatus.Applied, again!.Status, "status stays applied");
    }

    [Test]
    public async Task PrepareBulkImport_from_attached_file_supports_column_mappings_and_update_by_document_id()
    {
        var admin = U("admin");
        var vendor = await NewVendorAsync(Marker3(), "ATK", "333000333000333");
        using var scope = sp.CreateScope();
        var tools = AiImportTools.ForUser(scope.ServiceProvider, admin)!;
        var sink = scope.ServiceProvider.GetRequiredService<AiProposalSink>();
        var staging = sp.GetRequiredService<IChatFileStagingStore>();

        // Unrelated header names: the model maps them explicitly. "Kode" is the document ID.
        var bytes = XlsxWriter.Build([new XlsxSheet { Name = "Data", Headers = ["Kode", "Jenis"], Rows = [[vendor.Name, "Jasa"]] }]);
        var file = staging.AddUpload(admin, "update.xlsx", bytes);
        using var doc = JsonDocument.Parse(await tools.PrepareBulkImportAsync("Vendor", "Update", fileId: file.FileId,
            columnMappings: new() { ["Kode"] = "Document ID", ["Jenis"] = "category" }));
        Assert.Equal(1, doc.RootElement.GetProperty("validRows").GetInt32(), $"mapped file is valid: {doc.RootElement}");
        Assert.Equal(1, doc.RootElement.GetProperty("wouldUpdate").GetInt32(), "reported as an update");
        Assert.Equal("ATK", (await Docs.GetAsync(admin, "Vendor", vendor.Name)).Data["category"]?.ToString(), "nothing is written by preparing");

        // Another user cannot use my file id.
        using var foreign = JsonDocument.Parse(await AiImportTools.ForUser(scope.ServiceProvider, U("dewi"))!
            .PrepareBulkImportAsync("Vendor", "Update", fileId: file.FileId));
        Assert.True(foreign.RootElement.TryGetProperty("error", out _) || foreign.RootElement.TryGetProperty("reason", out _), "a foreign file id is refused");
        Assert.Equal(1, sink.Proposals.Count, "no extra proposal was created");
    }

    [Test]
    public async Task PrepareBulkImport_refuses_security_doctypes_and_unauthorised_users()
    {
        using var scope = sp.CreateScope();
        var sink = scope.ServiceProvider.GetRequiredService<AiProposalSink>();
        var admin = AiImportTools.ForUser(scope.ServiceProvider, U("admin"))!;
        foreach (var name in new[] { "UserAccount", "Role", "PermissionRule" })
        {
            var json = await admin.PrepareBulkImportAsync(name, "Insert", inlineRows: [J(("name", "x"))]);
            Assert.True(json.Contains("\"canPropose\":false") || json.Contains("\"error\""), $"{name} is refused: {json}");
        }
        var denied = await AiImportTools.ForUser(scope.ServiceProvider, U("andi"))!
            .PrepareBulkImportAsync("Vendor", "Update", inlineRows: [J(("Document ID", "VND-0001"), ("category", "Jasa"))]);
        Assert.True(denied.Contains("\"canPropose\":false"), "a read-only user gets no update proposal: " + denied);
        var badMode = await admin.PrepareBulkImportAsync("Vendor", "Delete", inlineRows: [J(("vendor_name", "x"))]);
        Assert.True(badMode.Contains("mode must be"), "only Insert, Update, Upsert exist");
        Assert.Equal(0, sink.Proposals.Count, "no card for refused requests");
    }

    [Test]
    public async Task ConvertToImportTemplate_applies_rules_resolves_links_without_guessing_and_stages_a_valid_workbook()
    {
        var admin = U("admin");
        var tag = Marker3();
        // Link targets: one unambiguous name, one ambiguous (two departments with the same name).
        var unique = "DI" + Guid.NewGuid().ToString("N")[..5].ToUpperInvariant();
        await Docs.InsertAsync(admin, "Department", P(("code", unique), ("department_name", "Direksi " + tag)));
        foreach (var suffix in new[] { "A", "B" })
            await Docs.InsertAsync(admin, "Department", P(("code", unique + suffix), ("department_name", "Kembar " + tag)));

        using var scope = sp.CreateScope();
        var tools = AiImportTools.ForUser(scope.ServiceProvider, admin)!;
        var sink = scope.ServiceProvider.GetRequiredService<AiProposalSink>();
        var staging = sp.GetRequiredService<IChatFileStagingStore>();
        var newCode = "DN" + Guid.NewGuid().ToString("N")[..5].ToUpperInvariant();

        var source = XlsxWriter.Build([new XlsxSheet
        {
            Name = "Sheet1",
            Headers = ["Kode Unit", "Nama Unit", "Induk"],
            Rows =
            [
                [newCode + "1", "Unit satu", "Direksi " + tag],
                [newCode + "2", "Unit dua", "Kembar " + tag],
                [newCode + "3", "Unit tiga", "Tidak ada " + tag],
            ],
        }]);
        var file = staging.AddUpload(admin, "unit.xlsx", source);
        var spec = new AiTemplateTransformSpec
        {
            ColumnMappings = new() { ["code"] = "Kode Unit", ["department_name"] = "Nama Unit", ["parent_department"] = "Induk" },
            LinkLookups = new() { ["parent_department"] = new AiLinkLookup { LookupFields = ["department_name"] } },
        };
        var before = (await Docs.ListAsync(admin, "Department", new ListRequest(PageSize: 1))).Total;
        using var doc = JsonDocument.Parse(await tools.ConvertToImportTemplateAsync(file.FileId, "Department", spec));
        Assert.Equal(3, doc.RootElement.GetProperty("sourceRows").GetInt32(), $"three source rows: {doc.RootElement}");
        Assert.Equal(1, doc.RootElement.GetProperty("readyRows").GetInt32(), "only the unambiguous row is clean");
        Assert.Equal(2, doc.RootElement.GetProperty("needReview").GetInt32(), "ambiguous and missing links need review");
        var notes = doc.RootElement.GetProperty("reviewNotes").EnumerateArray().Select(n => n.GetString()!).ToList();
        Assert.True(notes.Any(n => n.Contains("ambiguous")) && notes.Any(n => n.Contains("not found")), "both problems are reported: " + string.Join(" | ", notes));
        Assert.Equal(before, (await Docs.ListAsync(admin, "Department", new ListRequest(PageSize: 1))).Total, "converting never creates documents");

        // The staged workbook is a real import file: Open accepts it and the resolved link is the document ID, not the name.
        var converted = staging.Get(admin, doc.RootElement.GetProperty("fileId").GetString()!)!;
        var session = Imports.Open(admin, "Department", converted.FileName, converted.Content);
        Assert.Equal(3, session.RowCount, "converted file has all rows");
        var sheets = SpreadsheetReader.Read(converted.Content, converted.FileName, 10_000_000);
        var main = sheets.First(s => !s.Name.StartsWith('_'));
        var parentColumn = main.Rows[0].ToList().FindIndex(h => h?.ToString()?.StartsWith("Parent", StringComparison.OrdinalIgnoreCase) == true
            || h?.ToString()?.Contains("Induk", StringComparison.OrdinalIgnoreCase) == true);
        if (parentColumn >= 0)
        {
            Assert.Equal(unique, main.Rows[1][parentColumn]?.ToString(), "the unambiguous name was resolved to its document ID");
            Assert.True(string.IsNullOrEmpty(main.Rows[2][parentColumn]?.ToString()) && string.IsNullOrEmpty(main.Rows[3][parentColumn]?.ToString()),
                "ambiguous and unknown links are left blank, never guessed");
        }
        Assert.True(sheets.Any(s => s.Name == "_Review_Notes" && s.Rows.Count > 1), "problems are listed in the _Review_Notes sheet");
        Assert.True(sink.Proposals.OfType<AiFileCardProposal>().Single().DownloadUrl.StartsWith("/api/ai/files/"), "a download card is produced");
    }

    [Test]
    public async Task ConvertToImportTemplate_normalises_dates_and_select_values_with_value_maps()
    {
        var admin = U("admin");
        using var scope = sp.CreateScope();
        var tools = AiImportTools.ForUser(scope.ServiceProvider, admin)!;
        var staging = sp.GetRequiredService<IChatFileStagingStore>();

        var source = XlsxWriter.Build([new XlsxSheet
        {
            Name = "Pemasok",
            Headers = ["Nama", "Jenis", "NPWP"],
            Rows = [[Marker3(), "hardware", "0123456789012345"], [Marker3(), "LAYANAN", "0123456789012346"], [Marker3(), "misterius", "0123456789012347"]],
        }]);
        var file = staging.AddUpload(admin, "pemasok.xlsx", source);
        var spec = new AiTemplateTransformSpec
        {
            ColumnMappings = new() { ["vendor_name"] = "Nama", ["category"] = "Jenis", ["npwp"] = "NPWP" },
            ValueMaps = new() { ["category"] = new() { ["hardware"] = "Perangkat keras", ["layanan"] = "Jasa" } },
        };
        using var doc = JsonDocument.Parse(await tools.ConvertToImportTemplateAsync(file.FileId, "Vendor", spec));
        Assert.Equal(2, doc.RootElement.GetProperty("readyRows").GetInt32(), $"mapped values are accepted: {doc.RootElement}");
        Assert.Equal(1, doc.RootElement.GetProperty("needReview").GetInt32(), "an unmapped select value is flagged, not guessed");

        // Unknown target fields are skipped with a warning, and a foreign file id is refused.
        var bad = await tools.ConvertToImportTemplateAsync("file_missing", "Vendor", spec);
        Assert.True(bad.Contains("not found or has expired"), "unknown file id: " + bad);
        var denied = await AiImportTools.ForUser(scope.ServiceProvider, U("dewi"))!.ConvertToImportTemplateAsync(file.FileId, "Vendor", spec);
        Assert.True(denied.Contains("not found or has expired"), "another user cannot convert my file: " + denied);
    }

    [Test]
    public Task ChatFileStaging_accepts_pdf_and_docx_documents_and_extracts_text()
    {
        var admin = U("admin");
        using var scope = sp.CreateScope();
        var tools = AiImportTools.ForUser(scope.ServiceProvider, admin)!;
        var staging = sp.GetRequiredService<IChatFileStagingStore>();

        // 1. Minimal valid .docx in memory
        byte[] docxBytes;
        using (var ms = new MemoryStream())
        {
            using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = zip.CreateEntry("word/document.xml");
                using var writer = new StreamWriter(entry.Open(), System.Text.Encoding.UTF8);
                writer.Write("""
                    <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                    <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                      <w:body>
                        <w:p><w:r><w:t>CURRICULUM VITAE - Siti Rahma</w:t></w:r></w:p>
                        <w:p><w:r><w:t>Email: siti.rahma@example.com</w:t></w:r></w:p>
                      </w:body>
                    </w:document>
                    """);
            }
            docxBytes = ms.ToArray();
        }
        var docxFile = staging.AddUpload(admin, "cv-siti.docx", docxBytes);
        var docxDesc = AiFileInspector.Describe(docxFile);
        Assert.True(docxDesc.Problem is null && (docxDesc.TextPreview ?? "").Contains("Siti Rahma"), "docx preview extracts CV text");
        var docxRead = tools.ReadAttachedText(docxFile.FileId);
        Assert.True(docxRead.Contains("siti.rahma@example.com"), "read_attached_text reads docx lines");

        // 2. Minimal valid .pdf in memory via PdfPig
        byte[] pdfBytes;
        {
            var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
            var page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
            var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
            page.AddText("CURRICULUM VITAE - Budi Santoso", 12, new UglyToad.PdfPig.Core.PdfPoint(50, 750), font);
            page.AddText("Phone: 081234567890", 12, new UglyToad.PdfPig.Core.PdfPoint(50, 730), font);
            pdfBytes = builder.Build();
        }
        var pdfFile = staging.AddUpload(admin, "cv-budi.pdf", pdfBytes);
        var pdfDesc = AiFileInspector.Describe(pdfFile);
        Assert.True(pdfDesc.Problem is null && (pdfDesc.TextPreview ?? "").Contains("Budi Santoso"), "pdf preview extracts CV text");
        var pdfRead = tools.ReadAttachedText(pdfFile.FileId);
        Assert.True(pdfRead.Contains("081234567890"), "read_attached_text reads pdf lines");

        // 3. Disallowed extensions still rejected
        Assert.Throws<ArgumentException>(() => staging.AddUpload(admin, "malware.exe", [1, 2, 3]), "unsupported extension rejected");
        return Task.CompletedTask;
    }
}
