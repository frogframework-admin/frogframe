using Framework.Accounting;
using Framework.Documents;
using Framework.Metadata;
using Framework.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

/// <summary>Prasyarat & fondasi akuntansi: filter Link, Single DocType, buku besar append-only, periode, rantai hash.</summary>
sealed partial class Tests
{
    private const string JE = "JournalEntry";

    /// <summary>Bagan akun kecil + periode November 2026 (Terbuka) untuk tenant acme.</summary>
    private async Task SeedLedgerAsync()
    {
        var admin = U("admin");
        async Task A(string code, string name, string root, bool group, string? parent = null, bool active = true) =>
            await Docs.InsertAsync(admin, "Account", P(("code", code), ("account_name", name), ("root_type", root),
                ("balance_type", root is "Aset" or "Beban" ? "Debit" : "Kredit"), ("is_group", group), ("is_active", active), ("parent_account", parent)));
        await A("1000", "Aset", "Aset", true);
        await A("1100", "Kas", "Aset", false, "1000");
        await A("1900", "Kas lama", "Aset", false, "1000", active: false);
        await A("4000", "Pendapatan jasa", "Pendapatan", false);
        await A("5000", "Beban kantor", "Beban", false);
        await Docs.InsertAsync(admin, Ledger.PeriodDocType, P(("period_name", "2026-11"), ("start_date", "2026-11-01"), ("end_date", "2026-11-30"), ("status", "Terbuka")));
    }

    private static List<Dictionary<string, object?>> Lines(params (string Acc, decimal D, decimal K)[] l) =>
        l.Select(x => new Dictionary<string, object?> { ["account"] = x.Acc, ["debit"] = x.D, ["credit"] = x.K }).ToList();

    private async Task<Document> DraftJe(string date, params (string Acc, decimal D, decimal K)[] l) =>
        await Docs.InsertAsync(U("dewi"), JE, P(("posting_date", date), ("remarks", "uji"), ("items", Lines(l))));

    private ILedgerReader LedgerReader => sp.GetRequiredService<ILedgerReader>();

    [Test]
    public async Task Filter_link_diterapkan_di_pencarian_dan_ditegakkan_server()
    {
        await SeedLedgerAsync();
        var leaf = await Docs.SearchLinkAsync(U("dewi"), "Account", null, default, "JournalEntryItem", "account");
        Assert.True(leaf.Count > 0 && leaf.All(o => o.Name is not ("1000" or "1900")), "pencarian akun jurnal hanya akun daun yang aktif: " + string.Join(",", leaf.Select(o => o.Name)));
        var parents = await Docs.SearchLinkAsync(U("dewi"), "Account", null, default, "Account", "parent_account");
        Assert.True(parents.Select(o => o.Name).SequenceEqual(["1000"]), "induk akun hanya akun grup");

        var group = await Assert.Throws<ValidationFailedException>(() => DraftJe("2026-11-05", ("1000", 100, 0), ("4000", 0, 100)), "akun grup ditolak server");
        Assert.True(group.Errors.Any(e => e.Message.Contains("tidak memenuhi syarat")), string.Join("; ", group.Errors));
        await Assert.Throws<ValidationFailedException>(() => DraftJe("2026-11-05", ("1900", 100, 0), ("4000", 0, 100)), "akun nonaktif ditolak server");
    }

    [Test]
    public async Task Single_doctype_hanya_satu_per_tenant_dan_tidak_bisa_dihapus()
    {
        var admin = U("admin");
        var s1 = await Docs.InsertAsync(admin, "AccountingSettings", P());
        Assert.Equal("AccountingSettings", s1.Name, "nama dokumen tunggal = nama DocType");
        await Assert.Throws<ValidationFailedException>(() => Docs.InsertAsync(admin, "AccountingSettings", P()), "dokumen kedua ditolak");
        await Assert.Throws<InvalidStateException>(() => Docs.DeleteAsync(admin, "AccountingSettings", s1.Name, s1.Version), "tidak bisa dihapus");
        var bad = MetadataJson.ParseDocType(MetadataJson.Serialize(sp.GetRequiredService<MetadataRegistry>().Current.Get("JournalEntryItem").Def));
        bad.Version++; bad.IsSingle = true;
        Assert.True(!sp.GetRequiredService<MetadataRegistry>().Preview(bad).Valid, "child table tidak bisa sekaligus Single");
    }

    [Test]
    public async Task Jurnal_submit_diposting_seimbang_dengan_rantai_hash_utuh()
    {
        await SeedLedgerAsync();
        var je = await DraftJe("2026-11-05", ("1100", 1_000_000m, 0), ("4000", 0, 1_000_000m));
        je = await Docs.RunActionAsync(U("dewi"), JE, je.Name, DocActions.Submit, je.Version, null);
        var gl = await LedgerReader.GetVoucherAsync("acme", JE, je.Name);
        Assert.True(gl.Count == 2 && gl.Sum(e => e.Debit) == gl.Sum(e => e.Credit) && gl.Sum(e => e.Debit) == 1_000_000m, "2 baris seimbang");
        Assert.True(gl.All(e => e.PeriodId == "2026-11" && e.VoucherVersion == je.Version), "periode & versi voucher tercatat");
        Assert.True(await LedgerReader.VerifyChainAsync("acme") is null, "rantai hash utuh");
        Assert.True(await LedgerReader.VerifyChainAsync("globex") is null, "tenant lain tidak terpengaruh");
    }

    [Test]
    public async Task Posting_gagal_tidak_mengubah_dokumen_dan_tidak_menulis_buku_besar()
    {
        await SeedLedgerAsync();
        var unbalanced = await DraftJe("2026-11-05", ("1100", 500m, 0), ("4000", 0, 400m));
        var e1 = await Assert.Throws<ValidationFailedException>(() => Docs.RunActionAsync(U("dewi"), JE, unbalanced.Name, DocActions.Submit, unbalanced.Version, null), "tidak seimbang");
        Assert.True(e1.Errors.Any(e => e.Message.Contains("tidak seimbang")), string.Join("; ", e1.Errors));
        Assert.True((await Docs.GetAsync(U("dewi"), JE, unbalanced.Name)).DocStatus == DocStatus.Draft, "dokumen tetap Draft (atomik)");
        Assert.True((await LedgerReader.GetVoucherAsync("acme", JE, unbalanced.Name)).Count == 0, "tidak ada baris buku besar");

        var outside = await DraftJe("2026-12-03", ("1100", 100m, 0), ("4000", 0, 100m));
        var e2 = await Assert.Throws<ValidationFailedException>(() => Docs.RunActionAsync(U("dewi"), JE, outside.Name, DocActions.Submit, outside.Version, null), "di luar periode");
        Assert.True(e2.Errors.Any(e => e.Message.Contains("periode akuntansi yang Terbuka")), string.Join("; ", e2.Errors));
        Assert.True((await Docs.GetAsync(U("dewi"), JE, outside.Name)).DocStatus == DocStatus.Draft, "tetap Draft");
    }

