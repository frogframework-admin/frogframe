using Framework.Documents;
using Framework.Metadata;
using Framework.Printing;
using Framework.Security;
using Framework.Web.Printing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

/// <summary>
/// P3-2 end to end: a designed letterhead and print format change what PrintService builds, what the HTML (and so
/// the PDF) contains, without bypassing field permissions; without designs the print is unchanged.
/// </summary>
sealed partial class Tests
{
    [Test]
    public async Task Print_uses_designed_letterhead_and_format_in_html_and_pdf()
    {
        await using var provider = BuildPrintProvider(s =>
        {
            s.TryAddSingleton<ILetterheadProvider, ConfigLetterheadProvider>();
            s.TryAddSingleton<PrintService>();
            s.TryAddSingleton<PrintHtmlRenderer>();
            s.TryAddSingleton<IPdfRenderer, ChromiumPdfRenderer>();
        }, new() { ["Print:Letterheads:acme:CompanyName"] = "PT Config Letterhead" });
        var docs = provider.GetRequiredService<DocumentService>();
        var printer = provider.GetRequiredService<PrintService>();
        var html = provider.GetRequiredService<PrintHtmlRenderer>();
        var designs = provider.GetRequiredService<PrintDesignService>();
        var ana = new UserContext("ana", "Ana Sales", "acme", new HashSet<string> { "Sales" }, new Dictionary<string, string>());
        var fin = new UserContext("fia", "Fia Finance", "acme", new HashSet<string> { "Finance" }, new Dictionary<string, string>());

        var inv = await docs.InsertAsync(ana, "PrintInvoice", new Dictionary<string, object?>
        {
            ["customer"] = "PT Pelanggan", ["invoice_date"] = "2026-11-20", ["reference"] = "PO-7781", ["total"] = 1_500_000m,
            ["items"] = new List<Dictionary<string, object?>>
            {
                new() { ["item"] = "Consulting", ["qty"] = 2, ["rate"] = 500_000m, ["amount"] = 1_000_000m },
                new() { ["item"] = "Support", ["qty"] = 1, ["rate"] = 500_000m, ["amount"] = 500_000m },
            },
            ["notes"] = new List<Dictionary<string, object?>> { new() { ["note"] = "Handle with care" } },
        });
        inv = await docs.UpdateAsync(PrintAdmin, "PrintInvoice", inv.Name, inv.Version, new Dictionary<string, object?> { ["cost"] = 900_000m });
        inv = await docs.RunActionAsync(ana, "PrintInvoice", inv.Name, "Approve", inv.Version, null);

        // Without designs: the configured letterhead and the built-in layout, as before.
        var plain = await printer.BuildAsync(ana, "PrintInvoice", inv.Name);
        Assert.True(plain is { FormatName: null, Paper: "A4", Landscape: false, ShowLetterhead: true, Accent: null, FieldColumns: 2 }, "built-in page");
        Assert.Equal("PT Config Letterhead", plain.Letterhead.CompanyName, "letterhead from configuration");
        Assert.Equal(2, plain.Tables.Count, "both tables");
        Assert.True(plain.Sections.SelectMany(s => s.Fields).All(f => f.Label != "Internal cost"), "permission level 1 hidden from Sales");

        // Design a letterhead and the default format.
        await designs.SaveLetterheadAsync(PrintAdmin, null, new LetterheadDesign
        {
            Name = "Main", CompanyName = "PT Acme Nusantara", Address = "Jl. Sudirman 1, Jakarta", LogoDataUri = TinyPngDataUri, Align = "center",
            Accent = "#aa3300", FooterText = "Bank BCA 123 </style><script>alert(1)</script>",
        }, null);
        await designs.SaveFormatAsync(PrintAdmin, null, new PrintFormatDesign
        {
            DocType = "PrintInvoice", Name = "Standard", Paper = "Letter", Landscape = true, Accent = "#0055aa", FieldColumns = 3,
            HiddenTables = ["notes"],
            Format = new()
            {
                Title = "Tax Invoice",
                Sections = [new() { Title = "Billing", Fields = ["reference", "customer", "cost"] }],
                TableColumns = new() { ["items"] = ["item", "amount"] },
                TotalFields = ["total"], AmountInWordsField = "total",
                Signatures = [new() { Label = "Approved by", ToStates = ["Approved"] }],
                FooterNote = "Thank you.",
            },
        }, null);
        await designs.SaveFormatAsync(PrintAdmin, null, new PrintFormatDesign { DocType = "PrintInvoice", Name = "Customer copy", ShowLetterhead = false }, null);

        var m = await printer.BuildAsync(ana, "PrintInvoice", inv.Name);
        Assert.True(m is { FormatName: "Standard", Paper: "Letter", Landscape: true, Accent: "#0055aa", FieldColumns: 3, Title: "Tax Invoice" }, "designed page");
        Assert.True(m.Letterhead is { CompanyName: "PT Acme Nusantara", Align: "center", Accent: "#aa3300" } && m.Letterhead.LogoDataUri == TinyPngDataUri, "designed letterhead");
        Assert.True(m.Sections.Single().Fields.Select(f => f.Label).SequenceEqual(["Reference", "Customer"]), "block order; cost still hidden from Sales");
        Assert.True(m.Tables.Count == 1 && m.Tables[0].Columns.Select(c => c.Label).SequenceEqual(["Item", "Amount"]), "notes hidden, item columns chosen");
        Assert.True(m.Totals.Single().Label == "Total" && m.AmountInWords is { Length: > 0 }, "totals and words");
        Assert.Equal("Ana Sales", m.Signatures.Single().Name, "signature from the workflow");
        var mf = await printer.BuildAsync(fin, "PrintInvoice", inv.Name);
        Assert.True(mf.Sections.Single().Fields.Any(f => f.Label == "Internal cost"), "Finance may read permission level 1, so it prints for them");
        Assert.True((await printer.BuildAsync(ana, "PrintInvoice", inv.Name, "Customer copy")) is { FormatName: "Customer copy", ShowLetterhead: false }, "named format");

        // HTML: what the browser print view and the PDF use.
        var page = await html.RenderAsync(m);
        foreach (var expected in new[] { "size: Letter landscape", "--accent:#0055aa", "--lh-accent:#aa3300", "lh align-center", "<img src=\"data:image/png;base64,",
                     "repeat(3, minmax(0, 1fr))", "Tax Invoice", "PT Acme Nusantara", "Thank you." })
            Assert.True(page.Contains(expected), $"HTML contains {expected}");
        Assert.True(!page.Contains("Handle with care") && !page.Contains("<script>"), "hidden table not printed; letterhead text cannot inject markup");
        var plainPage = await html.RenderAsync(plain);
        Assert.True(plainPage.Contains("size: A4 portrait") && plainPage.Contains("PT Config Letterhead") && plainPage.Contains("style=\"--sheet-w:210mm;--sheet-h:297mm;\"") && !plainPage.Contains("--title:"), "built-in page unchanged");

        // PDF through headless Chrome when the server has it.
        try
        {
            var pdf = await provider.GetRequiredService<IPdfRenderer>().RenderAsync(page);
            Assert.True(pdf.Length > 1000 && System.Text.Encoding.ASCII.GetString(pdf, 0, 5) == "%PDF-", "PDF rendered");
            if (Environment.GetEnvironmentVariable("FROGFRAME_TEST_PDF_OUT") is { Length: > 0 } outPath) await File.WriteAllBytesAsync(outPath, pdf);
        }
        catch (PdfUnavailableException) { /* no Chrome on this machine: HTML checks above still apply */ }
    }

