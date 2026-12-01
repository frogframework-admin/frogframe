using Framework.Documents;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Apps.Erp.Hooks;

/// <summary>
/// Seeds sample Business Process models (L1-L3 hierarchy), Process Dictionary entries,
/// and modeling conventions for demo/development environments when Demo:SeedData is enabled.
/// </summary>
public static class ProcessDemoSeeder
{
    public static async Task EnsureSampleDataAsync(IServiceProvider sp, string tenant, CancellationToken ct = default)
    {
        var store = sp.GetRequiredService<IDocumentStore>();
        var docs = sp.GetRequiredService<DocumentService>();
        var m = new Masters(store, tenant);

        if (await m.GetAsync("ProcessModel", "P2P-01", ct) is not null) return;

        var admin = UserContext.System(tenant);

        // 1. Process Dictionary entries (idempotent by entry_name + entry_type)
        await EnsureDictionaryAsync(m, docs, admin, ct,
            ("Requester", "Role", "Employee submitting a purchase or leave request.", null, "Employee, Originator"),
            ("Department Manager", "Role", "Line manager who reviews and approves team requests.", null, "Approver, Supervisor"),
            ("Buyer", "Role", "Procurement officer who issues purchase orders to suppliers.", null, "Procurement, Purchasing"),
            ("Warehouse Staff", "Role", "Receives incoming goods and ships customer deliveries.", null, "Storekeeper, Logistics"),
            ("Finance Officer", "Role", "Handles invoicing, three-way matching, and payments.", null, "Accountant, AP/AR"),
            ("Sales Representative", "Role", "Creates customer quotations and sales orders.", null, "Account Executive, Sales"),
            ("HR Specialist", "Role", "Reviews and records approved employee leave.", null, "Human Resources"),
            ("FrogFrame ERP", "IT system", "Core ERP platform for procurement, sales, inventory, and HR.", null, "ERP"),
            ("E-Mail Notification", "IT system", "Automated approval and status notifications.", null, "Email"),
            ("Purchase Request", "Business object", "Internal request to purchase goods or services.", "PurchaseRequest", "PR"),
            ("Purchase Order", "Business object", "Formal order issued to a supplier.", "PurchaseOrder", "PO"),
            ("Goods Receipt", "Business object", "Confirmation that ordered goods arrived.", "GoodsReceipt", "GR"),
            ("Sales Order", "Business object", "Confirmed customer order.", "SalesOrder", "SO"),
            ("Stock Issue / Delivery", "Business object", "Stock movement for goods delivered to a customer.", "StockEntry", "DO, Delivery"),
            ("Sales Invoice", "Business object", "Customer bill for delivered goods or services.", "SalesInvoice", "SI"),
            ("Leave Application", "Business object", "Employee time-off request.", "LeaveApplication", "Leave"),
            ("Budget & Limit Approval", "Control", "Managerial sign-off before funds are committed.", null, "Approval control"),
            ("Three-Way Match", "Control", "Verify PO, Goods Receipt, and Supplier Invoice match before payment.", null, "3-way match")
        );

        // 2. L1 Value Chain
        await EnsurePublishedProcessAsync(m, docs, admin, ct,
            code: "VC-01",
            name: "Enterprise Value Chain",
            level: "L1 Value chain",
            category: "Core",
            parent: null,
            owner: await m.GetAsync("Employee", "EMP-0001", ct) is not null ? "EMP-0001" : null,
            description: "Top-level view of core operational value streams across sales, procurement, and fulfillment.",
            diagram: BuildValueChain());

        // 3. L2 Process Group: Procure to Pay
        await EnsurePublishedProcessAsync(m, docs, admin, ct,
            code: "GRP-P2P",
            name: "Procure to Pay",
            level: "L2 Process group",
            category: "Core",
            parent: "VC-01",
            owner: await m.GetAsync("Employee", "EMP-0001", ct) is not null ? "EMP-0001" : null,
            description: "End-to-end procurement from internal requisition to supplier payment.",
            diagram: BuildP2PGroup());

        // 4. L3 Process: Purchase Request to Purchase Order (with Activity mappings for Process Mining)
        await EnsurePublishedProcessAsync(m, docs, admin, ct,
            code: "P2P-01",
            name: "Purchase Request to Purchase Order",
            level: "L3 Process",
            category: "Core",
            parent: "GRP-P2P",
            owner: await m.GetAsync("Employee", "EMP-0002", ct) is not null ? "EMP-0002" : null,
            description: "How a purchase request is raised, reviewed by management, and converted into a purchase order.",
            diagram: BuildP2P01());

        // 5. L3 Process: Order to Cash
        await EnsurePublishedProcessAsync(m, docs, admin, ct,
            code: "O2C-01",
            name: "Order to Cash",
            level: "L3 Process",
            category: "Core",
            parent: "VC-01",
            owner: await m.GetAsync("Employee", "EMP-0001", ct) is not null ? "EMP-0001" : null,
            description: "From confirmed customer order through warehouse delivery, invoicing, and payment collection.",
            diagram: BuildO2C01());

        // 6. L3 Process: Employee Leave Request & Approval
        await EnsurePublishedProcessAsync(m, docs, admin, ct,
            code: "HR-LEAVE-01",
            name: "Employee Leave Request & Approval",
            level: "L3 Process",
            category: "Support",
            parent: null,
            owner: await m.GetAsync("Employee", "EMP-0002", ct) is not null ? "EMP-0002" : null,
            description: "Standard leave submission, manager approval, and HR recording workflow.",
            diagram: BuildLeave01());
    }

