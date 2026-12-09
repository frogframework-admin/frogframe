using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Framework.Files;
using Framework.Imports;
using Framework.Reports;
using Framework.Security;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Framework.Web.AI;

/// <summary>A file held for one chat user: either an upload or a file the assistant generated (converted template, failure report).</summary>
public sealed record StagedFile(
    string FileId, string TenantId, string UserId, string FileName, string Kind, byte[] Content, DateTimeOffset CreatedAt)
{
    public string ContentType => Path.GetExtension(FileName).ToLowerInvariant() switch
    {
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".csv" => "text/csv; charset=utf-8",
        ".pdf" => "application/pdf",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        _ => "text/plain; charset=utf-8",
    };
    public string Url => $"/api/ai/files/{Uri.EscapeDataString(FileId)}";
}

/// <summary>
/// Ephemeral per-user file staging for the assistant. Uploaded workbooks never enter the prompt: the model only receives a compact
/// descriptor (<see cref="AiFileInspector"/>) and refers to the file by id. Files are owned by (tenant, user), bounded in size and
/// count, and removed after <see cref="Lifetime"/>. Content lives in server memory only.
/// </summary>
public interface IChatFileStagingStore
{
    /// <summary>Stores an upload (.xlsx, .csv, .txt, .pdf or .docx, up to the size limit). Throws <see cref="ArgumentException"/> when it is not acceptable.</summary>
    StagedFile AddUpload(UserContext user, string fileName, byte[] content);
    /// <summary>Stores a file produced by the assistant (always .xlsx).</summary>
    StagedFile AddGenerated(UserContext user, string fileName, byte[] content);
    /// <summary>The file when it belongs to <paramref name="user"/> (same tenant and user id) and has not expired, otherwise null.</summary>
    StagedFile? Get(UserContext user, string fileId);
    bool Remove(UserContext user, string fileId);
}

public sealed class ChatFileStagingStore(TimeProvider clock, ImportLimits? limits = null) : IChatFileStagingStore
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(2);
    public const int MaxFilesPerUser = 20;
    public const long MaxBytesPerUser = 60L * 1024 * 1024;
    public static readonly IReadOnlySet<string> UploadExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".xlsx", ".csv", ".txt", ".pdf", ".docx" };

    private readonly ConcurrentDictionary<string, StagedFile> files = new(StringComparer.Ordinal);
    private long MaxFileBytes => limits?.MaxFileBytes ?? 10 * 1024 * 1024;

    public StagedFile AddUpload(UserContext user, string fileName, byte[] content)
    {
        var name = CleanName(fileName);
        if (!UploadExtensions.Contains(Path.GetExtension(name)))
            throw new ArgumentException("Only .xlsx, .csv, .txt, .pdf and .docx files can be attached.");
        return Add(user, name, "upload", content);
    }

    public StagedFile AddGenerated(UserContext user, string fileName, byte[] content) => Add(user, CleanName(fileName), "generated", content);

    public StagedFile? Get(UserContext user, string fileId)
    {
        Purge();
        if (!files.TryGetValue(fileId ?? "", out var file)) return null;
        return Owns(file, user) ? file : null;
    }

    public bool Remove(UserContext user, string fileId) =>
        Get(user, fileId) is { } file && files.TryRemove(file.FileId, out _);

    private StagedFile Add(UserContext user, string name, string kind, byte[] content)
    {
        if (content.Length == 0) throw new ArgumentException("The file is empty.");
        if (content.Length > MaxFileBytes)
            throw new ArgumentException($"The file is larger than {MaxFileBytes / 1024 / 1024} MB.");
        Purge();
        var mine = files.Values.Where(f => Owns(f, user)).OrderBy(f => f.CreatedAt).ToList();
        // Drop the oldest files first so a new upload always fits within the per-user count and byte budget.
        var total = mine.Sum(f => (long)f.Content.Length) + content.Length;
        foreach (var old in mine)
        {
            if (mine.Count(f => files.ContainsKey(f.FileId)) < MaxFilesPerUser && total <= MaxBytesPerUser) break;
            if (files.TryRemove(old.FileId, out _)) total -= old.Content.Length;
        }
        var file = new StagedFile("file_" + Guid.NewGuid().ToString("N")[..16], user.TenantId, user.Id, name, kind, content, clock.GetUtcNow());
        files[file.FileId] = file;
        return file;
    }

    private static bool Owns(StagedFile file, UserContext user) =>
        string.Equals(file.TenantId, user.TenantId, StringComparison.Ordinal) && string.Equals(file.UserId, user.Id, StringComparison.OrdinalIgnoreCase);

    private void Purge()
    {
        var cutoff = clock.GetUtcNow() - Lifetime;
        foreach (var (id, file) in files)
            if (file.CreatedAt < cutoff) files.TryRemove(id, out _);
    }

    /// <summary>File name without any path, control characters, or characters that could break a download header.</summary>
    internal static string CleanName(string? fileName)
    {
        var name = Path.GetFileName((fileName ?? "").Replace('\\', '/'));
        var clean = new string(name.Where(c => !char.IsControl(c) && c is not ('"' or ';' or '<' or '>' or '|' or '*' or '?' or ':')).ToArray()).Trim();
        if (clean.Length == 0) clean = "file";
        return clean.Length > 120 ? clean[^120..] : clean;
    }
}

