using System.Collections.Concurrent;
using System.Text.Json;
using Framework.Documents;
using Framework.Metadata;
using Framework.Security;

namespace Framework.Imports;

// ============================================================================
//  Excel/CSV imports into DocTypes. Each row follows the same pipeline as form entry through DocumentService:
//  permissions, row scope, field permissions, validation, hooks, numbering, initial workflow, audit, and outbox.
// ============================================================================

public sealed class ImportLimits
{
    public int MaxRows { get; set; } = 10_000;
    public long MaxFileBytes { get; set; } = 10 * 1024 * 1024;
}

/// <summary>Maps a file column to a DocType field; null means the column is ignored.</summary>
public sealed class ImportColumn
{
    public int Index { get; init; }
    public string Header { get; init; } = "";
    public string? Field { get; set; }
    public IReadOnlyList<string> Samples { get; init; } = [];
}

public sealed class ImportSheet
{
    public required SheetData Data { get; init; }
    public required List<ImportColumn> Columns { get; init; }
    /// <summary>Index of the import key column linking the main sheet to child-table sheets; -1 when absent.</summary>
    public int KeyColumn { get; init; } = -1;
    public int RowNumber(int dataIndex) => Data.FirstRowNumber + 1 + dataIndex; // Excel row number; the header is FirstRowNumber.
    public IEnumerable<(int Index, object?[] Row)> DataRows() => Data.Rows.Skip(1).Select((row, index) => (index, row))
        .Where(item => item.row.Any(value => value is not null && !(value is string text && text.Trim().Length == 0)));
}

/// <summary>Import wizard state stored in a Blazor circuit or an API request.</summary>
public sealed class ImportSession
{
    public required string DocType { get; init; }
    public required string FileName { get; init; }
    public required ImportSheet Main { get; init; }
    /// <summary>Maps table field names to their child-table sheets.</summary>
    public Dictionary<string, ImportSheet> Children { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
    public int RowCount => Main.DataRows().Count();
}

public sealed record ImportRowResult(int RowNumber, string? Key, bool Ok, IReadOnlyList<string> Errors, string? CreatedName = null);

public sealed record ImportPreview(IReadOnlyList<ImportRowResult> Rows, IReadOnlyList<string> Warnings)
{
    public int Ok => Rows.Count(row => row.Ok);
    public int Failed => Rows.Count(row => !row.Ok);
}

public sealed class ImportLog
{
    public string Id { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string DocType { get; set; } = "";
    public string FileName { get; set; } = "";
    public bool Atomic { get; set; }
    public int Total { get; set; }
    public int Succeeded { get; set; }
    public int Failed { get; set; }
    /// <summary>Names of created documents; up to 1,000 are stored in the log, with the rest available through the audit trail.</summary>
    public List<string> CreatedNames { get; set; } = [];
    public string UserId { get; set; } = "";
    public string UserName { get; set; } = "";
    public DateTimeOffset At { get; set; }
}

public interface IImportLogStore
{
    Task SaveAsync(ImportLog log, CancellationToken ct = default);
    Task<IReadOnlyList<ImportLog>> ListAsync(string tenantId, string docType, int take, CancellationToken ct = default);
}

public sealed class InMemoryImportLogStore : IImportLogStore
{
    private readonly ConcurrentDictionary<string, string> _logs = new();
    public Task SaveAsync(ImportLog log, CancellationToken ct = default) { _logs[log.Id] = JsonSerializer.Serialize(log); return Task.CompletedTask; }
    public Task<IReadOnlyList<ImportLog>> ListAsync(string tenantId, string docType, int take, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ImportLog>>(_logs.Values.Select(json => JsonSerializer.Deserialize<ImportLog>(json)!)
            .Where(log => log.TenantId == tenantId && log.DocType == docType).OrderByDescending(log => log.At).Take(take).ToList());
}

public sealed record ImportExecution(ImportLog Log, IReadOnlyList<ImportRowResult> Rows);

public sealed class DataImportService
{
    public const string KeyHeader = "Import key";
    internal const string LegacyKeyHeader = "Kunci impor";

    private readonly ImportLimits _limits;
    private readonly ImportMetadata _importMetadata;
    private readonly ImportTemplateBuilder _templateBuilder;
    private readonly ImportSessionParser _sessionParser;
    private readonly ImportRowPreparer _rowPreparer;
    private readonly ImportExecutor _executor;

    public DataImportService(
        DocumentService docs,
        IMetadataProvider metadata,
        IPermissionService permissions,
        IImportLogStore logs,
        TimeProvider clock,
        ImportLimits limits)
    {
        _limits = limits;
        _importMetadata = new ImportMetadata(metadata, permissions);
        _templateBuilder = new ImportTemplateBuilder(_importMetadata);
        _sessionParser = new ImportSessionParser(_importMetadata, limits);
        _rowPreparer = new ImportRowPreparer(docs, metadata, _importMetadata, _sessionParser);
        _executor = new ImportExecutor(docs, logs, clock, _importMetadata, _rowPreparer);
    }

    public ImportLimits Limits => _limits;
    public bool CanImport(UserContext user, string docType) => _importMetadata.CanImport(user, docType);
    public IReadOnlyList<CompiledField> Fields(UserContext user, CompiledDocType meta, bool child = false) => _importMetadata.Fields(user, meta, child);
    public IReadOnlyList<(CompiledField Table, CompiledDocType Child)> Tables(UserContext user, CompiledDocType meta) => _importMetadata.Tables(user, meta);
    public static bool IsRequired(CompiledField field) => ImportMetadata.IsRequired(field);
    public byte[] BuildTemplate(UserContext user, string docType) => _templateBuilder.Build(user, docType);
    public ImportSession Open(UserContext user, string docType, string fileName, byte[] file) => _sessionParser.Open(user, docType, fileName, file);
    public IReadOnlyList<string> MissingRequired(UserContext user, ImportSession session) => _sessionParser.MissingRequired(user, session);
    public static string Display(object? value) => ImportValueConverter.Display(value);
    public static bool TryNumber(object? value, out decimal number) => ImportValueConverter.TryNumber(value, out number);

    public Task<ImportPreview> SimulateAsync(UserContext user, ImportSession session, IProgress<int>? progress = null, CancellationToken ct = default) =>
        _executor.SimulateAsync(user, session, progress, ct);

    public Task<ImportExecution> ExecuteAsync(UserContext user, ImportSession session, bool atomic, IProgress<int>? progress = null, CancellationToken ct = default) =>
        _executor.ExecuteAsync(user, session, atomic, progress, ct);

    public Task<IReadOnlyList<ImportLog>> HistoryAsync(UserContext user, string docType, CancellationToken ct = default) =>
        _executor.HistoryAsync(user, docType, ct);

    public static byte[] FailureReport(ImportSession session, IReadOnlyList<ImportRowResult> results) =>
        ImportFailureReport.Build(session, results);
}