    [Test]
    public async Task Pembatalan_membuat_pembalik_dan_akun_terpakai_terlindungi()
    {
        await SeedLedgerAsync();
        var je = await DraftJe("2026-11-10", ("5000", 250_000m, 0), ("1100", 0, 250_000m));
        je = await Docs.RunActionAsync(U("dewi"), JE, je.Name, DocActions.Submit, je.Version, null);
        je = await Docs.RunActionAsync(U("dewi"), JE, je.Name, DocActions.Cancel, je.Version, null);
        var gl = await LedgerReader.GetVoucherAsync("acme", JE, je.Name);
        Assert.True(gl.Count == 4 && gl.Count(e => e.ReversalOf is not null) == 2, "2 baris asli + 2 pembalik");
        Assert.True(gl.GroupBy(e => e.Account).All(g => g.Sum(e => e.Debit) == g.Sum(e => e.Credit)), "saldo per akun kembali nol");
        Assert.True(gl.Where(e => e.ReversalOf is not null).All(e => e.PostingDate == new DateOnly(2026, 11, 10)), "periode asli masih Terbuka: tanggal pembalik = tanggal asli");
        Assert.True(await LedgerReader.VerifyChainAsync("acme") is null, "rantai tetap utuh");

        var kas = await Docs.GetAsync(U("admin"), "Account", "1100");
        var del = await Assert.Throws<ValidationFailedException>(() => Docs.DeleteAsync(U("admin"), "Account", "1100", kas.Version), "akun terpakai tidak bisa dihapus");
        Assert.True(del.Errors.Any(e => e.Message.Contains("sudah dipakai di buku besar")), "pesan jelas untuk pengguna");
        await Assert.Throws<ValidationFailedException>(() => Docs.UpdateAsync(U("admin"), "Account", "1100", kas.Version, P(("root_type", "Beban"))), "tipe akun terpakai tidak bisa diubah");
    }

    [Test]
    public async Task Periode_tidak_boleh_tumpang_tindih()
    {
        await SeedLedgerAsync();
        var e = await Assert.Throws<ValidationFailedException>(() => Docs.InsertAsync(U("admin"), Ledger.PeriodDocType,
            P(("period_name", "2026-12"), ("start_date", "2026-11-20"), ("end_date", "2026-12-31"), ("status", "Terbuka"))), "tumpang tindih");
        Assert.True(e.Errors.Any(x => x.Message.Contains("tumpang tindih")), string.Join("; ", e.Errors));
        await Assert.Throws<ValidationFailedException>(() => Docs.InsertAsync(U("admin"), Ledger.PeriodDocType,
            P(("period_name", "2027-01"), ("start_date", "2027-01-31"), ("end_date", "2027-01-01"))), "mulai setelah akhir");
    }

    [Test]
    public async Task Rantai_hash_mendeteksi_perubahan_dan_penghapusan_di_penyimpanan()
    {
        if (sp.GetRequiredService<IDocumentStore>() is not InMemoryDocumentStore mem) return; // versi PostgreSQL: test Pg_*
        await SeedLedgerAsync();
        var a = await DraftJe("2026-11-05", ("1100", 100m, 0), ("4000", 0, 100m));
        a = await Docs.RunActionAsync(U("dewi"), JE, a.Name, DocActions.Submit, a.Version, null);
        var b = await DraftJe("2026-11-06", ("1100", 200m, 0), ("4000", 0, 200m));
        b = await Docs.RunActionAsync(U("dewi"), JE, b.Name, DocActions.Submit, b.Version, null);

        void Tamper(Func<LedgerEntry, bool> match, Func<LedgerEntry, LedgerEntry?> change) => mem.TamperForTest(
            d => d.DocType == Ledger.InMemoryEntryDocType && d.Data.GetValueOrDefault("entry") is LedgerEntry e && match(e),
            d => change((LedgerEntry)d.Data["entry"]!) is { } entry ? new Document
            {
                DocType = d.DocType, Name = d.Name, TenantId = d.TenantId, Owner = d.Owner, DocStatus = d.DocStatus,
                WorkflowState = d.WorkflowState, Created = d.Created, Modified = d.Modified, ModifiedBy = d.ModifiedBy,
                Version = d.Version, SchemaVersion = d.SchemaVersion, WorkflowVersion = d.WorkflowVersion,
                AmendedFrom = d.AmendedFrom, Data = new(d.Data) { ["entry"] = entry }
            } : null);

        Tamper(e => e.VoucherName == a.Name && e.Debit > 0, e => e with { Debit = 999m });
        var broken = await LedgerReader.VerifyChainAsync("acme");
        Assert.True(broken is not null && broken.Reason.Contains("entry_hash"), "nilai yang diubah terdeteksi: " + broken);

        Tamper(e => e.VoucherName == a.Name && e.Debit == 999m, e => e with { Debit = 100m }); // kembalikan
        Assert.True(await LedgerReader.VerifyChainAsync("acme") is null, "dikembalikan → utuh lagi");
        Tamper(e => e.VoucherName == a.Name, _ => null); // hapus satu voucher utuh
        var gap = await LedgerReader.VerifyChainAsync("acme");
        Assert.True(gap is not null && gap.Seq == 1, "voucher yang dihapus utuh terdeteksi: " + gap);
    }

    [Test, PgTest]
    public async Task Pg_buku_besar_menolak_update_delete_dan_insert_tidak_seimbang()
    {
        await SeedLedgerAsync();
        var je = await DraftJe("2026-11-05", ("1100", 300m, 0), ("4000", 0, 300m));
        await Docs.RunActionAsync(U("dewi"), JE, je.Name, DocActions.Submit, je.Version, null);
        var db = sp.GetRequiredService<NpgsqlDataSource>();
        async Task<string> Fail(string sql)
        {
            try { await using var c = db.CreateCommand(sql); await c.ExecuteNonQueryAsync(); return "TIDAK DITOLAK"; }
            catch (PostgresException ex) { return ex.MessageText; }
        }
        Assert.True((await Fail("UPDATE frogframe_gl_entries SET debit = debit + 1 WHERE debit > 0")).Contains("append-only"), "UPDATE ditolak trigger");
        Assert.True((await Fail("DELETE FROM frogframe_gl_entries")).Contains("append-only"), "DELETE ditolak trigger");
        Assert.True((await Fail("TRUNCATE frogframe_gl_entries")).Contains("append-only"), "TRUNCATE ditolak trigger");
        var oneSided = await Fail("INSERT INTO frogframe_gl_entries (id, tenant_id, seq, posting_date, period_id, account_id, debit, credit, voucher_type, voucher_name, voucher_version, line_number, prev_hash, entry_hash, created_by) " +
            "VALUES (gen_random_uuid(), 'acme', 999, '2026-11-05', '2026-11', '1100', 50, 0, 'Manual', 'X-1', 1, 1, repeat('0',64), repeat('1',64), 'sql')");
        Assert.True(oneSided.Contains("tidak seimbang"), "insert langsung tidak seimbang ditolak saat COMMIT: " + oneSided);
        Assert.True(await LedgerReader.VerifyChainAsync("acme") is null, "rantai tetap utuh setelah upaya manipulasi yang ditolak");

        // Pemilik tabel bisa mematikan trigger (lapis 2 = pemisahan peran); rantai hash tetap mendeteksinya.
        await using (var c = db.CreateCommand("ALTER TABLE frogframe_gl_entries DISABLE TRIGGER trg_gl_no_update_delete; " +
            "UPDATE frogframe_gl_entries SET remarks = 'diubah' WHERE seq = 1; ALTER TABLE frogframe_gl_entries ENABLE TRIGGER trg_gl_no_update_delete;"))
            await c.ExecuteNonQueryAsync();
        var broken = await LedgerReader.VerifyChainAsync("acme");
        Assert.True(broken is not null && broken.Seq == 1, "perubahan oleh pemilik tabel terdeteksi rantai hash: " + broken);
    }
}

