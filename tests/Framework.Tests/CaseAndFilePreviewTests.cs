using System.IO.Compression;
using System.Text;
using Apps.Erp.Hooks;
using Framework.Files;

/// <summary>Case management rules (SLA, approval, breaches) and the file preview builder.</summary>
sealed partial class Tests
{
    private static readonly DateTimeOffset CaseT0 = new(2026, 3, 2, 8, 0, 0, TimeSpan.Zero);

    [Test]
    public Task Case_rules_sla_targets_due_dates_and_approval()
    {
        var targets = new List<IDictionary<string, object?>>
        {
            new Dictionary<string, object?> { ["priority"] = "1 - Critical", ["first_response_hours"] = 1m, ["resolution_hours"] = 8m },
            new Dictionary<string, object?> { ["priority"] = "3 - Medium", ["first_response_hours"] = 8m, ["resolution_hours"] = 72m },
        };
        Assert.Equal((1m, 8m), CaseRules.Target(targets, "1 - Critical")!.Value, "critical target");
        Assert.True(CaseRules.Target(targets, "4 - Low") is null, "no target for a priority the policy does not list");
        Assert.Equal(CaseT0.AddHours(72), CaseRules.Due(CaseT0, 72m), "resolution due in calendar hours");
        Assert.Equal(CaseT0.AddMinutes(90), CaseRules.Due(CaseT0, 1.5m), "fractional hours");

        Assert.True(CaseRules.RequiresApproval(false, "Refund", 0, 0), "refund always needs approval");
        Assert.True(CaseRules.RequiresApproval(false, "Credit note", 0, 1_000_000), "credit note always needs approval");
        Assert.True(CaseRules.RequiresApproval(true, "Explanation / information", 0, 0), "case type requires approval");
        Assert.True(!CaseRules.RequiresApproval(false, "Repair", 0, 0), "repair without compensation");
        Assert.True(!CaseRules.RequiresApproval(false, "Replacement", 400_000, 500_000), "replacement under the threshold");
        Assert.True(CaseRules.RequiresApproval(false, "Replacement", 600_000, 500_000), "replacement over the threshold");
        Assert.True(CaseRules.RequiresApproval(false, "Replacement", 1, 0), "threshold 0: any amount");

        Assert.True(CaseRules.IsOpen(CaseRules.Escalated) && CaseRules.IsOpen(null), "open states");
        Assert.True(!CaseRules.IsOpen(CaseRules.Resolved) && !CaseRules.IsOpen(CaseRules.Closed), "resolved and closed are not open");

        var team = new Dictionary<string, object?>
        {
            ["supervisor"] = "EMP-S",
            ["members"] = new List<Dictionary<string, object?>>
            {
                new Dictionary<string, object?> { ["employee"] = "EMP-A", ["is_active"] = true },
                new Dictionary<string, object?> { ["employee"] = "EMP-B", ["is_active"] = false },
            },
        };
        Assert.True(CaseRules.IsTeamMember(team, "EMP-A") && CaseRules.IsTeamMember(team, "EMP-S"), "member and supervisor");
        Assert.True(!CaseRules.IsTeamMember(team, "EMP-B") && !CaseRules.IsTeamMember(team, "EMP-X"), "inactive and outsider");
        return Task.CompletedTask;
    }

