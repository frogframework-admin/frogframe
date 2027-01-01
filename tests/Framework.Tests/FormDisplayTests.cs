using Framework.Metadata;
using Microsoft.Extensions.DependencyInjection;

/// <summary>Compact forms of the transaction documents (docs/guides/compact-forms.md).</summary>
sealed partial class Tests
{
    [Test]
    public async Task Compact_forms_keep_the_first_tab_short()
    {
        await using var p = BuildErpProvider();
        var metadata = p.GetRequiredService<MetadataRegistry>().Current;
        foreach (var name in new[] { "SalesInvoice", "SalesCreditNote", "SalesOrder", "Quotation", "PurchaseInvoice", "PurchaseDebitNote", "PurchaseOrder", "PurchaseRequest", "SupplierQuotation" })
        {
            var doc = metadata.Get(name);
            var first = doc.Layout[0];
            Assert.True(first.Sections[0].Columns.Sum(c => c.Fields.Count) <= 10, $"{name}: at most 10 fields at the top");
            Assert.True(first.Sections[^1].IsSummary && first.Sections.Count(s => s.IsSummary) == 1, $"{name}: ends with one block of totals");
            Assert.Equal(1, first.Sections.SelectMany(s => s.Columns).SelectMany(c => c.Fields).Count(f => f.Def.Summary == "total"), $"{name}: one emphasized total");
            Assert.True(doc.ByName["company"].Def.HideWhenSingleChoice, $"{name}: company disappears when there is only one");
            // A field that must be filled in may only be outside the first tab when it has a default value.
            var hidden = doc.Layout.Skip(1).SelectMany(t => t.Sections).SelectMany(s => s.Columns).SelectMany(c => c.Fields).Where(f => f.Def.RequiredWhen == "true" && f.Def.Default is null).ToList();
            Assert.True(hidden.Count == 0, $"{name}: required fields are on the first tab: {string.Join(", ", hidden.Select(f => f.Name))}");
            var shown = metadata.Get(doc.ByName["items"].Def.ChildDocType!).Fields.Where(f => f.Def.Visible).ToList();
            Assert.True(shown.Count <= 8, $"{name}: at most 8 columns, found {shown.Count}");
        }
    }

    [Test]
    public async Task Hidden_columns_of_compact_tables_are_never_required_without_a_reason()
    {
        await using var p = BuildErpProvider();
        var metadata = p.GetRequiredService<MetadataRegistry>().Current;
        // po_line is filled by the goods receipt itself from the purchase order.
        var problems = metadata.DocTypes.Values.Where(d => d.Def.IsChild).SelectMany(d => d.Fields.Where(f => !f.Def.Visible && f.Def.RequiredWhen == "true" && f.Def.Default is null).Select(f => $"{d.Name}.{f.Name}")).Except(["GoodsReceiptItem.po_line"]).ToList();
        Assert.True(problems.Count == 0, "hidden but required: " + string.Join(", ", problems));
    }
}