/// <summary>Q15: akun kontrol piutang/utang terkunci dari Jurnal Umum; bisa dilonggarkan per akun lewat flag.</summary>
sealed partial class Tests
{
    [Test]
    public async Task Akun_kontrol_ditolak_di_jurnal_umum_dan_wajib_untuk_piutang_default()
    {
        await SeedLedgerAsync();
        var admin = U("admin");
        await Docs.InsertAsync(admin, "Account", P(("code", "1300"), ("account_name", "Piutang usaha"), ("root_type", "Aset"),
            ("balance_type", "Debit"), ("is_group", false), ("is_active", true), ("parent_account", "1000"), ("is_control_account", true)));

        var e = await Assert.Throws<ValidationFailedException>(() => DraftJe("2026-11-05", ("1300", 100m, 0), ("4000", 0, 100m)), "akun kontrol ditolak");
        Assert.True(e.Errors.Any(x => x.Path == "items[0].account" && x.Message.Contains("akun kontrol")), string.Join("; ", e.Errors));

        // Dilonggarkan per akun: flag dimatikan → jurnal boleh (perubahan flag tercatat di audit akun).
        var piutang = await Docs.GetAsync(admin, "Account", "1300");
        await Docs.UpdateAsync(admin, "Account", "1300", piutang.Version, P(("is_control_account", false)));
        var ok = await DraftJe("2026-11-05", ("1300", 100m, 0), ("4000", 0, 100m));
        Assert.True(ok.DocStatus == DocStatus.Draft, "setelah flag dimatikan, jurnal diterima");

        var bad = await Assert.Throws<ValidationFailedException>(() => Docs.InsertAsync(admin, "AccountingSettings", P(("default_receivable_account", "1300"))),
            "piutang default harus akun kontrol");
        Assert.True(bad.Errors.Any(x => x.Path == "default_receivable_account"), string.Join("; ", bad.Errors));
    }

    [Test]
    public async Task Trial_balance_dan_general_ledger_drill_down_konsisten()
    {
        await SeedLedgerAsync();
        var admin = U("admin");
        var dewi = U("dewi");
        await Docs.InsertAsync(admin, Ledger.PeriodDocType, P(("period_name", "2026-10"),
            ("start_date", "2026-10-01"), ("end_date", "2026-10-31"), ("status", "Terbuka")));

        var jeOpen = await DraftJe("2026-10-15", ("1100", 500m, 0), ("4000", 0, 500m));
        await Docs.RunActionAsync(dewi, JE, jeOpen.Name, DocActions.Submit, jeOpen.Version, null);

        var je1 = await DraftJe("2026-11-05", ("1100", 300m, 0), ("4000", 0, 300m));
        await Docs.RunActionAsync(dewi, JE, je1.Name, DocActions.Submit, je1.Version, null);

        var je2 = await DraftJe("2026-11-10", ("4000", 100m, 0), ("1100", 0, 100m));
        await Docs.RunActionAsync(dewi, JE, je2.Name, DocActions.Submit, je2.Version, null);

        var store = sp.GetRequiredService<IDocumentStore>();
        var tb = new Apps.Erp.Reports.TrialBalanceReport(LedgerReader, store, TimeProvider.System);
        var tbRes = await tb.RunAsync(dewi, new Dictionary<string, string?> { ["from"] = "2026-11-01", ["to"] = "2026-11-30" }, Docs, default);
        var row1100 = tbRes.Rows.First(r => Equals(r["account"], "1100"));
        Assert.Equal(500m, Convert.ToDecimal(row1100["opening_debit"]), "TB opening_debit");
        Assert.Equal(300m, Convert.ToDecimal(row1100["debit"]), "TB debit");
        Assert.Equal(100m, Convert.ToDecimal(row1100["credit"]), "TB credit");
        Assert.Equal(700m, Convert.ToDecimal(row1100["closing_debit"]), "TB closing_debit");
        Assert.Equal("/reports/erp-general-ledger?account=1100&from=2026-11-01&to=2026-11-30", row1100["__link:account"] as string, "TB account link");
        Assert.Equal("/reports/erp-general-ledger?account=1100&to=2026-10-31", row1100["__link:opening_debit"] as string, "TB opening link");
        Assert.Equal("/reports/erp-general-ledger?account=1100&from=2026-11-01&to=2026-11-30", row1100["__link:debit"] as string, "TB debit link");

        var gl = new Apps.Erp.Reports.GeneralLedgerReport(LedgerReader, store, TimeProvider.System);
        var glRes = await gl.RunAsync(dewi, new Dictionary<string, string?> { ["account"] = "1100", ["from"] = "2026-11-01", ["to"] = "2026-11-30" }, Docs, default);
        Assert.Equal(5, glRes.Rows.Count, "GL row count");
        Assert.Equal("Opening Balance", glRes.Rows[0]["voucher_type"] as string, "GL opening row");
        Assert.Equal(500m, Convert.ToDecimal(glRes.Rows[0]["running_balance"]), "GL opening balance");
        Assert.Equal(je1.Name, glRes.Rows[1]["voucher_no"] as string, "GL row 1 voucher");
        Assert.Equal($"/app/JournalEntry/{je1.Name}", glRes.Rows[1]["__link:voucher_no"] as string, "GL row 1 link");
        Assert.Equal(800m, Convert.ToDecimal(glRes.Rows[1]["running_balance"]), "GL row 1 running");
        Assert.True((glRes.Rows[1]["against"] as string)?.Contains("4000") == true, "contra account shown");
        Assert.Equal(je2.Name, glRes.Rows[2]["voucher_no"] as string, "GL row 2 voucher");
        Assert.Equal(700m, Convert.ToDecimal(glRes.Rows[2]["running_balance"]), "GL row 2 running");
        Assert.Equal("Total Period Movement", glRes.Rows[3]["voucher_type"] as string, "GL total row");
        Assert.Equal(300m, Convert.ToDecimal(glRes.Rows[3]["debit"]), "GL total debit");
        Assert.Equal(100m, Convert.ToDecimal(glRes.Rows[3]["credit"]), "GL total credit");
        Assert.Equal("Closing Balance", glRes.Rows[4]["voucher_type"] as string, "GL closing row");
        Assert.Equal(700m, Convert.ToDecimal(glRes.Rows[4]["debit"]), "GL closing debit");
        Assert.Equal(700m, Convert.ToDecimal(glRes.Rows[4]["running_balance"]), "GL closing running");

        var glOpen = await gl.RunAsync(dewi, new Dictionary<string, string?> { ["account"] = "1100", ["to"] = "2026-10-31" }, Docs, default);
        Assert.Equal(4, glOpen.Rows.Count, "GL opening drill-down count");
        Assert.Equal(jeOpen.Name, glOpen.Rows[1]["voucher_no"] as string, "GL opening drill-down voucher");
        Assert.Equal(500m, Convert.ToDecimal(glOpen.Rows[3]["debit"]), "GL opening drill-down closing debit");
    }

