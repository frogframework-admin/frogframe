using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Files;
using Framework.Persistence;
using Framework.Security;
using Framework.Web.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using UglyToad.PdfPig;

namespace Apps.Erp.Ess;

/// <summary>Structured fields extracted from a receipt image or PDF by the Vision LLM.</summary>
public sealed record EssReceiptOcrResult(
    string Status,
    string? ExpenseDate,
    decimal? Amount,
    string? Merchant,
    string? SuggestedExpenseType,
    string? Description,
    double? Confidence,
    string? Error = null);

/// <summary>Duplicate detection result against the employee's prior non-rejected/non-cancelled expense claims.</summary>
public sealed record EssReceiptDuplicateCheck(
    bool IsExactFileDuplicate,
    bool PossibleDuplicate,
    string? MatchedClaim,
    string? Reason);

/// <summary>Combined output of receipt OCR extraction and duplicate detection.</summary>
public sealed record EssReceiptScanOutcome(
    EssReceiptOcrResult Ocr,
    EssReceiptDuplicateCheck DuplicateCheck);

/// <summary>
/// Scans uploaded expense receipts (JPEG, PNG, WebP, GIF, or text PDF) using the configured FrogFrame
/// <see cref="IAiChatClientProvider"/> to pre-fill date, total amount, merchant, and suggested
/// <c>ExpenseClaimType</c>, and runs 2-level duplicate detection (exact SHA-256 file match + semantic date/amount match).
/// Always fails gracefully so receipt upload never blocks manual claim entry.
/// </summary>
public sealed class EssReceiptScannerService(
    IDocumentStore store,
    IFileStore fileStore,
    IAiChatClientProvider? aiProvider = null,
    ILogger<EssReceiptScannerService>? logger = null)
{
    public static readonly TimeSpan ScanTimeout = TimeSpan.FromSeconds(12);

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public async Task<EssReceiptScanOutcome> ScanAndCheckAsync(
        UserContext user,
        string employee,
        string fileName,
        byte[] content,
        bool runOcr,
        CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var sha256 = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        var contentType = AttachmentService.SniffContentType(content, fileName);

        // Load employee's prior claims once for both Level 1 and Level 2 duplicate checks.
        var priorClaims = (await m.QueryAsync("ExpenseClaim", [new FilterClause("employee", "=", employee)], ct, take: 500))
            .Where(c => c.WorkflowState is not ("Rejected" or "Cancelled"))
            .ToList();

        // Level 1: exact binary duplicate via SHA-256 stored on FileRecord.
        var exactMatch = await FindExactFileDuplicateAsync(user.TenantId, sha256, priorClaims, ct);

        EssReceiptOcrResult ocr;
        if (!runOcr)
        {
            ocr = new EssReceiptOcrResult("skipped", null, null, null, null, null, null);
        }
        else
        {
            var activeTypes = (await m.QueryAsync("ExpenseClaimType", [], ct, take: 200))
                .Where(t => !(t.Data.TryGetValue("is_active", out var active) && active is false))
                .Select(t => t.Name)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();

            ocr = await ExtractWithAiAsync(content, contentType, activeTypes, ct);
        }

        // Level 2: semantic duplicate (same amount and date within ±1 day) if no exact file match was found.
        EssReceiptDuplicateCheck duplicate;
        if (exactMatch is not null)
        {
            duplicate = new EssReceiptDuplicateCheck(
                IsExactFileDuplicate: true,
                PossibleDuplicate: true,
                MatchedClaim: exactMatch,
                Reason: $"Identical receipt file was already uploaded on {exactMatch}");
        }
        else
        {
            duplicate = FindSemanticDuplicate(ocr, priorClaims);
        }

        return new EssReceiptScanOutcome(ocr, duplicate);
    }

    private async Task<string?> FindExactFileDuplicateAsync(
        string tenantId,
        string sha256,
        List<Document> priorClaims,
        CancellationToken ct)
    {
        var seenFileIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var claim in priorClaims)
        {
            foreach (var row in claim.Data.Rows("items"))
            {
                var fileId = row.Str("receipt");
                if (string.IsNullOrWhiteSpace(fileId) || !seenFileIds.Add(fileId)) continue;
                var info = await fileStore.GetInfoAsync(tenantId, fileId, ct);
                if (info is not null && string.Equals(info.Sha256, sha256, StringComparison.OrdinalIgnoreCase))
                    return claim.Name;
            }
        }
        return null;
    }

    private static EssReceiptDuplicateCheck FindSemanticDuplicate(EssReceiptOcrResult ocr, List<Document> priorClaims)
    {
        if (ocr.Amount is not > 0m || string.IsNullOrEmpty(ocr.ExpenseDate) ||
            !DateOnly.TryParseExact(ocr.ExpenseDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var ocrDate))
        {
            return new EssReceiptDuplicateCheck(false, false, null, null);
        }

        foreach (var claim in priorClaims)
        {
            foreach (var row in claim.Data.Rows("items"))
            {
                var amt = row.Dec("amount");
                if (amt != ocr.Amount.Value) continue;
                if (D.ToDate(row.GetValueOrDefault("expense_date")) is not { } itemDate) continue;
                if (Math.Abs(itemDate.DayNumber - ocrDate.DayNumber) > 1) continue;

                return new EssReceiptDuplicateCheck(
                    IsExactFileDuplicate: false,
                    PossibleDuplicate: true,
                    MatchedClaim: claim.Name,
                    Reason: $"Same amount ({amt:N0}) on {D.Iso(itemDate)} already exists on {claim.Name}");
            }
        }

        return new EssReceiptDuplicateCheck(false, false, null, null);
    }

    private async Task<EssReceiptOcrResult> ExtractWithAiAsync(
        byte[] content,
        string? contentType,
        List<string> activeTypes,
        CancellationToken ct)
    {
        if (aiProvider is null)
            return new EssReceiptOcrResult("unavailable", null, null, null, null, null, null, "AI provider is not configured");

        IChatClient client;
        try
        {
            client = aiProvider.GetChatClient(AiModelSlot.Fast);
        }
        catch (AiUnavailableException ex)
        {
            return new EssReceiptOcrResult("unavailable", null, null, null, null, null, null, ex.Message);
        }

        var isImage = contentType is "image/jpeg" or "image/png" or "image/webp" or "image/gif";
        var isPdf = contentType == "application/pdf";
        if (!isImage && !isPdf)
            return new EssReceiptOcrResult("unsupported", null, null, null, null, null, null, $"Unsupported receipt format: {contentType ?? "unknown"}");

        var typesList = activeTypes.Count > 0 ? string.Join(", ", activeTypes) : "(none)";
        var instruction = $$"""
            You are a receipt OCR parser for an ERP expense claim system.
            Extract fields from the provided receipt and reply ONLY with a single JSON object (no markdown, no explanation):
            {
              "expenseDate": "yyyy-MM-dd or null",
              "amount": 123456.00 or null,
              "merchant": "merchant/store name or null",
              "suggestedExpenseType": "one of [{{typesList}}] or null",
              "description": "short summary up to 100 chars or null",
              "confidence": 0.0 to 1.0
            }
            Rules:
            - "amount" must be the FINAL grand total paid (not subtotal, tax only, cash tendered, or change).
            - Return numeric "amount" with dot decimal separator and no currency symbols or thousand separators.
            - "suggestedExpenseType" MUST exactly match one item from [{{typesList}}] or be null if unsure.
            - Use null for any field that is illegible or missing.
            """;

        var contents = new List<AIContent> { new TextContent(instruction) };
        if (isImage)
        {
            contents.Add(new DataContent(content, contentType!));
        }
        else
        {
            var pdfText = ExtractPdfText(content);
            if (string.IsNullOrWhiteSpace(pdfText))
                return new EssReceiptOcrResult("unsupported", null, null, null, null, null, null, "PDF contains no extractable text; upload a photo/image of the receipt instead");
            contents.Add(new TextContent($"Receipt PDF text:\n{pdfText}"));
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(ScanTimeout);

            var response = await client.GetResponseAsync(
                [new ChatMessage(ChatRole.User, contents)],
                new ChatOptions { Temperature = 0f, ResponseFormat = ChatResponseFormat.Json },
                timeoutCts.Token);

            return ParseModelOutput(response.Text, activeTypes);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger?.LogWarning("Receipt OCR timed out after {Seconds}s", ScanTimeout.TotalSeconds);
            return new EssReceiptOcrResult("timeout", null, null, null, null, null, null, "OCR scan timed out; please enter details manually");
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Receipt OCR failed");
            return new EssReceiptOcrResult("failed", null, null, null, null, null, null, "OCR scan failed; please enter details manually");
        }
    }

    private static string ExtractPdfText(byte[] pdfBytes)
    {
        try
        {
            using var pdf = PdfDocument.Open(pdfBytes);
            var sb = new StringBuilder();
            foreach (var page in pdf.GetPages().Take(3))
            {
                sb.AppendLine(page.Text);
                if (sb.Length > 6000) break;
            }
            var text = sb.ToString().Trim();
            return text.Length > 6000 ? text[..6000] : text;
        }
        catch
        {
            return string.Empty;
        }
    }

    private sealed record RawOcrPayload(
        string? ExpenseDate,
        decimal? Amount,
        string? Merchant,
        string? SuggestedExpenseType,
        string? Description,
        double? Confidence);

    internal static EssReceiptOcrResult ParseModelOutput(string? rawText, IReadOnlyList<string> activeTypes)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return new EssReceiptOcrResult("failed", null, null, null, null, null, null, "Empty OCR response");

        var cleaned = rawText.Trim();
        if (cleaned.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNl = cleaned.IndexOf('\n');
            if (firstNl >= 0) cleaned = cleaned[(firstNl + 1)..];
            if (cleaned.EndsWith("```", StringComparison.Ordinal)) cleaned = cleaned[..^3];
            cleaned = cleaned.Trim();
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<RawOcrPayload>(cleaned, JsonOpts);
            if (parsed is null)
                return new EssReceiptOcrResult("failed", null, null, null, null, null, null, "Could not parse OCR JSON");

            string? validDate = null;
            if (!string.IsNullOrWhiteSpace(parsed.ExpenseDate) &&
                DateOnly.TryParseExact(parsed.ExpenseDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            {
                validDate = D.Iso(d);
            }

            decimal? validAmount = parsed.Amount is > 0m ? D.R2(parsed.Amount.Value) : null;
            var merchant = TrimOrNull(parsed.Merchant, 100);
            var description = TrimOrNull(parsed.Description, 140) ?? merchant;

            string? matchedType = null;
            if (!string.IsNullOrWhiteSpace(parsed.SuggestedExpenseType))
            {
                matchedType = activeTypes.FirstOrDefault(t =>
                    string.Equals(t, parsed.SuggestedExpenseType.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            double? confidence = parsed.Confidence is { } c ? Math.Clamp(c, 0.0, 1.0) : null;
            return new EssReceiptOcrResult("ok", validDate, validAmount, merchant, matchedType, description, confidence);
        }
        catch (JsonException)
        {
            return new EssReceiptOcrResult("failed", null, null, null, null, null, null, "Invalid OCR JSON response");
        }
    }

    private static string? TrimOrNull(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s.Trim();
        return t.Length > max ? t[..max] : t;
    }
}
