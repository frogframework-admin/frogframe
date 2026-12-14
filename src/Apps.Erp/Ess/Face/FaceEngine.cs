// ---------------------------------------------------------------------------------------------------------------------
// A copy of this file also lives in the ESS mobile app: EssApp/Services/Face/FaceEngine.cs (only the namespace differs).
// The app and server MUST use the same code and model files so face scores on the phone and server are comparable.
// When changing either one, update both and bump ModelVersion.
// ---------------------------------------------------------------------------------------------------------------------
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace Apps.Erp.Ess.Face;

/// <summary>Face found by the detector, in original image coordinates (after EXIF orientation is applied).</summary>
/// <param name="Landmarks">5 YuNet points, ordered from left of the image: eye, eye, nose, mouth corner, mouth corner.</param>
public sealed record FaceBox(float X, float Y, float Width, float Height, float Score, SKPoint[] Landmarks);

/// <summary>L2-normalized embedding vector of a single face.</summary>
public sealed record FaceEmbedding(float[] Vector, FaceBox Face);

/// <summary>Reason an image cannot be used for face recognition.</summary>
public enum FaceProblem { None, NoFace, MultipleFaces, FaceTooSmall, LowConfidence, InvalidImage, OutsideGuide }

public sealed record FaceAnalysis(FaceEmbedding? Embedding, FaceProblem Problem);

/// <summary>Detection-only result (without embedding), for live camera feedback.</summary>
/// <param name="Face">Evaluated face (image coordinates after rotation), if any.</param>
public sealed record FaceCheck(FaceProblem Problem, FaceBox? Face);

/// <summary>
/// Free, commercially usable, fully offline face recognition:
/// <list type="bullet">
/// <item>Detection + 5 landmarks: <b>YuNet</b> (OpenCV Zoo, MIT) — <c>face_detection_yunet_2023mar.onnx</c>.</item>
/// <item>128-dim embedding: <b>SFace</b> (OpenCV Zoo, Apache-2.0) — <c>face_recognition_sface_2021dec_int8.onnx</c>.</item>
/// <item>Passive anti-spoof (optional): <b>MiniFASNetV2</b> 128x128 from suriAI/face-antispoof-onnx (Apache-2.0) —
/// <c>face_antispoof_minifasv2_128_int8.onnx</c> (= <c>models/best_model_quantized.onnx</c> in that repo).</item>
/// </list>
/// Preprocessing mirrors <c>cv::FaceDetectorYN</c> and <c>cv::FaceRecognizerSF</c> (OpenCV), so the official OpenCV
/// threshold (cosine ≥ 0.363 = same person) applies. Thread-safe: <see cref="InferenceSession.Run(IReadOnlyCollection{NamedOnnxValue})"/>
/// is safe to call concurrently.
/// </summary>
public sealed class FaceEngine : IDisposable
{
    public const string DetectorFile = "face_detection_yunet_2023mar.onnx";
    public const string RecognizerFile = "face_recognition_sface_2021dec_int8.onnx";
    public const string AntiSpoofFile = "face_antispoof_minifasv2_128_int8.onnx";
    public const string ModelName = "opencv-sface";
    /// <summary>Stored on Face Registration and sent on punch; bump when the model or preprocessing changes.</summary>
    public const string ModelVersion = "sface-2021dec-int8/yunet-2023mar/v1";

    /// <summary>Official OpenCV cosine threshold for SFace (same person when ≥ this value).</summary>
    public const double CosineThreshold = 0.363;
    /// <summary>0–1 score equivalent to <see cref="CosineThreshold"/>; matches the server's default <c>ess_min_face_score</c>.</summary>
    public const double ScoreAtThreshold = 0.8;
    /// <summary>Cosine considered a perfect match (score 1.0).</summary>
    private const double CosineForFullScore = 0.7;