    [Test]
    public Task Case_rules_breach_flags()
    {
        var responseDue = CaseT0.AddHours(4);
        var resolutionDue = CaseT0.AddHours(24);
        var (r, s) = CaseRules.Breaches(responseDue, null, resolutionDue, null, open: true, CaseT0.AddHours(1));
        Assert.Equal((bool?)false, r, "not yet due");
        Assert.Equal((bool?)false, s, "not yet due");

        (r, s) = CaseRules.Breaches(responseDue, null, resolutionDue, null, open: true, CaseT0.AddHours(5));
        Assert.Equal((bool?)true, r, "open, past the response due time");
        Assert.Equal((bool?)false, s, "resolution not yet due");

        (r, s) = CaseRules.Breaches(responseDue, CaseT0.AddHours(2), resolutionDue, CaseT0.AddHours(30), open: false, CaseT0.AddHours(40));
        Assert.Equal((bool?)false, r, "responded in time");
        Assert.Equal((bool?)true, s, "resolved late");

        (r, s) = CaseRules.Breaches(responseDue, null, resolutionDue, null, open: false, CaseT0.AddHours(40));
        Assert.True(r is null && s is null, "cancelled before a response: flags unchanged");

        (r, s) = CaseRules.Breaches(null, null, null, null, open: true, CaseT0.AddHours(40));
        Assert.True(r == false && s == false, "no SLA: never breached");

        var d = new Dictionary<string, object?>
        {
            ["first_response_due"] = CaseRules.Stamp(responseDue), ["resolution_due"] = CaseRules.Stamp(resolutionDue),
            ["first_responded_at"] = CaseRules.Stamp(CaseT0.AddHours(6)),
        };
        CaseRules.ApplyBreaches(d, open: true, CaseT0.AddHours(25));
        Assert.Equal((object?)true, d["response_breached"], "late first response stored");
        Assert.Equal((object?)true, d["resolution_breached"], "overdue resolution stored");
        Assert.Equal((DateTimeOffset?)CaseT0.AddHours(6), CaseRules.Time(d["first_responded_at"]), "stored stamp parses back");
        return Task.CompletedTask;
    }

