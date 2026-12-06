using System.IO.Compression;
using System.Xml;

namespace Framework.Files;

internal static class XlsxPreviewParser
{
    internal static List<PreviewSheet> Read(byte[] content)
    {
        using var zip = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
        var shared = new List<string>();
        using (var reader = OpenXmlPreviewXml.OpenPart(zip, "xl/sharedStrings.xml"))
        {
            while (reader is not null && reader.Read())
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "si" && reader.NamespaceURI == OpenXmlPreviewXml.SheetNs)
                    shared.Add(TextCsvPreviewParser.Clip(OpenXmlPreviewXml.InnerText(reader, "t", OpenXmlPreviewXml.SheetNs)));
        }

        var rels = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var reader = OpenXmlPreviewXml.OpenPart(zip, "xl/_rels/workbook.xml.rels"))
        {
            while (reader is not null && reader.Read())
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Relationship" && reader.NamespaceURI == OpenXmlPreviewXml.PkgRelNs
                    && reader.GetAttribute("Id") is { } id && reader.GetAttribute("Target") is { } target)
                    rels[id] = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
        }

        var sheets = new List<(string Name, string Path)>();
        using (var reader = OpenXmlPreviewXml.OpenPart(zip, "xl/workbook.xml") ?? throw new InvalidDataException("Not a workbook."))
        {
            while (reader.Read())
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "sheet" && reader.NamespaceURI == OpenXmlPreviewXml.SheetNs
                    && reader.GetAttribute("id", OpenXmlPreviewXml.RelNs) is { } rid && rels.TryGetValue(rid, out var path))
                    sheets.Add((reader.GetAttribute("name") ?? path, path));
        }

        var result = new List<PreviewSheet>();
        foreach (var (name, path) in sheets.Take(FilePreviewBuilder.MaxSheets))
        {
            using var reader = OpenXmlPreviewXml.OpenPart(zip, path);
            if (reader is null) continue;
            result.Add(ReadWorksheet(reader, name, shared));
        }
        return result;
    }

    internal static int? ColumnIndex(string? cellRef)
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

    private static PreviewSheet ReadWorksheet(XmlReader reader, string name, List<string> shared)
    {
        var rows = new List<IReadOnlyList<string>>();
        var truncated = false;
        var nextRow = 1;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != OpenXmlPreviewXml.SheetNs || reader.LocalName != "row") continue;
            var rowNo = int.TryParse(reader.GetAttribute("r"), out var r) ? r : nextRow;
            // Keep short runs of empty rows between filled ones so the layout matches the sheet.
            if (rowNo - nextRow is > 0 and <= 3)
                while (nextRow < rowNo && rows.Count < FilePreviewBuilder.MaxRows) { rows.Add([]); nextRow++; }
            nextRow = rowNo + 1;
            if (rows.Count >= FilePreviewBuilder.MaxRows) { truncated = true; break; }

            var cells = new SortedDictionary<int, string>();
            var nextCol = 0;
            var col = 0;
            string? type = null;
            var raw = new System.Text.StringBuilder();
            var inline = new System.Text.StringBuilder();
            var textDepth = -1;
            var target = raw;
            foreach (var node in OpenXmlPreviewXml.Children(reader))
            {
                switch (node.NodeType)
                {
                    case XmlNodeType.Element when node.NamespaceURI == OpenXmlPreviewXml.SheetNs && node.LocalName == "c":
                        col = ColumnIndex(node.GetAttribute("r")) ?? nextCol;
                        nextCol = col + 1;
                        type = node.GetAttribute("t");
                        raw.Clear(); inline.Clear();
                        if (node.IsEmptyElement) break;
                        break;
                    case XmlNodeType.Element when node.NamespaceURI == OpenXmlPreviewXml.SheetNs && node.LocalName is "v" or "t" && !node.IsEmptyElement:
                        textDepth = node.Depth;
                        target = node.LocalName == "v" ? raw : inline;
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace when textDepth >= 0:
                        target.Append(node.Value);
                        break;
                    case XmlNodeType.EndElement when node.Depth == textDepth:
                        textDepth = -1;
                        break;
                    case XmlNodeType.EndElement when node.NamespaceURI == OpenXmlPreviewXml.SheetNs && node.LocalName == "c":
                        var value = CellValue(type, raw.ToString(), inline.ToString(), shared);
                        if (col >= FilePreviewBuilder.MaxColumns) truncated = true;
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
        "inlineStr" => TextCsvPreviewParser.Clip(inline),
        "b" => raw == "1" ? "TRUE" : "FALSE",
        _ => TextCsvPreviewParser.Clip(raw),
    };
}
