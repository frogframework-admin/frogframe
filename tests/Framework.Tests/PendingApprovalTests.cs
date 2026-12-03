using Apps.Erp.Home;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Files;
using Framework.Metadata;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Pending approval resolution, workflow progress steps, non-workflow submission clarity, and Home WaitingOn indicator.
/// </summary>
sealed partial class Tests
{
    [Test]
    public async Task Pending_approval_resolves_person_role_and_workflow_steps()
    {
        await using var sp = BuildErpProvider();
        var (docs, _, _) = await MatrixSetupAsync(sp);
        var users = sp.GetRequiredService<IUserAccountRepository>();
        await users.CreateAsync(new UserAccount
        {
            Id = "hr-rina", TenantId = "acme", UserName = "hr-rina", NormalizedUserName = "HR-RINA", Email = "hr-rina@acme.local",
            FullName = "Rina HR", Roles = ["HR-Time-Attendance", "Employee"], IsActive = true,
        });

        var staff = MatrixUser("STAFF-A");
        var leave = await docs.InsertAsync(staff, "LeaveApplication", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A",
            ["leave_type"] = "Annual",
            ["from_date"] = D.Iso(MatrixToday.AddDays(5)),
            ["to_date"] = D.Iso(MatrixToday.AddDays(6)),
            ["reason"] = "Family",
        });

        // In Draft: stepper starts at Draft active, WaitingOn is empty.
        var draftInfo = await docs.GetPendingApprovalAsync(staff, leave);
        Assert.True(draftInfo.HasWorkflow && !draftInfo.IsFinalized, "workflow draft is not finalized");
        Assert.Equal("Draft", draftInfo.CurrentState, "current state is Draft");
        Assert.Equal(0, draftInfo.WaitingOn.Count, "Draft does not wait on approvers yet");
        Assert.True(draftInfo.Steps.First().IsCurrent && draftInfo.Steps.Count >= 3, "stepper shows Draft active + upcoming steps");

        // Submit for approval: resolves leave_approver (MGR-A) and role fallback (HR-Time-Attendance -> Rina HR).
        leave = await docs.RunActionAsync(staff, "LeaveApplication", leave.Name, "Submit for approval", leave.Version, null);
        var pendingInfo = await docs.GetPendingApprovalAsync(staff, leave);
        Assert.Equal("Pending Approval", pendingInfo.CurrentState, "pending state");
        Assert.True(pendingInfo.WaitingOn.Any(w => w.Kind == "person" && w.DisplayName == "MGR-A"), "resolves MGR-A from leave_approver");
        Assert.True(pendingInfo.WaitingOn.Any(w => w.Kind == "role" && w.DisplayName == "HR-Time-Attendance" && w.Detail == "Rina HR"),
            "resolves HR-Time-Attendance role and tenant holder name");
        Assert.True(pendingInfo.Steps[0].IsCompleted && pendingInfo.Steps.Single(s => s.IsCurrent).State == "Pending Approval",
            "Draft completed, Pending Approval active");

        // Home MyRequests surfaces WaitingOn while pending.
        var home = sp.GetRequiredService<ErpHomeService>();
        var myBefore = await home.MyRequestsAsync(staff);
        var reqBefore = myBefore.Single(r => r.Name == leave.Name);
        Assert.True(!string.IsNullOrWhiteSpace(reqBefore.WaitingOn) && reqBefore.WaitingOn.Contains("MGR-A", StringComparison.Ordinal),
            $"MyRequests WaitingOn shows MGR-A, got: {reqBefore.WaitingOn}");

        // Approve: WaitingOn becomes empty and IsFinalized = true.
        var hr = MatrixUser("HR-USER", "HR-Time-Attendance", "Employee");
        leave = await docs.RunActionAsync(hr, "LeaveApplication", leave.Name, "Approve (HR)", leave.Version, "Approved");
        var approvedInfo = await docs.GetPendingApprovalAsync(staff, leave);
        Assert.True(approvedInfo.IsFinalized && approvedInfo.WaitingOn.Count == 0, "approved leave is finalized with no pending approvers");
        Assert.True(approvedInfo.Steps.Single(s => s.IsCurrent).State == "Approved", "Approved step is current");

