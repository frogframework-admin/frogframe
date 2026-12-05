using Microsoft.Extensions.Configuration;

namespace Framework.Web;

/// <summary>
/// Configuration section <c>Ui</c> controlling UI pagination defaults.
/// </summary>
public sealed class UiOptions
{
    public const string SectionName = "Ui";

    /// <summary>Number of mention items loaded per page on <c>/mentions</c>.</summary>
    public int MentionsPageSize { get; set; } = 20;

    /// <summary>Number of task items loaded per page on <c>/tasks</c>.</summary>
    public int TasksPageSize { get; set; } = 20;

    /// <summary>Number of entries loaded per page in the Form History &amp; Comments tab.</summary>
    public int HistoryCommentsPageSize { get; set; } = 10;

    /// <summary>Number of entries shown per page in the Home "Who is away" panel.</summary>
    public int WhoIsAwayPageSize { get; set; } = 5;

    /// <summary>Number of entries shown per page in the Home "1:1 check-ins due" panel.</summary>
    public int CheckInsDuePageSize { get; set; } = 5;

    /// <summary>Number of entries shown per page in the Home "My team today" panel.</summary>
    public int MyTeamPageSize { get; set; } = 5;

    public static UiOptions From(IConfiguration? configuration)
    {
        var options = new UiOptions();
        configuration?.GetSection(SectionName).Bind(options);
        if (options.MentionsPageSize < 1) options.MentionsPageSize = 20;
        if (options.TasksPageSize < 1) options.TasksPageSize = 20;
        if (options.HistoryCommentsPageSize < 1) options.HistoryCommentsPageSize = 10;
        if (options.WhoIsAwayPageSize < 1) options.WhoIsAwayPageSize = 5;
        if (options.CheckInsDuePageSize < 1) options.CheckInsDuePageSize = 5;
        if (options.MyTeamPageSize < 1) options.MyTeamPageSize = 5;
        return options;
    }
}
