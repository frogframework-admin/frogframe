namespace Framework.Documents;

public sealed record FieldError(string Path, string Message);

/// <summary>Failure of a single row in an atomic batch insert; nothing is persisted.</summary>
public sealed class BatchRowException(int index, Exception inner) : Exception($"Row {index + 1}: {inner.Message}", inner)
{
    public int Index { get; } = index;
}

public sealed class ValidationFailedException(IReadOnlyList<FieldError> errors)
    : Exception(errors.Count == 1 ? errors[0].Message : $"{errors.Count} validation errors")
{
    public IReadOnlyList<FieldError> Errors { get; } = errors;
}

public sealed class DocumentNotFoundException(string docType, string name)
    : Exception($"{docType} '{name}' not found");

public sealed class ConcurrencyException(string name, int expected, int actual)
    : Exception($"Document {name} was modified by another user (expected version {expected}, current version {actual}). Reload and try again.");

public sealed class InvalidPayloadException(string message, IReadOnlyList<string>? fields = null) : Exception(message)
{
    public IReadOnlyList<string> Fields { get; } = fields ?? [];
}

public sealed class InvalidStateException(string message) : Exception(message);

public sealed class LinkedDocumentException(string action, string docType, string name, string linkingDocType, string linkingName, string fieldLabel)
    : Exception($"Cannot {action} {docType} '{name}' because it is linked with {linkingDocType} '{linkingName}' via '{fieldLabel}'")
{
    public string Action { get; } = action;
    public string DocType { get; } = docType;
    public string Name { get; } = name;
    public string LinkingDocType { get; } = linkingDocType;
    public string LinkingName { get; } = linkingName;
    public string FieldLabel { get; } = fieldLabel;
}
