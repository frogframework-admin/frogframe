using Framework.Accounting;
using Framework.Documents;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

sealed partial class Tests
{
    [Test]
    public async Task SoftDelete_moves_document_to_trash_and_restore_brings_it_back()
    {
        var andi = U("andi");
        var pr = await Docs.InsertAsync(andi, PR, P(
            ("items", Items(1, 50000)),
            ("request_date", ReqDate()),
            ("required_by", ReqDate(3))));

        await Docs.DeleteAsync(andi, PR, pr.Name, pr.Version);

        await Assert.Throws<DocumentNotFoundException>(
            () => Docs.GetAsync(andi, PR, pr.Name),
            "soft-deleted document is hidden from GetAsync");

        var activeList = await Docs.ListAsync(andi, PR, new ListRequest(Filters: [new FilterClause("name", "=", pr.Name)]));
        Assert.Equal(0, activeList.Total, "soft-deleted document is excluded from ListAsync");

        var trash = await Docs.ListDeletedAsync(andi, PR, pr.Name);
        Assert.Equal(1, trash.Items.Count, "soft-deleted document appears in Trash");
        var trashed = trash.Items[0];
        Assert.True(trashed.DeletedAt is not null, "DeletedAt is populated");
        Assert.Equal(andi.Id, trashed.DeletedBy, "DeletedBy records actor");
        Assert.Equal(pr.Version + 1, trashed.Version, "Version increments on soft delete");

        var restored = await Docs.RestoreAsync(andi, PR, pr.Name, trashed.Version);
        Assert.Equal(trashed.Version + 1, restored.Version, "Version increments on restore");
        Assert.True(restored.DeletedAt is null, "DeletedAt is cleared after restore");

        var fetched = await Docs.GetAsync(andi, PR, pr.Name);
        Assert.Equal(pr.Name, fetched.Name, "Restored document is accessible via GetAsync");

        var trashAfterRestore = await Docs.ListDeletedAsync(andi, PR, pr.Name);
        Assert.Equal(0, trashAfterRestore.Items.Count, "Restored document is removed from Trash");

        var audit = await Docs.GetAuditAsync(andi, PR, pr.Name);
        Assert.True(audit.Any(a => a.Action == "Moved to Trash"), "Audit records soft delete");
        Assert.True(audit.Any(a => a.Action == "Restored"), "Audit records restore");
    }

    [Test]
    public async Task SoftDelete_purge_permanently_removes_document_from_trash()
    {
        var andi = U("andi");
        var pr = await Docs.InsertAsync(andi, PR, P(
            ("items", Items(1, 50000)),
            ("request_date", ReqDate()),
            ("required_by", ReqDate(3))));

        await Docs.DeleteAsync(andi, PR, pr.Name, pr.Version);
        var trash = await Docs.ListDeletedAsync(andi, PR, pr.Name);
        Assert.Equal(1, trash.Items.Count, "document is in Trash before purge");

        await Docs.PurgeAsync(andi, PR, pr.Name, trash.Items[0].Version);

        var trashAfterPurge = await Docs.ListDeletedAsync(andi, PR, pr.Name);
        Assert.Equal(0, trashAfterPurge.Items.Count, "purged document is removed from Trash");

        await Assert.Throws<DocumentNotFoundException>(
            () => Docs.RestoreAsync(andi, PR, pr.Name, trash.Items[0].Version),
            "purged document cannot be restored");
    }

