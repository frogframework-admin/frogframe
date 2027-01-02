using Framework.Documents;
using Framework.Files;
using Framework.Hooks;
using Framework.Persistence;
using Framework.Security;

namespace Apps.Erp.Hooks;

/// <summary>
/// Yearly withholding certificate: a PDF, one per employee, year and number; the employee is told once. The file itself is issued
/// by the tax system, not made here.
/// </summary>
public sealed class TaxCertificateHook(IDocumentStore store, IFileStore files, IUserDirectory? users = null, INotificationStore? inbox = null)
    : IBeforeValidate<TaxCertificate>, IAfterSave<TaxCertificate>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        if (d.Str("document") is { } id && id != c.Previous?.Data.Str("document")
            && await files.GetInfoAsync(c.Doc.TenantId, id, ct) is { } file && file.ContentType != "application/pdf")
            throw Errors.One("document", "Upload the certificate as a PDF");
        var same = (await new Masters(store, c.Doc.TenantId).QueryAsync("TaxCertificate", [new("employee", "=", d.Str("employee")), new("tax_year", "=", d.Dec("tax_year"))], ct, take: 50))
            .FirstOrDefault(x => x.Name != c.Doc.Name && x.Data.Str("certificate_no") == d.Str("certificate_no"));
        if (same is not null)
            throw Errors.One("certificate_no", $"{same.Name} already holds this certificate. Change that one, or enter another number for a second certificate of the year.");
    }

    public async Task AfterSaveAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        if (users is null || inbox is null || d.Str("document") == c.Previous?.Data.Str("document")) return;
        await Notify.ToEmployeesAsync(users, inbox, c.Doc.TenantId, [d.Str("employee")], $"Your {d.Str("certificate_type")} tax certificate for {d.Dec("tax_year"):0} is ready",
            "Download it in the ESS app for your yearly tax return.", c.Doc.DocType, c.Doc.Name, $"tax-certificate|{c.Doc.Name}|{d.Str("document")}", ct);
    }
}
