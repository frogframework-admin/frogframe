using System.IO.Compression;
using System.Xml;

namespace Framework.Files;

internal static class OpenXmlPreviewXml
{
    internal const string WordNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    internal const string SheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    internal const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    internal const string PkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    internal const long MaxXmlPartBytes = 25 * 1024 * 1024;

    private static XmlReaderSettings XmlSettings => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreWhitespace = false,
        MaxCharactersInDocument = MaxXmlPartBytes,
    };

    internal static XmlReader? OpenPart(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path.TrimStart('/'));
        if (entry is null) return null;
        if (entry.Length > MaxXmlPartBytes) throw new InvalidDataException($"Part {path} is too large to preview.");
        return XmlReader.Create(entry.Open(), XmlSettings);
    }

    /// <summary>
    /// The nodes inside the element the reader is on (nothing for an empty element). The reader ends on its end tag.
    /// Callers only inspect the current node, they never advance the reader themselves.
    /// </summary>
    internal static IEnumerable<XmlReader> Children(XmlReader reader)
    {
        if (reader.IsEmptyElement) yield break;
        var depth = reader.Depth;
        while (reader.Read() && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
            yield return reader;
    }

    /// <summary>Concatenated text of the descendant elements named <paramref name="textElement"/> (reader on the start element).</summary>
    internal static string InnerText(XmlReader reader, string textElement, string ns)
    {
        var sb = new System.Text.StringBuilder();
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
}
