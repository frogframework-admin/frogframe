using Framework.Documents;
using Framework.Files;
using Framework.Security;

namespace Framework.Web.Services;

/// <summary>Where a file comes from: an Attach/Image field value (<c>/files/{id}</c>) or the Attachments tab (<c>/files/attachment/{id}</c>).</summary>
public enum FileSource
{
    Field,
    Attachment,
}

/// <summary>
/// Reads document files with the same checks as the download endpoints, for downloads and for the preview dialog.
/// A file the caller may not read is reported as not found (null), so its existence is not revealed.
/// <list type="bullet">
/// <item>Field files: linked to a document → the caller may read that document and it still holds the file in the
/// field; not linked yet → only the uploader (or an administrator); profile photos → any signed-in user.</item>
/// <item>Attachments: the caller may read the document the attachment belongs to (<see cref="AttachmentService"/>).</item>
/// </list>
/// </summary>
public sealed class FileAccessService(IFileStore files, AttachmentService attachments, DocumentService docs)
{
    public sealed record FileContent(string FileName, string ContentType, byte[] Content);

    /// <exception cref="ObjectStorageUnavailableException">The object store is not reachable.</exception>
    public async Task<FileContent?> GetAsync(UserContext user, FileSource source, string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return source == FileSource.Attachment
            ? await GetAttachmentAsync(user, id, ct)
            : await GetFieldFileAsync(user, id, ct);
    }

    public async Task<FileContent?> GetFieldFileAsync(UserContext user, string id, CancellationToken ct = default)
    {
        if (await files.GetAsync(user.TenantId, id, ct) is not { } f) return null;
        bool allowed;
        if (f.Record.DocName is null || f.Record.DocType == "UserAccount")
        {
            allowed = f.Record.DocType == "UserAccount" || f.Record.UploadedBy == user.Id || user.IsAdmin;
        }
        else if (f.Record.DocType == "Employee" && f.Record.Field == "photo")
        {
            // Any signed-in user in the tenant can render an employee's profile avatar in Inbox / Directory views.
            allowed = true;
        }
        else
        {
            try
            {
                var doc = await docs.GetAsync(user, f.Record.DocType!, f.Record.DocName, ct);
                allowed = f.Record.Field is { } field && DocumentService.HasFieldFile(doc, field, id);
            }
            catch (Exception ex) when (ex is DocumentNotFoundException or PermissionDeniedException or KeyNotFoundException) { allowed = false; }
        }
        return allowed ? new FileContent(f.Record.FileName ?? id, f.Record.ContentType, f.Content) : null;
    }

    public async Task<FileContent?> GetAttachmentAsync(UserContext user, string id, CancellationToken ct = default)
    {
        try
        {
            var (record, content) = await attachments.GetFileAsync(user, id, ct);
            return new FileContent(record.FileName, record.ContentType, content);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or PermissionDeniedException or DocumentNotFoundException) { return null; }
    }

    /// <summary>Preview of a file the caller may read; null when it does not exist or may not be read.</summary>
    /// <exception cref="ObjectStorageUnavailableException">The object store is not reachable.</exception>
    public async Task<FilePreview?> PreviewAsync(UserContext user, FileSource source, string id, CancellationToken ct = default) =>
        await GetAsync(user, source, id, ct) is { } file ? FilePreviewBuilder.Build(file.FileName, file.ContentType, file.Content) : null;

    /// <summary>URL of the file; <paramref name="inline"/> asks the browser to display it (images and PDF only).</summary>
    public static string Url(FileSource source, string id, bool inline = false)
    {
        var path = source == FileSource.Attachment ? $"/files/attachment/{Uri.EscapeDataString(id)}" : $"/files/{Uri.EscapeDataString(id)}";
        return inline ? path + "?inline=true" : path;
    }
}