    [Test]
    public async Task Print_custom_html_template_enforces_security_and_permlevel_redaction()
    {
        await using var provider = BuildPrintProvider(s =>
        {
            s.TryAddSingleton<ILetterheadProvider, ConfigLetterheadProvider>();
            s.TryAddSingleton<PrintService>();
            s.TryAddSingleton<PrintHtmlRenderer>();
        });
        var docs = provider.GetRequiredService<DocumentService>();
        var printer = provider.GetRequiredService<PrintService>();
        var htmlRenderer = provider.GetRequiredService<PrintHtmlRenderer>();
        var designs = provider.GetRequiredService<PrintDesignService>();
        var ana = new UserContext("ana", "Ana Sales", "acme", new HashSet<string> { "Sales" }, new Dictionary<string, string>());
        var fin = new UserContext("fia", "Fia Finance", "acme", new HashSet<string> { "Finance" }, new Dictionary<string, string>());

        // Reject unsafe HTML, event handlers, external URLs, unsafe CSS, triple-braces, and unclosed blocks.
        foreach (var (badHtml, badCss, label) in new (string, string?, string)[]
        {
            ("<script>alert(1)</script>", null, "script tag"),
            ("<iframe src=\"about:blank\"></iframe>", null, "iframe tag"),
            ("<div onclick=\"alert(1)\">x</div>", null, "inline event handler"),
            ("<img src=\"https://evil.example/track.png\" />", null, "external img URL"),
            ("<div>{{{ doc.customer }}}</div>", null, "triple brace"),
            ("<div>{{#each tables.items}}{{ item }}</div>", null, "unclosed block"),
            ("<div>ok</div>", "@import url('https://evil.example/a.css');", "css import"),
            ("<div>ok</div>", ".bg { background: url('file:///etc/passwd'); }", "css file URL"),
            ("<div>ok</div>", "body { color: red; }</style><script>alert(1)</script>", "css style breakout"),
        })
        {
            await Assert.Throws<ValidationFailedException>(() => designs.SaveFormatAsync(PrintAdmin, null, new PrintFormatDesign
            {
                DocType = "PrintInvoice", Name = "Bad", UseCustomHtml = true, CustomHtml = badHtml, CustomCss = badCss
            }, null), $"rejected {label}");
        }

        // Save valid custom HTML template with loops, conditionals, number formatting, and permLevel-1 field reference.
        await designs.SaveFormatAsync(PrintAdmin, null, new PrintFormatDesign
        {
            DocType = "PrintInvoice",
            Name = "Custom Slip",
            IsDefault = true,
            ShowLetterhead = false,
            UseCustomHtml = true,
            CustomCss = ".inv-box { border: 1px solid #111; }",
            CustomHtml = """
                <div class="inv-box">
                  <h1>{{ doc.customer }}</h1>
                  {{#if doc.cost}}<div class="secret-cost">Cost: {{ doc.cost | number }}</div>{{/if}}
                  <ul>{{#each tables.items}}<li>{{ @number }}. {{ item }} = {{ amount | currency }}</li>{{/each}}</ul>
                </div>
                """
        }, null);

        var inv = await docs.InsertAsync(ana, "PrintInvoice", new Dictionary<string, object?>
        {
            ["customer"] = "PT Aman <script>evil()</script>",
            ["total"] = 1_500_000m,
            ["items"] = new List<Dictionary<string, object?>>
            {
                new() { ["item"] = "Layanan", ["qty"] = 1, ["rate"] = 1_500_000m, ["amount"] = 1_500_000m }
            }
        });
        await docs.UpdateAsync(PrintAdmin, "PrintInvoice", inv.Name, inv.Version, new Dictionary<string, object?> { ["cost"] = 900_000m });

        var salesModel = await printer.BuildAsync(ana, "PrintInvoice", inv.Name);
        var salesHtml = await htmlRenderer.RenderAsync(salesModel);
        Assert.True(salesHtml.Contains("PT Aman &lt;script&gt;evil()&lt;/script&gt;"), "interpolated values are HTML-encoded");
        Assert.True(salesHtml.Contains("1. Layanan = Rp1.500.000"), "loop and currency filter rendered");
        Assert.True(!salesHtml.Contains("secret-cost") && !salesHtml.Contains("900.000"), "permLevel 1 field redacted for Sales in custom HTML");

        var finModel = await printer.BuildAsync(fin, "PrintInvoice", inv.Name);
        var finHtml = await htmlRenderer.RenderAsync(finModel);
        Assert.True(finHtml.Contains("Cost: 900.000"), "permLevel 1 field visible to Finance in custom HTML");
    }

