using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;

namespace Framework.Documents;

public enum DocumentOperation { Insert, Update, Submit, Cancel, Delete, Transition, Amend }

public sealed class DocumentContext
{
    public required CompiledDocType Meta { get; init; }
    public required Document Doc { get; init; }
    public Document? Previous { get; init; }
    public required UserContext User { get; init; }
    public required DocumentOperation Operation { get; init; }
    public required IDocumentLookup Lookup { get; init; }
    public string? Comment { get; init; }
    public List<FieldError> Errors { get; } = [];
    /// <summary>Transient non-fatal notification messages emitted during document operations.</summary>
    public List<string> Messages { get; } = [];
    /// <summary>Domain events to be written to the outbox in the same transaction.</summary>
    public List<OutboxMessage> Events { get; } = [];
    public List<IUnitOfWorkExtension> Extensions { get; } = [];

    public void AddError(string path, string message) => Errors.Add(new FieldError(path, message));
    public void AddMessage(string message) => Messages.Add(message);
}

/// <summary>Tenant-scoped read access provided to handlers without crossing tenant boundaries.</summary>
public interface IDocumentLookup
{
    Task<Document?> GetAsync(string docType, string name, CancellationToken ct = default);
}

public interface IDocumentHandler
{
    string DocType { get; }
}

// Optional hooks are separated into small interfaces with a virtual base class, as described in RFC §6.
public interface IBeforeValidate : IDocumentHandler { Task BeforeValidateAsync(DocumentContext ctx, CancellationToken ct); }
public interface IValidateDocument : IDocumentHandler { Task ValidateAsync(DocumentContext ctx, CancellationToken ct); }
public interface IBeforeSave : IDocumentHandler { Task BeforeSaveAsync(DocumentContext ctx, CancellationToken ct); }
public interface IAfterSave : IDocumentHandler { Task AfterSaveAsync(DocumentContext ctx, CancellationToken ct); }
public interface IBeforeSubmit : IDocumentHandler { Task BeforeSubmitAsync(DocumentContext ctx, CancellationToken ct); }
public interface IBeforeCancel : IDocumentHandler { Task BeforeCancelAsync(DocumentContext ctx, CancellationToken ct); }

public abstract class DocumentHandlerBase : IBeforeValidate, IValidateDocument, IBeforeSave, IAfterSave, IBeforeSubmit, IBeforeCancel
{
    public abstract string DocType { get; }
    public virtual Task BeforeValidateAsync(DocumentContext ctx, CancellationToken ct) => Task.CompletedTask;
    public virtual Task ValidateAsync(DocumentContext ctx, CancellationToken ct) => Task.CompletedTask;
    public virtual Task BeforeSaveAsync(DocumentContext ctx, CancellationToken ct) => Task.CompletedTask;
    /// <summary>Runs inside the unit of work before commit. Do not call external systems here; write an event instead.</summary>
    public virtual Task AfterSaveAsync(DocumentContext ctx, CancellationToken ct) => Task.CompletedTask;
    public virtual Task BeforeSubmitAsync(DocumentContext ctx, CancellationToken ct) => Task.CompletedTask;
    public virtual Task BeforeCancelAsync(DocumentContext ctx, CancellationToken ct) => Task.CompletedTask;
}

public interface IDocumentHandlerRegistry
{
    IEnumerable<T> For<T>(string docType) where T : IDocumentHandler;
}

public sealed class DocumentHandlerRegistry(IEnumerable<IDocumentHandler> handlers) : IDocumentHandlerRegistry
{
    private readonly ILookup<string, IDocumentHandler> _byDocType = handlers.ToLookup(h => h.DocType);
    public IEnumerable<T> For<T>(string docType) where T : IDocumentHandler => _byDocType[docType].OfType<T>();
}