    private static async Task EnsureDictionaryAsync(
        Masters m, DocumentService docs, UserContext admin, CancellationToken ct,
        params (string Name, string Type, string Desc, string? DocType, string Synonyms)[] entries)
    {
        foreach (var (name, type, desc, docType, synonyms) in entries)
        {
            var existing = await m.QueryAsync("ProcessDictionaryEntry",
                [new FilterClause("entry_name", "=", name), new FilterClause("entry_type", "=", type)], ct, take: 1);
            if (existing.Count > 0) continue;

            var data = new Dictionary<string, object?>
            {
                ["entry_name"] = name,
                ["entry_type"] = type,
                ["is_active"] = true,
                ["description"] = desc,
                ["synonyms"] = synonyms,
            };
            if (!string.IsNullOrWhiteSpace(docType)) data["linked_doctype"] = docType;
            await docs.InsertAsync(admin, "ProcessDictionaryEntry", data, "Seeded sample process dictionary", ct);
        }
    }

    private static async Task EnsurePublishedProcessAsync(
        Masters m, DocumentService docs, UserContext admin, CancellationToken ct,
        string code, string name, string level, string category, string? parent, string? owner, string description, ProcessDef diagram)
    {
        if (await m.GetAsync("ProcessModel", code, ct) is not null) return;

        ProcessGraph.AutoLayout(diagram);
        var data = new Dictionary<string, object?>
        {
            ["process_code"] = code,
            ["process_name"] = name,
            ["process_level"] = level,
            ["category"] = category,
            ["description"] = description,
            ["diagram"] = ProcessGraph.Serialize(diagram),
        };
        if (!string.IsNullOrWhiteSpace(parent)) data["parent_process"] = parent;
        if (!string.IsNullOrWhiteSpace(owner)) data["process_owner"] = owner;

        var doc = await docs.InsertAsync(admin, "ProcessModel", data, "Seeded sample process model", ct);
        await docs.RunActionAsync(admin, "ProcessModel", doc.Name, "Publish", doc.Version, "Published as sample process model", ct);
    }

    private static ProcessDef BuildValueChain() => new()
    {
        Lanes =
        [
            new() { Id = "l1", Name = "Core Operations" }
        ],
        Nodes =
        [
            new() { Id = "s1", Kind = ProcessKinds.Start, Name = "Demand / Need", Lane = "l1" },
            new() { Id = "sp1", Kind = ProcessKinds.Subprocess, Name = "Order to Cash", Lane = "l1", Process = "O2C-01", System = "FrogFrame ERP", Documentation = "Sell, deliver, invoice, and collect customer payments." },
            new() { Id = "sp2", Kind = ProcessKinds.Subprocess, Name = "Procure to Pay", Lane = "l1", Process = "GRP-P2P", System = "FrogFrame ERP", Documentation = "Source, order, receive, and pay suppliers." },
            new() { Id = "e1", Kind = ProcessKinds.End, Name = "Value Delivered", Lane = "l1" }
        ],
        Flows =
        [
            new() { Id = "f1", From = "s1", To = "sp1" },
            new() { Id = "f2", From = "sp1", To = "sp2" },
            new() { Id = "f3", From = "sp2", To = "e1" }
        ]
    };

