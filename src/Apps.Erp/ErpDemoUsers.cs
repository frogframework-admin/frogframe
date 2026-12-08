using Framework.Web.Services;

namespace Apps.Erp;

/// <summary>
/// ERP demo personas (seeded in demo mode next to the framework's administrator, see <see cref="DemoUsers"/>).
/// Each is linked to an Employee of the demo data and holds the granular roles of their job.
/// </summary>
public static class ErpDemoUsers
{
    public static readonly IReadOnlyList<DemoPersona> All =
    [
        new("it01", "it01", "IT Staff", "acme", "IT", "EMP-0001", ["Employee", "User", "IT-Service-Desk"], "IT Staff"),
        new("it02", "it02", "IT Manager", "acme", "IT", "EMP-0003", ["Employee", "Manager", "IT-Admin", "IT-Service-Desk", "IT-Asset-Manager", "IT-Configuration-Manager", "IT-Problem-Manager", "IT-Change-Manager", "IT-Knowledge-Manager"], "IT Manager"),
        new("hr01", "hr01", "HR Staff", "acme", "HR", "EMP-0009", ["Employee", "HR-Recruitment", "HR-Employee-Management", "HR-Time-Attendance"], "HR Staff"),
        new("hr02", "hr02", "HR Manager", "acme", "HR", "EMP-0008", ["Employee", "Manager", "HR-Admin", "HR-Recruitment", "HR-Employee-Management", "HR-Time-Attendance", "HR-Talent", "HR-Payroll"], "HR Manager"),
        new("marketing01", "marketing01", "Marketing Staff", "acme", "MARKETING", "EMP-0002", ["Employee", "CRM-Lead-Management", "CRM-Marketing", "Case-Agent"], "Marketing Staff"),
        new("marketing02", "marketing02", "Marketing Manager", "acme", "MARKETING", "EMP-0004", ["Employee", "Manager", "CRM-Admin", "CRM-Lead-Management", "CRM-Sales", "Case-Supervisor", "Case-Admin"], "Marketing Manager"),
        new("purchasing01", "purchasing01", "Purchasing Staff", "acme", "PURCHASING", "EMP-0006", ["Employee", "Procurement-Admin", "Procurement-Buyer"], "Purchasing & Procurement Specialist"),
        new("warehouse01", "warehouse01", "Warehouse", "acme", "WAREHOUSE", "EMP-0010", ["Employee", "Stock-Admin", "Stock-Keeper", "Procurement-Receiving"], "Warehouse Officer"),
        new("finance01", "finance01", "Finance Staff", "acme", "FINANCE", "EMP-0005", ["Employee", "Finance-Receivable", "Finance-Payable", "Finance-Tax", "Accounting-General-Ledger", "Accounting-Fixed-Assets", "Accounting-Budget-Costing"], "Finance & Accounting Specialist"),
        new("finance02", "finance02", "Finance Treasury", "acme", "FINANCE", null, ["Employee", "Finance-Admin", "Finance-Treasury", "Finance-Cashier", "Accounting-Admin", "Accounting-Closing"], "Treasury & Finance Controller"),
    ];

    /// <summary>Demo accounts of earlier versions, deleted when the demo accounts are seeded.</summary>
    public static readonly IReadOnlyList<string> RetiredIds = ["andi", "budi", "citra", "joko", "maya", "rina", "sari", "dewi", "tono"];

    /// <summary>Adds the ERP personas to the demo accounts. Idempotent.</summary>
    public static void Register()
    {
        DemoUsers.Register(All);
        DemoUsers.RegisterRetiredIds(RetiredIds);
    }
}