    private const int DetectorInput = 640;          // YuNet 2023mar takes a fixed 640x640 input
    private const float MinDetectionScore = 0.75f;
    private const float NmsIou = 0.3f;
    private const float MinFaceSize = 80;            // pixels, on the original image
    private const int AlignedSize = 112;
    private const int AntiSpoofSize = 128;
    private const float AntiSpoofExpansion = 1.5f;  // square crop at 1.5x face box (model's default bbox_expansion_factor)
    private static readonly int[] Strides = [8, 16, 32];

    // 5-point ArcFace/SFace template for a 112x112 face (matches OpenCV alignCrop).
    private static readonly SKPoint[] Template112 =
    [
        new(38.2946f, 51.6963f), new(73.5318f, 51.5014f), new(56.0252f, 71.7366f),
        new(41.5493f, 92.3655f), new(70.7299f, 92.2041f),
    ];

    private readonly InferenceSession _detector;
    private readonly InferenceSession _recognizer;
    private readonly InferenceSession? _antiSpoof;
    private readonly string _detectorInput;
    private readonly string _recognizerInput;
    private readonly string? _antiSpoofInput;

    /// <param name="antiSpoofModel">Optional; without this model <see cref="RealProbability(byte[])"/> returns null.</param>
    public FaceEngine(byte[] detectorModel, byte[] recognizerModel, byte[]? antiSpoofModel = null)
    {
        var options = new Microsoft.ML.OnnxRuntime.SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        _detector = new InferenceSession(detectorModel, options);
        _recognizer = new InferenceSession(recognizerModel, options);
        _detectorInput = _detector.InputMetadata.Keys.First();
        _recognizerInput = _recognizer.InputMetadata.Keys.First();
        if (antiSpoofModel is { Length: > 0 })
        {
            _antiSpoof = new InferenceSession(antiSpoofModel, options);
            _antiSpoofInput = _antiSpoof.InputMetadata.Keys.First();
        }
    }

    public bool HasAntiSpoof => _antiSpoof is not null;

    public void Dispose()
    {
        _detector.Dispose();
        _recognizer.Dispose();
        _antiSpoof?.Dispose();
    }

    // ================================================================= main API

    /// <summary>
    /// Finds a single sufficiently large face and computes its embedding.
    /// <paramref name="allowMultipleFaces"/>: when true, uses the largest face (e.g. other people in background).
    /// </summary>
    public FaceAnalysis Analyze(byte[] imageBytes, bool allowMultipleFaces = true)
    {
        using var image = LoadUpright(imageBytes);
        if (image is null) return new FaceAnalysis(null, FaceProblem.InvalidImage);

        var faces = Detect(image);
        if (faces.Count == 0) return new FaceAnalysis(null, FaceProblem.NoFace);
        var face = faces.OrderByDescending(f => f.Width * f.Height).First();
        if (!allowMultipleFaces && faces.Count > 1) return new FaceAnalysis(null, FaceProblem.MultipleFaces);
        if (Math.Min(face.Width, face.Height) < MinFaceSize) return new FaceAnalysis(null, FaceProblem.FaceTooSmall);
        if (face.Score < MinDetectionScore) return new FaceAnalysis(null, FaceProblem.LowConfidence);

        return new FaceAnalysis(new FaceEmbedding(Embed(image, face), face), FaceProblem.None);
    }