    [Test]
    public async Task Profit_and_loss_drill_down_ke_general_ledger_konsisten()
    {
        await using var provider = BuildErpProvider();
        var (docs, _, _) = await MatrixSetupAsync(provider);
        var sys = Framework.Security.UserContext.System("acme");
        var ledger = provider.GetRequiredService<ILedgerReader>();
        var store = provider.GetRequiredService<IDocumentStore>();

        await docs.InsertAsync(sys, "Account", P(("account_code", "1100"), ("account_name", "Cash"), ("root_type", "Asset"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Debit"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "4100"), ("account_name", "Sales Income"), ("root_type", "Income"),
            ("report_type", "Profit and Loss"), ("normal_balance", "Credit"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "6400"), ("account_name", "Travel Expense"), ("root_type", "Expense"),
            ("report_type", "Profit and Loss"), ("normal_balance", "Debit"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "CostCenter", P(("cost_center_code", "CC-OPS"), ("cost_center_name", "Operations"), ("company", "ACME"), ("is_group", false)));
        await docs.InsertAsync(sys, "FiscalYear", P(("fiscal_year_name", "2026"), ("start_date", "2026-01-01"), ("end_date", "2026-12-31"), ("status", "Open")));
        await docs.InsertAsync(sys, "AccountingPeriod", P(("period_name", "2026-11"), ("fiscal_year", "2026"), ("start_date", "2026-11-01"), ("end_date", "2026-11-30"), ("status", "Open")));

        var jeInc = await docs.InsertAsync(sys, "JournalEntry", P(("company", "ACME"), ("posting_date", "2026-11-03"), ("remarks", "Service revenue"),
            ("accounts", new List<Dictionary<string, object?>>
            {
                new() { ["account"] = "1100", ["debit"] = 1_000m, ["credit"] = 0m },
                new() { ["account"] = "4100", ["debit"] = 0m, ["credit"] = 1_000m, ["cost_center"] = "CC-OPS" },
            })));
        await docs.RunActionAsync(sys, "JournalEntry", jeInc.Name, DocActions.Submit, jeInc.Version, null);

        var jeExp = await docs.InsertAsync(sys, "JournalEntry", P(("company", "ACME"), ("posting_date", "2026-11-08"), ("remarks", "Travel claim"),
            ("accounts", new List<Dictionary<string, object?>>
            {
                new() { ["account"] = "6400", ["debit"] = 370m, ["credit"] = 0m, ["cost_center"] = "CC-OPS" },
                new() { ["account"] = "1100", ["debit"] = 0m, ["credit"] = 370m },
            })));
        await docs.RunActionAsync(sys, "JournalEntry", jeExp.Name, DocActions.Submit, jeExp.Version, null);

        var pnl = new Apps.Erp.Reports.ProfitAndLossReport(ledger, store, TimeProvider.System);
        var pnlRes = await pnl.RunAsync(sys, new Dictionary<string, string?> { ["from"] = "2026-11-01", ["to"] = "2026-11-30" }, docs, default);

        var expRow = pnlRes.Rows.First(r => (r["label"] as string)?.Contains("6400") == true);
        Assert.Equal(370m, Convert.ToDecimal(expRow["amount"]), "P&L 6400 amount");
        Assert.Equal("/reports/erp-general-ledger?account=6400&from=2026-11-01&to=2026-11-30&exclude_closing=true", expRow["__link:label"] as string, "P&L 6400 label link");
        Assert.Equal("/reports/erp-general-ledger?account=6400&from=2026-11-01&to=2026-11-30&exclude_closing=true", expRow["__link:amount"] as string, "P&L 6400 amount link");

        var totalExpRow = pnlRes.Rows.First(r => Equals(r["label"], "Total expense"));
        Assert.Equal("/reports/erp-general-ledger?root_type=Expense&from=2026-11-01&to=2026-11-30&exclude_closing=true", totalExpRow["__link:amount"] as string, "P&L Total expense link");

        var netRow = pnlRes.Rows.First(r => Equals(r["label"], "Net profit (loss)"));
        Assert.Equal(630m, Convert.ToDecimal(netRow["amount"]), "P&L Net profit");
        Assert.True(!netRow.ContainsKey("__link:amount") && !netRow.ContainsKey("__link:label"), "Net profit row is not clickable");

        var pnlCc = await pnl.RunAsync(sys, new Dictionary<string, string?> { ["from"] = "2026-11-01", ["to"] = "2026-11-30", ["group_by"] = "Cost center" }, docs, default);
        var ccRow = pnlCc.Rows.First(r => Equals(r["label"], "CC-OPS"));
        Assert.Equal("/reports/erp-general-ledger?cost_center=CC-OPS&root_type=Expense&from=2026-11-01&to=2026-11-30&exclude_closing=true", ccRow["__link:expense"] as string, "P&L CC expense link");

        var gl = new Apps.Erp.Reports.GeneralLedgerReport(ledger, store, TimeProvider.System);
        var glExp = await gl.RunAsync(sys, new Dictionary<string, string?>
        {
            ["account"] = "6400", ["cost_center"] = "CC-OPS", ["from"] = "2026-11-01", ["to"] = "2026-11-30", ["exclude_closing"] = "true"
        }, docs, default);
        Assert.Equal(2, glExp.Rows.Count, "P&L GL drill-down has 1 entry + 1 Total row");
        Assert.Equal(jeExp.Name, glExp.Rows[0]["voucher_no"] as string, "P&L GL entry voucher");
        Assert.Equal("CC-OPS", glExp.Rows[0]["cost_center"] as string, "P&L GL entry cost_center");
        Assert.Equal(370m, Convert.ToDecimal(glExp.Rows[0]["net_amount"]), "P&L GL entry net_amount");
        Assert.Equal("Total", glExp.Rows[1]["voucher_type"] as string, "P&L GL Total row");
        Assert.Equal(370m, Convert.ToDecimal(glExp.Rows[1]["net_amount"]), "P&L GL Total net_amount matches P&L");

        var glInc = await gl.RunAsync(sys, new Dictionary<string, string?>
        {
            ["root_type"] = "Income", ["from"] = "2026-11-01", ["to"] = "2026-11-30", ["exclude_closing"] = "true"
        }, docs, default);
        Assert.Equal(2, glInc.Rows.Count, "P&L Income root_type drill-down");
        Assert.Equal(1_000m, Convert.ToDecimal(glInc.Rows[1]["net_amount"]), "P&L Income Total net_amount = Cr - Dr");
    }

    [Test]
    public async Task Balance_sheet_drill_down_konsisten()
    {
        await using var provider = BuildErpProvider();
        var (docs, _, _) = await MatrixSetupAsync(provider);
        var sys = Framework.Security.UserContext.System("acme");
        var ledger = provider.GetRequiredService<ILedgerReader>();
        var store = provider.GetRequiredService<IDocumentStore>();

        await docs.InsertAsync(sys, "Account", P(("account_code", "1100"), ("account_name", "Cash"), ("root_type", "Asset"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Debit"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "2110"), ("account_name", "Accounts Payable"), ("root_type", "Liability"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Credit"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "4100"), ("account_name", "Sales Income"), ("root_type", "Income"),
            ("report_type", "Profit and Loss"), ("normal_balance", "Credit"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "6400"), ("account_name", "Travel Expense"), ("root_type", "Expense"),
            ("report_type", "Profit and Loss"), ("normal_balance", "Debit"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "CostCenter", P(("cost_center_code", "CC-OPS"), ("cost_center_name", "Operations"), ("company", "ACME"), ("is_group", false)));
        await docs.InsertAsync(sys, "FiscalYear", P(("fiscal_year_name", "2026"), ("start_date", "2026-01-01"), ("end_date", "2026-12-31"), ("status", "Open")));
        await docs.InsertAsync(sys, "AccountingPeriod", P(("period_name", "2026-10"), ("fiscal_year", "2026"), ("start_date", "2026-10-01"), ("end_date", "2026-10-31"), ("status", "Open")));
        await docs.InsertAsync(sys, "AccountingPeriod", P(("period_name", "2026-11"), ("fiscal_year", "2026"), ("start_date", "2026-11-01"), ("end_date", "2026-11-30"), ("status", "Open")));

        var je1 = await docs.InsertAsync(sys, "JournalEntry", P(("company", "ACME"), ("posting_date", "2026-10-15"), ("remarks", "Oct revenue"),
            ("accounts", new List<Dictionary<string, object?>>
            {
                new() { ["account"] = "1100", ["debit"] = 500m, ["credit"] = 0m },
                new() { ["account"] = "4100", ["debit"] = 0m, ["credit"] = 500m, ["cost_center"] = "CC-OPS" },
            })));
        await docs.RunActionAsync(sys, "JournalEntry", je1.Name, DocActions.Submit, je1.Version, null);

        var je2 = await docs.InsertAsync(sys, "JournalEntry", P(("company", "ACME"), ("posting_date", "2026-11-10"), ("remarks", "Nov travel"),
            ("accounts", new List<Dictionary<string, object?>>
            {
                new() { ["account"] = "6400", ["debit"] = 200m, ["credit"] = 0m, ["cost_center"] = "CC-OPS" },
                new() { ["account"] = "2110", ["debit"] = 0m, ["credit"] = 200m },
            })));
        await docs.RunActionAsync(sys, "JournalEntry", je2.Name, DocActions.Submit, je2.Version, null);

        var bs = new Apps.Erp.Reports.BalanceSheetReport(ledger, store, TimeProvider.System);
        var bsRes = await bs.RunAsync(sys, new Dictionary<string, string?> { ["as_of"] = "2026-11-30" }, docs, default);

        var cashRow = bsRes.Rows.First(r => (r["label"] as string)?.Contains("1100") == true);
        Assert.Equal(500m, Convert.ToDecimal(cashRow["amount"]), "BS Cash amount");
        Assert.Equal("/reports/erp-general-ledger?account=1100&to=2026-11-30", cashRow["__link:label"] as string, "BS Cash label link");
        Assert.Equal("/reports/erp-general-ledger?account=1100&to=2026-11-30", cashRow["__link:amount"] as string, "BS Cash amount link");

        var apRow = bsRes.Rows.First(r => (r["label"] as string)?.Contains("2110") == true);
        Assert.Equal(200m, Convert.ToDecimal(apRow["amount"]), "BS AP amount");
        Assert.Equal("/reports/erp-general-ledger?account=2110&to=2026-11-30", apRow["__link:amount"] as string, "BS AP amount link");

        var cyeRow = bsRes.Rows.First(r => (r["label"] as string)?.Contains("Current year earnings") == true);
        Assert.Equal(300m, Convert.ToDecimal(cyeRow["amount"]), "BS Current year earnings");
        Assert.Equal("/reports/erp-profit-and-loss?from=2026-01-01&to=2026-11-30", cyeRow["__link:amount"] as string, "BS CYE links to P&L");

        var totalAssetRow = bsRes.Rows.First(r => Equals(r["label"], "Total asset"));
        Assert.Equal("/reports/erp-general-ledger?root_type=Asset&to=2026-11-30", totalAssetRow["__link:amount"] as string, "BS Total asset link");

        var totalLeRow = bsRes.Rows.First(r => Equals(r["label"], "Total liabilities and equity"));
        Assert.True(!totalLeRow.ContainsKey("__link:amount") && !totalLeRow.ContainsKey("__link:label"), "Total L&E is not clickable");

        var gl = new Apps.Erp.Reports.GeneralLedgerReport(ledger, store, TimeProvider.System);
        var glCash = await gl.RunAsync(sys, new Dictionary<string, string?> { ["account"] = "1100", ["to"] = "2026-11-30" }, docs, default);
        Assert.Equal(4, glCash.Rows.Count, "BS Cash GL drill-down has Opening + 1 entry + Total + Closing");
        Assert.Equal(500m, Convert.ToDecimal(glCash.Rows[3]["debit"]), "BS Cash GL Closing debit matches BS");
    }

    [Test]
    public async Task Cash_flow_indirect_method_reconciles_and_drills_down()
    {
        await using var provider = BuildErpProvider();
        var (docs, _, _) = await MatrixSetupAsync(provider);
        var sys = Framework.Security.UserContext.System("acme");
        var ledger = provider.GetRequiredService<ILedgerReader>();
        var store = provider.GetRequiredService<IDocumentStore>();

        await docs.InsertAsync(sys, "Account", P(("account_code", "1100"), ("account_name", "Cash"), ("root_type", "Asset"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Debit"), ("account_type", "Cash"), ("is_group", false), ("is_active", true)));
        // Not a control account: a manual journal may not post to those (JournalEntryHook), and this test posts journals only.
        await docs.InsertAsync(sys, "Account", P(("account_code", "1200"), ("account_name", "Other Receivables"), ("root_type", "Asset"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Debit"), ("cash_flow_section", "Operating - Working Capital"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "1500"), ("account_name", "Equipment"), ("root_type", "Asset"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Debit"), ("account_type", "Fixed Asset"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "1590"), ("account_name", "Accumulated Depreciation"), ("root_type", "Asset"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Credit"), ("account_type", "Accumulated Depreciation"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "2200"), ("account_name", "Bank Loan"), ("root_type", "Liability"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Credit"), ("cash_flow_section", "Financing"), ("cash_flow_group", "Proceeds from Bank Loans"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "4100"), ("account_name", "Sales Income"), ("root_type", "Income"),
            ("report_type", "Profit and Loss"), ("normal_balance", "Credit"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "6500"), ("account_name", "Depreciation Expense"), ("root_type", "Expense"),
            ("report_type", "Profit and Loss"), ("normal_balance", "Debit"), ("account_type", "Depreciation Expense"), ("is_group", false), ("is_active", true)));

        await docs.InsertAsync(sys, "CostCenter", P(("cost_center_code", "CC-OPS"), ("cost_center_name", "Operations"), ("company", "ACME"), ("is_group", false)));
        await docs.InsertAsync(sys, "FiscalYear", P(("fiscal_year_name", "2026"), ("start_date", "2026-01-01"), ("end_date", "2026-12-31"), ("status", "Open")));
        await docs.InsertAsync(sys, "AccountingPeriod", P(("period_name", "2026-10"), ("fiscal_year", "2026"), ("start_date", "2026-10-01"), ("end_date", "2026-10-31"), ("status", "Open")));
        await docs.InsertAsync(sys, "AccountingPeriod", P(("period_name", "2026-11"), ("fiscal_year", "2026"), ("start_date", "2026-11-01"), ("end_date", "2026-11-30"), ("status", "Open")));

        // Opening cash di Oktober: Dr Cash 1000, Cr Bank Loan 1000
        var jeOpen = await docs.InsertAsync(sys, "JournalEntry", P(("company", "ACME"), ("posting_date", "2026-10-20"), ("remarks", "Initial loan"),
            ("accounts", new List<Dictionary<string, object?>>
            {
                new() { ["account"] = "1100", ["debit"] = 1_000m, ["credit"] = 0m },
                new() { ["account"] = "2200", ["debit"] = 0m, ["credit"] = 1_000m },
            })));
        await docs.RunActionAsync(sys, "JournalEntry", jeOpen.Name, DocActions.Submit, jeOpen.Version, null);

        // November: Penjualan 600 (400 kas + 200 piutang), Penyusutan 100, Beli aset 300 (kas), Tambahan pinjaman 200 (kas)
        var jeNov = await docs.InsertAsync(sys, "JournalEntry", P(("company", "ACME"), ("posting_date", "2026-11-15"), ("remarks", "Nov activities"),
            ("accounts", new List<Dictionary<string, object?>>
            {
                new() { ["account"] = "1100", ["debit"] = 400m, ["credit"] = 0m },
                new() { ["account"] = "1200", ["debit"] = 200m, ["credit"] = 0m },
                new() { ["account"] = "4100", ["debit"] = 0m, ["credit"] = 600m, ["cost_center"] = "CC-OPS" },
                new() { ["account"] = "6500", ["debit"] = 100m, ["credit"] = 0m, ["cost_center"] = "CC-OPS" },
                new() { ["account"] = "1590", ["debit"] = 0m, ["credit"] = 100m },
                new() { ["account"] = "1500", ["debit"] = 300m, ["credit"] = 0m },
                new() { ["account"] = "1100", ["debit"] = 0m, ["credit"] = 300m },
                new() { ["account"] = "1100", ["debit"] = 200m, ["credit"] = 0m },
                new() { ["account"] = "2200", ["debit"] = 0m, ["credit"] = 200m },
            })));
        await docs.RunActionAsync(sys, "JournalEntry", jeNov.Name, DocActions.Submit, jeNov.Version, null);

        var cf = new Apps.Erp.Reports.CashFlowReport(ledger, store, TimeProvider.System);
        var res = await cf.RunAsync(sys, new Dictionary<string, string?> { ["from"] = "2026-11-01", ["to"] = "2026-11-30" }, docs, default);

        // Operating = Net Profit (600 - 100 = 500) + Depr (100) - AR increase (200) = 400
        Assert.Equal(400m, Convert.ToDecimal(res.Rows.First(r => Equals(r["label"], "Net cash from operating activities"))["amount"]), "Operating cash flow");
        // Investing = -300
        Assert.Equal(-300m, Convert.ToDecimal(res.Rows.First(r => Equals(r["label"], "Net cash from investing activities"))["amount"]), "Investing cash flow");
        // Financing = +200
        Assert.Equal(200m, Convert.ToDecimal(res.Rows.First(r => Equals(r["label"], "Net cash from financing activities"))["amount"]), "Financing cash flow");
        // Net Change = 400 - 300 + 200 = 300; Opening = 1000; Ending = 1300; Variance = 0
        Assert.Equal(300m, Convert.ToDecimal(res.Rows.First(r => Equals(r["label"], "Net increase (decrease) in cash and equivalents"))["amount"]), "Net cash change");
        Assert.Equal(1_000m, Convert.ToDecimal(res.Rows.First(r => (r["label"] as string)?.StartsWith("Cash and equivalents at beginning") == true)["amount"]), "Opening cash");
        Assert.Equal(1_300m, Convert.ToDecimal(res.Rows.First(r => (r["label"] as string)?.StartsWith("Cash and equivalents at end") == true)["amount"]), "Ending cash");
        Assert.Equal(0m, Convert.ToDecimal(res.Rows.First(r => (r["label"] as string)?.StartsWith("Check:") == true)["amount"]), "Cash flow reconciliation variance");

        var netProfitRow = res.Rows.First(r => (r["label"] as string)?.Contains("Net profit (loss)") == true);
        Assert.Equal("/reports/erp-profit-and-loss?from=2026-11-01&to=2026-11-30", netProfitRow["__link:amount"] as string, "Net profit drills down to P&L");
    }

    [Test]
    public async Task Statement_of_changes_in_equity_reconciles_with_balance_sheet()
    {
        await using var provider = BuildErpProvider();
        var (docs, _, _) = await MatrixSetupAsync(provider);
        var sys = Framework.Security.UserContext.System("acme");
        var ledger = provider.GetRequiredService<ILedgerReader>();
        var store = provider.GetRequiredService<IDocumentStore>();

        await docs.InsertAsync(sys, "Account", P(("account_code", "1100"), ("account_name", "Cash"), ("root_type", "Asset"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Debit"), ("account_type", "Cash"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "3100"), ("account_name", "Share Capital"), ("root_type", "Equity"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Credit"), ("account_type", "Capital"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "3200"), ("account_name", "Retained Earnings"), ("root_type", "Equity"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Credit"), ("account_type", "Retained Earnings"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "3400"), ("account_name", "Revaluation Reserve"), ("root_type", "Equity"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Credit"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "4100"), ("account_name", "Sales Income"), ("root_type", "Income"),
            ("report_type", "Profit and Loss"), ("normal_balance", "Credit"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "6100"), ("account_name", "Operating Expense"), ("root_type", "Expense"),
            ("report_type", "Profit and Loss"), ("normal_balance", "Debit"), ("is_group", false), ("is_active", true)));

        await docs.InsertAsync(sys, "CostCenter", P(("cost_center_code", "CC-OPS"), ("cost_center_name", "Operations"), ("company", "ACME"), ("is_group", false)));
        await docs.InsertAsync(sys, "FiscalYear", P(("fiscal_year_name", "2026"), ("start_date", "2026-01-01"), ("end_date", "2026-12-31"), ("status", "Open")));
        await docs.InsertAsync(sys, "AccountingPeriod", P(("period_name", "2026-10"), ("fiscal_year", "2026"), ("start_date", "2026-10-01"), ("end_date", "2026-10-31"), ("status", "Open")));
        await docs.InsertAsync(sys, "AccountingPeriod", P(("period_name", "2026-11"), ("fiscal_year", "2026"), ("start_date", "2026-11-01"), ("end_date", "2026-11-30"), ("status", "Open")));

        // Oktober (sebelum periode laporan): Setoran modal awal 1000 + laba belum ditutup 200
        var jeOct = await docs.InsertAsync(sys, "JournalEntry", P(("company", "ACME"), ("posting_date", "2026-10-15"), ("remarks", "Opening capital & Oct profit"),
            ("accounts", new List<Dictionary<string, object?>>
            {
                new() { ["account"] = "1100", ["debit"] = 1_200m, ["credit"] = 0m },
                new() { ["account"] = "3100", ["debit"] = 0m, ["credit"] = 1_000m },
                new() { ["account"] = "4100", ["debit"] = 0m, ["credit"] = 200m, ["cost_center"] = "CC-OPS" },
            })));
        await docs.RunActionAsync(sys, "JournalEntry", jeOct.Name, DocActions.Submit, jeOct.Version, null);

        // November (periode laporan): Tambahan modal 500, Laba Nov 300 (500 - 200), Dividen -100, Cadangan revaluasi +150
        var jeNov = await docs.InsertAsync(sys, "JournalEntry", P(("company", "ACME"), ("posting_date", "2026-11-20"), ("remarks", "Nov equity movements"),
            ("accounts", new List<Dictionary<string, object?>>
            {
                new() { ["account"] = "1100", ["debit"] = 500m, ["credit"] = 0m },
                new() { ["account"] = "3100", ["debit"] = 0m, ["credit"] = 500m },
                new() { ["account"] = "1100", ["debit"] = 500m, ["credit"] = 0m },
                new() { ["account"] = "4100", ["debit"] = 0m, ["credit"] = 500m, ["cost_center"] = "CC-OPS" },
                new() { ["account"] = "6100", ["debit"] = 200m, ["credit"] = 0m, ["cost_center"] = "CC-OPS" },
                new() { ["account"] = "1100", ["debit"] = 0m, ["credit"] = 200m },
                new() { ["account"] = "3200", ["debit"] = 100m, ["credit"] = 0m },
                new() { ["account"] = "1100", ["debit"] = 0m, ["credit"] = 100m },
                new() { ["account"] = "1100", ["debit"] = 150m, ["credit"] = 0m },
                new() { ["account"] = "3400", ["debit"] = 0m, ["credit"] = 150m },
            })));
        await docs.RunActionAsync(sys, "JournalEntry", jeNov.Name, DocActions.Submit, jeNov.Version, null);

        var eq = new Apps.Erp.Reports.ChangesInEquityReport(ledger, store, TimeProvider.System);
        var res = await eq.RunAsync(sys, new Dictionary<string, string?> { ["from"] = "2026-11-01", ["to"] = "2026-11-30" }, docs, default);

        var openRow = res.Rows.First(r => (r["label"] as string)?.StartsWith("Opening balance") == true);
        Assert.Equal(1_000m, Convert.ToDecimal(openRow["share_capital"]), "Opening Share Capital");
        Assert.Equal(200m, Convert.ToDecimal(openRow["retained_earnings"]), "Opening Retained Earnings includes prior unclosed profit");
        Assert.Equal(1_200m, Convert.ToDecimal(openRow["total_equity"]), "Opening Total Equity");

        var profitRow = res.Rows.First(r => (r["label"] as string)?.Contains("Profit (loss) for the period") == true);
        Assert.Equal(300m, Convert.ToDecimal(profitRow["retained_earnings"]), "Period Net Profit");
        Assert.Equal("/reports/erp-profit-and-loss?from=2026-11-01&to=2026-11-30", profitRow["__link:total_equity"] as string, "Profit drills down to P&L");

        var closeRow = res.Rows.First(r => (r["label"] as string)?.StartsWith("Closing balance") == true);
        Assert.Equal(1_500m, Convert.ToDecimal(closeRow["share_capital"]), "Closing Share Capital");
        Assert.Equal(400m, Convert.ToDecimal(closeRow["retained_earnings"]), "Closing Retained Earnings (200 + 300 - 100)");
        Assert.Equal(150m, Convert.ToDecimal(closeRow["other_equity"]), "Closing Other Equity");
        Assert.Equal(2_050m, Convert.ToDecimal(closeRow["total_equity"]), "Closing Total Equity");
        Assert.Equal("/reports/erp-balance-sheet?as_of=2026-11-30", closeRow["__link:total_equity"] as string, "Closing Equity links to Balance Sheet");

        var checkRow = res.Rows.First(r => (r["label"] as string)?.StartsWith("Check:") == true);
        Assert.Equal(0m, Convert.ToDecimal(checkRow["total_equity"]), "Reconciled to Balance Sheet Total Equity");
    }

    [Test]
    public async Task Deferred_revenue_and_expense_schedule_posts_and_reverses()
    {
        await using var provider = BuildErpProvider();
        var (docs, _, _) = await MatrixSetupAsync(provider);
        var sys = Framework.Security.UserContext.System("acme");
        var ledger = provider.GetRequiredService<ILedgerReader>();

        await docs.InsertAsync(sys, "Account", P(("account_code", "1140"), ("account_name", "Prepaid Insurance"), ("root_type", "Asset"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Debit"), ("account_type", "Prepaid Expense"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "2150"), ("account_name", "Unearned SaaS Revenue"), ("root_type", "Liability"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Credit"), ("account_type", "Unearned Revenue"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "4110"), ("account_name", "Subscription Income"), ("root_type", "Income"),
            ("report_type", "Profit and Loss"), ("normal_balance", "Credit"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "6210"), ("account_name", "Insurance Expense"), ("root_type", "Expense"),
            ("report_type", "Profit and Loss"), ("normal_balance", "Debit"), ("is_group", false), ("is_active", true)));

        await docs.InsertAsync(sys, "CostCenter", P(("cost_center_code", "CC-OPS"), ("cost_center_name", "Operations"), ("company", "ACME"), ("is_group", false)));
        await docs.InsertAsync(sys, "FiscalYear", P(("fiscal_year_name", "2026"), ("start_date", "2026-01-01"), ("end_date", "2026-12-31"), ("status", "Open")));
        await docs.InsertAsync(sys, "AccountingPeriod", P(("period_name", "2026-10"), ("fiscal_year", "2026"), ("start_date", "2026-10-01"), ("end_date", "2026-10-31"), ("status", "Open")));
        await docs.InsertAsync(sys, "AccountingPeriod", P(("period_name", "2026-11"), ("fiscal_year", "2026"), ("start_date", "2026-11-01"), ("end_date", "2026-11-30"), ("status", "Open")));
        await docs.InsertAsync(sys, "AccountingPeriod", P(("period_name", "2026-12"), ("fiscal_year", "2026"), ("start_date", "2026-12-01"), ("end_date", "2026-12-31"), ("status", "Open")));

        // 1. Deferred Revenue: 3 bulan straight-line (1000 / 3 = 333.33 + 333.33 + 333.34 = 1000.00)
        var defRev = await docs.InsertAsync(sys, "DeferredSchedule", P(
            ("company", "ACME"), ("schedule_type", "Deferred Revenue"), ("title", "Q4 SaaS Plan"),
            ("deferred_account", "2150"), ("recognition_account", "4110"), ("cost_center", "CC-OPS"),
            ("total_amount", 1_000m), ("start_date", "2026-10-01"), ("end_date", "2026-12-31"),
            ("recognition_method", "Monthly Straight Line")));
        var revLines = (List<Dictionary<string, object?>>)defRev.Data["schedule"]!;
        Assert.Equal(3, revLines.Count, "Deferred revenue generates 3 monthly lines");
        Assert.Equal(1_000m, revLines.Sum(r => Convert.ToDecimal(r["amount"])), "Straight-line schedule sums exactly to total");
        defRev = await docs.RunActionAsync(sys, "DeferredSchedule", defRev.Name, DocActions.Submit, defRev.Version, null);

        // 2. Deferred Expense: 2 bulan daily pro-rata (Okt 31 hari + Nov 30 hari = 61 hari)
        var defExp = await docs.InsertAsync(sys, "DeferredSchedule", P(
            ("company", "ACME"), ("schedule_type", "Deferred Expense"), ("title", "Office Insurance"),
            ("deferred_account", "1140"), ("recognition_account", "6210"), ("cost_center", "CC-OPS"),
            ("total_amount", 610m), ("start_date", "2026-10-01"), ("end_date", "2026-11-30"),
            ("recognition_method", "Daily Pro-Rata")));
        var expLines = (List<Dictionary<string, object?>>)defExp.Data["schedule"]!;
        Assert.Equal(2, expLines.Count, "Deferred expense generates 2 monthly lines");
        Assert.Equal(310m, Convert.ToDecimal(expLines[0]["amount"]), "Oct daily pro-rata = 31/61 * 610 = 310");
        Assert.Equal(300m, Convert.ToDecimal(expLines[1]["amount"]), "Nov daily pro-rata = 30/61 * 610 = 300");
        defExp = await docs.RunActionAsync(sys, "DeferredSchedule", defExp.Name, DocActions.Submit, defExp.Version, null);

        // 3. Jalankan DeferredRecognitionRun untuk Oktober (harus menarik 1 baris revenue + 1 baris expense)
        var runOct = await docs.InsertAsync(sys, "DeferredRecognitionRun", P(
            ("company", "ACME"), ("accounting_period", "2026-10"), ("schedule_type", "All")));
        runOct = await docs.RunActionAsync(sys, "DeferredRecognitionRun", runOct.Name, DocActions.Submit, runOct.Version, null);

        var octEntries = await ledger.GetVoucherAsync("acme", "DeferredRecognitionRun", runOct.Name);
        Assert.Equal(4, octEntries.Count, "Oct run posts 2 Dr + 2 Cr GL lines");
        Assert.Equal(333.33m, octEntries.Single(e => e.Account == "2150").Debit, "Dr Unearned Revenue");
        Assert.Equal(333.33m, octEntries.Single(e => e.Account == "4110").Credit, "Cr Subscription Income");
        Assert.Equal(310m, octEntries.Single(e => e.Account == "6210").Debit, "Dr Insurance Expense");
        Assert.Equal(310m, octEntries.Single(e => e.Account == "1140").Credit, "Cr Prepaid Insurance");

        // 4. Reload DeferredSchedule: recognized_amount ter-update & tidak bisa di-cancel sebelum run dibatalkan
        var loadedRev = await docs.GetAsync(sys, "DeferredSchedule", defRev.Name);
        Assert.Equal(333.33m, Convert.ToDecimal(loadedRev!.Data["recognized_amount"]), "OnLoad computes recognized_amount");
        Assert.Equal(666.67m, Convert.ToDecimal(loadedRev.Data["remaining_amount"]), "OnLoad computes remaining_amount");
        await Assert.Throws<LinkedDocumentException>(
            () => docs.RunActionAsync(sys, "DeferredSchedule", defRev.Name, DocActions.Cancel, loadedRev.Version, null),
            "Cannot cancel schedule with posted recognition run");

        // 5. Cancel run membalik jurnal GL & membuka kembali jadwal
        await docs.RunActionAsync(sys, "DeferredRecognitionRun", runOct.Name, DocActions.Cancel, runOct.Version, null);
        var revAfterCancel = await docs.GetAsync(sys, "DeferredSchedule", defRev.Name);
        Assert.Equal(0m, Convert.ToDecimal(revAfterCancel!.Data["recognized_amount"]), "Recognized resets to 0 after run cancel");
    }

    [Test]
    public async Task Cash_flow_multi_account_drill_down_and_opening_balance_separation()
    {
        await using var provider = BuildErpProvider();
        var (docs, _, _) = await MatrixSetupAsync(provider);
        var sys = Framework.Security.UserContext.System("acme");
        var ledger = provider.GetRequiredService<ILedgerReader>();
        var store = provider.GetRequiredService<IDocumentStore>();

        await docs.InsertAsync(sys, "Account", P(("account_code", "1100"), ("account_name", "Cash"), ("root_type", "Asset"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Debit"), ("account_type", "Cash"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "1110"), ("account_name", "Bank BCA"), ("root_type", "Asset"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Debit"), ("account_type", "Bank"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "1200"), ("account_name", "AR Domestic"), ("root_type", "Asset"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Debit"), ("cash_flow_section", "Operating - Working Capital"), ("cash_flow_group", "Change in Accounts Receivable"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "1210"), ("account_name", "AR Export"), ("root_type", "Asset"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Debit"), ("cash_flow_section", "Operating - Working Capital"), ("cash_flow_group", "Change in Accounts Receivable"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "3100"), ("account_name", "Share Capital"), ("root_type", "Equity"),
            ("report_type", "Balance Sheet"), ("normal_balance", "Credit"), ("account_type", "Capital"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "Account", P(("account_code", "4100"), ("account_name", "Sales Income"), ("root_type", "Income"),
            ("report_type", "Profit and Loss"), ("normal_balance", "Credit"), ("is_group", false), ("is_active", true)));

        await docs.InsertAsync(sys, "CostCenter", P(("cost_center_code", "CC-OPS"), ("cost_center_name", "Operations"), ("company", "ACME"), ("is_group", false)));
        await docs.InsertAsync(sys, "FiscalYear", P(("fiscal_year_name", "2026"), ("start_date", "2026-01-01"), ("end_date", "2026-12-31"), ("status", "Open")));
        await docs.InsertAsync(sys, "AccountingPeriod", P(("period_name", "2026-01"), ("fiscal_year", "2026"), ("start_date", "2026-01-01"), ("end_date", "2026-01-31"), ("status", "Open")));

        // Opening Balance JE on 2026-01-01: Dr Cash 300, Dr Bank 700, Cr Share Capital 1000
        var jeOpen = await docs.InsertAsync(sys, "JournalEntry", P(("company", "ACME"), ("voucher_type", "Opening Balance"), ("posting_date", "2026-01-01"), ("remarks", "Opening 2026"),
            ("accounts", new List<Dictionary<string, object?>>
            {
                new() { ["account"] = "1100", ["debit"] = 300m, ["credit"] = 0m },
                new() { ["account"] = "1110", ["debit"] = 700m, ["credit"] = 0m },
                new() { ["account"] = "3100", ["debit"] = 0m, ["credit"] = 1_000m },
            })));
        await docs.RunActionAsync(sys, "JournalEntry", jeOpen.Name, DocActions.Submit, jeOpen.Version, null);

        // January movements: credit sales to 2 different AR accounts (1200: 150, 1210: 250) + cash sales 100
        var jeSales = await docs.InsertAsync(sys, "JournalEntry", P(("company", "ACME"), ("voucher_type", "Journal Entry"), ("posting_date", "2026-01-15"), ("remarks", "Jan sales"),
            ("accounts", new List<Dictionary<string, object?>>
            {
                new() { ["account"] = "1100", ["debit"] = 100m, ["credit"] = 0m },
                new() { ["account"] = "1200", ["debit"] = 150m, ["credit"] = 0m },
                new() { ["account"] = "1210", ["debit"] = 250m, ["credit"] = 0m },
                new() { ["account"] = "4100", ["debit"] = 0m, ["credit"] = 500m, ["cost_center"] = "CC-OPS" },
            })));
        await docs.RunActionAsync(sys, "JournalEntry", jeSales.Name, DocActions.Submit, jeSales.Version, null);

        var cf = new Apps.Erp.Reports.CashFlowReport(ledger, store, TimeProvider.System);
        var res = await cf.RunAsync(sys, new Dictionary<string, string?> { ["from"] = "2026-01-01", ["to"] = "2026-01-31" }, docs, default);

        // Opening Balance JE is excluded from Financing (Financing = 0) and included in Opening Cash (1000)
        Assert.Equal(0m, Convert.ToDecimal(res.Rows.First(r => Equals(r["label"], "Net cash from financing activities"))["amount"]), "Opening Balance JE excluded from Financing");
        Assert.Equal(1_000m, Convert.ToDecimal(res.Rows.First(r => (r["label"] as string)?.StartsWith("Cash and equivalents at beginning") == true)["amount"]), "Opening Cash includes Opening Balance JE");
        Assert.Equal(100m, Convert.ToDecimal(res.Rows.First(r => Equals(r["label"], "Net cash from operating activities"))["amount"]), "Operating = 500 profit - 400 AR = 100");
        Assert.Equal(1_100m, Convert.ToDecimal(res.Rows.First(r => (r["label"] as string)?.StartsWith("Cash and equivalents at end") == true)["amount"]), "Ending Cash = 1100");
        Assert.Equal(0m, Convert.ToDecimal(res.Rows.First(r => (r["label"] as string)?.StartsWith("Check:") == true)["amount"]), "Reconciled with variance = 0");

        // Grouped AR row (2 accounts) now has a multi-account drill-down link
        var arRow = res.Rows.First(r => (r["label"] as string)?.Contains("Change in Accounts Receivable") == true);
        Assert.Equal(-400m, Convert.ToDecimal(arRow["amount"]), "Combined AR cash impact");
        var arLink = arRow["__link:amount"] as string;
        Assert.Equal("/reports/erp-general-ledger?accounts=1200%2C1210&from=2026-01-01&to=2026-01-31&exclude_closing=true&exclude_opening=true", arLink, "Multi-account AR drill-down link");

        // Opening & Ending Cash rows link to the multi-account Cash & Bank GL
        var closeCashRow = res.Rows.First(r => (r["label"] as string)?.StartsWith("Cash and equivalents at end") == true);
        Assert.Equal("/reports/erp-general-ledger?accounts=1100%2C1110&to=2026-01-31", closeCashRow["__link:amount"] as string, "Ending Cash drills down to Cash & Bank GL");

        // Verify GeneralLedgerReport accepts accounts=1200,1210 and exclude_opening=true filters
        var gl = new Apps.Erp.Reports.GeneralLedgerReport(ledger, store, TimeProvider.System);
        var glAr = await gl.RunAsync(sys, new Dictionary<string, string?>
        {
            ["accounts"] = "1200,1210",
            ["from"] = "2026-01-01",
            ["to"] = "2026-01-31",
            ["exclude_closing"] = "true",
            ["exclude_opening"] = "true",
        }, docs, default);
        Assert.Equal(3, glAr.Rows.Count, "Multi-account GL returns 2 AR entries + 1 Total row");
        Assert.Equal(400m, Convert.ToDecimal(glAr.Rows[2]["debit"]), "Multi-account GL total debit = 150 + 250");
    }
}
