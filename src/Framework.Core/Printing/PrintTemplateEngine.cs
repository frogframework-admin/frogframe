using System.Collections;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Framework.Documents;
using Framework.Security;

namespace Framework.Printing;

/// <summary>Pre-built custom print format preset offered in the Print Designer for a DocType.</summary>
public sealed record PrintPreset(
    string Id,
    string DocType,
    string Name,
    string Description,
    string Html,
    string? Css = null,
    string Paper = "A4",
    bool Landscape = false,
    bool ShowLetterhead = false);

/// <summary>Documentation entry for a template variable shown in the Print Designer reference panel.</summary>
public sealed record PrintVariableDoc(string Variable, string Description);

/// <summary>
/// Supplies enriched, domain-specific template variables, synthetic preview data, and starter presets
/// for a specific DocType when rendering custom HTML print formats.
/// </summary>
public interface IPrintContextEnricher
{
    string DocType { get; }
    IReadOnlyList<PrintVariableDoc> Variables { get; }
    IReadOnlyList<PrintPreset> Presets { get; }
    Task<IReadOnlyDictionary<string, object?>> EnrichAsync(UserContext user, Document doc, CancellationToken ct = default);
    IReadOnlyDictionary<string, object?> SampleContext();
}

/// <summary>
/// Sandboxed, zero-code-execution Mustache/Handlebars-lite template engine and HTML/CSS security validator
/// for custom document print formats rendered to browser print views and headless Chromium PDFs.
/// Every interpolated value is HTML-encoded automatically; dangerous tags, event handlers, and external URLs are rejected.
/// </summary>
public static partial class PrintTemplateEngine
{
    public const int MaxHtmlLength = 64_000;
    public const int MaxCssLength = 24_000;
    private const int MaxLoopIterations = 2_000;
    private static readonly CultureInfo IdCulture = CultureInfo.GetCultureInfo("id-ID");

