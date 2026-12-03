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

    private const string WordNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string SheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";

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
                    var (text, truncated) = DecodeText(content);
                    return new FilePreview(kind, fileName, contentType, size, Text: text, Truncated: truncated);
                }
                case FilePreviewKind.Table when IsXlsx(contentType):
                {
                    var sheets = ReadXlsx(content);
                    return new FilePreview(kind, fileName, contentType, size, Sheets: sheets, Truncated: sheets.Any(s => s.Truncated));
                }
                case FilePreviewKind.Table:
                {
                    var (text, cut) = DecodeText(content);
                    var sheet = ReadCsv(text, cut);
                    return new FilePreview(kind, fileName, contentType, size, Sheets: [sheet], Truncated: sheet.Truncated);
                }
                case FilePreviewKind.Document:
                {
                    var (blocks, truncated) = ReadDocx(content);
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

    private static FilePreview Unsupported(string fileName, string contentType, long size, string message) =>
        new(FilePreviewKind.Unsupported, fileName, contentType, size, Message: message);

    private static bool IsXlsx(string contentType) =>
        contentType.StartsWith("application/vnd.openxmlformats-officedocument.spreadsheetml", StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------------------------------------------------------
    // Text and CSV
    // ---------------------------------------------------------------------------------------------------------------

    private static (string Text, bool Truncated) DecodeText(byte[] content)
    {
        var start = content.Length >= 3 && content[0] == 0xEF && content[1] == 0xBB && content[2] == 0xBF ? 3 : 0;
        // Decoding at most 4 bytes per char covers MaxTextChars; invalid UTF-8 falls back to Latin-1.
        var take = (int)Math.Min(content.Length - start, (long)MaxTextChars * 4);
        string text;
        try { text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content, start, take); }
        catch (DecoderFallbackException) when (take < content.Length - start)
        {
            // The cut may split a multi-byte character: decode leniently.
            text = Encoding.UTF8.GetString(content, start, take);
        }
        catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(content, start, take); }
        var truncated = take < content.Length - start;
        if (text.Length > MaxTextChars) { text = text[..MaxTextChars]; truncated = true; }
        return (text.Replace("\r\n", "\n"), truncated);
    }

    /// <summary>RFC 4180 CSV with the delimiter (comma, semicolon or tab) guessed from the first line.</summary>
    public static PreviewSheet ReadCsv(string text, bool alreadyTruncated = false)
    {
        var firstLine = text.Split('\n', 2)[0];
        var delimiter = new[] { ',', ';', '\t' }.OrderByDescending(d => firstLine.Count(c => c == d)).First();
        var rows = new List<IReadOnlyList<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        var truncated = alreadyTruncated;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cell.Append(c);
                continue;
            }
            if (c == '"' && cell.Length == 0) { quoted = true; continue; }
            if (c == delimiter) { row.Add(Cell(cell)); cell.Clear(); continue; }
            if (c == '\r') continue;
            if (c == '\n')
            {
                row.Add(Cell(cell)); cell.Clear();
                if (!AddRow(rows, row)) { truncated = true; break; }
                row = [];
                continue;
            }
            cell.Append(c);
        }
        if (rows.Count < MaxRows && (cell.Length > 0 || row.Count > 0)) { row.Add(Cell(cell)); AddRow(rows, row); }
        return new PreviewSheet("CSV", rows, truncated);
    }

    private static bool AddRow(List<IReadOnlyList<string>> rows, List<string> row)
    {
        if (rows.Count >= MaxRows) return false;
        if (row.Count == 1 && row[0].Length == 0) return true; // blank line
        rows.Add(row.Count > MaxColumns ? row.Take(MaxColumns).ToList() : row);
        return true;
    }

    private static string Cell(StringBuilder sb) => Clip(sb.ToString());

    private static string Clip(string s) => s.Length > MaxCellChars ? s[..MaxCellChars] + "…" : s;

    // ---------------------------------------------------------------------------------------------------------------
    // Office Open XML
    // ---------------------------------------------------------------------------------------------------------------

    private static XmlReaderSettings XmlSettings => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreWhitespace = false,
        MaxCharactersInDocument = MaxXmlPartBytes,
    };

    private static XmlReader? OpenPart(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path.TrimStart('/'));
        if (entry is null) return null;
        if (entry.Length > MaxXmlPartBytes) throw new InvalidDataException($"Part {path} is too large to preview.");
        return XmlReader.Create(entry.Open(), XmlSettings);
    }

    private static List<PreviewSheet> ReadXlsx(byte[] content)
    {
        using var zip = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
        var shared = new List<string>();
        using (var reader = OpenPart(zip, "xl/sharedStrings.xml"))
        {
            while (reader is not null && reader.Read())
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "si" && reader.NamespaceURI == SheetNs)
                    shared.Add(Clip(InnerText(reader, "t", SheetNs)));
        }

        var rels = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var reader = OpenPart(zip, "xl/_rels/workbook.xml.rels"))
        {
            while (reader is not null && reader.Read())
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Relationship" && reader.NamespaceURI == PkgRelNs
                    && reader.GetAttribute("Id") is { } id && reader.GetAttribute("Target") is { } target)
                    rels[id] = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
        }

        var sheets = new List<(string Name, string Path)>();
        using (var reader = OpenPart(zip, "xl/workbook.xml") ?? throw new InvalidDataException("Not a workbook."))
        {
            while (reader.Read())
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "sheet" && reader.NamespaceURI == SheetNs
                    && reader.GetAttribute("id", RelNs) is { } rid && rels.TryGetValue(rid, out var path))
                    sheets.Add((reader.GetAttribute("name") ?? path, path));
        }

        var result = new List<PreviewSheet>();
        foreach (var (name, path) in sheets.Take(MaxSheets))
        {
            using var reader = OpenPart(zip, path);
            if (reader is null) continue;
            result.Add(ReadWorksheet(reader, name, shared));
        }
        return result;
    }

    private static PreviewSheet ReadWorksheet(XmlReader reader, string name, List<string> shared)
    {
        var rows = new List<IReadOnlyList<string>>();
        var truncated = false;
        var nextRow = 1;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != SheetNs || reader.LocalName != "row") continue;
            var rowNo = int.TryParse(reader.GetAttribute("r"), out var r) ? r : nextRow;
            // Keep short runs of empty rows between filled ones so the layout matches the sheet.
            if (rowNo - nextRow is > 0 and <= 3)
                while (nextRow < rowNo && rows.Count < MaxRows) { rows.Add([]); nextRow++; }
            nextRow = rowNo + 1;
            if (rows.Count >= MaxRows) { truncated = true; break; }

            var cells = new SortedDictionary<int, string>();
            var nextCol = 0;
            var col = 0;
            string? type = null;
            var raw = new StringBuilder();
            var inline = new StringBuilder();
            var textDepth = -1;   // depth of the <v> or <t> element whose text is being collected
            var target = raw;
            foreach (var node in Children(reader))
            {
                switch (node.NodeType)
                {
                    case XmlNodeType.Element when node.NamespaceURI == SheetNs && node.LocalName == "c":
                        col = ColumnIndex(node.GetAttribute("r")) ?? nextCol;
                        nextCol = col + 1;
                        type = node.GetAttribute("t");
                        raw.Clear(); inline.Clear();
                        if (node.IsEmptyElement) break;
                        break;
                    case XmlNodeType.Element when node.NamespaceURI == SheetNs && node.LocalName is "v" or "t" && !node.IsEmptyElement:
                        textDepth = node.Depth;
                        target = node.LocalName == "v" ? raw : inline;
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace when textDepth >= 0:
                        target.Append(node.Value);
                        break;
                    case XmlNodeType.EndElement when node.Depth == textDepth:
                        textDepth = -1;
                        break;
                    case XmlNodeType.EndElement when node.NamespaceURI == SheetNs && node.LocalName == "c":
                        var value = CellValue(type, raw.ToString(), inline.ToString(), shared);
                        if (col >= MaxColumns) truncated = true;
                        else if (value.Length > 0) cells[col] = value;
                        break;
                }
            }
            var row = new string[cells.Count == 0 ? 0 : cells.Keys.Max() + 1];
            for (var i = 0; i < row.Length; i++) row[i] = cells.GetValueOrDefault(i, "");
            rows.Add(row);
        }
        while (rows.Count > 0 && rows[^1].Count == 0) rows.RemoveAt(rows.Count - 1);
        return new PreviewSheet(name, rows, truncated);
    }

    private static string CellValue(string? type, string raw, string inline, List<string> shared) => type switch
    {
        "s" when int.TryParse(raw, out var i) && i >= 0 && i < shared.Count => shared[i],
        "s" => "",
        "inlineStr" => Clip(inline),
        "b" => raw == "1" ? "TRUE" : "FALSE",
        _ => Clip(raw),
    };

    /// <summary>
    /// The nodes inside the element the reader is on (nothing for an empty element). The reader ends on its end tag.
    /// Callers only inspect the current node, they never advance the reader themselves.
    /// </summary>
    private static IEnumerable<XmlReader> Children(XmlReader reader)
    {
        if (reader.IsEmptyElement) yield break;
        var depth = reader.Depth;
        while (reader.Read() && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
            yield return reader;
    }

    /// <summary>Concatenated text of the descendant elements named <paramref name="textElement"/> (reader on the start element).</summary>
    private static string InnerText(XmlReader reader, string textElement, string ns)
    {
        var sb = new StringBuilder();
        var textDepth = -1;
        foreach (var node in Children(reader))
        {
            if (node.NodeType == XmlNodeType.Element && node.LocalName == textElement && node.NamespaceURI == ns && !node.IsEmptyElement)
                textDepth = node.Depth;
            else if (node.NodeType == XmlNodeType.EndElement && node.Depth == textDepth)
                textDepth = -1;
            else if (textDepth >= 0 && node.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
                sb.Append(node.Value);
        }
        return sb.ToString();
    }

    /// <summary>"C7" → 2 (zero-based column). Null when the reference has no letters.</summary>
    public static int? ColumnIndex(string? cellRef)
    {
        if (string.IsNullOrEmpty(cellRef)) return null;
        var index = 0;
        var letters = 0;
        foreach (var ch in cellRef)
        {
            if (ch is >= 'A' and <= 'Z') { index = index * 26 + (ch - 'A' + 1); letters++; }
            else if (ch is >= 'a' and <= 'z') { index = index * 26 + (ch - 'a' + 1); letters++; }
            else break;
            if (letters > 3) return null;
        }
        return letters == 0 ? null : index - 1;
    }

    private static (List<PreviewBlock> Blocks, bool Truncated) ReadDocx(byte[] content)
    {
        using var zip = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
        using var reader = OpenPart(zip, "word/document.xml") ?? throw new InvalidDataException("Not a Word document.");
        var blocks = new List<PreviewBlock>();
        var truncated = false;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != WordNs) continue;
            if (blocks.Count >= MaxBlocks) { truncated = true; break; }
            if (reader.LocalName == "p") { if (ReadParagraph(reader) is { } p) blocks.Add(p); }
            else if (reader.LocalName == "tbl") blocks.Add(ReadTable(reader));
        }
        return (blocks, truncated);
    }

    private static PreviewBlock? ReadParagraph(XmlReader reader)
    {
        var text = new StringBuilder();
        string? style = null;
        var list = false;
        var level = 0;
        var textDepth = -1;
        foreach (var node in Children(reader))
        {
            if (node.NodeType == XmlNodeType.EndElement && node.Depth == textDepth) { textDepth = -1; continue; }
            if (textDepth >= 0 && node.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
            {
                text.Append(node.Value);
                continue;
            }
            if (node.NodeType != XmlNodeType.Element || node.NamespaceURI != WordNs) continue;
            switch (node.LocalName)
            {
                case "pStyle": style = node.GetAttribute("val", WordNs); break;
                case "numPr": list = true; break;
                case "ilvl": level = int.TryParse(node.GetAttribute("val", WordNs), out var l) ? Math.Clamp(l, 0, 8) : 0; break;
                case "tab": text.Append('\t'); break;
                case "br": case "cr": text.Append('\n'); break;
                case "t" when !node.IsEmptyElement: textDepth = node.Depth; break;
            }
        }
        var value = text.ToString();
        if (value.Trim().Length == 0) return null;
        if (value.Length > MaxTextChars / 10) value = value[..(MaxTextChars / 10)] + "…";
        if (style is not null && (style.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) || style is "Title" or "Subtitle"))
        {
            var headingLevel = style is "Title" ? 1 : style is "Subtitle" ? 2
                : int.TryParse(style.AsSpan(7), out var h) ? Math.Clamp(h, 1, 6) : 2;
            return new PreviewBlock(PreviewBlockKind.Heading, value, headingLevel);
        }
        // Lists come from numbering (numPr) or from a list paragraph style ("List Bullet", "ListNumber2", "List Paragraph").
        if (style is not null && style.StartsWith("List", StringComparison.OrdinalIgnoreCase))
        {
            list = true;
            if (level == 0 && style.Length > 0 && char.IsDigit(style[^1])) level = Math.Clamp(style[^1] - '1', 0, 8);
        }
        return list ? new PreviewBlock(PreviewBlockKind.ListItem, value, level) : new PreviewBlock(PreviewBlockKind.Paragraph, value);
    }

    private static PreviewBlock ReadTable(XmlReader reader)
    {
        var rows = new List<IReadOnlyList<string>>();
        List<string>? row = null;
        StringBuilder? cell = null;
        var cellParagraphs = 0;
        var textDepth = -1;
        var nested = 0;   // nested tables inside a cell are flattened into the cell text
        var tableDepth = reader.Depth;
        foreach (var node in Children(reader))
        {
            if (node.NodeType == XmlNodeType.EndElement && node.Depth == textDepth) { textDepth = -1; continue; }
            if (textDepth >= 0 && node.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
            {
                cell?.Append(node.Value);
                continue;
            }
            if (node.NamespaceURI != WordNs) continue;
            if (node.NodeType == XmlNodeType.Element)
            {
                switch (node.LocalName)
                {
                    case "tbl": nested++; break;
                    case "tr" when nested == 0:
                        if (row is not null && rows.Count < MaxRows) rows.Add(row);
                        row = [];
                        break;
                    case "tc" when nested == 0:
                        cell = new StringBuilder(); cellParagraphs = 0;
                        break;
                    case "p" when cell is not null:
                        if (cellParagraphs++ > 0) cell.Append('\n');
                        break;
                    case "tab": cell?.Append('\t'); break;
                    case "t" when !node.IsEmptyElement: textDepth = node.Depth; break;
                }
            }
            else if (node.NodeType == XmlNodeType.EndElement)
            {
                if (node.LocalName == "tbl" && node.Depth > tableDepth) nested--;
                else if (node.LocalName == "tc" && nested == 0 && row is not null && cell is not null)
                {
                    if (row.Count < MaxColumns) row.Add(Clip(cell.ToString()));
                    cell = null;
                }
            }
        }
        if (row is not null && rows.Count < MaxRows) rows.Add(row);
        return new PreviewBlock(PreviewBlockKind.Table, "", Rows: rows);
    }
}
