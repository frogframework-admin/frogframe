using System.Text;

namespace Framework.Files;

internal static class TextCsvPreviewParser
{
    internal static (string Text, bool Truncated) DecodeText(byte[] content)
    {
        var start = content.Length >= 3 && content[0] == 0xEF && content[1] == 0xBB && content[2] == 0xBF ? 3 : 0;
        // Decoding at most 4 bytes per char covers MaxTextChars; invalid UTF-8 falls back to Latin-1.
        var take = (int)Math.Min(content.Length - start, (long)FilePreviewBuilder.MaxTextChars * 4);
        string text;
        try { text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content, start, take); }
        catch (DecoderFallbackException) when (take < content.Length - start)
        {
            // The cut may split a multi-byte character: decode leniently.
            text = Encoding.UTF8.GetString(content, start, take);
        }
        catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(content, start, take); }
        var truncated = take < content.Length - start;
        if (text.Length > FilePreviewBuilder.MaxTextChars) { text = text[..FilePreviewBuilder.MaxTextChars]; truncated = true; }
        return (text.Replace("\r\n", "\n"), truncated);
    }

    /// <summary>RFC 4180 CSV with the delimiter (comma, semicolon or tab) guessed from the first line.</summary>
    internal static PreviewSheet ReadCsv(string text, bool alreadyTruncated = false)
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
        if (rows.Count < FilePreviewBuilder.MaxRows && (cell.Length > 0 || row.Count > 0)) { row.Add(Cell(cell)); AddRow(rows, row); }
        return new PreviewSheet("CSV", rows, truncated);
    }

    internal static string Clip(string value) => value.Length > FilePreviewBuilder.MaxCellChars ? value[..FilePreviewBuilder.MaxCellChars] + "…" : value;

    private static bool AddRow(List<IReadOnlyList<string>> rows, List<string> row)
    {
        if (rows.Count >= FilePreviewBuilder.MaxRows) return false;
        if (row.Count == 1 && row[0].Length == 0) return true;
        rows.Add(row.Count > FilePreviewBuilder.MaxColumns ? row.Take(FilePreviewBuilder.MaxColumns).ToList() : row);
        return true;
    }

    private static string Cell(StringBuilder value) => Clip(value.ToString());
}
