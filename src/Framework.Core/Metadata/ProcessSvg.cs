using System.Globalization;
using System.Xml.Linq;

namespace Framework.Metadata;

public static partial class ProcessGraph
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

    /// <summary>
    /// Standalone SVG picture of the model (inline styles, no CSS variables), for download, for PNG conversion in the
    /// browser, and for documents. A title band on top carries the process name and a subtitle (code, revision, state).
    /// </summary>
    public static string ToSvg(ProcessDef p, string title, string? subtitle = null)
    {
        const double header = 56;
        var width = Width(p);
        var height = Height(p) + header + 10;
        string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        const string font = "Segoe UI, Helvetica, Arial, sans-serif";
        const string ink = "#1f2937", muted = "#6b7280", line = "#d1d5db";

        var root = new XElement(Svg + "svg",
            new XAttribute("width", F(width)), new XAttribute("height", F(height)),
            new XAttribute("viewBox", $"0 0 {F(width)} {F(height)}"),
            new XAttribute("font-family", font));
        root.Add(new XElement(Svg + "defs",
            new XElement(Svg + "marker", new XAttribute("id", "arrow"), new XAttribute("viewBox", "0 0 10 10"), new XAttribute("refX", "9"), new XAttribute("refY", "5"),
                new XAttribute("markerWidth", "7"), new XAttribute("markerHeight", "7"), new XAttribute("orient", "auto-start-reverse"),
                new XElement(Svg + "path", new XAttribute("d", "M 0 0 L 10 5 L 0 10 z"), new XAttribute("fill", "#4b5563")))));
        root.Add(new XElement(Svg + "rect", new XAttribute("width", "100%"), new XAttribute("height", "100%"), new XAttribute("fill", "#ffffff")));
        root.Add(Text(12, 24, title, 16, ink, "700"));
        if (!string.IsNullOrWhiteSpace(subtitle)) root.Add(Text(12, 43, subtitle!, 11, muted));

        var body = new XElement(Svg + "g", new XAttribute("transform", $"translate(0 {F(header)})"));
        root.Add(body);

        for (var i = 0; i < p.Lanes.Count; i++)
        {
            var top = LaneTop(i);
            body.Add(new XElement(Svg + "rect", Attr("x", 0), Attr("y", top), Attr("width", width), Attr("height", LaneHeight),
                new XAttribute("fill", i % 2 == 0 ? "#ffffff" : "#f9fafb"), new XAttribute("stroke", line)));
            body.Add(new XElement(Svg + "rect", Attr("x", 0), Attr("y", top), Attr("width", LaneHeader), Attr("height", LaneHeight),
                new XAttribute("fill", "#f3f4f6"), new XAttribute("stroke", line)));
            var name = string.IsNullOrWhiteSpace(p.Lanes[i].Name) ? "(unnamed lane)" : p.Lanes[i].Name;
            body.Add(new XElement(Svg + "text", new XAttribute("transform", $"translate({F(LaneHeader / 2 + 4)} {F(top + LaneHeight / 2)}) rotate(-90)"),
                new XAttribute("text-anchor", "middle"), new XAttribute("font-size", "12"), new XAttribute("font-weight", "600"), new XAttribute("fill", ink),
                Clip(name, 22)));
        }

        var byId = p.Nodes.GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var f in p.Flows)
        {
            if (!byId.TryGetValue(f.From, out var a) || !byId.TryGetValue(f.To, out var b)) continue;
            var pts = Waypoints(a, b);
            body.Add(new XElement(Svg + "path", new XAttribute("d", "M " + string.Join(" L ", pts.Select(pt => $"{F(pt.X)} {F(pt.Y)}"))),
                new XAttribute("fill", "none"), new XAttribute("stroke", "#4b5563"), new XAttribute("stroke-width", "1.4"), new XAttribute("marker-end", "url(#arrow)")));
            if (!string.IsNullOrWhiteSpace(f.Label))
            {
                var seg = Enumerable.Range(0, pts.Count - 1).OrderByDescending(i => Math.Abs(pts[i + 1].X - pts[i].X) + Math.Abs(pts[i + 1].Y - pts[i].Y)).First();
                var lx = (pts[seg].X + pts[seg + 1].X) / 2; var ly = (pts[seg].Y + pts[seg + 1].Y) / 2 - 10;
                var label = Clip(f.Label!, 22);
                var w = label.Length * 6.2 + 12;
                body.Add(new XElement(Svg + "rect", Attr("x", lx - w / 2), Attr("y", ly - 9), Attr("width", w), Attr("height", 18), new XAttribute("rx", "4"),
                    new XAttribute("fill", "#ffffff"), new XAttribute("stroke", line)));
                body.Add(Text(lx, ly + 4, label, 10.5, ink, anchor: "middle"));
            }
        }

        foreach (var n in p.Nodes)
        {
            var (w, h) = Size(n.Kind);
            double cx = n.X + w / 2, cy = n.Y + h / 2;
            switch (n.Kind)
            {
                case ProcessKinds.Start:
                case ProcessKinds.End:
                    var end = n.Kind == ProcessKinds.End;
                    body.Add(new XElement(Svg + "circle", Attr("cx", cx), Attr("cy", cy), Attr("r", w / 2),
                        new XAttribute("fill", end ? "#fef2f2" : "#f0fdf4"), new XAttribute("stroke", end ? "#dc2626" : "#16a34a"), new XAttribute("stroke-width", end ? "4" : "2")));
                    if (!string.IsNullOrWhiteSpace(n.Name)) body.Add(Text(cx, n.Y + h + 14, Clip(n.Name, 22), 11, ink, anchor: "middle"));
                    break;
                case ProcessKinds.Exclusive:
                case ProcessKinds.Parallel:
                    body.Add(new XElement(Svg + "polygon", new XAttribute("points", $"{F(cx)},{F(n.Y)} {F(n.X + w)},{F(cy)} {F(cx)},{F(n.Y + h)} {F(n.X)},{F(cy)}"),
                        new XAttribute("fill", "#fffbeb"), new XAttribute("stroke", "#d97706"), new XAttribute("stroke-width", "1.6")));
                    var mark = n.Kind == ProcessKinds.Exclusive
                        ? $"M {F(cx - 8)} {F(cy - 8)} L {F(cx + 8)} {F(cy + 8)} M {F(cx + 8)} {F(cy - 8)} L {F(cx - 8)} {F(cy + 8)}"
                        : $"M {F(cx)} {F(cy - 11)} L {F(cx)} {F(cy + 11)} M {F(cx - 11)} {F(cy)} L {F(cx + 11)} {F(cy)}";
                    body.Add(new XElement(Svg + "path", new XAttribute("d", mark), new XAttribute("stroke", ink), new XAttribute("stroke-width", "3"),
                        new XAttribute("stroke-linecap", "round"), new XAttribute("fill", "none")));
                    if (!string.IsNullOrWhiteSpace(n.Name)) body.Add(Text(cx, n.Y - 6, Clip(n.Name, 26), 11, ink, anchor: "middle"));
                    break;
                default:
                    body.Add(new XElement(Svg + "rect", Attr("x", n.X), Attr("y", n.Y), Attr("width", w), Attr("height", h), new XAttribute("rx", "10"),
                        new XAttribute("fill", "#ffffff"), new XAttribute("stroke", "#2563eb"), new XAttribute("stroke-width", "1.6")));
                    if (n.Kind == ProcessKinds.Task && n.TaskType is { } tt)
                        body.Add(Text(n.X + 6, n.Y + 12, TaskTypeTag(tt), 8.5, muted, "700"));
                    var lines = WrapLabel(n.Name, 17, 3);
                    var first = cy - (lines.Count - 1) * 7 + 4;
                    for (var li = 0; li < lines.Count; li++) body.Add(Text(cx, first + li * 14, lines[li], 11.5, ink, "600", "middle"));
                    if (n.Kind == ProcessKinds.Subprocess)
                    {
                        body.Add(new XElement(Svg + "rect", Attr("x", cx - 6), Attr("y", n.Y + h - 14), Attr("width", 12), Attr("height", 12),
                            new XAttribute("fill", "#ffffff"), new XAttribute("stroke", ink)));
                        body.Add(new XElement(Svg + "path", new XAttribute("d", $"M {F(cx - 3)} {F(n.Y + h - 8)} L {F(cx + 3)} {F(n.Y + h - 8)} M {F(cx)} {F(n.Y + h - 11)} L {F(cx)} {F(n.Y + h - 5)}"),
                            new XAttribute("stroke", ink), new XAttribute("stroke-width", "1.4")));
                    }
                    break;
            }
        }
        return root.ToString(SaveOptions.DisableFormatting);

        XAttribute Attr(string name, double v) => new(name, F(v));
        XElement Text(double x, double y, string content, double size, string fill, string? weight = null, string? anchor = null)
        {
            var t = new XElement(Svg + "text", Attr("x", x), Attr("y", y), new XAttribute("font-size", F(size)), new XAttribute("fill", fill), content);
            if (weight is not null) t.Add(new XAttribute("font-weight", weight));
            if (anchor is not null) t.Add(new XAttribute("text-anchor", anchor));
            return t;
        }
    }

    public static string TaskTypeTag(string taskType) => taskType switch
    {
        ProcessTaskTypes.User => "USER", ProcessTaskTypes.Service => "SYSTEM", ProcessTaskTypes.Manual => "MANUAL", _ => taskType.ToUpperInvariant(),
    };

    /// <summary>Word wrap for step labels: at most <paramref name="maxLines"/> lines, the last one ellipsized.</summary>
    public static List<string> WrapLabel(string? text, int width, int maxLines)
    {
        var words = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var current = "";
        foreach (var word in words)
        {
            var w = word.Length > width ? word[..(width - 1)] + "…" : word;
            if (current.Length == 0) current = w;
            else if (current.Length + 1 + w.Length <= width) current += " " + w;
            else { lines.Add(current); current = w; }
        }
        if (current.Length > 0) lines.Add(current);
        if (lines.Count > maxLines)
        {
            lines = lines.Take(maxLines).ToList();
            var last = lines[^1];
            lines[^1] = (last.Length >= width ? last[..(width - 1)] : last) + "…";
        }
        return lines.Count == 0 ? [""] : lines;
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
