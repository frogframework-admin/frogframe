using System.Collections.Concurrent;
using Framework.Documents;
using Framework.Imports;
using Framework.Metadata;
using Framework.Reports;
using Framework.Security;

namespace Framework.Web.AI;

public enum AiProposalStatus { Pending, Applying, Applied, Cancelled, Conflict, Failed, Expired }

/// <summary>One field of an insert proposal as shown on the confirmation card.</summary>
public sealed record AiFieldValue(string Field, string Label, string? Display);

/// <summary>One before → after row of an update proposal.</summary>
public sealed record AiFieldDiff(string Label, string? Before, string? After);

/// <summary>
/// A write the assistant has PREPARED for the user. Nothing is saved until the user presses the confirmation button,
/// which runs <see cref="AiProposalExecutor"/> with the user's own permissions. The payload lives on the server only.
/// </summary>
public abstract class AiActionProposal
{
    public required string ProposalId { get; init; }
    public required string TenantId { get; init; }
    public required string UserId { get; init; }
    public required string DocType { get; init; }
    public required string DocTypeTitle { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>Server-side payload (insert fields or update patch). Never sent to the model after creation.</summary>
    public required IReadOnlyDictionary<string, object?> Payload { get; init; }

    /// <summary>Validation errors found when the proposal was prepared. The user cannot apply a proposal that has problems.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public AiProposalStatus Status { get; set; } = AiProposalStatus.Pending;
    public string? ResultMessage { get; set; }
    public string? ResultUrl { get; set; }

    public abstract string Kind { get; }
    public bool CanApply => Status == AiProposalStatus.Pending && Problems.Count == 0;
}

public sealed class AiInsertProposal : AiActionProposal
{
    public override string Kind => "insert";
    public required IReadOnlyList<AiFieldValue> Fields { get; init; }
}

public sealed class AiUpdateProposal : AiActionProposal
{
    public override string Kind => "update";
    public required string DocName { get; init; }
    /// <summary>Version the diff was computed against (optimistic concurrency).</summary>
    public required int ExpectedVersion { get; init; }
    public required IReadOnlyList<AiFieldDiff> Changes { get; init; }
    public string Url => $"/app/{DocType}/{Uri.EscapeDataString(DocName)}";
}

/// <summary>Proposals created during one assistant request. Scoped: one instance per request scope.</summary>
public sealed class AiProposalSink
{
    private readonly List<AiActionProposal> items = [];
    public IReadOnlyList<AiActionProposal> Proposals => items;
    public void Add(AiActionProposal proposal)
    {
        items.Add(proposal);
        Framework.Observability.AiMetrics.Proposal(proposal.Kind, "proposed");
    }
}

/// <summary>
/// In-memory store of pending proposals, keyed by id and owned by (tenant, user): another user can never read or apply them.
/// Proposals expire (default 30 minutes) and the number per user is capped.
/// </summary>
public sealed class AiProposalStore(TimeProvider clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);
    private const int MaxPerUser = 50;

    private readonly ConcurrentDictionary<string, AiActionProposal> items = new(StringComparer.Ordinal);

    public DateTimeOffset Now => clock.GetUtcNow();

    public static string NewId() => "prop_" + Guid.NewGuid().ToString("N")[..16];

    public void Add(AiActionProposal proposal)
    {
        Purge();
        var mine = items.Values.Where(p => p.TenantId == proposal.TenantId && p.UserId == proposal.UserId)
            .OrderBy(p => p.CreatedAt).ToList();
        foreach (var old in mine.Take(Math.Max(0, mine.Count - MaxPerUser + 1)))
            items.TryRemove(old.ProposalId, out _);
        items[proposal.ProposalId] = proposal;
    }

    /// <summary>The proposal when it belongs to <paramref name="user"/> (same tenant and user id), otherwise null.</summary>
    public AiActionProposal? Get(UserContext user, string proposalId)
    {
        if (!items.TryGetValue(proposalId, out var p)) return null;
        if (!string.Equals(p.TenantId, user.TenantId, StringComparison.Ordinal) ||
            !string.Equals(p.UserId, user.Id, StringComparison.OrdinalIgnoreCase)) return null;
        if (p.Status == AiProposalStatus.Pending && p.ExpiresAt <= Now)
        {
            p.Status = AiProposalStatus.Expired;
            p.ResultMessage = "This proposal expired. Ask the assistant to prepare it again.";
        }
        return p;
    }