    [Test]
    public async Task SoftDelete_bulk_delete_permission_scope_totals_and_tenant_isolation()
    {
        var andi = U("andi");
        var admin = U("admin");
        var pr1 = await Docs.InsertAsync(andi, PR, P(
            ("items", Items(1, 20000)),
            ("request_date", ReqDate()),
            ("required_by", ReqDate(3))));
        var pr2 = await Docs.InsertAsync(andi, PR, P(
            ("items", Items(1, 30000)),
            ("request_date", ReqDate()),
            ("required_by", ReqDate(3))));

        // Create a Vendor that only admin can delete, then move it to Trash
        var v = await Docs.InsertAsync(admin, "Vendor", P(("vendor_name", "PT Trash Scope")));
        await Docs.DeleteAsync(admin, "Vendor", v.Name, v.Version);

        var bulk = await Docs.BulkDeleteAsync(andi, PR, [pr1.Name, pr2.Name]);
        Assert.Equal(2, bulk.Succeeded.Count, "both documents soft-deleted");

        // Andi cannot delete Vendors, so Vendor in Trash must not be counted in Andi's Total
        var andiAllTrash = await Docs.ListDeletedAsync(andi, docType: null, search: v.Name);
        Assert.Equal(0, andiAllTrash.Total, "permission-filtered Total does not leak unauthorized DocTypes");

        var otherTenantUser = new UserContext("other", "admin", "Admin", new HashSet<string> { "System Manager" }, new Dictionary<string, string>());
        var otherTrash = await Docs.ListDeletedAsync(otherTenantUser, PR);
        Assert.Equal(0, otherTrash.Items.Count, "other tenant cannot see trashed documents");

        await Assert.Throws<DocumentNotFoundException>(
            () => Docs.RestoreAsync(otherTenantUser, PR, pr1.Name, pr1.Version + 1),
            "other tenant cannot restore trashed document");
    }

    [Test]
    public async Task SoftDelete_amend_skips_names_in_trash_and_field_naming_points_to_trash()
    {
        var andi = U("andi");
        var budi = U("budi");
        var admin = U("admin");

        // 1. Amend numbering skips trashed amendment drafts
        var doc = await Docs.InsertAsync(andi, PR, P(
            ("items", Items(1, 500_000)),
            ("vendor", "VND-0001"),
            ("request_date", ReqDate()),
            ("required_by", ReqDate(1))));
        await Docs.RunActionAsync(andi, PR, doc.Name, "Ajukan", 1, "submit");
        await Docs.RunActionAsync(budi, PR, doc.Name, "Tolak", 2, "cancel");

        var amend1 = await Docs.RunActionAsync(andi, PR, doc.Name, DocActions.Amend, 3, null);
        Assert.Equal($"{doc.Name}-1", amend1.Name, "first amendment is -1");
        await Docs.DeleteAsync(andi, PR, amend1.Name, amend1.Version);

        var amend2 = await Docs.RunActionAsync(andi, PR, doc.Name, DocActions.Amend, 3, null);
        Assert.Equal($"{doc.Name}-2", amend2.Name, "second amendment skips trashed -1 and uses -2");

        // 2. Field-named DocType (Account) gives clear Trash error when name is held in Trash
        await SeedLedgerAsync();
        var acc = await Docs.InsertAsync(admin, "Account", P(
            ("code", "1888"),
            ("account_name", "Kas Sementara"),
            ("root_type", "Aset"),
            ("balance_type", "Debit"),
            ("is_group", false),
            ("is_active", true),
            ("parent_account", "1000")));
        await Docs.DeleteAsync(admin, "Account", acc.Name, acc.Version);

        var dupEx = await Assert.Throws<ValidationFailedException>(
            () => Docs.InsertAsync(admin, "Account", P(
                ("code", "1888"),
                ("account_name", "Kas Baru"),
                ("root_type", "Aset"),
                ("balance_type", "Debit"),
                ("is_group", false),
                ("is_active", true),
                ("parent_account", "1000"))),
            "re-creating an Account whose code is in Trash fails with clear validation error");
        Assert.True(dupEx.Errors.Any(e => e.Message.Contains("Trash")), "validation message mentions Trash");
    }

