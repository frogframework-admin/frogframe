using System.Globalization;
using System.Runtime.CompilerServices;
using Apps.Erp.Ess;
using Framework.Documents;
using Framework.Files;
using Framework.Security;
using Framework.Web.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

/// <summary>ESS receipt OCR scanner: Vision LLM extraction, 2-level duplicate detection, and graceful fallback.</summary>
sealed partial class Tests
{
    private sealed class FakeReceiptChatClient(Func<IEnumerable<ChatMessage>, ChatResponse> reply) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default) =>
            Task.FromResult(reply(messages));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class FakeReceiptAiProvider(IChatClient? client, string? unavailableReason = null) : IAiChatClientProvider
    {
        public IChatClient GetChatClient() =>
            client ?? throw new AiUnavailableException(unavailableReason ?? "AI is disabled");
    }

    [Test]
    public async Task Ess_receipt_scanner_extracts_fields_and_detects_exact_and_semantic_duplicates()
    {
        var today = MatrixToday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var fakeJson = $$"""
            {
              "expenseDate": "{{today}}",
              "amount": 150000,
              "merchant": "SPBU Pertamina 44.552.01",
              "suggestedExpenseType": "fuel",
              "description": "Pertamax 12L - SPBU Pertamina 44.552.01",
              "confidence": 0.94
            }
            """;

        bool receivedImageBinary = false;
        var fakeClient = new FakeReceiptChatClient(msgs =>
        {
            receivedImageBinary = msgs.SelectMany(m => m.Contents).OfType<DataContent>().Any(d => d.MediaType == "image/jpeg");
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, fakeJson));
        });

        var directory = new FixedUserDirectory(() => [MatrixUser("STAFF-A"), MatrixUser("MGR-A")]);
        await using var sp = BuildEssRequestProvider(s =>
        {
            s.Replace(ServiceDescriptor.Singleton<IUserDirectory>(directory));
            s.AddSingleton<EssClaimService>();
            s.AddSingleton<IAiChatClientProvider>(new FakeReceiptAiProvider(fakeClient));
            s.AddSingleton<EssReceiptScannerService>();
        });

        var (docs, _, _) = await MatrixSetupAsync(sp);
        var claims = sp.GetRequiredService<EssClaimService>();
        var scanner = sp.GetRequiredService<EssReceiptScannerService>();
        var sys = UserContext.System("acme");
        var staff = MatrixUser("STAFF-A");

        await docs.InsertAsync(sys, "Account", P(("account_code", "5110"), ("account_name", "Fuel Expense"), ("root_type", "Expense"),
            ("report_type", "Profit and Loss"), ("normal_balance", "Debit"), ("is_group", false), ("is_active", true)));
        await docs.InsertAsync(sys, "ExpenseClaimType", P(("type_name", "Fuel"), ("default_account", "5110"), ("requires_receipt", true), ("max_amount_per_item", 500_000m)));

        // Minimal valid JPEG header bytes
        byte[] jpegReceipt1 = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01, 0xFF, 0xD9];
        byte[] jpegReceipt2 = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x02, 0x02, 0xFF, 0xD9];

        // 1. First upload + scan: extracts fields, matches ExpenseClaimType case-insensitively, no duplicates
        var fileId1 = await claims.UploadReceiptAsync(staff, "spbu1.jpg", new MemoryStream(jpegReceipt1), default);
        var scan1 = await scanner.ScanAndCheckAsync(staff, "STAFF-A", "spbu1.jpg", jpegReceipt1, runOcr: true, default);

        Assert.True(receivedImageBinary, "JPEG binary sent as DataContent to Vision LLM");
        Assert.Equal("ok", scan1.Ocr.Status, "OCR succeeded");
        Assert.Equal(today, scan1.Ocr.ExpenseDate, "date extracted");
        Assert.Equal(150_000m, scan1.Ocr.Amount, "amount extracted");
        Assert.Equal("SPBU Pertamina 44.552.01", scan1.Ocr.Merchant, "merchant extracted");
        Assert.Equal("Fuel", scan1.Ocr.SuggestedExpenseType, "suggestedExpenseType canonicalized to active ExpenseClaimType");
        Assert.True(!scan1.DuplicateCheck.PossibleDuplicate && !scan1.DuplicateCheck.IsExactFileDuplicate, "first receipt is not a duplicate");

        // Submit claim with receipt 1
        var claim1 = await claims.CreateAsync(staff, "STAFF-A", new EssClaimRequest(
            "Field visit", null,
            [new EssClaimItemRequest(today, "Fuel", scan1.Ocr.Description, 150_000m, fileId1)],
            Submit: true), default);

        // 2. Re-uploading the exact same JPEG triggers Level 1 exact file duplicate
        var scanExact = await scanner.ScanAndCheckAsync(staff, "STAFF-A", "spbu1-copy.jpg", jpegReceipt1, runOcr: false, default);
        Assert.Equal("skipped", scanExact.Ocr.Status, "OCR skipped when runOcr=false");
        Assert.True(scanExact.DuplicateCheck.IsExactFileDuplicate && scanExact.DuplicateCheck.PossibleDuplicate, "Level 1 exact SHA-256 duplicate detected");
        Assert.Equal(claim1.Name, scanExact.DuplicateCheck.MatchedClaim, "matched prior claim name");

        // 3. Uploading a DIFFERENT JPEG with the same date & amount triggers Level 2 semantic duplicate
        var scanSemantic = await scanner.ScanAndCheckAsync(staff, "STAFF-A", "spbu2.jpg", jpegReceipt2, runOcr: true, default);
        Assert.True(!scanSemantic.DuplicateCheck.IsExactFileDuplicate && scanSemantic.DuplicateCheck.PossibleDuplicate, "Level 2 semantic duplicate detected");
        Assert.Equal(claim1.Name, scanSemantic.DuplicateCheck.MatchedClaim, "semantic match points to prior claim");
    }

    [Test]
    public async Task Ess_receipt_scanner_falls_back_gracefully_when_ai_is_unavailable()
    {
        await using var sp = BuildEssRequestProvider(s =>
        {
            s.AddSingleton<IAiChatClientProvider>(new FakeReceiptAiProvider(null, "AI is turned off"));
            s.AddSingleton<EssReceiptScannerService>();
        });
        _ = await MatrixSetupAsync(sp);
        var scanner = sp.GetRequiredService<EssReceiptScannerService>();
        var staff = MatrixUser("STAFF-A");
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0xFF, 0xD9];

        var outcome = await scanner.ScanAndCheckAsync(staff, "STAFF-A", "receipt.jpg", jpeg, runOcr: true, default);
        Assert.Equal("unavailable", outcome.Ocr.Status, "graceful unavailable status when AI is disabled");
        Assert.True(!outcome.DuplicateCheck.PossibleDuplicate, "duplicate check still runs cleanly");
    }
}
