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
        var meta = metadata.Get(user, session.DocType, session.Mode);
        var (rows, warnings) = await rowPreparer.PrepareAsync(user, session, ct);
        if (session.Mode != ImportMode.Insert)
        {
            var planned = await PlanAllAsync(user, session, meta, rows, progress, ct);
            return new ImportPreview(planned.Select(plan => plan.Result).ToList(), [.. session.Warnings, .. warnings]);
        }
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
        var meta = metadata.Get(user, session.DocType, session.Mode);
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
        if (session.Mode != ImportMode.Insert)
            return await ExecuteChangesAsync(user, session, meta, rows, log, atomic, progress, ct);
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

    private static CompiledField? NamingFieldOf(CompiledDocType meta) => ImportMetadata.NamingField(meta);

    // ----- Update / Upsert -----

    /// <summary>What one row will do: update <see cref="Existing"/>, insert a new document, or fail with <see cref="Result"/>.</summary>
    private sealed record RowPlan(PreparedImportRow Row, Document? Existing, bool Insert, ImportRowResult Result);

    private async Task<List<RowPlan>> PlanAllAsync(UserContext user, ImportSession session, CompiledDocType meta,
        IReadOnlyList<PreparedImportRow> rows, IProgress<int>? progress, CancellationToken ct)
    {
        var plans = new List<RowPlan>();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < rows.Count; index++)
        {
            plans.Add(await PlanAsync(user, session, meta, rows[index], seen, ct));
            if (index % 50 == 0) progress?.Report(index);
        }
        return plans;
    }

    private async Task<RowPlan> PlanAsync(UserContext user, ImportSession session, CompiledDocType meta, PreparedImportRow row,
        Dictionary<string, int> seen, CancellationToken ct)
    {
        RowPlan Fail(params string[] errors) => new(row, null, false, new ImportRowResult(row.RowNumber, row.Key, false, errors));
        if (row.Payload is null) return Fail([.. row.Errors]);

        Document? existing = null;
        if (row.DocName is { } docName)
        {
            if (!seen.TryAdd(docName, row.RowNumber))
                return Fail($"Document '{docName}' is already targeted by row {seen[docName]}.");
            try { existing = await docs.GetAsync(user, session.DocType, docName, ct); }
            catch (DocumentNotFoundException) { existing = null; }
            catch (PermissionDeniedException) { return Fail($"You are not allowed to access {meta.Title} '{docName}'."); }
            if (existing is null && session.Mode == ImportMode.Update) return Fail($"{meta.Title} '{docName}' was not found.");
            // Upsert may create a document with a chosen ID only when the DocType is named by a field; otherwise the ID would be ignored.
            if (existing is null && NamingFieldOf(meta) is null)
                return Fail($"{meta.Title} '{docName}' was not found. Leave the Document ID empty to create a new document.");
        }
        try
        {
            if (existing is not null)
            {
                await docs.ValidateUpdateAsync(user, session.DocType, existing.Name, existing.Version, PatchOf(meta, row), ct);
                return new RowPlan(row, existing, false, new ImportRowResult(row.RowNumber, row.Key, true, [], existing.Name, "Updated"));
            }
            var draft = await docs.ValidateInsertAsync(user, session.DocType, row.Payload, ct);
            if (NamingFieldOf(meta) is not null && !seen.TryAdd(draft.Name, row.RowNumber) && seen[draft.Name] != row.RowNumber)
                return Fail($"Document ID '{draft.Name}' is already used by row {seen[draft.Name]}.");
            return new RowPlan(row, null, true, new ImportRowResult(row.RowNumber, row.Key, true, [], null, "Created"));
        }
        catch (Exception exception) when (exception is ValidationFailedException or PermissionDeniedException or InvalidPayloadException
                                              or InvalidStateException or ConcurrencyException)
        {
            return Fail([.. FormatErrors(meta, exception)]);
        }
    }

    /// <summary>The patch of an update row: only the mapped, non-empty cells. The naming field is dropped when it was only the lookup key.</summary>
    private static Dictionary<string, object?> PatchOf(CompiledDocType meta, PreparedImportRow row)
    {
        var patch = new Dictionary<string, object?>(row.Payload!);
        if (NamingFieldOf(meta) is { } naming) patch.Remove(naming.Name);
        return patch;
    }

    private async Task<ImportExecution> ExecuteChangesAsync(UserContext user, ImportSession session, CompiledDocType meta,
        IReadOnlyList<PreparedImportRow> rows, ImportLog log, bool atomic, IProgress<int>? progress, CancellationToken ct)
    {
        var plans = await PlanAllAsync(user, session, meta, rows, null, ct);
        var results = new List<ImportRowResult>();
        // "All or nothing" for updates means: if any row fails validation, nothing is saved. Rows are then applied one by one,
        // so a concurrent change between validation and saving can still fail an individual row; it is reported on that row.
        if (atomic && plans.Any(plan => !plan.Result.Ok))
        {
            results.AddRange(plans.Select(plan => plan.Result.Ok
                ? new ImportRowResult(plan.Row.RowNumber, plan.Row.Key, false, ["Not saved: another row failed (all-or-nothing mode)."])
                : plan.Result));
        }
        else
        {
            for (var index = 0; index < plans.Count; index++)
            {
                var plan = plans[index];
                if (!plan.Result.Ok)
                {
                    results.Add(plan.Result);
                    continue;
                }
                try
                {
                    if (plan.Existing is not null)
                    {
                        var updated = await docs.UpdateAsync(user, session.DocType, plan.Existing.Name, plan.Existing.Version,
                            PatchOf(meta, plan.Row), ct);
                        results.Add(new(plan.Row.RowNumber, plan.Row.Key, true, [], updated.Name, "Updated"));
                    }
                    else
                    {
                        var created = await docs.InsertAsync(user, session.DocType, plan.Row.Payload!, $"Created through import #{log.Id}", ct);
                        results.Add(new(plan.Row.RowNumber, plan.Row.Key, true, [], created.Name, "Created"));
                    }
                }
                catch (Exception exception) when (exception is ValidationFailedException or PermissionDeniedException or InvalidPayloadException
                                                      or InvalidStateException or ConcurrencyException)
                {
                    results.Add(new(plan.Row.RowNumber, plan.Row.Key, false, FormatErrors(meta, exception)));
                }
                if (index % 25 == 0) progress?.Report(index);
            }
        }
        log.Succeeded = results.Count(result => result.Ok);
        log.Failed = results.Count - log.Succeeded;
        log.CreatedNames = results.Where(result => result is { Ok: true, Action: "Created", CreatedName: not null }).Select(result => result.CreatedName!).Take(1000).ToList();
        await logs.SaveAsync(log, ct);
        return new ImportExecution(log, results);
    }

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
