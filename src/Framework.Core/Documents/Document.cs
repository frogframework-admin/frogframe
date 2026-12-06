using Framework.Metadata;

namespace Framework.Documents;

public static class DocStatus
{
    public const int Draft = 0, Submitted = 1, Cancelled = 2;
    public static string Label(int s) => s switch { 0 => "Draft", 1 => "Submitted", 2 => "Cancelled", _ => "?" };
}

public sealed class Document
{
    public required string DocType { get; init; }
    public required string Name { get; init; }
    public required string TenantId { get; init; }
    public required string Owner { get; init; }
    public int DocStatus { get; set; }
    public string? WorkflowState { get; set; }
    public DateTimeOffset Created { get; init; }
    public DateTimeOffset Modified { get; set; }
    public string ModifiedBy { get; set; } = "";
    /// <summary>Version number used for optimistic concurrency.</summary>
    public int Version { get; set; } = 1;
    public int SchemaVersion { get; set; }
    public int? WorkflowVersion { get; set; }
    public string? AmendedFrom { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public string? DeletedBy { get; set; }
    public Dictionary<string, object?> Data { get; set; } = new();
    /// <summary>Transient messages emitted by hooks (e.g. msgprint) during the operation lifecycle.</summary>
    public List<string> TransientMessages { get; } = [];

    public object? Get(string key) => key switch
    {
        StandardFields.Name => Name,
        StandardFields.Owner => Owner,
        StandardFields.DocStatus => (decimal)DocStatus,
        StandardFields.WorkflowState => WorkflowState,
        StandardFields.Created => Created.ToString("yyyy-MM-dd HH:mm:ss"),
        StandardFields.Modified => Modified.ToString("yyyy-MM-dd HH:mm:ss"),
        StandardFields.ModifiedBy => ModifiedBy,
        StandardFields.AmendedFrom => AmendedFrom,
        _ => Data.TryGetValue(key, out var v) ? v : null
    };

    public Document Clone()
    {
        var copy = new Document
        {
            DocType = DocType, Name = Name, TenantId = TenantId, Owner = Owner, DocStatus = DocStatus,
            WorkflowState = WorkflowState, Created = Created, Modified = Modified, ModifiedBy = ModifiedBy,
            Version = Version, SchemaVersion = SchemaVersion, WorkflowVersion = WorkflowVersion,
            AmendedFrom = AmendedFrom, DeletedAt = DeletedAt, DeletedBy = DeletedBy, Data = DeepCopy(Data)
        };
        copy.TransientMessages.AddRange(TransientMessages);
        return copy;
    }

    public static Dictionary<string, object?> DeepCopy(IReadOnlyDictionary<string, object?> src) =>
        src.ToDictionary(kv => kv.Key, kv => kv.Value switch
        {
            List<Dictionary<string, object?>> rows => (object?)rows.Select(r => DeepCopy(r)).ToList(),
            List<string> names => new List<string>(names), // TableMultiSelect
            _ => kv.Value,
        });
}