    private static byte[] PreviewZip(params (string Path, string Content)[] parts)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, content) in parts)
            {
                using var w = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                w.Write(content);
            }
        return ms.ToArray();
    }

    private const string XlsxCt = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string DocxCt = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    [Test]
    public Task File_preview_kinds_text_and_csv()
    {
        Assert.Equal(FilePreviewKind.Image, FilePreviewBuilder.KindOf("image/png", "a.png"), "png");
        Assert.Equal(FilePreviewKind.Pdf, FilePreviewBuilder.KindOf("application/pdf", "Report.PDF"), "pdf");
        Assert.Equal(FilePreviewKind.Unsupported, FilePreviewBuilder.KindOf("application/octet-stream", "Report.pdf"), "pdf is never trusted by extension");
        Assert.Equal(FilePreviewKind.Unsupported, FilePreviewBuilder.KindOf("image/svg+xml", "logo.svg"), "svg is not shown inline");
        Assert.Equal(FilePreviewKind.Table, FilePreviewBuilder.KindOf("application/octet-stream", "book.xlsx"), "xlsx by extension");
        Assert.Equal(FilePreviewKind.Table, FilePreviewBuilder.KindOf("text/csv", "data.csv"), "csv");
        Assert.Equal(FilePreviewKind.Table, FilePreviewBuilder.KindOf(XlsxCt, "book.xlsx"), "xlsx");
        Assert.Equal(FilePreviewKind.Document, FilePreviewBuilder.KindOf(DocxCt, "memo.docx"), "docx");
        Assert.Equal(FilePreviewKind.Text, FilePreviewBuilder.KindOf("application/json", "x.json"), "json is text");
        Assert.Equal(FilePreviewKind.Unsupported, FilePreviewBuilder.KindOf("application/zip", "x.zip"), "zip");

        var text = FilePreviewBuilder.Build("notes.txt", "text/plain", Encoding.UTF8.GetBytes("halo\ndunia"));
        Assert.Equal(FilePreviewKind.Text, text.Kind, "text kind");
        Assert.Equal("halo\ndunia", text.Text, "text content");

        var csv = FilePreviewBuilder.Build("d.csv", "text/csv", Encoding.UTF8.GetBytes("name;amount\n\"Budi; Jr\";10\nSari;20\n"));
        var rows = csv.Sheets![0].Rows;
        Assert.Equal(3, rows.Count, "csv rows");
        Assert.Equal("Budi; Jr", rows[1][0], "quoted cell with the delimiter");
        Assert.Equal("20", rows[2][1], "semicolon delimiter detected");
        Assert.Equal((int?)2, FilePreviewBuilder.ColumnIndex("C7"), "column index");
        return Task.CompletedTask;
    }

    [Test]
    public Task File_preview_xlsx_and_docx()
    {
        const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var xlsx = PreviewZip(
            ("xl/workbook.xml", $"<workbook xmlns=\"{ns}\" xmlns:r=\"{rel}\"><sheets><sheet name=\"Data\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/></Relationships>"),
            ("xl/sharedStrings.xml", $"<sst xmlns=\"{ns}\"><si><t>Item</t></si><si><t>Qty</t></si><si><r><t>Kopi </t></r><r><t>Arabika</t></r></si></sst>"),
            ("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{ns}\"><sheetData>" +
                "<row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" t=\"s\"><v>1</v></c></row>" +
                "<row r=\"2\"><c r=\"A2\" t=\"s\"><v>2</v></c><c r=\"C2\"><v>12</v></c></row></sheetData></worksheet>"));
        var book = FilePreviewBuilder.Build("book.xlsx", XlsxCt, xlsx);
        Assert.Equal(FilePreviewKind.Table, book.Kind, "xlsx kind: " + book.Message);
        Assert.Equal("Data", book.Sheets![0].Name, "sheet name");
        Assert.Equal("Kopi Arabika", book.Sheets[0].Rows[1][0], "rich-text shared string");
        Assert.Equal("12", book.Sheets[0].Rows[1][2], "cell placed by its reference, gap kept");

        const string w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var docx = PreviewZip(("word/document.xml", $"<w:document xmlns:w=\"{w}\"><w:body>" +
            "<w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>Judul</w:t></w:r></w:p>" +
            "<w:p><w:r><w:t xml:space=\"preserve\">Satu </w:t></w:r><w:r><w:tab/><w:t>dua</w:t></w:r></w:p>" +
            "<w:p><w:pPr><w:numPr><w:ilvl w:val=\"0\"/></w:numPr></w:pPr><w:r><w:t>Butir</w:t></w:r></w:p>" +
            "<w:tbl><w:tr><w:tc><w:p><w:r><w:t>A</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>B</w:t></w:r></w:p></w:tc></w:tr></w:tbl>" +
            "</w:body></w:document>"));
        var doc = FilePreviewBuilder.Build("memo.docx", DocxCt, docx);
        Assert.Equal(FilePreviewKind.Document, doc.Kind, "docx kind: " + doc.Message);
        var blocks = doc.Blocks!;
        Assert.Equal(PreviewBlockKind.Heading, blocks[0].Kind, "heading");
        Assert.Equal(1, blocks[0].Level, "heading level");
        Assert.Equal("Satu \tdua", blocks[1].Text, "runs and tab kept together");
        Assert.Equal(PreviewBlockKind.ListItem, blocks[2].Kind, "numbered paragraph is a list item");
        Assert.Equal("B", blocks[3].Rows![0][1], "table cell");
        return Task.CompletedTask;
    }

    [Test]
    public Task File_preview_rejects_dtd_and_broken_files()
    {
        const string w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var xxe = PreviewZip(("word/document.xml",
            $"<?xml version=\"1.0\"?><!DOCTYPE d [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><w:document xmlns:w=\"{w}\"><w:body><w:p><w:r><w:t>&x;</w:t></w:r></w:p></w:body></w:document>"));
        var r = FilePreviewBuilder.Build("x.docx", DocxCt, xxe);
        Assert.Equal(FilePreviewKind.Unsupported, r.Kind, "DTD refused");
        Assert.True(r.Blocks is null || r.Blocks.All(b => !(b.Text ?? "").Contains("root:")), "no entity expansion");

        var broken = FilePreviewBuilder.Build("y.xlsx", XlsxCt, Encoding.UTF8.GetBytes("not a zip"));
        Assert.Equal(FilePreviewKind.Unsupported, broken.Kind, "broken file falls back to download");
        Assert.True(!string.IsNullOrEmpty(broken.Message), "broken file explains why");
        return Task.CompletedTask;
    }
}