        var myAfter = await home.MyRequestsAsync(staff);
        var reqAfter = myAfter.Single(r => r.Name == leave.Name);
        Assert.True(reqAfter.WaitingOn is null, "approved request has no WaitingOn");
    }

    [Test]
    public async Task Pending_approval_respects_empty_condition_clauses_and_non_workflow_finalized_docs()
    {
        await using var sp = BuildErpProvider();
        var (docs, _, _) = await MatrixSetupAsync(sp);
        var users = sp.GetRequiredService<IUserAccountRepository>();
        await users.CreateAsync(new UserAccount
        {
            Id = "it-budi", TenantId = "acme", UserName = "it-budi", NormalizedUserName = "IT-BUDI", Email = "it-budi@acme.local",
            FullName = "Budi IT", Roles = ["IT-Admin", "Employee"], IsActive = true,
        });
        var sys = UserContext.System("acme");

        // Non-workflow submittable document (DisciplinaryAction) reports IsFinalized = true without WaitingOn.
        var spDoc = await docs.InsertAsync(sys, "DisciplinaryAction", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A",
            ["warning_level"] = "SP1",
            ["violation_category"] = "Conduct",
            ["issued_date"] = D.Iso(MatrixToday),
            ["valid_until"] = D.Iso(MatrixToday.AddDays(90)),
            ["description"] = "Late attendance",
        });
        spDoc = await docs.RunActionAsync(sys, "DisciplinaryAction", spDoc.Name, DocActions.Submit, spDoc.Version, null);
        var spInfo = await docs.GetPendingApprovalAsync(sys, spDoc);
        Assert.True(!spInfo.HasWorkflow && spInfo.IsFinalized && spInfo.WaitingOn.Count == 0 && spInfo.Steps.Count == 0,
            "submitted non-workflow document is finalized with no pending approvals");

        // ITAccessRequest without manager_approver should skip manager_approver and show IT-Admin (Budi IT);
        // with manager_approver set, it shows that specific manager instead of IT-Admin.
        await docs.InsertAsync(sys, "ITBusinessService", new Dictionary<string, object?>
        {
            ["service_name"] = "CRM",
            ["service_owner"] = "PLT-A",
            ["is_active"] = true,
        });
        var staff = MatrixUser("STAFF-A");
        var mgrReq = await docs.InsertAsync(staff, "ITAccessRequest", new Dictionary<string, object?>
        {
            ["requested_for"] = "STAFF-A",
            ["system"] = "CRM",
            ["access_level"] = "Read",
            ["justification"] = "Need CRM access",
        });
        mgrReq = await docs.RunActionAsync(staff, "ITAccessRequest", mgrReq.Name, "Submit for approval", mgrReq.Version, null);
        var mgrInfo = await docs.GetPendingApprovalAsync(staff, mgrReq);
        Assert.Equal(1, mgrInfo.WaitingOn.Count, "only manager_approver matches when present");
        Assert.Equal("MGR-A", mgrInfo.WaitingOn[0].DisplayName, "resolves MGR-A from manager_approver");

        var sponsor = MatrixUser("SPONSOR");
        var itReq = await docs.InsertAsync(staff, "ITAccessRequest", new Dictionary<string, object?>
        {
            ["requested_for"] = "SPONSOR",
            ["system"] = "CRM",
            ["access_level"] = "Read",
            ["justification"] = "Executive access",
        });
        itReq = await docs.RunActionAsync(staff, "ITAccessRequest", itReq.Name, "Submit for approval", itReq.Version, null);
        var itInfo = await docs.GetPendingApprovalAsync(sponsor, itReq);
        Assert.Equal(1, itInfo.WaitingOn.Count, "only IT-Admin transition matches when manager_approver is empty");
        Assert.Equal("IT-Admin", itInfo.WaitingOn[0].DisplayName, "resolves IT-Admin");
        Assert.Equal("Budi IT", itInfo.WaitingOn[0].Detail, "resolves IT-Admin holder name");
    }

    [Test]
    public async Task Child_table_file_upload_authorizes_via_parent_and_attaches_on_save()
    {
        await using var sp = BuildErpProvider();
        var (docs, _, _) = await MatrixSetupAsync(sp);
        var fileService = sp.GetRequiredService<FileService>();
        var fileStore = sp.GetRequiredService<IFileStore>();
        var sys = UserContext.System("acme");

        await docs.InsertAsync(sys, "Account", new Dictionary<string, object?>
        {
            ["account_code"] = "5100",
            ["account_name"] = "Travel Expense",
            ["root_type"] = "Expense",
            ["report_type"] = "Profit and Loss",
            ["normal_balance"] = "Debit",
            ["is_group"] = false,
            ["is_active"] = true,
        });
        await docs.InsertAsync(sys, "ExpenseClaimType", new Dictionary<string, object?>
        {
            ["type_name"] = "Transport",
            ["default_account"] = "5100",
        });

        // Non-admin Employee (STAFF-A) must be able to upload a receipt on child table ExpenseClaimItem via parent ExpenseClaim.
        var staff = MatrixUser("STAFF-A");
        var pdfBytes = "%PDF-1.4\n%test"u8.ToArray();
        var fileId = await fileService.UploadFieldFileAsync(
            staff, "ExpenseClaimItem", "receipt", "receipt.pdf", new MemoryStream(pdfBytes), parentDocType: "ExpenseClaim");

        // Also works without explicit parentDocType when resolving parent table owners.
        var fileIdImplicit = await fileService.UploadFieldFileAsync(
            staff, "ExpenseClaimItem", "receipt", "receipt2.pdf", new MemoryStream(pdfBytes));

        // Saving the parent ExpenseClaim binds the child-table file to ExpenseClaim + "items.receipt".
        var claim = await docs.InsertAsync(staff, "ExpenseClaim", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A",
            ["purpose"] = "Client visit",
            ["items"] = new List<Dictionary<string, object?>>
            {
                new()
                {
                    ["expense_date"] = D.Iso(MatrixToday),
                    ["expense_type"] = "Transport",
                    ["description"] = "Taxi",
                    ["amount"] = 100000m,
                    ["receipt"] = fileId,
                }
            }
        });

        var record = await fileStore.GetInfoAsync("acme", fileId);
        Assert.Equal("ExpenseClaim", record?.DocType, "attached to parent DocType");
        Assert.Equal(claim.Name, record?.DocName, "attached to parent DocName");
        Assert.Equal("items.receipt", record?.Field, "attached with table.field path");
        Assert.True(DocumentService.HasFieldFile(claim, "items.receipt", fileId), "HasFieldFile matches child row receipt");
        Assert.True(!DocumentService.HasFieldFile(claim, "items.receipt", fileIdImplicit), "unreferenced file does not match");
    }

    [Test]
    public async Task Expense_claim_derives_account_from_type_and_cost_center_from_hierarchy()
    {
        await using var sp = BuildErpProvider();
        var (docs, _, _) = await MatrixSetupAsync(sp);
        var sys = UserContext.System("acme");

        await docs.InsertAsync(sys, "Account", new Dictionary<string, object?>
        {
            ["account_code"] = "5100",
            ["account_name"] = "Travel Expense",
            ["root_type"] = "Expense",
            ["report_type"] = "Profit and Loss",
            ["normal_balance"] = "Debit",
            ["is_group"] = false,
            ["is_active"] = true,
        });
        await docs.InsertAsync(sys, "Account", new Dictionary<string, object?>
        {
            ["account_code"] = "5200",
            ["account_name"] = "Other Expense",
            ["root_type"] = "Expense",
            ["report_type"] = "Profit and Loss",
            ["normal_balance"] = "Debit",
            ["is_group"] = false,
            ["is_active"] = true,
        });
        await docs.InsertAsync(sys, "ExpenseClaimType", new Dictionary<string, object?>
        {
            ["type_name"] = "Transport",
            ["default_account"] = "5100",
            ["requires_receipt"] = false,
        });

        await docs.InsertAsync(sys, "CostCenter", new Dictionary<string, object?>
        {
            ["cost_center_code"] = "CC-EMP",
            ["cost_center_name"] = "Employee CC",
            ["company"] = "ACME",
            ["is_group"] = false,
        });
        await docs.InsertAsync(sys, "CostCenter", new Dictionary<string, object?>
        {
            ["cost_center_code"] = "CC-PRJ",
            ["cost_center_name"] = "Project CC",
            ["company"] = "ACME",
            ["is_group"] = false,
        });
        await docs.InsertAsync(sys, "CostCenter", new Dictionary<string, object?>
        {
            ["cost_center_code"] = "CC-HDR",
            ["cost_center_name"] = "Header CC",
            ["company"] = "ACME",
            ["is_group"] = false,
        });
        await docs.InsertAsync(sys, "CostCenter", new Dictionary<string, object?>
        {
            ["cost_center_code"] = "CC-ROW",
            ["cost_center_name"] = "Row CC",
            ["company"] = "ACME",
            ["is_group"] = false,
        });

        var emp = await docs.GetAsync(sys, "Employee", "STAFF-A");
        emp.Data["cost_center"] = "CC-EMP";
        await docs.UpdateAsync(sys, "Employee", emp.Name, emp.Version, emp.Data);

        await docs.InsertAsync(sys, "Project", new Dictionary<string, object?>
        {
            ["project_code"] = "PRJ-CC",
            ["project_name"] = "Project With CC",
            ["company"] = "ACME",
            ["cost_center"] = "CC-PRJ",
            ["status"] = "In Progress",
        });

        var staff = MatrixUser("STAFF-A");

        // 1. Account is always overwritten from ExpenseClaimType; cost_center falls back to Employee.
        var claim = await docs.InsertAsync(staff, "ExpenseClaim", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A",
            ["purpose"] = "Default employee cost center",
            ["items"] = new List<Dictionary<string, object?>>
            {
                new()
                {
                    ["expense_date"] = D.Iso(MatrixToday),
                    ["expense_type"] = "Transport",
                    ["description"] = "Taxi",
                    ["amount"] = 50000m,
                    ["account"] = "5200", // stale/wrong account must be overwritten
                }
            }
        });
        var rows = (List<Dictionary<string, object?>>)claim.Data["items"]!;
        Assert.Equal("5100", rows[0]["account"] as string, "account always derived from ExpenseClaimType");
        Assert.Equal("CC-EMP", rows[0]["cost_center"] as string, "cost center falls back to Employee");

        // 2. Selecting a Project overrides Employee cost center on draft update.
        claim.Data["project"] = "PRJ-CC";
        claim = await docs.UpdateAsync(staff, "ExpenseClaim", claim.Name, claim.Version, claim.Data);
        rows = (List<Dictionary<string, object?>>)claim.Data["items"]!;
        Assert.Equal("CC-PRJ", rows[0]["cost_center"] as string, "project cost center overrides Employee");

        // 3. Explicit header cost_center overrides Project cost center.
        claim.Data["cost_center"] = "CC-HDR";
        claim = await docs.UpdateAsync(staff, "ExpenseClaim", claim.Name, claim.Version, claim.Data);
        rows = (List<Dictionary<string, object?>>)claim.Data["items"]!;
        Assert.Equal("CC-HDR", rows[0]["cost_center"] as string, "header cost center overrides Project");

        // 4. allocate_cost_center_per_item preserves per-row override and defaults blank rows to hierarchy.
        claim.Data["allocate_cost_center_per_item"] = true;
        rows[0]["cost_center"] = "CC-ROW";
        rows.Add(new Dictionary<string, object?>
        {
            ["expense_date"] = D.Iso(MatrixToday),
            ["expense_type"] = "Transport",
            ["description"] = "Parking",
            ["amount"] = 10000m,
        });
        claim = await docs.UpdateAsync(staff, "ExpenseClaim", claim.Name, claim.Version, claim.Data);
        rows = (List<Dictionary<string, object?>>)claim.Data["items"]!;
        Assert.Equal("CC-ROW", rows[0]["cost_center"] as string, "per-row override preserved when allocate_cost_center_per_item is true");
        Assert.Equal("CC-HDR", rows[1]["cost_center"] as string, "blank row falls back to header cost center");
    }

    [Test]
    public async Task Pending_approval_resolves_position_title_instead_of_position_id()
    {
        await using var sp = BuildErpProvider();
        var (docs, _, _) = await MatrixSetupAsync(sp);
        var store = sp.GetRequiredService<Framework.Persistence.IDocumentStore>();
        var now = DateTimeOffset.UtcNow;

        var uow = new Framework.Persistence.UnitOfWork();
        uow.Upserts.Add((new Document
        {
            TenantId = "acme",
            DocType = "Position",
            Name = "POS-000002",
            Owner = "system",
            ModifiedBy = "system",
            Created = now,
            Modified = now,
            Version = 1,
            SchemaVersion = 1,
            Data = new Dictionary<string, object?> { ["position_title"] = "IT Manager" },
        }, null));

        var mgr = await store.GetAsync("acme", "Employee", "MGR-A");
        Assert.True(mgr is not null, "MGR-A exists");
        mgr!.Data["position"] = "POS-000002";
        uow.Upserts.Add((mgr, mgr.Version));
        await store.CommitAsync(uow, CancellationToken.None);

        var staff = MatrixUser("STAFF-A");
        var leave = await docs.InsertAsync(staff, "LeaveApplication", new Dictionary<string, object?>
        {
            ["employee"] = "STAFF-A",
            ["leave_type"] = "Annual",
            ["from_date"] = D.Iso(MatrixToday.AddDays(7)),
            ["to_date"] = D.Iso(MatrixToday.AddDays(8)),
            ["reason"] = "Position title test",
        });
        leave = await docs.RunActionAsync(staff, "LeaveApplication", leave.Name, "Submit for approval", leave.Version, null);

        var pendingInfo = await docs.GetPendingApprovalAsync(staff, leave);
        var personTarget = pendingInfo.WaitingOn.Single(w => w.Kind == "person");
        Assert.Equal("MGR-A", personTarget.DisplayName, "display name is manager full name");
        Assert.Equal("IT Manager", personTarget.Detail, "detail resolves Position.position_title instead of POS-000002");
    }
}