public sealed record AiSheetDescriptor(string Name, int Rows, IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> SampleRows);

/// <summary>Compact description of a staged file that is safe to give the model: names, headers, counts and a few truncated sample rows.</summary>
public sealed record AiFileDescriptor(
    string FileId, string FileName, string Kind, int SizeBytes, IReadOnlyList<AiSheetDescriptor> Sheets, string? TextPreview, int? TextLines, string? Problem);

public static class AiFileInspector
{
    public const int MaxSampleRows = 8;
    public const int MaxCellChars = 60;
    public const int MaxTextPreviewChars = 4000;

    public static AiFileDescriptor Describe(StagedFile file, long maxBytes = 10 * 1024 * 1024)
    {
        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        try
        {
            if (IsTextDocument(extension))
            {
                var text = ExtractText(file);
                if (text.Trim().Length == 0)
                    return new AiFileDescriptor(file.FileId, file.FileName, file.Kind, file.Content.Length, [],
                        null, 0, extension == ".pdf" ? "No selectable text was found in this PDF (it may be a scanned image)." : "The file contains no text.");
                return new AiFileDescriptor(file.FileId, file.FileName, file.Kind, file.Content.Length, [],
                    Truncate(text, MaxTextPreviewChars), text.Split('\n').Length, null);
            }
            var sheets = SpreadsheetReader.Read(file.Content, file.FileName, maxBytes)
                .Where(sheet => sheet.Rows.Count > 0)
                .Select(sheet => new AiSheetDescriptor(
                    sheet.Name,
                    sheet.Rows.Skip(1).Count(row => row.Any(value => value is not null && !(value is string s && s.Trim().Length == 0))),
                    sheet.Rows[0].Select(value => Cell(value)).ToList(),
                    sheet.Rows.Skip(1).Take(MaxSampleRows).Select(row => (IReadOnlyList<string>)row.Select(value => Cell(value)).ToList()).ToList()))
                .ToList();
            return new AiFileDescriptor(file.FileId, file.FileName, file.Kind, file.Content.Length, sheets, null, null,
                sheets.Count == 0 ? "The file contains no data." : null);
        }
        catch (Exception ex) when (ex is TemplateException or InvalidDataException or IOException or ArgumentException or UglyToad.PdfPig.Core.PdfDocumentFormatException)
        {
            return new AiFileDescriptor(file.FileId, file.FileName, file.Kind, file.Content.Length, [], null, null, "The file could not be read: " + ex.Message);
        }
    }

    public static bool IsTextDocument(string extension) => extension is ".txt" or ".pdf" or ".docx";

    /// <summary>Extracts plain text from .txt, .docx or .pdf (capped to avoid unbounded memory use).</summary>
    public static string ExtractText(StagedFile file, int maxChars = 200_000)
    {
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        return ext switch
        {
            ".txt" => Truncate(Encoding.UTF8.GetString(file.Content), maxChars),
            ".docx" => ExtractDocxText(file, maxChars),
            ".pdf" => ExtractPdfText(file.Content, maxChars),
            _ => throw new InvalidDataException($"'{ext}' is not a text document."),
        };
    }

    /// <summary>Lines [offset, offset+count) of a text/document file (.txt, .docx, .pdf), capped at 6,000 characters.</summary>
    public static string ReadTextLines(StagedFile file, int offset, int count)
    {
        var lines = ExtractText(file).Split('\n');
        var slice = lines.Skip(Math.Max(0, offset)).Take(Math.Clamp(count, 1, 200));
        return Truncate(string.Join('\n', slice.Select(line => line.TrimEnd('\r'))), 6000);
    }

    private static string ExtractDocxText(StagedFile file, int maxChars)
    {
        var preview = FilePreviewBuilder.Build(file.FileName, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", file.Content);
        if (preview.Kind != FilePreviewKind.Document || preview.Blocks is null)
            throw new InvalidDataException(preview.Message ?? "The Word document could not be read.");
        var sb = new StringBuilder();
        foreach (var b in preview.Blocks)
        {
            if (b.Kind == PreviewBlockKind.Table && b.Rows is not null)
            {
                foreach (var row in b.Rows)
                {
                    sb.AppendLine(string.Join(" | ", row.Select(c => c.Replace('\n', ' ').Trim())));
                    if (sb.Length >= maxChars) break;
                }
            }
            else if (!string.IsNullOrWhiteSpace(b.Text))
            {
                if (b.Kind == PreviewBlockKind.ListItem) sb.Append("- ");
                sb.AppendLine(b.Text.Trim());
            }
            if (sb.Length >= maxChars) break;
        }
        return Truncate(sb.ToString().TrimEnd(), maxChars);
    }

    private static string ExtractPdfText(byte[] content, int maxChars)
    {
        using var pdf = PdfDocument.Open(content);
        var sb = new StringBuilder();
        foreach (var page in pdf.GetPages())
        {
            if (pdf.NumberOfPages > 1) sb.AppendLine($"--- Page {page.Number} ---");
            var pageText = ContentOrderTextExtractor.GetText(page);
            if (!string.IsNullOrWhiteSpace(pageText)) sb.AppendLine(pageText.Trim());
            if (sb.Length >= maxChars) break;
        }
        return Truncate(sb.ToString().TrimEnd(), maxChars);
    }

    private static string Cell(object? value) => Truncate(Framework.Imports.DataImportService.Display(value), MaxCellChars);

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";
}
