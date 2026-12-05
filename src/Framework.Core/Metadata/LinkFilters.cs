using System.Globalization;
using System.Text.Json;
using Framework.Documents;
using Framework.Expressions;
using Framework.Persistence;

namespace Framework.Metadata;

/// <summary>Evaluasi filter Link statis: dipakai validasi server, pencarian Link, dan lookup dialog.</summary>
public static class LinkFilters
{
    public static readonly IReadOnlySet<string> Ops = new HashSet<string> { "=", "!=", "in" };

    public static object? ToValue(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => e.GetDecimal(),
        JsonValueKind.Array => e.EnumerateArray().Select(ToValue).ToList(),
        _ => null,
    };

    private static object? Actual(Document doc, string field) =>
        doc.Get(field);

    public static bool Matches(Document doc, LinkFilterDef f, IReadOnlyDictionary<string, object?>? contextData = null)
    {
        var actual = Actual(doc, f.Field);
        if (!TryResolveExpected(f.Value, contextData, out var expected)) return true;
        return f.Op switch
        {
            "=" => Values.AreEqual(actual, expected),
            "!=" => !Values.AreEqual(actual, expected),
            "in" => expected is IEnumerable<object?> list && list.Any(x => Values.AreEqual(actual, x)),
            _ => false,
        };
    }

    public static string Describe(LinkFilterDef f) =>
        $"{f.Field} {f.Op} {(f.Value.ValueKind == JsonValueKind.Undefined ? "" : f.Value.GetRawText())}";

    public static IReadOnlyList<FilterClause> ToClauses(IEnumerable<LinkFilterDef> filters, IReadOnlyDictionary<string, object?>? contextData = null)
    {
        var list = new List<FilterClause>();
        foreach (var f in filters)
        {
            if (TryResolveExpected(f.Value, contextData, out var expected))
                list.Add(new FilterClause(f.Field, f.Op, expected));
        }
        return list;
    }

    private static bool TryResolveExpected(JsonElement raw, IReadOnlyDictionary<string, object?>? contextData, out object? expected)
    {
        expected = ToValue(raw);
        if (expected is string s && s.StartsWith('$') && s.Length > 1)
        {
            var field = s[1..];
            if (contextData is null || !contextData.TryGetValue(field, out var val) || val is null || (val is string vs && string.IsNullOrWhiteSpace(vs)))
            {
                expected = null;
                return false;
            }
            expected = val;
        }
        return true;
    }
}