    /// <summary>
    /// Detection only (~30–80 ms on phone), to enable the capture button only when a single clear face is present.
    /// <paramref name="guideAspect"/>: width/height aspect ratio of the camera guide oval (matches AttendancePhotoCrop:
    /// center crop of that ratio); when set, the face must be inside the oval and fill enough of it.
    /// <paramref name="rotateDegrees"/>: 0/90/180/270, for preview snapshots whose orientation differs from the screen.
    /// </summary>
    public FaceCheck Check(byte[] imageBytes, float? guideAspect = null, int rotateDegrees = 0)
    {
        using var loaded = LoadUpright(imageBytes);
        if (loaded is null) return new FaceCheck(FaceProblem.InvalidImage, null);
        using var rotated = rotateDegrees % 360 == 0 ? null : Rotate(loaded, rotateDegrees);
        var image = rotated ?? loaded;

        var faces = Detect(image);
        var confident = faces.Where(f => f.Score >= MinDetectionScore).ToList();
        if (confident.Count == 0)
            return faces.Count == 0 ? new FaceCheck(FaceProblem.NoFace, null) : new FaceCheck(FaceProblem.LowConfidence, faces[0]);
        if (confident.Count > 1) return new FaceCheck(FaceProblem.MultipleFaces, null);

        var face = confident[0];
        if (Math.Min(face.Width, face.Height) < MinFaceSize) return new FaceCheck(FaceProblem.FaceTooSmall, face);
        if (guideAspect is { } aspect and > 0)
        {
            // Oval area = center portion of the image with 'aspect' ratio (identical to attendance photo crop).
            float gw = image.Width, gh = image.Height;
            if (gw / gh > aspect) gw = gh * aspect;
            else gh = gw / aspect;
            float ex = image.Width / 2f, ey = image.Height / 2f;
            var dx = (face.X + face.Width / 2 - ex) / (gw / 2);
            var dy = (face.Y + face.Height / 2 - ey) / (gh / 2);
            if (dx * dx + dy * dy > 0.35f) return new FaceCheck(FaceProblem.OutsideGuide, face); // face center within ~60% of oval center
            if (face.Width < gw * 0.35f) return new FaceCheck(FaceProblem.FaceTooSmall, face);
        }
        return new FaceCheck(FaceProblem.None, face);
    }