    private static ProcessDef BuildP2PGroup() => new()
    {
        Lanes =
        [
            new() { Id = "l1", Name = "Procurement & Finance" }
        ],
        Nodes =
        [
            new() { Id = "s1", Kind = ProcessKinds.Start, Name = "Need Identified", Lane = "l1" },
            new() { Id = "sp1", Kind = ProcessKinds.Subprocess, Name = "PR to PO", Lane = "l1", Process = "P2P-01", System = "FrogFrame ERP", Documentation = "Create and approve purchase requests, then issue purchase orders." },
            new() { Id = "t1", Kind = ProcessKinds.Task, TaskType = ProcessTaskTypes.User, Name = "Receive Goods", Lane = "l1", System = "FrogFrame ERP", DocType = "GoodsReceipt", Refs = ["Warehouse Staff", "Goods Receipt"], Documentation = "Inspect and record delivered items against the purchase order." },
            new() { Id = "t2", Kind = ProcessKinds.Task, TaskType = ProcessTaskTypes.User, Name = "Match & Pay Invoice", Lane = "l1", System = "FrogFrame ERP", DocType = "PurchaseInvoice", Refs = ["Finance Officer", "Three-Way Match"], Documentation = "Perform three-way match and schedule supplier payment." },
            new() { Id = "e1", Kind = ProcessKinds.End, Name = "Supplier Paid", Lane = "l1" }
        ],
        Flows =
        [
            new() { Id = "f1", From = "s1", To = "sp1" },
            new() { Id = "f2", From = "sp1", To = "t1" },
            new() { Id = "f3", From = "t1", To = "t2" },
            new() { Id = "f4", From = "t2", To = "e1" }
        ]
    };

    private static ProcessDef BuildP2P01() => new()
    {
        Lanes =
        [
            new() { Id = "l1", Name = "Requester", Ref = "Requester" },
            new() { Id = "l2", Name = "Department Manager", Ref = "Department Manager" },
            new() { Id = "l3", Name = "Buyer", Ref = "Buyer" }
        ],
        Nodes =
        [
            new() { Id = "s1", Kind = ProcessKinds.Start, Name = "Need Goods / Service", Lane = "l1" },
            new() { Id = "t1", Kind = ProcessKinds.Task, TaskType = ProcessTaskTypes.User, Name = "Create Purchase Request", Lane = "l1", System = "FrogFrame ERP", DocType = "PurchaseRequest", Activity = "Created", Refs = ["FrogFrame ERP", "Purchase Request"], Documentation = "Enter items, quantities, required date, and cost center." },
            new() { Id = "t2", Kind = ProcessKinds.Task, TaskType = ProcessTaskTypes.User, Name = "Review & Approve Request", Lane = "l2", System = "FrogFrame ERP", DocType = "PurchaseRequest", Activity = "Approved", Refs = ["Budget & Limit Approval"], Documentation = "Verify budget availability and business need." },
            new() { Id = "g1", Kind = ProcessKinds.Exclusive, Name = "Approved?", Lane = "l2" },
            new() { Id = "t3", Kind = ProcessKinds.Task, TaskType = ProcessTaskTypes.User, Name = "Issue Purchase Order", Lane = "l3", System = "FrogFrame ERP", DocType = "PurchaseOrder", Activity = "Created", Refs = ["FrogFrame ERP", "Purchase Order"], Documentation = "Select supplier, confirm pricing, and issue the PO." },
            new() { Id = "e1", Kind = ProcessKinds.End, Name = "PO Issued", Lane = "l3" },
            new() { Id = "e2", Kind = ProcessKinds.End, Name = "Request Rejected", Lane = "l2" }
        ],
        Flows =
        [
            new() { Id = "f1", From = "s1", To = "t1" },
            new() { Id = "f2", From = "t1", To = "t2" },
            new() { Id = "f3", From = "t2", To = "g1" },
            new() { Id = "f4", From = "g1", To = "t3", Label = "Yes" },
            new() { Id = "f5", From = "g1", To = "e2", Label = "No" },
            new() { Id = "f6", From = "t3", To = "e1" }
        ]
    };