    private void Purge()
    {
        var cutoff = Now - Lifetime - TimeSpan.FromHours(1);
        foreach (var (id, p) in items)
            if (p.CreatedAt < cutoff) items.TryRemove(id, out _);
    }
}

/// <summary>
/// Applies a proposal ONLY when the user presses the confirmation button (called from the UI, never from a model tool).
/// Everything is re-validated by <see cref="DocumentService"/> with the user's own permissions at that moment, so a proposal
/// can never do more than the user could do in the normal form. Updates carry the inspected version: a concurrent edit
/// produces a Conflict status instead of overwriting newer data.
/// </summary>
public sealed class AiProposalExecutor(
    DocumentService documents, AiProposalStore store, AiWritePolicy policy, MetadataRegistry registry,
    DataImportService? importer = null, IChatFileStagingStore? files = null)
{
    private readonly object gate = new();

    public async Task<AiActionProposal?> ApplyAsync(UserContext user, string proposalId, CancellationToken ct = default)
    {
        var wasPending = store.Get(user, proposalId)?.CanApply == true;
        var result = await ApplyCoreAsync(user, proposalId, ct);
        if (wasPending && result is not null && result.Status != AiProposalStatus.Pending)
            Framework.Observability.AiMetrics.Proposal(result.Kind, result.Status == AiProposalStatus.Applied ? "applied" : "failed");
        return result;
    }

    private async Task<AiActionProposal?> ApplyCoreAsync(UserContext user, string proposalId, CancellationToken ct)
    {
        var proposal = store.Get(user, proposalId);
        if (proposal is null) return null;

        lock (gate)
        {
            // One click wins: a second click or a retry sees a non-pending status and does nothing.
            if (!proposal.CanApply) return proposal;
            proposal.Status = AiProposalStatus.Applying;
        }

        try
        {
            if (!registry.Current.TryGet(proposal.DocType, out var meta))
                return Fail(proposal, AiProposalStatus.Failed, $"{proposal.DocType} no longer exists.");
            if (proposal is AiBulkImportProposal bulk) return await ApplyBulkAsync(user, bulk, ct);
            var eligibility = policy.Check(user, meta, proposal is AiInsertProposal ? AiWriteKind.Insert : AiWriteKind.Update);
            if (!eligibility.Allowed)
                return Fail(proposal, AiProposalStatus.Failed, eligibility.Reason ?? "Not allowed.");

            var payload = proposal.Payload.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            switch (proposal)
            {
                case AiInsertProposal:
                {
                    var doc = await documents.InsertAsync(user, proposal.DocType, payload, "Dibuat lewat AI Assistant", ct);
                    proposal.Status = AiProposalStatus.Applied;
                    proposal.ResultMessage = $"Created {proposal.DocTypeTitle} {doc.Name}.";
                    proposal.ResultUrl = $"/app/{proposal.DocType}/{Uri.EscapeDataString(doc.Name)}";
                    return proposal;
                }
                case AiUpdateProposal update:
                {
                    var doc = await documents.UpdateAsync(user, proposal.DocType, update.DocName, update.ExpectedVersion, payload, ct);
                    proposal.Status = AiProposalStatus.Applied;
                    proposal.ResultMessage = $"Updated {proposal.DocTypeTitle} {doc.Name}.";
                    proposal.ResultUrl = update.Url;
                    return proposal;
                }
                default:
                    return Fail(proposal, AiProposalStatus.Failed, "Unknown proposal type.");
            }
        }
        catch (ConcurrencyException)
        {
            return Fail(proposal, AiProposalStatus.Conflict,
                "Someone else changed this document after the proposal was prepared. Nothing was changed. Ask the assistant to prepare the update again.");
        }
        catch (ValidationFailedException ex)
        {
            return Fail(proposal, AiProposalStatus.Failed, "Not saved: " + string.Join("; ", ex.Errors.Select(e => $"{e.Path}: {e.Message}")));
        }
        catch (Exception ex) when (ex is PermissionDeniedException or InvalidPayloadException or InvalidStateException or DocumentNotFoundException)
        {
            return Fail(proposal, AiProposalStatus.Failed, ex.Message);
        }
        catch
        {
            // Unknown failure: release the proposal so the user may retry; do not leak internals.
            proposal.Status = AiProposalStatus.Pending;
            throw;
        }
    }

    /// <summary>
    /// Runs the dry-run-validated rows through <see cref="DataImportService.ExecuteAsync"/> with the user's own permissions. When no row failed
    /// the import is all-or-nothing; otherwise the valid rows are saved and the failed rows are skipped (and offered as a download).
    /// Update rows are applied to the document's latest version at this moment, changing only the mapped, non-empty columns.
    /// </summary>
    private async Task<AiActionProposal> ApplyBulkAsync(UserContext user, AiBulkImportProposal bulk, CancellationToken ct)
    {
        if (importer is null) return Fail(bulk, AiProposalStatus.Failed, "Bulk import is not available.");
        var kinds = bulk.Mode switch
        {
            ImportMode.Insert => new[] { AiWriteKind.Insert },
            ImportMode.Update => new[] { AiWriteKind.Update },
            _ => new[] { AiWriteKind.Insert, AiWriteKind.Update },
        };
        if (!registry.Current.TryGet(bulk.DocType, out var meta))
            return Fail(bulk, AiProposalStatus.Failed, $"{bulk.DocType} no longer exists.");
        foreach (var kind in kinds)
        {
            var eligibility = policy.Check(user, meta, kind);
            if (!eligibility.Allowed) return Fail(bulk, AiProposalStatus.Failed, eligibility.Reason ?? "Not allowed.");
        }

        try
        {
            var run = await importer.ExecuteAsync(user, bulk.Session, atomic: bulk.FailedRows == 0, ct: ct);
            var created = run.Rows.Count(r => r.Ok && r.Action != "Updated");
            var updated = run.Rows.Count(r => r.Ok && r.Action == "Updated");
            var failed = run.Rows.Count(r => !r.Ok);
            if (failed > 0 && files is not null)
                bulk.FailedRowsUrl = files.AddGenerated(user, $"failed-rows-{bulk.DocType}.xlsx", DataImportService.FailureReport(bulk.Session, run.Rows)).Url;
            bulk.ResultUrl = $"/app/{bulk.DocType}";
            var parts = new List<string>();
            if (created > 0) parts.Add($"{created:N0} created");
            if (updated > 0) parts.Add($"{updated:N0} updated");
            if (failed > 0) parts.Add($"{failed:N0} not saved");
            var summary = $"{bulk.DocTypeTitle}: {string.Join(", ", parts)} (import {run.Log.Id}).";
            if (created + updated == 0)
                return Fail(bulk, AiProposalStatus.Failed, "Nothing was saved. " + string.Join("; ", run.Rows.Where(r => !r.Ok).Take(3).Select(r => $"Row {r.RowNumber}: {string.Join(", ", r.Errors.Take(2))}")));
            bulk.Status = AiProposalStatus.Applied;
            bulk.ResultMessage = summary;
            return bulk;
        }
        catch (Exception ex) when (ex is TemplateException or PermissionDeniedException or InvalidPayloadException or InvalidStateException)
        {
            return Fail(bulk, AiProposalStatus.Failed, ex.Message);
        }
    }

    public AiActionProposal? Cancel(UserContext user, string proposalId)
    {
        var proposal = store.Get(user, proposalId);
        if (proposal is null) return null;
        lock (gate)
        {
            if (proposal.Status != AiProposalStatus.Pending) return proposal;
            proposal.Status = AiProposalStatus.Cancelled;
            proposal.ResultMessage = "Cancelled. Nothing was changed.";
        }
        Framework.Observability.AiMetrics.Proposal(proposal.Kind, "cancelled");
        return proposal;
    }

    private static AiActionProposal Fail(AiActionProposal proposal, AiProposalStatus status, string message)
    {
        proposal.Status = status;
        proposal.ResultMessage = message;
        return proposal;
    }
}