    /// <summary>Cosine similarity of two embeddings (−1…1).</summary>
    public static double Cosine(IReadOnlyList<float> a, IReadOnlyList<double> b)
    {
        if (a.Count != b.Count) throw new ArgumentException("The face templates have different lengths.");
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Count; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * (double)a[i];
            nb += b[i] * b[i];
        }
        return na == 0 || nb == 0 ? 0 : dot / (Math.Sqrt(na) * Math.Sqrt(nb));
    }

    /// <summary>
    /// Maps cosine to a 0–1 score compared by the server against <c>ess_min_face_score</c>: 0 → 0,
    /// <see cref="CosineThreshold"/> → <see cref="ScoreAtThreshold"/> (0.8), ≥ 0.7 → 1. Linear in between.
    /// </summary>
    public static decimal ScoreFromCosine(double cosine)
    {
        double score;
        if (cosine <= 0) score = 0;
        else if (cosine < CosineThreshold) score = ScoreAtThreshold * cosine / CosineThreshold;
        else score = ScoreAtThreshold + (1 - ScoreAtThreshold) * Math.Min(1, (cosine - CosineThreshold) / (CosineForFullScore - CosineThreshold));
        return Math.Round((decimal)score, 4);
    }

    /// <summary>Averages multiple embeddings (registration), re-normalized to unit length.</summary>
    public static double[] Average(IReadOnlyList<float[]> vectors)
    {
        if (vectors.Count == 0) throw new ArgumentException("At least one face is required.", nameof(vectors));
        var sum = new double[vectors[0].Length];
        foreach (var v in vectors)
            for (var i = 0; i < sum.Length; i++) sum[i] += v[i];
        var norm = Math.Sqrt(sum.Sum(x => x * x));
        return norm == 0 ? sum : sum.Select(x => x / norm).ToArray();
    }

    // ================================================================= detection (YuNet)

    public IReadOnlyList<FaceBox> Detect(SKBitmap image)
    {
        var scale = DetectorInput / (float)Math.Max(image.Width, image.Height);
        using var input = new SKBitmap(new SKImageInfo(DetectorInput, DetectorInput, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(input))
        {
            canvas.Clear(SKColors.Black);
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium };
            // Letterbox at top-left corner: divide coordinates by 'scale' to map back to the original image.
            canvas.DrawBitmap(image, new SKRect(0, 0, image.Width * scale, image.Height * scale), paint);
        }

        // YuNet: NCHW, BGR channel order, 0–255 values without normalization.
        var tensor = ToTensor(input, bgr: true);
        using var results = _detector.Run([NamedOnnxValue.CreateFromTensor(_detectorInput, tensor)]);
        var outputs = results.ToDictionary(r => r.Name, r => r.AsEnumerable<float>().ToArray());

        var faces = new List<FaceBox>();
        foreach (var stride in Strides)
        {
            var cls = Output(outputs, $"cls_{stride}");
            var obj = Output(outputs, $"obj_{stride}");
            var bbox = Output(outputs, $"bbox_{stride}");
            var kps = Output(outputs, $"kps_{stride}");
            var cols = DetectorInput / stride;
            var rows = DetectorInput / stride;
            for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
            {
                var idx = r * cols + c;
                var score = MathF.Sqrt(Math.Clamp(cls[idx], 0, 1) * Math.Clamp(obj[idx], 0, 1));
                if (score < MinDetectionScore * 0.8f) continue;

                var cx = (c + bbox[idx * 4 + 0]) * stride;
                var cy = (r + bbox[idx * 4 + 1]) * stride;
                var w = MathF.Exp(bbox[idx * 4 + 2]) * stride;
                var h = MathF.Exp(bbox[idx * 4 + 3]) * stride;
                // Map back to original image coordinates (pixel centers at integer coordinates, matching OpenCV).
                var landmarks = new SKPoint[5];
                for (var n = 0; n < 5; n++)
                    landmarks[n] = new SKPoint(Unscale((kps[idx * 10 + 2 * n] + c) * stride, scale), Unscale((kps[idx * 10 + 2 * n + 1] + r) * stride, scale));
                faces.Add(new FaceBox(Unscale(cx - w / 2, scale), Unscale(cy - h / 2, scale), w / scale, h / scale, score, landmarks));
            }
        }
        return Nms(faces);
    }

    private static float Unscale(float v, float scale) => (v + 0.5f) / scale - 0.5f;

    private static float[] Output(Dictionary<string, float[]> outputs, string name) =>
        outputs.TryGetValue(name, out var v) ? v
            : throw new InvalidOperationException($"The face detector model has no '{name}' output. Use {DetectorFile} from OpenCV Zoo.");

    private static List<FaceBox> Nms(List<FaceBox> faces)
    {
        var kept = new List<FaceBox>();
        foreach (var f in faces.OrderByDescending(f => f.Score))
            if (kept.All(k => Iou(k, f) < NmsIou)) kept.Add(f);
        return kept;
    }

    private static float Iou(FaceBox a, FaceBox b)
    {
        var x1 = Math.Max(a.X, b.X);
        var y1 = Math.Max(a.Y, b.Y);
        var x2 = Math.Min(a.X + a.Width, b.X + b.Width);
        var y2 = Math.Min(a.Y + a.Height, b.Y + b.Height);
        var inter = Math.Max(0, x2 - x1) * Math.Max(0, y2 - y1);
        var union = a.Width * a.Height + b.Width * b.Height - inter;
        return union <= 0 ? 0 : inter / union;
    }

    // ================================================================= pengenalan (SFace)

    public float[] Embed(SKBitmap image, FaceBox face)
    {
        using var aligned = Align(image, face.Landmarks);
        // SFace (FaceRecognizerSF): NCHW, urutan kanal RGB (swapRB dari BGR OpenCV), nilai 0–255.
        var tensor = ToTensor(aligned, bgr: false);
        using var results = _recognizer.Run([NamedOnnxValue.CreateFromTensor(_recognizerInput, tensor)]);
        var vector = results.First().AsEnumerable<float>().ToArray();
        var norm = MathF.Sqrt(vector.Sum(v => v * v));
        if (norm > 0)
            for (var i = 0; i < vector.Length; i++) vector[i] /= norm;
        return vector;
    }

    /// <summary>Meluruskan wajah ke 112x112 dengan transformasi similarity (rotasi + skala + geser) dari 5 landmark.</summary>
    private static SKBitmap Align(SKBitmap image, SKPoint[] src)
    {
        // Kuadrat terkecil untuk dst = [a −b; b a]·src + t (Umeyama tanpa refleksi).
        float msx = src.Average(p => p.X), msy = src.Average(p => p.Y);
        float mdx = Template112.Average(p => p.X), mdy = Template112.Average(p => p.Y);
        double num1 = 0, num2 = 0, den = 0;
        for (var i = 0; i < 5; i++)
        {
            double sx = src[i].X - msx, sy = src[i].Y - msy;
            double dx = Template112[i].X - mdx, dy = Template112[i].Y - mdy;
            num1 += sx * dx + sy * dy;
            num2 += sx * dy - sy * dx;
            den += sx * sx + sy * sy;
        }
        if (den <= 0) throw new InvalidOperationException("Invalid face landmarks.");
        var a = (float)(num1 / den);
        var b = (float)(num2 / den);
        var tx = mdx - (a * msx - b * msy);
        var ty = mdy - (b * msx + a * msy);
        // Landmark & template memakai konvensi OpenCV (pusat piksel = bilangan bulat); Skia memakai x + 0,5.
        // Sesuaikan translasi agar hasilnya sama dengan cv::warpAffine (diuji: piksel beda maks. 1).
        tx += 0.5f - 0.5f * a + 0.5f * b;
        ty += 0.5f - 0.5f * b - 0.5f * a;

        var aligned = new SKBitmap(new SKImageInfo(AlignedSize, AlignedSize, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(aligned);
        canvas.Clear(SKColors.Black);
        canvas.SetMatrix(new SKMatrix(a, -b, tx, b, a, ty, 0, 0, 1));
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
        canvas.DrawBitmap(image, 0, 0, paint);
        canvas.Flush();
        return aligned;
    }

    // ================================================================= liveness

    /// <summary>
    /// Head-turn ratio from landmarks: (nose x − eye-midpoint x) / eye distance. ~0 when facing straight; ±30° turn
    /// gives ±0.3–0.5. Tilting a flat photo shifts this ratio very little (tested: range ≤ 0.24 at ±50° tilt),
    /// so a "turn left then right" challenge defeats printed photos and static phone screens.
    /// </summary>
    public static float Yaw(FaceBox face)
    {
        var l = face.Landmarks;
        var midX = (l[0].X + l[1].X) / 2;
        var dx = l[1].X - l[0].X;
        var dy = l[1].Y - l[0].Y;
        var eyes = MathF.Sqrt(dx * dx + dy * dy);
        return eyes <= 0 ? 0 : (l[2].X - midX) / eyes;
    }

    /// <summary>
    /// Probability that the largest face in the image is a real face (not a photo/screen), 0–1; null without
    /// anti-spoof model or when no face is found. Passive signal: combine with an active challenge, never use alone.
    /// </summary>
    public double? RealProbability(byte[] imageBytes)
    {
        if (_antiSpoof is null) return null;
        using var image = LoadUpright(imageBytes);
        if (image is null) return null;
        var faces = Detect(image);
        if (faces.Count == 0) return null;
        return RealProbability(image, faces.OrderByDescending(f => f.Width * f.Height).First());
    }

    public double? RealProbability(SKBitmap image, FaceBox face)
    {
        if (_antiSpoof is null) return null;
        using var crop = AntiSpoofCrop(image, face);
        // Model: NCHW, RGB, 0–1 values; output logits [real, fake].
        var tensor = ToTensor(crop, bgr: false, scale: 1f / 255f);
        using var results = _antiSpoof.Run([NamedOnnxValue.CreateFromTensor(_antiSpoofInput!, tensor)]);
        var logits = results.First().AsEnumerable<float>().ToArray();
        return 1.0 / (1.0 + Math.Exp(-(logits[0] - logits[1])));
    }

    /// <summary>Square crop at 1.5x face box with reflection padding (BORDER_REFLECT_101), resized to 128x128.</summary>
    private static SKBitmap AntiSpoofCrop(SKBitmap image, FaceBox face)
    {
        var side = (int)(Math.Max(face.Width, face.Height) * AntiSpoofExpansion);
        side = Math.Max(side, 1);
        var cx = face.X + face.Width / 2;
        var cy = face.Y + face.Height / 2;
        var x0 = (int)(cx - Math.Max(face.Width, face.Height) * AntiSpoofExpansion / 2);
        var y0 = (int)(cy - Math.Max(face.Width, face.Height) * AntiSpoofExpansion / 2);

        // Copy per pixel (Rgba8888 = 4 bytes) using reflected indices for out-of-bounds areas.
        var src = MemoryMarshal.Cast<byte, int>(image.GetPixelSpan());
        var srcStride = image.RowBytes / 4;
        var buffer = new int[side * side];
        for (var y = 0; y < side; y++)
        {
            var row = Reflect101(y0 + y, image.Height) * srcStride;
            for (var x = 0; x < side; x++)
                buffer[y * side + x] = src[row + Reflect101(x0 + x, image.Width)];
        }
        using var square = new SKBitmap(new SKImageInfo(side, side, SKColorType.Rgba8888, SKAlphaType.Premul));
        Marshal.Copy(buffer, 0, square.GetPixels(), buffer.Length);

        var resized = new SKBitmap(new SKImageInfo(AntiSpoofSize, AntiSpoofSize, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(resized);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        canvas.DrawBitmap(square, new SKRect(0, 0, AntiSpoofSize, AntiSpoofSize), paint);
        return resized;
    }

    /// <summary>Reflection index without repeating edge pixels (OpenCV BORDER_REFLECT_101): −1 → 1, n → n−2.</summary>
    private static int Reflect101(int i, int n)
    {
        if (n == 1) return 0;
        var period = 2 * (n - 1);
        i %= period;
        if (i < 0) i += period;
        return i < n ? i : period - i;
    }

    // ================================================================= image utilities

    private static DenseTensor<float> ToTensor(SKBitmap bitmap, bool bgr, float scale = 1f)
    {
        int w = bitmap.Width, h = bitmap.Height, plane = w * h;
        var data = new float[3 * plane];
        var pixels = bitmap.GetPixelSpan(); // Rgba8888: R, G, B, A per pixel (opaque image, premul = as-is)
        for (var i = 0; i < plane; i++)
        {
            float r = pixels[i * 4] * scale, g = pixels[i * 4 + 1] * scale, b = pixels[i * 4 + 2] * scale;
            data[i] = bgr ? b : r;
            data[plane + i] = g;
            data[2 * plane + i] = bgr ? r : b;
        }
        return new DenseTensor<float>(data, [1, 3, h, w]);
    }

    /// <summary>Rotates an image clockwise by a multiple of 90 degrees.</summary>
    public static SKBitmap Rotate(SKBitmap source, int degrees)
    {
        var d = ((degrees % 360) + 360) % 360;
        float w = source.Width, h = source.Height;
        var swap = d is 90 or 270;
        var m = d switch
        {
            90 => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),   // (x, y) → (h − y, x)
            180 => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            270 => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),  // (x, y) → (y, w − x)
            _ => SKMatrix.Identity,
        };
        var rotated = new SKBitmap(new SKImageInfo(swap ? source.Height : source.Width, swap ? source.Width : source.Height,
            SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(rotated);
        canvas.SetMatrix(m);
        canvas.DrawBitmap(source, 0, 0);
        return rotated;
    }

    /// <summary>Decodes JPEG/PNG to Rgba8888 with EXIF orientation applied; null if not an image.</summary>
    public static SKBitmap? LoadUpright(byte[] bytes)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null) return null;
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var decoded = new SKBitmap(info);
        if (codec.GetPixels(info, decoded.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            decoded.Dispose();
            return null;
        }

        var origin = codec.EncodedOrigin;
        if (origin == SKEncodedOrigin.TopLeft) return decoded;

        float w = decoded.Width, h = decoded.Height;
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        // Matrix mapping stored pixels to upright position (x' = sx·x + kx·y + tx, y' = ky·x + sy·y + ty).
        var m = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity,
        };
        var upright = new SKBitmap(new SKImageInfo(swap ? decoded.Height : decoded.Width, swap ? decoded.Width : decoded.Height,
            SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(upright))
        {
            canvas.SetMatrix(m);
            canvas.DrawBitmap(decoded, 0, 0);
        }
        decoded.Dispose();
        return upright;
    }
}
