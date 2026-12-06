using Framework.Documents;
using Framework.Metadata;
using Framework.Security;

namespace Framework.Sharing;

/// <summary>Row scope check that also honours active document shares, for services that load a single document.</summary>
public static class RowAccess
{
    /// <summary>
    /// True when the user's role scope covers the document for <paramref name="action"/>, or when an active share
    /// covers this document (read; write only for a write share) and either a role gives the DocType permission for
    /// that action or the share grants <see cref="DocShare.ElevatedWrite"/>. Shares never grant other actions.
    /// </summary>
    public static async Task<bool> InScopeAsync(this IPermissionService permissions, IDocShareStore? shares,
        UserContext user, CompiledDocType meta, string action, Document doc, CancellationToken ct = default,
        TimeProvider? clock = null)
    {
        if (permissions.InScope(user, meta, action, doc.Owner, doc.Data)) return true;
        if (shares is null || action is not (DocActions.Read or DocActions.Write)) return false;
        var share = await shares.FindAsync(user.TenantId, meta.Name, doc.Name, user.Id, ct);
        if (share is null || !share.IsActive((clock ?? TimeProvider.System).GetUtcNow())) return false;
        if (share.CanWrite && share.ElevatedWrite) return true;
        return permissions.Can(user, meta, action) && (action == DocActions.Read || share.CanWrite);
    }

    /// <summary>True when the user holds an active elevated write share on the specified document.</summary>
    public static async Task<bool> HasElevatedWriteAsync(IDocShareStore? shares,
        UserContext user, CompiledDocType meta, string docName, CancellationToken ct = default,
        TimeProvider? clock = null)
    {
        if (shares is null || meta.Def.IsSingle || meta.Def.IsChild || string.IsNullOrWhiteSpace(docName)) return false;
        var share = await shares.FindAsync(user.TenantId, meta.Name, docName, user.Id, ct);
        return share is { CanWrite: true, ElevatedWrite: true } && share.IsActive((clock ?? TimeProvider.System).GetUtcNow());
    }

    /// <summary>
    /// True when the user can perform <paramref name="action"/> on <paramref name="doc"/> either through role
    /// permission + row scope/share, or through an active <see cref="DocShare.ElevatedWrite"/> share (for read/write).
    /// </summary>
    public static async Task<bool> CanAccessAsync(this IPermissionService permissions, IDocShareStore? shares,
        UserContext user, CompiledDocType meta, string action, Document doc, CancellationToken ct = default,
        TimeProvider? clock = null)
    {
        if (permissions.Can(user, meta, action) && await permissions.InScopeAsync(shares, user, meta, action, doc, ct, clock))
            return true;
        if (action is DocActions.Read or DocActions.Write)
            return await HasElevatedWriteAsync(shares, user, meta, doc.Name, ct, clock);
        return false;
    }
}
