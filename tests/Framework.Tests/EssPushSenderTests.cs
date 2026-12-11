using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Apps.Erp.Ess;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>FCM HTTP v1 and APNs senders, against a fake HTTP server: request shape, signed tokens, dead tokens.</summary>
sealed partial class Tests
{
    private sealed record PushCall(string Method, Uri Uri, string? Authorization, Dictionary<string, string> Headers, string Body);

    private sealed class FakePushHandler(Func<PushCall, (HttpStatusCode Status, string Body)> respond) : HttpMessageHandler
    {
        public List<PushCall> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var call = new PushCall(request.Method.Method, request.RequestUri!, request.Headers.Authorization?.ToString(),
                request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value)),
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
            lock (Calls) Calls.Add(call);
            var (status, body) = respond(call);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static byte[] PushB64(string s) => Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/') + new string('=', (4 - s.Length % 4) % 4));

    /// <summary>Splits a JWT, returns (header, claims, signing input, signature).</summary>
    private static (JsonElement Header, JsonElement Claims, byte[] Input, byte[] Signature) PushJwtParts(string jwt)
    {
        var parts = jwt.Split('.');
        Assert.Equal(3, parts.Length, "JWT has three parts");
        return (JsonDocument.Parse(PushB64(parts[0])).RootElement, JsonDocument.Parse(PushB64(parts[1])).RootElement,
            Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), PushB64(parts[2]));
    }

    private static EssPushMessage PushMessage() => new("Expense Claim from Budi awaits your approval", "EXP-2026-000012 is waiting.", "claim_approval", "EXP-2026-000012", "ExpenseClaim", "EXP-2026-000012");

    private static EssDevice PushTarget(string platform, string token) =>
        new("acme", token, "u-A", "A", platform, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    [Test]
    public async Task Ess_fcm_sender_signs_the_token_request_caches_it_and_reports_unregistered_tokens()
    {
        using var rsa = RSA.Create(2048);
        var options = new FcmOptions("proj-1", "svc@proj-1.iam.gserviceaccount.com", rsa.ExportPkcs8PrivateKeyPem(), "https://oauth.test/token");
        var handler = new FakePushHandler(call =>
            call.Uri.Host == "oauth.test" ? (HttpStatusCode.OK, """{"access_token":"at-1","expires_in":3600}""")
            : call.Body.Contains("tok-dead") ? (HttpStatusCode.NotFound, """{"error":{"code":404,"status":"NOT_FOUND","details":[{"errorCode":"UNREGISTERED"}]}}""")
            : (HttpStatusCode.OK, "{}"));
        var sender = new FcmPushSender(options, new HttpClient(handler), TimeProvider.System, NullLogger.Instance) { SendUri = new("https://fcm.test/v1/projects/proj-1/messages:send") };
        IEssPlatformPushSender platform = sender;

        var dead = await platform.SendAsync([PushTarget("android", "tok-ok"), PushTarget("android", "tok-dead")], PushMessage(), default);
        Assert.Equal("tok-dead", string.Join(",", dead), "only the unregistered token is reported");

        var tokenCall = handler.Calls.Single(c => c.Uri.Host == "oauth.test");
        var assertion = System.Web.HttpUtility.ParseQueryString(tokenCall.Body)["assertion"]!;
        var (header, claims, input, signature) = PushJwtParts(assertion);
        Assert.True(header.GetProperty("alg").GetString() == "RS256" && claims.GetProperty("iss").GetString() == options.ClientEmail
                    && claims.GetProperty("scope").GetString() == FcmPushSender.Scope && claims.GetProperty("aud").GetString() == options.TokenUri, "assertion claims");
        Assert.True(rsa.VerifyData(input, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1), "assertion signed with the service account key");

        var sends = handler.Calls.Where(c => c.Uri.Host == "fcm.test").ToList();
        Assert.True(sends.Count == 2 && sends.All(c => c.Authorization == "Bearer at-1"), "both pushes use the access token");
        var message = JsonDocument.Parse(sends[0].Body).RootElement.GetProperty("message");
        Assert.True(message.GetProperty("token").GetString() == "tok-ok" && message.GetProperty("android").GetProperty("priority").GetString() == "high", "token and priority");
        var data = message.GetProperty("data");
        Assert.True(data.GetProperty("type").GetString() == "claim_approval" && data.GetProperty("refId").GetString() == "EXP-2026-000012"
                    && data.GetProperty("title").GetString()!.Contains("awaits your approval") && data.GetProperty("docType").GetString() == "ExpenseClaim", "data-only payload the app expects");

        await platform.SendAsync([PushTarget("android", "tok-ok")], PushMessage(), default);
        Assert.Equal(1, handler.Calls.Count(c => c.Uri.Host == "oauth.test"), "access token is cached");
    }

    [Test]
    public async Task Ess_apns_sender_uses_a_signed_provider_token_and_reports_gone_tokens()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var options = new ApnsOptions(key.ExportPkcs8PrivateKeyPem(), "KEY123", "TEAM456", "com.perusahaan.essapp", Production: false);
        var handler = new FakePushHandler(call => call.Uri.AbsolutePath.EndsWith("tok-gone")
            ? (HttpStatusCode.Gone, """{"reason":"Unregistered"}""") : (HttpStatusCode.OK, ""));
        var sender = new ApnsPushSender(options, new HttpClient(handler), TimeProvider.System, NullLogger.Instance) { BaseUri = new("https://apns.test") };
        Assert.Equal("api.sandbox.push.apple.com", new ApnsPushSender(options, new HttpClient(handler), TimeProvider.System, NullLogger.Instance).BaseUri.Host, "sandbox host for development builds");

        var dead = await ((IEssPlatformPushSender)sender).SendAsync([PushTarget("ios", "tok-ok"), PushTarget("ios", "tok-gone")], PushMessage(), default);
        Assert.Equal("tok-gone", string.Join(",", dead), "410 means the token is gone");

        var call = handler.Calls.First();
        Assert.True(call.Method == "POST" && call.Uri.AbsolutePath == "/3/device/tok-ok", "device path");
        Assert.True(call.Headers["apns-topic"] == "com.perusahaan.essapp" && call.Headers["apns-push-type"] == "alert", "topic and push type");
        Assert.True(call.Authorization!.StartsWith("bearer "), "bearer provider token");
        var (header, claims, input, signature) = PushJwtParts(call.Authorization["bearer ".Length..]);
        Assert.True(header.GetProperty("alg").GetString() == "ES256" && header.GetProperty("kid").GetString() == "KEY123" && claims.GetProperty("iss").GetString() == "TEAM456", "provider token claims");
        Assert.True(key.VerifyData(input, signature, HashAlgorithmName.SHA256), "provider token signed with the .p8 key");
        var body = JsonDocument.Parse(call.Body).RootElement;
        Assert.True(body.GetProperty("aps").GetProperty("alert").GetProperty("title").GetString()!.Contains("awaits your approval")
                    && body.GetProperty("type").GetString() == "claim_approval" && body.GetProperty("refId").GetString() == "EXP-2026-000012", "alert and the custom keys the app reads");
        Assert.Equal(handler.Calls[0].Authorization, handler.Calls[1].Authorization, "provider token reused");
    }

    [Test]
    public async Task Ess_push_sender_routes_by_platform_and_survives_a_failing_service()
    {
        var android = new RecordingPlatformSender { Dead = ["a-dead"] };
        var ios = new RecordingPlatformSender { Throw = true };
        var sender = new EssPushSender(android, ios, NullLogger.Instance);
        var dead = await sender.SendAsync([PushTarget("android", "a-dead"), PushTarget("ios", "i-1"), PushTarget("windows", "w-1")], PushMessage(), default);
        Assert.Equal("a-dead", string.Join(",", dead), "dead tokens from the working service; the failing one is skipped");
        Assert.Equal("a-dead", string.Join(",", android.Seen), "Android devices go to FCM only");
        Assert.Equal("i-1", string.Join(",", ios.Seen), "iOS devices go to APNs only");

        var unconfigured = new EssPushSender(null, null, NullLogger.Instance);
        Assert.Equal(0, (await unconfigured.SendAsync([PushTarget("android", "x")], PushMessage(), default)).Count, "no credentials: nothing sent, nothing removed");
    }

    private sealed class RecordingPlatformSender : IEssPlatformPushSender
    {
        public IReadOnlyList<string> Dead { get; init; } = [];
        public bool Throw { get; init; }
        public List<string> Seen { get; } = [];

        public Task<IReadOnlyList<string>> SendAsync(IReadOnlyList<EssDevice> devices, EssPushMessage message, CancellationToken ct)
        {
            Seen.AddRange(devices.Select(d => d.Token));
            return Throw ? throw new HttpRequestException("push service down") : Task.FromResult(Dead);
        }
    }
}
