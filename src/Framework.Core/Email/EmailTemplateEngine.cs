using System.Reflection;
using System.Text.RegularExpressions;

namespace Framework.Email;

public static class EmailTemplateEngine
{
    private static readonly Regex VariableRegex = new(@"\{\{\s*([a-zA-Z0-9_.-]+)\s*\}\}", RegexOptions.Compiled);

    public static string Render(string template, IReadOnlyDictionary<string, string?> variables)
    {
        if (string.IsNullOrEmpty(template)) return "";

        return VariableRegex.Replace(template, match =>
        {
            var key = match.Groups[1].Value;
            if (variables.TryGetValue(key, out var val) && val is not null)
                return val;
            return "";
        });
    }

    public static string Render(string template, object model)
    {
        if (string.IsNullOrEmpty(template) || model is null) return "";

        var dict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (model is IDictionary<string, object?> d)
        {
            foreach (var kvp in d)
                dict[kvp.Key] = kvp.Value?.ToString();
        }
        else
        {
            foreach (var prop in model.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (prop.CanRead)
                    dict[prop.Name] = prop.GetValue(model)?.ToString();
            }
        }
        return Render(template, dict);
    }
}
