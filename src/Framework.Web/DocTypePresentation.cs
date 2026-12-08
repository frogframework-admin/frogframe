namespace Framework.Web;

/// <summary>
/// How an application wants its DocTypes presented in navigation and global search when the menu does not say:
/// the sidebar/search icon and the rank among the DocTypes searched live by the awesomebar (higher first, default 10).
/// The framework has no defaults of its own; the ERP registers its master data and transactions.
/// Register at startup; registering a DocType again replaces its values.
/// </summary>
public static class DocTypePresentation
{
    public const string DefaultIcon = "file-text";
    public const int DefaultSearchPriority = 10;

    private static readonly object Gate = new();
    private static Dictionary<string, string> _icons = new(StringComparer.Ordinal);
    private static Dictionary<string, int> _priorities = new(StringComparer.Ordinal);

    /// <summary>Lucide icon for DocTypes, e.g. <c>("Employee", "users")</c>.</summary>
    public static void RegisterIcons(IEnumerable<(string DocType, string Icon)> icons)
    {
        lock (Gate)
        {
            var map = new Dictionary<string, string>(_icons, StringComparer.Ordinal);
            foreach (var (docType, icon) in icons) map[docType] = icon;
            _icons = map;
        }
    }

    /// <summary>Global search rank of DocTypes, e.g. <c>("Customer", 100)</c>.</summary>
    public static void RegisterSearchPriorities(IEnumerable<(string DocType, int Priority)> priorities)
    {
        lock (Gate)
        {
            var map = new Dictionary<string, int>(_priorities, StringComparer.Ordinal);
            foreach (var (docType, priority) in priorities) map[docType] = priority;
            _priorities = map;
        }
    }

    public static string IconFor(string docType) => _icons.GetValueOrDefault(docType, DefaultIcon);

    public static int SearchPriorityOf(string docType) => _priorities.GetValueOrDefault(docType, DefaultSearchPriority);

    /// <summary>Test support: forgets every registration.</summary>
    public static void ResetRegistrations()
    {
        lock (Gate)
        {
            _icons = new(StringComparer.Ordinal);
            _priorities = new(StringComparer.Ordinal);
        }
    }
}
