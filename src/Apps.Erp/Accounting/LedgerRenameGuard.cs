using Framework.Accounting;
using Framework.Persistence;

namespace Apps.Erp.Accounting;

/// <summary>
/// Refuses to rename a document that the general ledger has posted against.
/// <para>
/// This is not a conservative choice, it is a structural one. <c>Ledger.CanonicalOf</c> feeds both
/// <c>VoucherName</c> and <c>AgainstVoucherName</c> into each entry's hash, and every entry's hash is the
/// previous hash of the next one. Changing a name would therefore invalidate the entry that carries it and
/// every entry recorded after it, and <c>VerifyChainAsync</c> would report the ledger as tampered with — a
/// permanent, unrepairable state, because the ledger is append-only by design and <c>deploy/sql/gl-roles.sql</c>
/// revokes UPDATE on it from the application role in the first place.
/// </para>
/// <para>
/// Renaming before submission is unaffected: entries only exist once a voucher has been posted.
/// </para>
/// </summary>
public sealed class LedgerRenameGuard(ILedgerReader ledger) : IDocumentRenameGuard
{
    public async Task<string?> VetoAsync(string tenantId, string docType, string name, CancellationToken ct = default)
    {
        if ((await ledger.GetVoucherAsync(tenantId, docType, name, ct)).Count > 0)
            return $"{docType} '{name}' has been posted to the general ledger and cannot be renamed. " +
                   "Its name is part of the ledger's hash chain. Cancel and amend it instead.";

        if ((await ledger.GetAgainstAsync(tenantId, docType, name, ct)).Count > 0)
            return $"{docType} '{name}' is settled against by ledger entries and cannot be renamed. " +
                   "Those entries record its name inside their hash chain.";

        return null;
    }
}
