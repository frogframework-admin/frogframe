using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Framework.Files;

internal static class DocxPreviewParser
{
    internal static (List<PreviewBlock> Blocks, bool Truncated) Read(byte[] content)
    {
        using var zip = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
        using var reader = OpenXmlPreviewXml.OpenPart(zip, "word/document.xml") ?? throw new InvalidDataException("Not a Word document.");
        var blocks = new List<PreviewBlock>();
        var truncated = false;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != OpenXmlPreviewXml.WordNs) continue;
            if (blocks.Count >= FilePreviewBuilder.MaxBlocks) { truncated = true; break; }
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
        foreach (var node in OpenXmlPreviewXml.Children(reader))
        {
            if (node.NodeType == XmlNodeType.EndElement && node.Depth == textDepth) { textDepth = -1; continue; }
            if (textDepth >= 0 && node.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
            {
                text.Append(node.Value);
                continue;
            }
            if (node.NodeType != XmlNodeType.Element || node.NamespaceURI != OpenXmlPreviewXml.WordNs) continue;
            switch (node.LocalName)
            {
                case "pStyle": style = node.GetAttribute("val", OpenXmlPreviewXml.WordNs); break;
                case "numPr": list = true; break;
                case "ilvl": level = int.TryParse(node.GetAttribute("val", OpenXmlPreviewXml.WordNs), out var l) ? Math.Clamp(l, 0, 8) : 0; break;
                case "tab": text.Append('\t'); break;
                case "br": case "cr": text.Append('\n'); break;
                case "t" when !node.IsEmptyElement: textDepth = node.Depth; break;
            }
        }
        var value = text.ToString();
        if (value.Trim().Length == 0) return null;
        if (value.Length > FilePreviewBuilder.MaxTextChars / 10) value = value[..(FilePreviewBuilder.MaxTextChars / 10)] + "…";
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
        var nested = 0;
        var tableDepth = reader.Depth;
        foreach (var node in OpenXmlPreviewXml.Children(reader))
        {
            if (node.NodeType == XmlNodeType.EndElement && node.Depth == textDepth) { textDepth = -1; continue; }
            if (textDepth >= 0 && node.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
            {
                cell?.Append(node.Value);
                continue;
            }
            if (node.NamespaceURI != OpenXmlPreviewXml.WordNs) continue;
            if (node.NodeType == XmlNodeType.Element)
            {
                switch (node.LocalName)
                {
                    case "tbl": nested++; break;
                    case "tr" when nested == 0:
                        if (row is not null && rows.Count < FilePreviewBuilder.MaxRows) rows.Add(row);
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
                    if (row.Count < FilePreviewBuilder.MaxColumns) row.Add(TextCsvPreviewParser.Clip(cell.ToString()));
                    cell = null;
                }
            }
        }
        if (row is not null && rows.Count < FilePreviewBuilder.MaxRows) rows.Add(row);
        return new PreviewBlock(PreviewBlockKind.Table, "", Rows: rows);
    }
}
