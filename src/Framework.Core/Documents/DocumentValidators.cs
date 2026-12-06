using Framework.Metadata;

namespace Framework.Documents;

public interface IFieldValidator
{
    string Name { get; }
    string? Validate(object? value, CompiledField field);
}

public interface IValidatorRegistry
{
    bool TryGet(string name, out IFieldValidator validator);
}

public sealed class ValidatorRegistry(IEnumerable<IFieldValidator> validators) : IValidatorRegistry
{
    private readonly Dictionary<string, IFieldValidator> _map = validators.ToDictionary(v => v.Name);
    public bool TryGet(string name, out IFieldValidator validator) => _map.TryGetValue(name, out validator!);
}
