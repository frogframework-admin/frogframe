using System.Globalization;
using Framework.Documents;
using Framework.Metadata;
using Framework.Reports;
using Framework.Security;

namespace Framework.Imports;

internal sealed class ImportExecutor(
    DocumentService docs, IImportLogStore logs, TimeProvider clock, ImportMetadata metadata, ImportRowPreparer rowPreparer)
{
    public async Task<ImportPreview> SimulateAsync(UserContext user, ImportSession session, IProgress<int>? progress, CancellationToken ct)
    {
        var meta = metadata.Get(user, session.DocType);
        var (rows, warnings) = await rowPreparer.PrepareAsync(user, session, ct);
        var results = new List<ImportRowResult>();
        var names = NamingFieldOf(meta) is not null ? new Dictionary<string, int>(StringComparer.Ordinal) : null;
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (row.Payload is null)
            {
                results.Add(new(row.RowNumber, row.Key, false, row.Errors));
                continue;
            }
            try
            {
                var draft = await docs.ValidateInsertAsync(user, session.DocType, row.Payload, ct);
                if (names is not null && !names.TryAdd(draft.Name, row.RowNumber))
                    results.Add(new(row.RowNumber, row.Key, false, [$"Document ID '{draft.Name}' is already used by row {names[draft.Name]}."]));
                else
                    results.Add(new(row.RowNumber, row.Key, true, []));
            }
            catch (Exception exception) when (exception is ValidationFailedException or PermissionDeniedException or InvalidPayloadException or InvalidStateException)
            {
                results.Add(new(row.RowNumber, row.Key, false, FormatErrors(meta, exception)));
            }
            if (index % 50 == 0) progress?.Report(index);
        }
        return new ImportPreview(results, [.. session.Warnings, .. warnings]);
    }

    public async Task<ImportExecution> ExecuteAsync(UserContext user, ImportSession session, bool atomic, IProgress<int>? progress, CancellationToken ct)
    {
        var meta = metadata.Get(user, session.DocType);
        var (rows, _) = await rowPreparer.PrepareAsync(user, session, ct);
        var log = new ImportLog
        {
            Id = "imp_" + Guid.NewGuid().ToString("N")[..10],
            TenantId = user.TenantId,
            DocType = session.DocType,
            FileName = session.FileName,
            Atomic = atomic,
            Total = rows.Count,
            UserId = user.Id,
            UserName = user.FullName,
            At = clock.GetUtcNow(),
        };
        var action = $"Created through import #{log.Id}";
        var results = new List<ImportRowResult>();
        if (atomic)
        {
            if (rows.Any(row => row.Payload is null))
                results.AddRange(rows.Select(row => row.Payload is null
                    ? new ImportRowResult(row.RowNumber, row.Key, false, row.Errors)
                    : new ImportRowResult(row.RowNumber, row.Key, false, ["Not saved: another row failed (all-or-nothing mode)."] )));
            else
            {
                try
                {
                    var created = await docs.InsertBatchAsync(user, session.DocType,
                        rows.Select(row => (IDictionary<string, object?>)row.Payload!).ToList(), action, ct);
                    results.AddRange(rows.Select((row, index) => new ImportRowResult(row.RowNumber, row.Key, true, [], created[index].Name)));
                }
                catch (BatchRowException exception)
                {
                    results.AddRange(rows.Select((row, index) => index == exception.Index
                        ? new ImportRowResult(row.RowNumber, row.Key, false, FormatErrors(meta, exception))
                        : new ImportRowResult(row.RowNumber, row.Key, false,
                            [$"Not saved: row {rows[exception.Index].RowNumber} failed (all-or-nothing mode)."])));
                }
            }
        }
        else
        {
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                if (row.Payload is null)
                {
                    results.Add(new(row.RowNumber, row.Key, false, row.Errors));
                    continue;
                }
                try
                {
                    var document = await docs.InsertAsync(user, session.DocType, row.Payload, action, ct);
                    results.Add(new(row.RowNumber, row.Key, true, [], document.Name));
                }
                catch (Exception exception) when (exception is ValidationFailedException or PermissionDeniedException or InvalidPayloadException or InvalidStateException)
                {
                    results.Add(new(row.RowNumber, row.Key, false, FormatErrors(meta, exception)));
                }
                if (index % 25 == 0) progress?.Report(index);
            }
        }
        log.Succeeded = results.Count(result => result.Ok);
        log.Failed = results.Count - log.Succeeded;
        log.CreatedNames = results.Where(result => result.CreatedName is not null).Select(result => result.CreatedName!).Take(1000).ToList();
        await logs.SaveAsync(log, ct);
        return new ImportExecution(log, results);
    }

    public Task<IReadOnlyList<ImportLog>> HistoryAsync(UserContext user, string docType, CancellationToken ct) =>
        logs.ListAsync(user.TenantId, docType, 20, ct);

    private static CompiledField? NamingFieldOf(CompiledDocType meta) =>
        meta.Def.Naming.Pattern.StartsWith("field:") && meta.ByName.TryGetValue(meta.Def.Naming.Pattern["field:".Length..], out var field) ? field : null;

    private static IReadOnlyList<string> FormatErrors(CompiledDocType meta, Exception exception) => exception switch
    {
        ValidationFailedException validation => validation.Errors.Select(error =>
            string.IsNullOrEmpty(error.Path) || error.Message.Contains(FieldLabel(meta, error.Path))
                ? error.Message
                : $"{FieldLabel(meta, error.Path)}: {error.Message}").ToList(),
        InvalidPayloadException payload => [$"{payload.Message}: {string.Join(", ", payload.Fields)}"],
        BatchRowException batch => FormatErrors(meta, batch.InnerException!),
        _ => [exception.Message],
    };

    private static string FieldLabel(CompiledDocType meta, string path) =>
        meta.ByName.TryGetValue(path.Split('.', '[')[0], out var field) ? field.Label : path;
}

internal static class ImportFailureReport
{
    /// <summary>Creates a workbook of failed rows with their original values and a Reason column, ready to fix and re-import.</summary>
    public static byte[] Build(ImportSession session, IReadOnlyList<ImportRowResult> results)
    {
        var failed = results.Where(result => !result.Ok).ToDictionary(result => result.RowNumber);
        var keys = results.Where(result => !result.Ok && result.Key is not null).Select(result => result.Key!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        XlsxSheet Copy(ImportSheet sheet, Func<int, object?[], bool> include, Func<int, string?>? reason)
        {
            var headers = sheet.Data.Rows[0].Select(header => Convert.ToString(header, CultureInfo.InvariantCulture) ?? "").ToList();
            if (reason is not null) headers.Add("Reason");
            return new XlsxSheet
            {
                Name = sheet.Data.Name,
                Headers = headers,
                Rows = sheet.DataRows().Where(row => include(row.Index, row.Row))
                    .Select(row => reason is null ? row.Row : [.. row.Row, .. new object?[headers.Count - 1 - row.Row.Length], reason(sheet.RowNumber(row.Index))]).ToList(),
                Widths = reason is null ? [] : new() { [headers.Count - 1] = 70 },
            };
        }
        var sheets = new List<XlsxSheet>
        {
            Copy(session.Main, (index, _) => failed.ContainsKey(session.Main.RowNumber(index)), rowNumber => string.Join("; ", failed[rowNumber].Errors)),
        };
        foreach (var (_, child) in session.Children)
            sheets.Add(Copy(child, (_, row) => ImportRowPreparer.KeyOf(child, row) is { } key && keys.Contains(key), null));
        return XlsxWriter.Build(sheets);
    }
}
