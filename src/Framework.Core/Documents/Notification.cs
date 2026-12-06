namespace Framework.Documents;

public sealed record Notification(Guid Id, string TenantId, string UserId, string Subject, string Body,
    string? DocType, string? DocName, DateTimeOffset At, bool Read = false);
