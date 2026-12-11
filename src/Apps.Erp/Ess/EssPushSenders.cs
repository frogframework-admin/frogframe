using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Apps.Erp.Ess;

/// <param name="ProjectId">Firebase project id.</param>
/// <param name="ClientEmail">Service account e-mail (<c>client_email</c>).</param>
/// <param name="PrivateKeyPem">Service account private key (<c>private_key</c>, PKCS#8 PEM).</param>
/// <param name="TokenUri">OAuth token endpoint of the service account.</param>
public sealed record FcmOptions(string ProjectId, string ClientEmail, string PrivateKeyPem, string TokenUri = "https://oauth2.googleapis.com/token");

/// <param name="KeyPem">The APNs auth key (.p8 file contents, PKCS#8 PEM).</param>
/// <param name="BundleId">App id, e.g. com.perusahaan.essapp (the <c>apns-topic</c>).</param>
/// <param name="Production">False sends through the APNs sandbox (development builds).</param>
public sealed record ApnsOptions(string KeyPem, string KeyId, string TeamId, string BundleId, bool Production);

/// <summary>Delivery to one push service. Returns the tokens it rejected as permanently invalid.</summary>
internal interface IEssPlatformPushSender
{
    Task<IReadOnlyList<string>> SendAsync(IReadOnlyList<EssDevice> devices, EssPushMessage message, CancellationToken ct);
}

/// <summary>
/// The production <see cref="IEssPushSender"/>: Android devices through FCM HTTP v1, iOS devices through APNs. A platform whose
/// credentials are not configured is skipped (logged), so the app still runs without push. Configuration (section <c>Ess:Push</c>):
/// <list type="bullet">
/// <item><c>Fcm:ServiceAccountFile</c> (path of the Firebase service account JSON, e.g. a Docker secret) or <c>Fcm:ServiceAccountJson</c>; optional <c>Fcm:ProjectId</c>.</item>
/// <item><c>Apns:KeyFile</c> (path of the .p8 key) or <c>Apns:Key</c> (its contents), <c>Apns:KeyId</c>, <c>Apns:TeamId</c>, <c>Apns:BundleId</c>, <c>Apns:Production</c> (default true).</item>
/// </list>
/// </summary>
public sealed class EssPushSender : IEssPushSender
{
    private readonly IEssPlatformPushSender? _android;
    private readonly IEssPlatformPushSender? _ios;
    private readonly ILogger _log;

    public EssPushSender(IConfiguration configuration, ILogger<EssPushSender> log, TimeProvider? clock = null)
    {
        _log = log;
        clock ??= TimeProvider.System;
        var section = configuration.GetSection("Ess:Push");
        try
        {
            if (LoadFcm(section.GetSection("Fcm")) is { } fcm) _android = new FcmPushSender(fcm, new HttpClient(), clock, log);
            if (LoadApns(section.GetSection("Apns")) is { } apns) _ios = new ApnsPushSender(apns, CreateHttp2Client(), clock, log);
        }
        catch (Exception ex) when (ex is IOException or JsonException or CryptographicException or FormatException or UnauthorizedAccessException)
        {
            log.LogError(ex, "ESS push credentials could not be loaded; push stays disabled for the platform being configured");
        }
        if (_android is null) log.LogWarning("ESS push: FCM is not configured (Ess:Push:Fcm); Android devices receive no push");
        if (_ios is null) log.LogWarning("ESS push: APNs is not configured (Ess:Push:Apns); iOS devices receive no push");
    }

    internal EssPushSender(IEssPlatformPushSender? android, IEssPlatformPushSender? ios, ILogger log) =>
        (_android, _ios, _log) = (android, ios, log);

    public async Task<IReadOnlyList<string>> SendAsync(IReadOnlyList<EssDevice> devices, EssPushMessage message, CancellationToken ct = default)
    {
        var dead = new List<string>();
        foreach (var group in devices.GroupBy(d => d.Platform))
        {
            var sender = group.Key switch { "android" => _android, "ios" => _ios, _ => null };
            if (sender is null) continue;
            try { dead.AddRange(await sender.SendAsync(group.ToList(), message, ct)); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or CryptographicException)
            {
                _log.LogWarning(ex, "ESS push to {Platform} failed", group.Key);
            }
        }
        return dead;
    }

