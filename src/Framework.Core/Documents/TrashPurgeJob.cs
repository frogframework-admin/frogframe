using Framework.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Framework.Documents;

/// <summary>How long documents stay in the Trash before the retention job deletes them permanently.</summary>
public sealed class TrashRetentionOptions
{
    /// <summary>Days a document stays in the Trash. 0 or less keeps documents until they are deleted by hand.</summary>
    public int RetentionDays { get; init; } = 30;
}

/// <summary>Daily job that permanently deletes documents that have been in the Trash longer than the retention period.</summary>
public sealed class TrashPurgeJob : IScheduledJob
{
    public string Name => "Framework.TrashPurge";
    public string Schedule => "@daily";

    public async Task ExecuteAsync(ScheduledJobContext context, CancellationToken ct)
    {
        var days = context.Services.GetService<TrashRetentionOptions>()?.RetentionDays ?? 30;
        if (days <= 0) return;
        await context.Docs.PurgeExpiredTrashAsync(context.TenantId, context.ScheduledTime.AddDays(-days), ct: ct);
    }
}
