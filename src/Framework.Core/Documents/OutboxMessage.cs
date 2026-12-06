namespace Framework.Documents;

public sealed class OutboxMessage
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string TenantId { get; init; }
    public required string Type { get; init; }
    public required Dictionary<string, string?> Payload { get; init; }
    /// <summary>Idempotency key that prevents duplicate side effects when processing is retried.</summary>
    public required string IdempotencyKey { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Attempts { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public string? LastError { get; set; }
    public bool DeadLettered { get; set; }
}
