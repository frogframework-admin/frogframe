using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Framework.Files;

/// <summary>How a file is shown in the preview dialog.</summary>
public enum FilePreviewKind
{
    /// <summary>Shown by the browser from the inline URL (&lt;img&gt;).</summary>
    Image,
    /// <summary>Shown by the browser's PDF viewer from the inline URL (&lt;iframe&gt;).</summary>
    Pdf,
    /// <summary>Plain text (.txt, .log).</summary>
    Text,
    /// <summary>One or more sheets of rows (.csv, .xlsx).</summary>
    Table,
    /// <summary>Paragraphs, headings, list items and tables extracted from a Word document (.docx).</summary>
    Document,
    /// <summary>No preview for this type: download only.</summary>
    Unsupported,
}

public sealed record PreviewSheet(string Name, IReadOnlyList<IReadOnlyList<string>> Rows, bool Truncated);

public enum PreviewBlockKind { Heading, Paragraph, ListItem, Table }

public sealed record PreviewBlock(PreviewBlockKind Kind, string Text, int Level = 0, IReadOnlyList<IReadOnlyList<string>>? Rows = null);

/// <summary>
/// What the preview dialog shows. Text, tables and Word content are extracted on the server and rendered as encoded
/// text: no file content is ever executed or embedded as HTML. <see cref="Truncated"/> says that only the beginning
/// is shown (the download always has the whole file).
/// </summary>
public sealed record FilePreview(
    FilePreviewKind Kind,
    string FileName,
    string ContentType,
    long Size,
    string? Text = null,
    IReadOnlyList<PreviewSheet>? Sheets = null,
    IReadOnlyList<PreviewBlock>? Blocks = null,
    bool Truncated = false,
    string? Message = null);

/// <summary>
/// Builds previews for the file types FrogFrame accepts (AttachmentService.SniffContentType): images, PDF, text,
/// CSV, .xlsx and .docx. Office files are read with System.IO.Compression and XmlReader (DTDs prohibited, entry sizes
/// capped), so a malformed or hostile file yields <see cref="FilePreviewKind.Unsupported"/> instead of an exception.
/// </summary>
public static class FilePreviewBuilder
{
    public const int MaxTextChars = 200_000;
    public const int MaxRows = 200;
    public const int MaxColumns = 40;
    public const int MaxSheets = 10;
    public const int MaxBlocks = 1_000;
    public const int MaxCellChars = 500;
    /// <summary>Largest uncompressed XML part read from an Office file (zip-bomb guard).</summary>
    public const long MaxXmlPartBytes = 25 * 1024 * 1024;

    public static FilePreviewKind KindOf(string contentType, string fileName)
    {
        var type = (contentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        var ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        if (type.StartsWith("image/", StringComparison.Ordinal) && type is not "image/svg+xml") return FilePreviewKind.Image;
        if (type == "application/pdf") return FilePreviewKind.Pdf;
        if (type == "text/csv" || ext == ".csv") return FilePreviewKind.Table;
        // Formats parsed on the server may fall back on the extension (browsers often upload them as
        // application/octet-stream). Images and PDF never do: the browser renders those itself.
        if (type == "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" || ext == ".xlsx") return FilePreviewKind.Table;
        if (type == "application/vnd.openxmlformats-officedocument.wordprocessingml.document" || ext == ".docx") return FilePreviewKind.Document;
        if (type.StartsWith("text/", StringComparison.Ordinal) || type is "application/json" or "application/xml"
            || ext is ".txt" or ".log" or ".json" or ".xml" or ".md") return FilePreviewKind.Text;
        return FilePreviewKind.Unsupported;
    }

    /// <summary>True when the browser may display the file itself (inline URL): images and PDF.</summary>
    public static bool IsInlineViewable(string contentType, string fileName) =>
        KindOf(contentType, fileName) is FilePreviewKind.Image or FilePreviewKind.Pdf;

    public static FilePreview Build(string fileName, string contentType, byte[] content)
    {
        var kind = KindOf(contentType, fileName);
        var size = content.LongLength;
        try
        {
            switch (kind)
            {
                case FilePreviewKind.Image:
                case FilePreviewKind.Pdf:
                    return new FilePreview(kind, fileName, contentType, size);
                case FilePreviewKind.Text:
                {
                    var (text, truncated) = TextCsvPreviewParser.DecodeText(content);
                    return new FilePreview(kind, fileName, contentType, size, Text: text, Truncated: truncated);
                }
                case FilePreviewKind.Table when IsXlsx(contentType):
                {
                    var sheets = XlsxPreviewParser.Read(content);
                    return new FilePreview(kind, fileName, contentType, size, Sheets: sheets, Truncated: sheets.Any(s => s.Truncated));
                }
                case FilePreviewKind.Table:
                {
                    var (text, cut) = TextCsvPreviewParser.DecodeText(content);
                    var sheet = TextCsvPreviewParser.ReadCsv(text, cut);
                    return new FilePreview(kind, fileName, contentType, size, Sheets: [sheet], Truncated: sheet.Truncated);
                }
                case FilePreviewKind.Document:
                {
                    var (blocks, truncated) = DocxPreviewParser.Read(content);
                    return new FilePreview(kind, fileName, contentType, size, Blocks: blocks, Truncated: truncated);
                }
                default:
                    return Unsupported(fileName, contentType, size, "No preview for this file type. Download it to open it.");
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or InvalidOperationException
                                       or DecoderFallbackException or FormatException or ArgumentException)
        {
            return Unsupported(fileName, contentType, size, "The file could not be read for a preview. Download it to open it.");
        }
    }

    public static PreviewSheet ReadCsv(string text, bool alreadyTruncated = false) =>
        TextCsvPreviewParser.ReadCsv(text, alreadyTruncated);

    public static int? ColumnIndex(string? cellRef) => XlsxPreviewParser.ColumnIndex(cellRef);

    private static FilePreview Unsupported(string fileName, string contentType, long size, string message) =>
        new(FilePreviewKind.Unsupported, fileName, contentType, size, Message: message);

    private static bool IsXlsx(string contentType) =>
        contentType.StartsWith("application/vnd.openxmlformats-officedocument.spreadsheetml", StringComparison.OrdinalIgnoreCase);
}