    private static FcmOptions? LoadFcm(IConfigurationSection s)
    {
        var json = s["ServiceAccountJson"] is { Length: > 0 } inline ? inline
                 : s["ServiceAccountFile"] is { Length: > 0 } path ? File.ReadAllText(path) : null;
        if (json is null) return null;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string Required(string name) => root.TryGetProperty(name, out var v) && v.GetString() is { Length: > 0 } text
            ? text : throw new FormatException($"Firebase service account JSON has no '{name}'");
        var project = s["ProjectId"] is { Length: > 0 } p ? p : Required("project_id");
        var tokenUri = root.TryGetProperty("token_uri", out var t) && t.GetString() is { Length: > 0 } uri ? uri : "https://oauth2.googleapis.com/token";
        return new FcmOptions(project, Required("client_email"), Required("private_key"), tokenUri);
    }

    private static ApnsOptions? LoadApns(IConfigurationSection s)
    {
        var key = s["Key"] is { Length: > 0 } inline ? inline : s["KeyFile"] is { Length: > 0 } path ? File.ReadAllText(path) : null;
        if (key is null) return null;
        string Required(string name) => s[name] is { Length: > 0 } v ? v : throw new FormatException($"Ess:Push:Apns:{name} is required");
        return new ApnsOptions(key, Required("KeyId"), Required("TeamId"), Required("BundleId"), !bool.TryParse(s["Production"], out var prod) || prod);
    }

    private static HttpClient CreateHttp2Client() =>
        new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(30) })
        {
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrHigher,
        };
}

internal static class PushJwt
{
    public static string Base64Url(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Sign(object header, object claims, Func<byte[], byte[]> sign)
    {
        var opts = JsonSerializerOptions.Web;
        var signingInput = Base64Url(JsonSerializer.SerializeToUtf8Bytes(header, opts)) + "." + Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims, opts));
        return signingInput + "." + Base64Url(sign(Encoding.ASCII.GetBytes(signingInput)));
    }
}

/// <summary>FCM HTTP v1. Data-only messages: the app builds the notification itself (foreground and background alike).</summary>
internal sealed class FcmPushSender(FcmOptions options, HttpClient http, TimeProvider clock, ILogger log) : IEssPlatformPushSender
{
    internal const string Scope = "https://www.googleapis.com/auth/firebase.messaging";
    internal Uri SendUri { get; init; } = new($"https://fcm.googleapis.com/v1/projects/{options.ProjectId}/messages:send");

    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _accessToken;
    private DateTimeOffset _expires;

    public async Task<IReadOnlyList<string>> SendAsync(IReadOnlyList<EssDevice> devices, EssPushMessage message, CancellationToken ct)
    {
        var dead = new List<string>();
        foreach (var device in devices)
        {
            using var response = await PostAsync(device.Token, message, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                _accessToken = null; // expired or revoked: fetch a new one for the next push
                log.LogWarning("FCM rejected the access token (401)");
                continue;
            }
            if (response.IsSuccessStatusCode) continue;
            var body = await response.Content.ReadAsStringAsync(ct);
            if (IsUnregistered(response.StatusCode, body)) dead.Add(device.Token);
            else log.LogWarning("FCM push failed: {Status} {Body}", (int)response.StatusCode, body.Length > 300 ? body[..300] : body);
        }
        return dead;
    }