    [GeneratedRegex(@"<\s*/?\s*(script|iframe|frame|frameset|object|embed|applet|meta|base|link|form|input|button|textarea|select|video|audio|source|portal)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BlockedTagRegex();

    [GeneratedRegex(@"\bon[a-z0-9_]+\s*=|\bsrcdoc\s*=|\bformaction\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BlockedAttrRegex();

    [GeneratedRegex(@"\b(?:src|href|xlink:href|action)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlAttrRegex();

    [GeneratedRegex(@"@import\b|expression\s*\(|javascript\s*:|vbscript\s*:|<\s*/?\s*style\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BlockedCssRegex();

    [GeneratedRegex(@"url\s*\(\s*(?:""([^""]*)""|'([^']*)'|([^)]*))\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CssUrlRegex();

    [GeneratedRegex(@"^data:image/(png|jpeg|webp|svg\+xml);base64,[A-Za-z0-9+/=\s]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SafeDataImageRegex();

    [GeneratedRegex(@"\{\{\s*(#[a-zA-Z]+|/[a-zA-Z]+|else)\b([^}]*)\}\}|\{\{([^}]+)\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();

    /// <summary>Validates HTML safety, CSS safety, and template block syntax.</summary>
    public static IReadOnlyList<string> Validate(string? html, string? css)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(html))
        {
            errors.Add("Custom HTML template is required when Custom HTML mode is enabled.");
            return errors;
        }
        if (html.Length > MaxHtmlLength)
            errors.Add($"Custom HTML template cannot exceed {MaxHtmlLength:N0} characters.");
        if (css is { Length: > MaxCssLength })
            errors.Add($"Custom CSS cannot exceed {MaxCssLength:N0} characters.");

        ValidateSafeHtml(html, errors);
        if (!string.IsNullOrWhiteSpace(css))
            ValidateSafeCss(css, errors);
        ValidateSyntax(html, errors);
        return errors;
    }

    public static void ValidateSafeHtml(string html, List<string> errors)
    {
        if (BlockedTagRegex().Match(html) is { Success: true } tagMatch)
            errors.Add($"HTML tag '{tagMatch.Groups[1].Value}' is not allowed in print templates.");

        if (BlockedAttrRegex().Match(html) is { Success: true } attrMatch)
            errors.Add($"HTML attribute '{attrMatch.Value.Trim()}' is not allowed in print templates.");

        foreach (Match m in UrlAttrRegex().Matches(html))
        {
            var raw = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).Trim();
            if (!IsSafeTemplateUrl(raw))
            {
                errors.Add($"External or unsafe URL '{Truncate(raw, 40)}' is not allowed in print templates (only inline data:image or template variables are permitted).");
                break;
            }
        }

        // Check inline style="..." for unsafe url(...)
        foreach (Match m in CssUrlRegex().Matches(html))
        {
            var raw = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).Trim();
            if (!IsSafeTemplateUrl(raw))
            {
                errors.Add($"External or unsafe CSS url('{Truncate(raw, 40)}') is not allowed in print templates.");
                break;
            }
        }
    }

    public static void ValidateSafeCss(string css, List<string> errors)
    {
        if (BlockedCssRegex().Match(css) is { Success: true } m)
            errors.Add($"CSS construct '{m.Value.Trim()}' is not allowed in print styles.");

        foreach (Match u in CssUrlRegex().Matches(css))
        {
            var raw = (u.Groups[1].Success ? u.Groups[1].Value : u.Groups[2].Success ? u.Groups[2].Value : u.Groups[3].Value).Trim();
            if (!IsSafeTemplateUrl(raw, allowTemplateVar: false))
            {
                errors.Add($"External or unsafe CSS url('{Truncate(raw, 40)}') is not allowed in print styles.");
                break;
            }
        }
    }

    private static bool IsSafeTemplateUrl(string url, bool allowTemplateVar = true)
    {
        if (string.IsNullOrEmpty(url) || url.StartsWith('#')) return true;
        if (allowTemplateVar && url.StartsWith("{{", StringComparison.Ordinal) && url.EndsWith("}}", StringComparison.Ordinal))
            return true;
        return SafeDataImageRegex().IsMatch(url);
    }

    public static void ValidateSyntax(string html, List<string> errors)
    {
        if (html.Contains("{{{", StringComparison.Ordinal))
            errors.Add("Unescaped triple-brace '{{{ ... }}}' tags are not allowed; use '{{ ... }}'.");

        try
        {
            _ = ParseNodes(html);
        }
        catch (FormatException ex)
        {
            errors.Add(ex.Message);
        }
    }

    /// <summary>Renders a validated template against the given context dictionary.</summary>
    public static string Render(string template, IReadOnlyDictionary<string, object?> rootContext)
    {
        if (string.IsNullOrEmpty(template)) return "";
        var nodes = ParseNodes(template);
        var stack = new List<object?> { rootContext };
        var sb = new StringBuilder(template.Length + 512);
        RenderNodes(nodes, stack, sb);
        return sb.ToString();
    }

    /// <summary>Returns CSS only if it passes safety validation; otherwise returns empty string.</summary>
    public static string SanitizeCss(string? css)
    {
        if (string.IsNullOrWhiteSpace(css)) return "";
        var errors = new List<string>();
        ValidateSafeCss(css, errors);
        return errors.Count == 0 ? css : "";
    }

    // ---------------- AST & Parser ----------------

    private abstract record Node;
    private sealed record TextNode(string Text) : Node;
    private sealed record ExprNode(string Path, string? Filter, string? FilterArg) : Node;
    private sealed record BlockNode(string Kind, string Expr, List<Node> Body, List<Node> ElseBody) : Node;

    private sealed class BlockFrame(string kind, string expr)
    {
        public string Kind { get; } = kind;
        public string Expr { get; } = expr;
        public List<Node> Body { get; } = [];
        public List<Node> ElseBody { get; } = [];
        public bool InElse { get; set; }
        public List<Node> CurrentList => InElse ? ElseBody : Body;
    }

    private static List<Node> ParseNodes(string template)
    {
        var root = new List<Node>();
        var stack = new Stack<BlockFrame>();
        List<Node> Target() => stack.Count > 0 ? stack.Peek().CurrentList : root;

        var pos = 0;
        foreach (Match m in TokenRegex().Matches(template))
        {
            if (m.Index > pos)
                Target().Add(new TextNode(template[pos..m.Index]));
            pos = m.Index + m.Length;

            if (m.Groups[1].Success)
            {
                var directive = m.Groups[1].Value;
                var arg = m.Groups[2].Value.Trim();
                if (directive is "#each" or "#if" or "#unless")
                {
                    if (string.IsNullOrWhiteSpace(arg))
                        throw new FormatException($"Template block '{{{{{directive}}}}}' requires a variable name.");
                    stack.Push(new BlockFrame(directive[1..], arg));
                }
                else if (directive == "else")
                {
                    if (stack.Count == 0)
                        throw new FormatException("Unexpected '{{else}}' outside of an {{#if}}, {{#unless}}, or {{#each}} block.");
                    var top = stack.Peek();
                    if (top.InElse)
                        throw new FormatException($"Duplicate '{{{{else}}}}' inside '{{{{#{top.Kind} {top.Expr}}}}}' block.");
                    top.InElse = true;
                }
                else if (directive.StartsWith('/'))
                {
                    var closeKind = directive[1..];
                    if (stack.Count == 0)
                        throw new FormatException($"Unexpected closing tag '{{{{/{closeKind}}}}}' with no matching opening block.");
                    var top = stack.Pop();
                    if (!string.Equals(top.Kind, closeKind, StringComparison.Ordinal))
                        throw new FormatException($"Mismatched closing tag '{{{{/{closeKind}}}}}'; expected '{{{{/{top.Kind}}}}}' for '{{{{#{top.Kind} {top.Expr}}}}}'.");
                    Target().Add(new BlockNode(top.Kind, top.Expr, top.Body, top.ElseBody));
                }
                else
                {
                    throw new FormatException($"Unsupported block directive '{{{{{directive}}}}}'. Supported blocks: #each, #if, #unless.");
                }
            }
            else
            {
                var rawExpr = m.Groups[3].Value.Trim();
                if (string.IsNullOrEmpty(rawExpr)) continue;
                var (path, filter, filterArg) = ParseExpr(rawExpr);
                Target().Add(new ExprNode(path, filter, filterArg));
            }
        }

        if (pos < template.Length)
            Target().Add(new TextNode(template[pos..]));

        if (stack.Count > 0)
        {
            var unclosed = stack.Peek();
            throw new FormatException($"Unclosed block '{{{{#{unclosed.Kind} {unclosed.Expr}}}}}' — missing '{{{{/{unclosed.Kind}}}}}'.");
        }

        return root;
    }

    private static (string Path, string? Filter, string? FilterArg) ParseExpr(string raw)
    {
        var pipeIdx = raw.IndexOf('|');
        if (pipeIdx < 0) return (raw.Trim(), null, null);
        var path = raw[..pipeIdx].Trim();
        var rest = raw[(pipeIdx + 1)..].Trim();
        var colonIdx = rest.IndexOf(':');
        if (colonIdx < 0) return (path, rest.ToLowerInvariant(), null);
        var filter = rest[..colonIdx].Trim().ToLowerInvariant();
        var arg = rest[(colonIdx + 1)..].Trim().Trim('\'', '"');
        return (path, filter, arg);
    }

    // ---------------- Evaluator ----------------

    private static void RenderNodes(List<Node> nodes, List<object?> stack, StringBuilder sb)
    {
        foreach (var node in nodes)
        {
            switch (node)
            {
                case TextNode t:
                    sb.Append(t.Text);
                    break;

                case ExprNode e:
                    var val = Resolve(stack, e.Path);
                    var formatted = FormatValue(val, e.Path, e.Filter, e.FilterArg);
                    sb.Append(WebUtility.HtmlEncode(formatted));
                    break;

                case BlockNode b when b.Kind == "if":
                    RenderNodes(IsTruthy(Resolve(stack, b.Expr)) ? b.Body : b.ElseBody, stack, sb);
                    break;

                case BlockNode b when b.Kind == "unless":
                    RenderNodes(!IsTruthy(Resolve(stack, b.Expr)) ? b.Body : b.ElseBody, stack, sb);
                    break;

                case BlockNode b when b.Kind == "each":
                    var collection = Resolve(stack, b.Expr);
                    if (collection is IEnumerable enumerable and not string and not IDictionary<string, object?>)
                    {
                        var index = 0;
                        foreach (var item in enumerable)
                        {
                            if (index >= MaxLoopIterations) break;
                            var frame = WrapLoopItem(item, index);
                            stack.Add(frame);
                            RenderNodes(b.Body, stack, sb);
                            stack.RemoveAt(stack.Count - 1);
                            index++;
                        }
                        if (index == 0 && b.ElseBody.Count > 0)
                            RenderNodes(b.ElseBody, stack, sb);
                    }
                    else if (b.ElseBody.Count > 0)
                    {
                        RenderNodes(b.ElseBody, stack, sb);
                    }
                    break;
            }
        }
    }

    private static Dictionary<string, object?> WrapLoopItem(object? item, int index)
    {
        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["@index"] = index,
            ["@number"] = index + 1,
            ["this"] = item
        };
        if (item is IReadOnlyDictionary<string, object?> ro)
        {
            foreach (var kv in ro) dict[kv.Key] = kv.Value;
        }
        else if (item is IDictionary<string, object?> rw)
        {
            foreach (var kv in rw) dict[kv.Key] = kv.Value;
        }
        return dict;
    }

    private static object? Resolve(List<object?> stack, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (path is "." or "this")
            return stack[^1] is IReadOnlyDictionary<string, object?> d && d.TryGetValue("this", out var self) ? self : stack[^1];

        var parts = path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;

        // Walk from innermost scope outward to find the first matching root key.
        for (var s = stack.Count - 1; s >= 0; s--)
        {
            if (!TryGetProperty(stack[s], parts[0], out var current))
                continue;
            var ok = true;
            for (var i = 1; i < parts.Length; i++)
            {
                if (!TryGetProperty(current, parts[i], out current))
                {
                    ok = false;
                    break;
                }
            }
            if (ok) return current;
        }
        return null;
    }

    private static bool TryGetProperty(object? target, string key, out object? value)
    {
        if (target is IReadOnlyDictionary<string, object?> ro && ro.TryGetValue(key, out value))
            return true;
        if (target is IDictionary<string, object?> rw && rw.TryGetValue(key, out value))
            return true;
        if (target is IDictionary legacy && legacy.Contains(key))
        {
            value = legacy[key];
            return true;
        }
        value = null;
        return false;
    }

    private static bool IsTruthy(object? val) => val switch
    {
        null => false,
        bool b => b,
        string s => !string.IsNullOrWhiteSpace(s),
        decimal dec => dec != 0m,
        double dbl => dbl != 0d,
        int i => i != 0,
        long l => l != 0L,
        ICollection col => col.Count > 0,
        IEnumerable en => en.Cast<object?>().Any(),
        _ => true
    };

    private static string FormatValue(object? val, string path, string? filter, string? filterArg)
    {
        // Guard: if a data URI variable is interpolated, ensure unsafe schemes cannot slip through.
        if (path.EndsWith("logoDataUri", StringComparison.OrdinalIgnoreCase) && val is string uri && !SafeDataImageRegex().IsMatch(uri))
            return "";

        if (filter == "default")
            return val is null || (val is string ws && string.IsNullOrWhiteSpace(ws)) ? (filterArg ?? "") : ConvertToString(val);

        if (filter == "number")
        {
            var dec = ToDecimal(val);
            return dec.ToString("#,0", IdCulture);
        }

        if (filter == "currency")
        {
            var dec = ToDecimal(val);
            return dec < 0m ? $"-Rp{Math.Abs(dec).ToString("#,0", IdCulture)}" : $"Rp{dec.ToString("#,0", IdCulture)}";
        }

        if (filter == "upper")
            return ConvertToString(val).ToUpperInvariant();

        if (filter == "date")
        {
            var fmt = string.IsNullOrWhiteSpace(filterArg) ? "d MMMM yyyy" : filterArg;
            if (val is DateOnly d) return d.ToString(fmt, IdCulture);
            if (val is DateTimeOffset dto) return dto.ToLocalTime().ToString(fmt, IdCulture);
            if (val is DateTime dt) return dt.ToString(fmt, IdCulture);
            if (val is string ds && DateOnly.TryParse(ds, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                return parsed.ToString(fmt, IdCulture);
        }

        return ConvertToString(val);
    }

    private static decimal ToDecimal(object? val) => val switch
    {
        null => 0m,
        decimal d => d,
        int i => i,
        long l => l,
        double db => (decimal)db,
        float f => (decimal)f,
        string s when decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var p) => p,
        _ => 0m
    };

    private static string ConvertToString(object? val) => val switch
    {
        null => "",
        decimal d => d.ToString("#,0.##", IdCulture),
        DateOnly dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture),
        bool b => b ? "Yes" : "No",
        _ => Convert.ToString(val, CultureInfo.InvariantCulture) ?? ""
    };

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