    private static ProcessDef BuildO2C01() => new()
    {
        Lanes =
        [
            new() { Id = "l1", Name = "Sales Representative", Ref = "Sales Representative" },
            new() { Id = "l2", Name = "Warehouse Staff", Ref = "Warehouse Staff" },
            new() { Id = "l3", Name = "Finance Officer", Ref = "Finance Officer" }
        ],
        Nodes =
        [
            new() { Id = "s1", Kind = ProcessKinds.Start, Name = "Customer Order Received", Lane = "l1" },
            new() { Id = "t1", Kind = ProcessKinds.Task, TaskType = ProcessTaskTypes.User, Name = "Confirm Sales Order", Lane = "l1", System = "FrogFrame ERP", DocType = "SalesOrder", Activity = "Submitted", Refs = ["FrogFrame ERP", "Sales Order"], Documentation = "Verify stock, pricing, and customer credit limit." },
            new() { Id = "t2", Kind = ProcessKinds.Task, TaskType = ProcessTaskTypes.User, Name = "Pick, Pack & Ship", Lane = "l2", System = "FrogFrame ERP", DocType = "StockEntry", Activity = "Submitted", Refs = ["Stock Issue / Delivery"], Documentation = "Prepare goods and record stock delivery." },
            new() { Id = "t3", Kind = ProcessKinds.Task, TaskType = ProcessTaskTypes.User, Name = "Issue Sales Invoice", Lane = "l3", System = "FrogFrame ERP", DocType = "SalesInvoice", Activity = "Submitted", Refs = ["Sales Invoice"], Documentation = "Generate customer invoice and send via e-mail." },
            new() { Id = "t4", Kind = ProcessKinds.Task, TaskType = ProcessTaskTypes.User, Name = "Record Payment", Lane = "l3", System = "FrogFrame ERP", DocType = "PaymentEntry", Activity = "Submitted", Refs = ["FrogFrame ERP"], Documentation = "Reconcile incoming bank transfer against invoice." },
            new() { Id = "e1", Kind = ProcessKinds.End, Name = "Cash Collected", Lane = "l3" }
        ],
        Flows =
        [
            new() { Id = "f1", From = "s1", To = "t1" },
            new() { Id = "f2", From = "t1", To = "t2" },
            new() { Id = "f3", From = "t2", To = "t3" },
            new() { Id = "f4", From = "t3", To = "t4" },
            new() { Id = "f5", From = "t4", To = "e1" }
        ]
    };

    private static ProcessDef BuildLeave01() => new()
    {
        Lanes =
        [
            new() { Id = "l1", Name = "Requester", Ref = "Requester" },
            new() { Id = "l2", Name = "Department Manager", Ref = "Department Manager" },
            new() { Id = "l3", Name = "HR Specialist", Ref = "HR Specialist" }
        ],
        Nodes =
        [
            new() { Id = "s1", Kind = ProcessKinds.Start, Name = "Plan Time Off", Lane = "l1" },
            new() { Id = "t1", Kind = ProcessKinds.Task, TaskType = ProcessTaskTypes.User, Name = "Submit Leave Application", Lane = "l1", System = "FrogFrame ERP", DocType = "LeaveApplication", Activity = "Created", Refs = ["Leave Application"], Documentation = "Choose leave type, dates, and handover notes." },
            new() { Id = "t2", Kind = ProcessKinds.Task, TaskType = ProcessTaskTypes.User, Name = "Approve Leave", Lane = "l2", System = "FrogFrame ERP", DocType = "LeaveApplication", Activity = "Approved", Refs = ["E-Mail Notification"], Documentation = "Check team coverage and approve or reject." },
            new() { Id = "g1", Kind = ProcessKinds.Exclusive, Name = "Approved?", Lane = "l2" },
            new() { Id = "t3", Kind = ProcessKinds.Task, TaskType = ProcessTaskTypes.Service, Name = "Update Leave Balance", Lane = "l3", System = "FrogFrame ERP", DocType = "LeaveApplication", Activity = "Submitted", Refs = ["FrogFrame ERP"], Documentation = "Deduct approved days from employee leave balance." },
            new() { Id = "e1", Kind = ProcessKinds.End, Name = "Leave Scheduled", Lane = "l3" },
            new() { Id = "e2", Kind = ProcessKinds.End, Name = "Leave Declined", Lane = "l2" }
        ],
        Flows =
        [
            new() { Id = "f1", From = "s1", To = "t1" },
            new() { Id = "f2", From = "t1", To = "t2" },
            new() { Id = "f3", From = "t2", To = "g1" },
            new() { Id = "f4", From = "g1", To = "t3", Label = "Yes" },
            new() { Id = "f5", From = "g1", To = "e2", Label = "No" },
            new() { Id = "f6", From = "t3", To = "e1" }
        ]
    };
}