    private async Task<HttpResponseMessage> PostAsync(string deviceToken, EssPushMessage m, CancellationToken ct)
    {
        var data = new Dictionary<string, string> { ["title"] = m.Title, ["body"] = m.Body, ["type"] = m.Type };
        if (m.RefId is not null) data["refId"] = m.RefId;
        if (m.DocType is not null) data["docType"] = m.DocType;
        if (m.DocName is not null) data["docName"] = m.DocName;
        using var request = new HttpRequestMessage(HttpMethod.Post, SendUri)
        {
            Content = JsonContent.Create(new { message = new { token = deviceToken, android = new { priority = "high" }, data } }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(ct));
        return await http.SendAsync(request, ct);
    }

    private static bool IsUnregistered(HttpStatusCode status, string body) =>
        // A bare 404 can also mean a wrong project id, which must not wipe every token: require FCM's own error code.
        body.Contains("UNREGISTERED", StringComparison.Ordinal)
        || (status == HttpStatusCode.BadRequest && body.Contains("not a valid FCM registration token", StringComparison.OrdinalIgnoreCase));

    private async Task<string> AccessTokenAsync(CancellationToken ct)
    {
        await _tokenLock.WaitAsync(ct);
        try
        {
            if (_accessToken is not null && clock.GetUtcNow() < _expires - TimeSpan.FromMinutes(1)) return _accessToken;

            using var rsa = RSA.Create();
            rsa.ImportFromPem(options.PrivateKeyPem);
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            var assertion = PushJwt.Sign(new { alg = "RS256", typ = "JWT" },
                new { iss = options.ClientEmail, scope = Scope, aud = options.TokenUri, iat = now, exp = now + 3600 },
                input => rsa.SignData(input, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

            using var response = await http.PostAsync(options.TokenUri, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer", ["assertion"] = assertion,
            }), ct);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            _accessToken = doc.RootElement.GetProperty("access_token").GetString() ?? throw new InvalidOperationException("Google returned no access_token");
            _expires = clock.GetUtcNow().AddSeconds(doc.RootElement.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 3600);
            return _accessToken;
        }
        finally { _tokenLock.Release(); }
    }
}

/// <summary>APNs over HTTP/2 with a token-based (.p8) provider token.</summary>
internal sealed class ApnsPushSender(ApnsOptions options, HttpClient http, TimeProvider clock, ILogger log) : IEssPlatformPushSender
{
    internal Uri BaseUri { get; init; } = new(options.Production ? "https://api.push.apple.com" : "https://api.sandbox.push.apple.com");

    private string? _jwt;
    private DateTimeOffset _issued;

    public async Task<IReadOnlyList<string>> SendAsync(IReadOnlyList<EssDevice> devices, EssPushMessage m, CancellationToken ct)
    {
        var dead = new List<string>();
        var payload = new Dictionary<string, object?>
        {
            ["aps"] = new { alert = new { title = m.Title, body = m.Body }, sound = "default" },
            ["type"] = m.Type, ["refId"] = m.RefId, ["docType"] = m.DocType, ["docName"] = m.DocName,
        };
        foreach (var device in devices)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(BaseUri, $"/3/device/{device.Token}"))
            {
                Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrHigher,
                Content = JsonContent.Create(payload),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("bearer", ProviderToken());
            request.Headers.TryAddWithoutValidation("apns-topic", options.BundleId);
            request.Headers.TryAddWithoutValidation("apns-push-type", "alert");
            request.Headers.TryAddWithoutValidation("apns-priority", "10");
            using var response = await http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode) continue;
            var body = await response.Content.ReadAsStringAsync(ct);
            if (response.StatusCode == HttpStatusCode.Gone || body.Contains("BadDeviceToken", StringComparison.Ordinal)) dead.Add(device.Token);
            else
            {
                if (body.Contains("ExpiredProviderToken", StringComparison.Ordinal)) _jwt = null;
                log.LogWarning("APNs push failed: {Status} {Body}", (int)response.StatusCode, body.Length > 300 ? body[..300] : body);
            }
        }
        return dead;
    }

    /// <summary>Provider token, reused for 40 minutes (Apple accepts 20–60 minutes).</summary>
    private string ProviderToken()
    {
        if (_jwt is not null && clock.GetUtcNow() - _issued < TimeSpan.FromMinutes(40)) return _jwt;
        using var key = ECDsa.Create();
        key.ImportFromPem(options.KeyPem);
        _issued = clock.GetUtcNow();
        return _jwt = PushJwt.Sign(new { alg = "ES256", kid = options.KeyId }, new { iss = options.TeamId, iat = _issued.ToUnixTimeSeconds() },
            input => key.SignData(input, HashAlgorithmName.SHA256));
    }
}
