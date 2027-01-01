using System.IO.Compression;
using Framework.Web.BrowserExtension;
using Framework.Web.Printing;

/// <summary>Message, phone number and browser extension for sending a document over WhatsApp (docs/guides/whatsapp.md).</summary>
sealed partial class Tests
{
    [Test]
    public async Task WhatsApp_numbers_get_the_country_code()
    {
        await Task.CompletedTask;
        foreach (var (typed, expected) in new (string?, string?)[]
        {
            ("0812-3456-7890", "6281234567890"), ("+62 (0)812 3456 7890", "6281234567890"), ("62 812 3456 7890", "6281234567890"), ("0062 812 3456 7890", "6281234567890"),
            ("81234567890", "6281234567890"), ("0812 3456 7890 / 0813 1111 2222", "6281234567890"), ("(021) 555-1234", "62215551234"), ("+65 6123 4567", "6561234567"), ("+1 212 555 0100", "12125550100"),
            ("123", null), ("", null), (null, null), ("n/a", null),
        })
            Assert.Equal(expected, ChatNumbers.Normalize(typed), typed ?? "null");
        Assert.Equal("6591234567", ChatNumbers.Normalize("091234567", "65"), "another country");
    }

    [Test]
    public async Task WhatsApp_message_follows_the_language_and_the_contact_of_the_customer()
    {
        var (w, print) = await PrintWorldAsync(translated: true);
        await using var _ = w;
        await w.RawAsync("Customer", "CUST", ("phone", "(021) 555-1234"));
        await w.RawAsync("SalesInvoice", "SI-1", ("company", "ACME"), ("customer", "CUST"), ("posting_date", "2026-12-30"), ("due_date", "2027-01-29"), ("currency", "IDR"), ("items", PrintLines()), ("grand_total", 1_942_500m));
        var m = await print.BuildChatAsync(w.Sys, "SalesInvoice", "SI-1", null);
        Assert.Equal("Yth. Customer One,\n\nBerikut faktur SI-1 dari kami, PDF terlampir.\nTotal: Rp1.942.500\nJatuh tempo: 29 Jan 2027\n\nTerima kasih,\nACME", m.Text, "Indonesian");
        Assert.True(m.Phones.Single() is { Number: "62215551234", Source: "Phone" } && m.IsDraftDocument, "number of the customer; the invoice is a draft");

        await w.RawAsync("Contact", "BUDI", ("full_name", "Budi"), ("mobile", "0812-3456-7890"));
        await w.RawAsync("Customer", "CUST", ("primary_contact", "BUDI"), ("print_language", "English"));
        await w.RawAsync("SalesInvoice", "SI-1", ("currency", "USD"), ("due_date", null));
        m = await print.BuildChatAsync(w.Sys, "SalesInvoice", "SI-1", null);
        Assert.Equal("6281234567890 Primary contact › Mobile,62215551234 Phone", string.Join(",", m.Phones.Select(p => $"{p.Number} {p.Source}")), "the mobile of the contact comes first");
        Assert.True(m.Text.Contains("Total: USD 1,942,500.00") && !m.Text.Contains("Due date") && !m.Text.Contains('{'), "English; the line without a value is left out: " + m.Text);
        Assert.True((await print.BuildChatAsync(w.Sys, "SalesInvoice", "SI-1", "id")).Text.StartsWith("Yth."), "language chosen in the form");

        await w.RawAsync("Contact", "SARI", ("full_name", "Sari"), ("mobile", "+62 813 1111 2222"));
        await w.RawAsync("Quotation", "QT-1", ("company", "ACME"), ("customer", "CUST"), ("contact", "SARI"), ("currency", "IDR"), ("items", PrintLines()), ("grand_total", 100m));
        Assert.Equal("6281311112222", (await print.BuildChatAsync(w.Sys, "Quotation", "QT-1", null)).Phones[0].Number, "the contact named on the quotation comes first");
    }

    [Test]
    public async Task WhatsApp_extension_works_only_with_this_server()
    {
        await Task.CompletedTask;
        using var zip = new ZipArchive(new MemoryStream(ExtensionPackage.Build("https://erp.example.com")));
        string Text(string name) { using var r = new StreamReader(zip.GetEntry("frogframe-whatsapp/" + name)!.Open()); return r.ReadToEnd(); }
        using var manifest = System.Text.Json.JsonDocument.Parse(Text("manifest.json"));
        var root = manifest.RootElement;
        Assert.Equal(ExtensionPackage.Version, root.GetProperty("version").GetString(), "version");
        Assert.Equal("https://erp.example.com/*|https://web.whatsapp.com/*", string.Join("|", root.GetProperty("content_scripts").EnumerateArray().Select(x => x.GetProperty("matches")[0].GetString())), "pages");
        Assert.Equal("storage", string.Join(",", root.GetProperty("permissions").EnumerateArray().Select(x => x.GetString())), "no access to browsing data");
        Assert.True(zip.Entries.All(e => !Text(e.Name).Contains("__")), "every placeholder is filled in");

        var rejected = false;
        try { ExtensionPackage.Build("https://erp.example.com/%27);alert(1);//"); }
        catch (ArgumentException) { rejected = true; }
        Assert.True(rejected, "extension origin cannot contain a path or injected script");
    }
}