    [Test]
    public async Task SoftDelete_restore_rejects_missing_or_trashed_links_and_retention_purges_expired()
    {
        var admin = U("admin");
        var andi = U("andi");

        var vendor = await Docs.InsertAsync(admin, "Vendor", P(("vendor_name", "PT Dangling Link")));
        var pr = await Docs.InsertAsync(andi, PR, P(
            ("vendor", vendor.Name),
            ("items", Items(1, 50_000)),
            ("request_date", ReqDate()),
            ("required_by", ReqDate(3))));

        // Move PR to Trash first, then move Vendor to Trash
        await Docs.DeleteAsync(andi, PR, pr.Name, pr.Version);
        await Docs.DeleteAsync(admin, "Vendor", vendor.Name, vendor.Version);

        var trashedPr = (await Docs.ListDeletedAsync(andi, PR, pr.Name)).Items.Single();
        var restoreEx1 = await Assert.Throws<ValidationFailedException>(
            () => Docs.RestoreAsync(andi, PR, pr.Name, trashedPr.Version),
            "cannot restore PR while linked Vendor is in Trash");
        Assert.True(restoreEx1.Errors.Any(e => e.Message.Contains("Trash")), "error tells user linked document is in Trash");

        // Purge Vendor permanently -> error says no longer exists
        var trashedVendor = (await Docs.ListDeletedAsync(admin, "Vendor", vendor.Name)).Items.Single();
        await Docs.PurgeAsync(admin, "Vendor", vendor.Name, trashedVendor.Version);

        var restoreEx2 = await Assert.Throws<ValidationFailedException>(
            () => Docs.RestoreAsync(andi, PR, pr.Name, trashedPr.Version),
            "cannot restore PR when linked Vendor was permanently deleted");
        Assert.True(restoreEx2.Errors.Any(e => e.Message.Contains("no longer exists")), "error tells user linked document no longer exists");

        // Retention purge deletes entries older than cutoff
        var purgedCount = await Docs.PurgeExpiredTrashAsync(andi.TenantId, DateTimeOffset.UtcNow.AddMinutes(5));
        Assert.True(purgedCount >= 1, "expired Trash entries are purged");
        Assert.Equal(0, (await Docs.ListDeletedAsync(andi, PR, pr.Name)).Items.Count, "PR removed after retention purge");
    }

    [Test]
    public async Task SoftDelete_ledger_rejects_posting_to_trashed_account_or_period()
    {
        var admin = U("admin");
        var dewi = U("dewi");
        await SeedLedgerAsync();

        var je = await DraftJe("2026-11-10", ("1100", 100_000, 0), ("4000", 0, 100_000));
        // Move Account 1100? Wait: je links to 1100 so LinkCheck blocks deleting 1100 while je is active!
        // Instead, delete AccountingPeriod 2026-11 (not linked by Link field on JE) and try posting JE!
        var period = await Docs.GetAsync(admin, Ledger.PeriodDocType, "2026-11");
        await Docs.DeleteAsync(admin, Ledger.PeriodDocType, period.Name, period.Version);

        var ex = await Assert.Throws<ValidationFailedException>(
            () => Docs.RunActionAsync(dewi, JE, je.Name, DocActions.Submit, je.Version, null),
            "cannot post journal entry into a trashed AccountingPeriod");
        Assert.True(ex.Errors.Any(e => e.Message.Contains("periode akuntansi yang Terbuka")), string.Join("; ", ex.Errors));
    }

    [Test, PgTest]
    public async Task Pg_SoftDelete_round_trip_and_purge()
    {
        var andi = U("andi");
        var pr = await Docs.InsertAsync(andi, PR, P(
            ("items", Items(1, 25_000)),
            ("request_date", ReqDate()),
            ("required_by", ReqDate(3))));

        await Docs.DeleteAsync(andi, PR, pr.Name, pr.Version);
        await Assert.Throws<DocumentNotFoundException>(() => Docs.GetAsync(andi, PR, pr.Name), "Pg GetAsync hides trashed doc");

        var trash = await Docs.ListDeletedAsync(andi, PR, pr.Name);
        Assert.Equal(1, trash.Items.Count, "Pg QueryDeletedAsync finds trashed doc");

        var restored = await Docs.RestoreAsync(andi, PR, pr.Name, trash.Items[0].Version);
        Assert.Equal(pr.Name, (await Docs.GetAsync(andi, PR, pr.Name)).Name, "Pg RestoreAsync brings doc back");

        await Docs.DeleteAsync(andi, PR, pr.Name, restored.Version);
        var trash2 = await Docs.ListDeletedAsync(andi, PR, pr.Name);
        await Docs.PurgeAsync(andi, PR, pr.Name, trash2.Items[0].Version);
        Assert.Equal(0, (await Docs.ListDeletedAsync(andi, PR, pr.Name)).Items.Count, "Pg PurgeAsync removes doc permanently");
    }
}
