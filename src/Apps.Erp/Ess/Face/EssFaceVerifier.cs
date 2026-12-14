using Framework.Documents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Apps.Erp.Ess.Face;

/// <summary>Result of checking an attendance photo on the server.</summary>
/// <param name="Score">0–1 (same scale as the app, see <see cref="FaceEngine.ScoreFromCosine"/>); null when no face was found.</param>
/// <param name="RealProbability">Anti-spoof: probability the face is real (not a photo or screen); null without that model.</param>
public sealed record EssServerFaceCheck(decimal? Score, FaceProblem Problem, double? RealProbability = null);

/// <summary>
/// Server-side face verification with the same models and code as the ESS app (<see cref="FaceEngine"/>), so a modified
/// app cannot simply send a high score:
/// <list type="bullet">
/// <item>registration: the template is recomputed from the photos HR verifies;</item>
/// <item>attendance: the score is recomputed from the punch photo.</item>
/// </list>
/// Optional: when the model files are missing (<c>Ess:Face:ModelDir</c>, default <c>models/face</c> next to the app),
/// <see cref="IsAvailable"/> is false and the app's score is used as before.
/// </summary>
public sealed class EssFaceVerifier(IConfiguration config, ILogger<EssFaceVerifier> log) : IDisposable
{
    private readonly Lazy<FaceEngine?> _engine = new(() => Load(config, log), LazyThreadSafetyMode.ExecutionAndPublication);

    public bool IsAvailable => _engine.Value is not null;

    /// <summary>True when templates of this model version can be compared with this server's engine.</summary>
    public bool Supports(string? modelVersion) => IsAvailable && modelVersion == FaceEngine.ModelVersion;

    private static FaceEngine? Load(IConfiguration config, ILogger log)
    {
        var dir = config["Ess:Face:ModelDir"] is { Length: > 0 } configured
            ? configured
            : Path.Combine(AppContext.BaseDirectory, "models", "face");
        var detector = Path.Combine(dir, FaceEngine.DetectorFile);
        var recognizer = Path.Combine(dir, FaceEngine.RecognizerFile);
        var antiSpoof = Path.Combine(dir, FaceEngine.AntiSpoofFile); // optional
        if (!File.Exists(detector) || !File.Exists(recognizer))
        {
            log.LogWarning("ESS face models not found in {Dir}; face scores from the app are not verified on the server.", dir);
            return null;
        }
        try
        {
            var engine = new FaceEngine(File.ReadAllBytes(detector), File.ReadAllBytes(recognizer),
                File.Exists(antiSpoof) ? File.ReadAllBytes(antiSpoof) : null);
            log.LogInformation("ESS face verification enabled ({Version}, anti-spoof {AntiSpoof}).",
                FaceEngine.ModelVersion, engine.HasAntiSpoof ? "on" : "off");
            return engine;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "ESS face models in {Dir} could not be loaded; face scores from the app are not verified on the server.", dir);
            return null;
        }
    }

    /// <summary>
    /// Template from registration photos: every photo must show one clear face, all of the same person.
    /// Throws <see cref="ValidationFailedException"/> with a message for the employee otherwise.
    /// </summary>
    public async Task<double[]> TemplateFromPhotosAsync(IReadOnlyList<byte[]> photos, CancellationToken ct)
    {
        var engine = _engine.Value ?? throw new InvalidOperationException("Face verification is not available on this server.");
        var vectors = new List<float[]>();
        for (var i = 0; i < photos.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var photo = photos[i];
            var analysis = await Task.Run(() => engine.Analyze(photo, allowMultipleFaces: false), ct);
            if (analysis.Embedding is null)
                throw new ValidationFailedException([new FieldError($"photo_{i + 1}", $"Photo {i + 1}: {Describe(analysis.Problem)}")]);
            vectors.Add(analysis.Embedding.Vector);
        }
        var template = FaceEngine.Average(vectors);
        for (var i = 0; i < vectors.Count; i++)
            if (FaceEngine.Cosine(vectors[i], template) < FaceEngine.CosineThreshold)
                throw new ValidationFailedException([new FieldError($"photo_{i + 1}", $"Photo {i + 1} does not show the same person as the other photos.")]);
        return template;
    }

    /// <summary>Score of the face on an attendance photo against the employee's verified template.</summary>
    public async Task<EssServerFaceCheck> CheckAsync(byte[] photo, IReadOnlyList<double> template, CancellationToken ct)
    {
        var engine = _engine.Value ?? throw new InvalidOperationException("Face verification is not available on this server.");
        var analysis = await Task.Run(() => engine.Analyze(photo), ct);
        if (analysis.Embedding is null) return new EssServerFaceCheck(null, analysis.Problem);
        var real = engine.HasAntiSpoof ? await Task.Run(() => engine.RealProbability(photo), ct) : null;
        return new EssServerFaceCheck(FaceEngine.ScoreFromCosine(FaceEngine.Cosine(analysis.Embedding.Vector, template)), FaceProblem.None, real);
    }

    public static string Describe(FaceProblem problem) => problem switch
    {
        FaceProblem.NoFace => "no face was found",
        FaceProblem.MultipleFaces => "more than one face is visible",
        FaceProblem.FaceTooSmall => "the face is too small",
        FaceProblem.LowConfidence => "the face is not clear enough",
        FaceProblem.InvalidImage => "the image could not be read",
        FaceProblem.OutsideGuide => "the face is not centered",
        _ => "the face could not be checked",
    };

    public void Dispose()
    {
        if (_engine.IsValueCreated) _engine.Value?.Dispose();
    }
}
