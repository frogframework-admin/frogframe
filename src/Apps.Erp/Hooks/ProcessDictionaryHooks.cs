using Framework.Documents;
using Framework.Hooks;
using Framework.Metadata;
using Framework.Persistence;

namespace Apps.Erp.Hooks;

public sealed class ProcessDictionaryEntry { }

/// <summary>
/// Loads a tenant's modeling conventions (ProcessModelingSettings) and process dictionary for
/// <see cref="ProcessGraph.Check"/>. Reads the store directly: conventions apply to everyone who saves a model,
/// whatever they may read themselves.
/// </summary>
public sealed class ProcessConventionsService(IDocumentStore store)
{
    public const string SettingsDocType = "ProcessModelingSettings";
    public const string DictionaryDocType = "ProcessDictionaryEntry";
    public const int MaxDictionaryEntries = 5000;

    public async Task<ProcessConventions> LoadAsync(string tenant, CancellationToken ct = default)
    {
        var m = new Masters(store, tenant);
        var s = await m.SingleAsync(SettingsDocType, ct);
        var entries = await m.QueryAsync(DictionaryDocType, [], ct, "entry_name", "asc", MaxDictionaryEntries);
        return new ProcessConventions
        {
            RequireTaskType = s.Bool("require_task_type"),
            RequireTaskSystem = s.Bool("require_task_system"),
            RequireTaskDocumentation = s.Bool("require_task_documentation"),
            RequireLaneFromDictionary = s.Bool("require_lane_from_dictionary"),
            RequireDecisionLabels = s.Bool("require_decision_labels"),
            RequireEventNames = s.Bool("require_event_names"),
            MaxSteps = (int)Math.Max(0m, s.Dec("max_steps")),
            Dictionary = entries.ToDictionary(e => e.Name, Item, StringComparer.Ordinal),
        };
    }

    public static ProcessDictionaryItem Item(Document e) => new(
        e.Name,
        e.Data.Str("entry_name") ?? e.Name,
        e.Data.Str("entry_type") ?? ProcessDictionaryTypes.Role,
        e.Data.GetValueOrDefault("is_active") is not false);
}

/// <summary>
/// Process dictionary entries: one name per type, the linked DocType must exist, and an entry still used by a
/// process model cannot be deleted (deactivate it instead).
/// </summary>
public sealed class ProcessDictionaryEntryHook(IDocumentStore store, IMetadataProvider metadata)
    : IBeforeValidate<ProcessDictionaryEntry>, IBeforeDelete<ProcessDictionaryEntry>
{
    public async Task BeforeValidateAsync(HookContext c, CancellationToken ct)
    {
        var d = c.Doc.Data;
        var errors = new Errors();
        var name = d.Str("entry_name")?.Trim();
        var type = d.Str("entry_type");
        if (name is not null) d["entry_name"] = name;
        if (type is not null && !ProcessDictionaryTypes.All.Contains(type))
            errors.Add("entry_type", $"Unknown type '{type}'");

        if (name is not null && type is not null)
        {
            var same = await new Masters(store, c.Doc.TenantId).QueryAsync(ProcessConventionsService.DictionaryDocType,
                [new FilterClause("entry_type", "=", type)], ct, take: ProcessConventionsService.MaxDictionaryEntries);
            var clash = same.FirstOrDefault(e => e.Name != c.Doc.Name && string.Equals(e.Data.Str("entry_name"), name, StringComparison.OrdinalIgnoreCase));
            if (clash is not null)
                errors.Add("entry_name", $"{type} \"{name}\" already exists ({clash.Name})");
        }

        if (d.Str("linked_doctype") is { } dt)
        {
            d["linked_doctype"] = dt.Trim();
            if (!metadata.Current.TryGet(dt.Trim(), out _))
                errors.Add("linked_doctype", $"DocType '{dt}' does not exist");
        }
        errors.ThrowIfAny();
    }

    public async Task BeforeDeleteAsync(HookContext c, CancellationToken ct)
    {
        var users = await new Masters(store, c.Doc.TenantId).QueryAsync("ProcessModel",
            [new FilterClause("dictionary_refs", "like", ProcessGraph.ReferenceToken(c.Doc.Name))], ct, take: 6);
        if (users.Count > 0)
            throw Errors.One("entry_name",
                $"Used by process model(s) {string.Join(", ", users.Take(5).Select(u => u.Name))}{(users.Count > 5 ? ", …" : "")}. Deactivate the entry instead, or remove it from those models first");
    }
}
