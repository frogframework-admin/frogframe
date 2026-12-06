namespace Framework.Documents;

public sealed record FieldChange(string Field, string? Old, string? New, int PermLevel = 0);

public sealed record AuditEntry
{
    public long Id { get; init; }
    public required string TenantId { get; init; }
    public required string DocType { get; init; }
    public required string DocName { get; init; }
    public required string Action { get; init; }
    public required string Actor { get; init; }
    public required DateTimeOffset At { get; init; }
    public IReadOnlyList<FieldChange> Changes { get; init; } = [];
    public string? Comment { get; init; }
    public string? FromState { get; init; }
    public string? ToState { get; init; }
    public int? WorkflowVersion { get; init; }
    public int SchemaVersion { get; init; }
}