    [Test]
    public async Task Print_payslip_custom_preset_renders_two_column_rahasia_slip_and_sample_preview()
    {
        await using var sp = BuildEssRequestProvider(s =>
        {
            s.TryAddSingleton<ILetterheadProvider, ConfigLetterheadProvider>();
            s.TryAddSingleton<PrintService>();
            s.TryAddSingleton<PrintHtmlRenderer>();
        });
        var (docs, _, _) = await MatrixSetupAsync(sp);
        var sys = UserContext.System("acme");
        var hrPayroll = MatrixUser("HR-PAYROLL", Apps.Erp.ErpRoles.HrPayroll, "Employee");
        var designs = sp.GetRequiredService<PrintDesignService>();
        var printer = sp.GetRequiredService<PrintService>();
        var htmlRenderer = sp.GetRequiredService<PrintHtmlRenderer>();

        var enricher = printer.GetEnricher("Payslip");
        Assert.True(enricher is not null && enricher.Presets.Count >= 2, "PayslipPrintEnricher registered with presets");
        var preset = enricher!.Presets[0];

        var saved = await designs.SaveFormatAsync(PrintAdmin, null, new PrintFormatDesign
        {
            DocType = "Payslip",
            Name = preset.Name,
            IsDefault = true,
            Paper = preset.Paper,
            Landscape = preset.Landscape,
            ShowLetterhead = preset.ShowLetterhead,
            UseCustomHtml = true,
            CustomHtml = preset.Html,
            CustomCss = preset.Css
        }, null);

        // System Manager (blocked from real Payslip records by restrictAdmin) still gets a rich sample preview in Print Designer.
        var samplePreview = await printer.BuildSamplePreviewAsync(PrintAdmin, "Payslip", saved.Design);
        var sampleHtml = await htmlRenderer.RenderAsync(samplePreview);
        Assert.True(sampleHtml.Contains("PAYSLIP") && sampleHtml.Contains("CONFIDENTIAL") && sampleHtml.Contains("EARNINGS") && sampleHtml.Contains("BENEFITS"), "sample preview renders full 2-column slip");

        // Real Payslip printed by HR-Payroll renders enriched Employee + Pendapatan + Potongan + Benefit (Kantin).
        await docs.InsertAsync(sys, "Bank", new Dictionary<string, object?> { ["bank_code"] = "014", ["bank_name"] = "Bank Central Asia" });
        var staffA = await docs.GetAsync(sys, "Employee", "STAFF-A");
        await docs.UpdateAsync(sys, "Employee", "STAFF-A", staffA.Version, new Dictionary<string, object?>
        {
            ["ptkp_status"] = "K/3",
            ["npwp"] = "4730233235180000",
            ["bank_accounts"] = new List<Dictionary<string, object?>>
            {
                new() { ["bank"] = "014", ["account_no"] = "201901200005", ["account_holder"] = "Staff A", ["currency"] = "IDR", ["is_default"] = true }
            }
        });

        await docs.InsertAsync(sys, "Account", new Dictionary<string, object?> { ["account_code"] = "5100", ["account_name"] = "Salary Expense", ["root_type"] = "Expense", ["report_type"] = "Profit and Loss", ["normal_balance"] = "Debit", ["is_group"] = false });
        await docs.InsertAsync(sys, "Account", new Dictionary<string, object?> { ["account_code"] = "2110", ["account_name"] = "Salary Payable", ["root_type"] = "Liability", ["report_type"] = "Balance Sheet", ["normal_balance"] = "Credit", ["is_group"] = false });
        await docs.InsertAsync(sys, "Account", new Dictionary<string, object?> { ["account_code"] = "2160", ["account_name"] = "Accruals", ["root_type"] = "Liability", ["report_type"] = "Balance Sheet", ["normal_balance"] = "Credit", ["is_group"] = false });

        await docs.InsertAsync(sys, "SalaryComponent", new Dictionary<string, object?> { ["component_name"] = "Gaji Pokok", ["component_type"] = "Earning", ["is_active"] = true, ["is_taxable"] = true, ["is_regular"] = true, ["in_bpjs_base"] = true });
        await docs.InsertAsync(sys, "SalaryComponent", new Dictionary<string, object?> { ["component_name"] = "Kantin", ["component_type"] = "Benefit", ["account"] = "2160", ["is_active"] = true, ["is_taxable"] = true });
        await docs.SetSingleAsync(sys, "PayrollSettings", new Dictionary<string, object?> { ["base_salary_component"] = "Gaji Pokok", ["salary_expense_account"] = "5100", ["salary_payable_account"] = "2110", ["pph21_payable_account"] = "2110" });

        var sa = await docs.InsertAsync(sys, "SalaryAssignment", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A", ["company"] = "ACME", ["from_date"] = "2026-01-01", ["is_active"] = true,
            ["bpjs_employment"] = true, ["pension_member"] = true, ["bpjs_health"] = true,
            ["earnings"] = new List<Dictionary<string, object?>> { new() { ["salary_component"] = "Gaji Pokok", ["amount"] = 5_000_000m } },
            ["benefits"] = new List<Dictionary<string, object?>> { new() { ["salary_component"] = "Kantin", ["amount"] = 850_000m } }
        });
        await docs.RunActionAsync(sys, "SalaryAssignment", sa.Name, DocActions.Submit, sa.Version, null);

        var run = await docs.InsertAsync(hrPayroll, "PayrollRun", new Dictionary<string, object?> { ["company"] = "ACME", ["period"] = "2026-12", ["posting_date"] = "2026-12-31" });
        var slip = await docs.InsertAsync(hrPayroll, "Payslip", new Dictionary<string, object?> { ["payroll_run"] = run.Name, ["employee"] = "STAFF-A" });

        var realModel = await printer.BuildAsync(hrPayroll, "Payslip", slip.Name);
        var realHtml = await htmlRenderer.RenderAsync(realModel);
        foreach (var expected in new[]
        {
            "PAYSLIP", "CONFIDENTIAL", "STAFF-A", "December 2026", "4730233235180000", "201901200005", "K/3",
            "5.000.000", "Kantin", "850.000", "Total Earnings", "Net Pay",
            "Working days in period", "Attendance summary", "On time (ONT) days",
            "Official Electronic Document", "No wet signature is required", "Document ID:", "Issued:", slip.Name
        })
            Assert.True(realHtml.Contains(expected), $"Payslip HTML contains '{expected}'");
    }
}
