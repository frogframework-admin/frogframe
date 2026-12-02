using Framework.Documents;
using Framework.Metadata;
using Framework.Persistence;

sealed partial class Tests
{
    [Test]
    public async Task Rename_follows_links_in_parent_fields_and_child_tables()
    {
        var admin = U("admin");
        var andi = U("andi");

        var vendor = await Docs.InsertAsync(admin, "Vendor", P(
            ("vendor_name", "PT Rename Parent"), ("category", "Jasa")));
        var product = await Docs.InsertAsync(admin, "Product", P(
            ("product_name", "Produk Rename Anak"), ("uom", "unit"), ("price", 125000m)));

        var items = Items(2, 75000);
        items[0]["product"] = product.Name;
        var pr = await Docs.InsertAsync(andi, PR, P(
            ("vendor", vendor.Name), ("items", items),
            ("request_date", ReqDate()), ("required_by", ReqDate(3))));

        var newVendor = vendor.Name + "-R";
        var newProduct = product.Name + "-R";

        var renamedVendor = await Docs.RenameAsync(admin, "Vendor", vendor.Name, newVendor, vendor.Version);
        Assert.Equal(newVendor, renamedVendor.Name, "the document answers to its new name");
        Assert.Equal(vendor.Version + 1, renamedVendor.Version, "rename bumps the version");

        await Docs.RenameAsync(admin, "Product", product.Name, newProduct, product.Version);

        // A Link in a parent field, and a Link inside a child table row, both have to follow.
        var after = await Docs.GetAsync(admin, PR, pr.Name);
        Assert.Equal(newVendor, after.Data.GetValueOrDefault("vendor") as string,
            "the parent Link field now points at the new name");
        var row = ((System.Collections.IEnumerable)after.Data["items"]!).Cast<object>().First();
        var productRef = ((Dictionary<string, object?>)row).GetValueOrDefault("product") as string;
        Assert.Equal(newProduct, productRef, "the Link inside the child table row follows too");

        // The old names must be gone, not merely shadowed by the new ones.
        await Assert.Throws<DocumentNotFoundException>(
            () => Docs.GetAsync(admin, "Vendor", vendor.Name), "the old name no longer resolves");
    }

    [Test]
    public async Task Rename_carries_the_naming_field_of_a_field_named_doctype()
    {
        var admin = U("admin");
        // Customer is named "field:code", so the name is also stored in a field. That field is read-only
        // after the first save, which makes rename the only way to change it — and means a rename that
        // left the field behind would make the document contradict its own key.
        var code = "C-RN-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var customer = await Docs.InsertAsync(admin, "Customer", P(
            ("code", code), ("customer_name", "PT Uji Ganti Nama")));
        Assert.Equal(code, customer.Name, "the document is named after its code field");

        var newCode = code + "X";
        var renamed = await Docs.RenameAsync(admin, "Customer", customer.Name, newCode, customer.Version);

        Assert.Equal(newCode, renamed.Name, "the key changed");
        Assert.Equal(newCode, renamed.Data.GetValueOrDefault("code") as string,
            "the naming field changed with it, so the document agrees with its own key");
    }

    [Test]
    public async Task Rename_moves_the_audit_trail_and_records_the_change()
    {
        var admin = U("admin");
        var vendor = await Docs.InsertAsync(admin, "Vendor", P(
            ("vendor_name", "PT Jejak Audit"), ("category", "Jasa")));
        var newName = vendor.Name + "-A";

        await Docs.RenameAsync(admin, "Vendor", vendor.Name, newName, vendor.Version);

        var audit = await Docs.GetAuditAsync(admin, "Vendor", newName);
        Assert.True(audit.Any(a => a.Action == "Renamed"), "the rename itself is recorded");
        Assert.True(audit.Any(a => a.Action == "Dibuat"),
            "history from before the rename moved with the document");

        var change = audit.First(a => a.Action == "Renamed").Changes.FirstOrDefault(c => c.Field == "name");
        Assert.True(change is not null, "the entry records a change to the name field");
        Assert.Equal(vendor.Name, change!.Old, "the old name stays discoverable in the trail");
        Assert.Equal(newName, change.New, "and the new one is recorded beside it");
    }

    [Test]
    public async Task Rename_is_refused_when_the_doctype_has_not_opted_in()
    {
        var admin = U("admin");
        var andi = U("andi");
        // PurchaseRequest does not set document.allowRename, so it must refuse regardless of permissions.
        var pr = await Docs.InsertAsync(andi, PR, P(
            ("items", Items(1, 50000)), ("request_date", ReqDate()), ("required_by", ReqDate(3))));

        var ex = await Assert.Throws<InvalidStateException>(
            () => Docs.RenameAsync(admin, PR, pr.Name, pr.Name + "-X", pr.Version),
            "a DocType that has not opted in cannot be renamed");
        Assert.True(ex.Message.Contains("allowRename"), "the refusal says how to allow it: " + ex.Message);
    }

    [Test]
    public async Task Rename_is_refused_when_the_new_name_is_unusable()
    {
        var admin = U("admin");
        var a = await Docs.InsertAsync(admin, "Vendor", P(("vendor_name", "PT Tabrakan A"), ("category", "Jasa")));
        var b = await Docs.InsertAsync(admin, "Vendor", P(("vendor_name", "PT Tabrakan B"), ("category", "Jasa")));

        await Assert.Throws<ValidationFailedException>(
            () => Docs.RenameAsync(admin, "Vendor", a.Name, b.Name, a.Version),
            "a name already in use is refused rather than merging the two documents");

        await Assert.Throws<ValidationFailedException>(
            () => Docs.RenameAsync(admin, "Vendor", a.Name, a.Name, a.Version),
            "renaming to the current name is refused");

        await Assert.Throws<ValidationFailedException>(
            () => Docs.RenameAsync(admin, "Vendor", a.Name, "bad/name", a.Version),
            "a name with characters that are not allowed is refused");

        await Assert.Throws<ConcurrencyException>(
            () => Docs.RenameAsync(admin, "Vendor", a.Name, a.Name + "-Z", a.Version + 5),
            "a stale version is refused, so a rename cannot overwrite a concurrent edit");
    }

    [Test]
    public async Task Rename_is_refused_for_a_document_in_the_trash()
    {
        var admin = U("admin");
        var vendor = await Docs.InsertAsync(admin, "Vendor", P(
            ("vendor_name", "PT Di Tempat Sampah"), ("category", "Jasa")));
        await Docs.DeleteAsync(admin, "Vendor", vendor.Name, vendor.Version);

        await Assert.Throws<DocumentNotFoundException>(
            () => Docs.RenameAsync(admin, "Vendor", vendor.Name, vendor.Name + "-T", vendor.Version + 1),
            "a trashed document cannot be renamed; it has to be restored first");
    }
}
