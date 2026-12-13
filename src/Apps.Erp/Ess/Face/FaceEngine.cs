// ---------------------------------------------------------------------------------------------------------------------
// Salinan file ini juga ada di aplikasi ESS: EssApp/Services/Face/FaceEngine.cs (hanya namespace yang berbeda).
// Aplikasi dan server WAJIB memakai kode dan file model yang sama, agar skor wajah di HP dan di server sebanding.
// Bila mengubah salah satu, ubah keduanya dan naikkan ModelVersion.
// ---------------------------------------------------------------------------------------------------------------------
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace Apps.Erp.Ess.Face;

/// <summary>Wajah yang ditemukan detektor, dalam koordinat gambar asli (setelah orientasi EXIF diterapkan).</summary>
/// <param name="Landmarks">5 titik YuNet, urut dari sisi kiri gambar: mata, mata, hidung, sudut mulut, sudut mulut.</param>
public sealed record FaceBox(float X, float Y, float Width, float Height, float Score, SKPoint[] Landmarks);

/// <summary>Embedding (vektor ternormalisasi L2) dari satu wajah.</summary>
public sealed record FaceEmbedding(float[] Vector, FaceBox Face);

/// <summary>Alasan gambar tidak bisa dipakai untuk pengenalan wajah.</summary>
public enum FaceProblem { None, NoFace, MultipleFaces, FaceTooSmall, LowConfidence, InvalidImage }

public sealed record FaceAnalysis(FaceEmbedding? Embedding, FaceProblem Problem);

/// <summary>
/// Pengenalan wajah gratis dan boleh dipakai komersial, sepenuhnya offline:
/// <list type="bullet">
/// <item>Deteksi + 5 landmark: <b>YuNet</b> (OpenCV Zoo, MIT) — <c>face_detection_yunet_2023mar.onnx</c>.</item>
/// <item>Embedding 128 dimensi: <b>SFace</b> (OpenCV Zoo, Apache-2.0) — <c>face_recognition_sface_2021dec_int8.onnx</c>.</item>
/// </list>
/// Pra-proses meniru <c>cv::FaceDetectorYN</c> dan <c>cv::FaceRecognizerSF</c> (OpenCV), sehingga ambang resmi OpenCV
/// (cosine ≥ 0.363 = orang yang sama) berlaku. Thread-safe: <see cref="InferenceSession.Run(IReadOnlyCollection{NamedOnnxValue})"/>
/// aman dipanggil paralel.
/// </summary>
public sealed class FaceEngine : IDisposable
{
    public const string DetectorFile = "face_detection_yunet_2023mar.onnx";
    public const string RecognizerFile = "face_recognition_sface_2021dec_int8.onnx";
    public const string ModelName = "opencv-sface";
    /// <summary>Disimpan di Face Registration dan dikirim saat absen; ganti bila model atau pra-proses berubah.</summary>
    public const string ModelVersion = "sface-2021dec-int8/yunet-2023mar/v1";

    /// <summary>Ambang cosine resmi OpenCV untuk SFace (orang yang sama bila ≥ nilai ini).</summary>
    public const double CosineThreshold = 0.363;
    /// <summary>Skor 0–1 yang setara dengan <see cref="CosineThreshold"/>; sama dengan default <c>ess_min_face_score</c> server.</summary>
    public const double ScoreAtThreshold = 0.8;
    /// <summary>Cosine yang dianggap cocok sempurna (skor 1.0).</summary>
    private const double CosineForFullScore = 0.7;

    private const int DetectorInput = 640;          // YuNet 2023mar memakai masukan tetap 640x640
    private const float MinDetectionScore = 0.75f;
    private const float NmsIou = 0.3f;
    private const float MinFaceSize = 80;            // piksel, pada gambar asli
    private const int AlignedSize = 112;
    private static readonly int[] Strides = [8, 16, 32];

    // Template 5 titik ArcFace/SFace untuk wajah 112x112 (sama dengan alignCrop OpenCV).
    private static readonly SKPoint[] Template112 =
    [
        new(38.2946f, 51.6963f), new(73.5318f, 51.5014f), new(56.0252f, 71.7366f),
        new(41.5493f, 92.3655f), new(70.7299f, 92.2041f),
    ];

    private readonly InferenceSession _detector;
    private readonly InferenceSession _recognizer;
    private readonly string _detectorInput;
    private readonly string _recognizerInput;

    public FaceEngine(byte[] detectorModel, byte[] recognizerModel)
    {
        var options = new Microsoft.ML.OnnxRuntime.SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        _detector = new InferenceSession(detectorModel, options);
        _recognizer = new InferenceSession(recognizerModel, options);
        _detectorInput = _detector.InputMetadata.Keys.First();
        _recognizerInput = _recognizer.InputMetadata.Keys.First();
    }

    public void Dispose()
    {
        _detector.Dispose();
        _recognizer.Dispose();
    }

    // ================================================================= API utama

    /// <summary>
    /// Mencari tepat satu wajah yang cukup besar lalu menghitung embedding-nya.
    /// <paramref name="allowMultipleFaces"/>: bila true, wajah terbesar dipakai (mis. ada orang lain di latar).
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

    /// <summary>Kemiripan cosine dua embedding (−1…1).</summary>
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
    /// Mengubah cosine menjadi skor 0–1 yang dibandingkan server dengan <c>ess_min_face_score</c>: 0 → 0,
    /// <see cref="CosineThreshold"/> → <see cref="ScoreAtThreshold"/> (0.8), ≥ 0.7 → 1. Linear di antaranya.
    /// </summary>
    public static decimal ScoreFromCosine(double cosine)
    {
        double score;
        if (cosine <= 0) score = 0;
        else if (cosine < CosineThreshold) score = ScoreAtThreshold * cosine / CosineThreshold;
        else score = ScoreAtThreshold + (1 - ScoreAtThreshold) * Math.Min(1, (cosine - CosineThreshold) / (CosineForFullScore - CosineThreshold));
        return Math.Round((decimal)score, 4);
    }

    /// <summary>Rata-rata beberapa embedding (registrasi), dinormalisasi ulang ke panjang 1.</summary>
    public static double[] Average(IReadOnlyList<float[]> vectors)
    {
        if (vectors.Count == 0) throw new ArgumentException("At least one face is required.", nameof(vectors));
        var sum = new double[vectors[0].Length];
        foreach (var v in vectors)
            for (var i = 0; i < sum.Length; i++) sum[i] += v[i];
        var norm = Math.Sqrt(sum.Sum(x => x * x));
        return norm == 0 ? sum : sum.Select(x => x / norm).ToArray();
    }

    // ================================================================= deteksi (YuNet)

    public IReadOnlyList<FaceBox> Detect(SKBitmap image)
    {
        var scale = DetectorInput / (float)Math.Max(image.Width, image.Height);
        using var input = new SKBitmap(new SKImageInfo(DetectorInput, DetectorInput, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(input))
        {
            canvas.Clear(SKColors.Black);
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium };
            // Letterbox di pojok kiri atas: koordinat cukup dibagi 'scale' untuk kembali ke gambar asli.
            canvas.DrawBitmap(image, new SKRect(0, 0, image.Width * scale, image.Height * scale), paint);
        }

        // YuNet: NCHW, urutan kanal BGR, nilai 0–255 tanpa normalisasi.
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
                var landmarks = new SKPoint[5];
                for (var n = 0; n < 5; n++)
                    landmarks[n] = new SKPoint((kps[idx * 10 + 2 * n] + c) * stride / scale, (kps[idx * 10 + 2 * n + 1] + r) * stride / scale);
                faces.Add(new FaceBox((cx - w / 2) / scale, (cy - h / 2) / scale, w / scale, h / scale, score, landmarks));
            }
        }
        return Nms(faces);
    }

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

        var aligned = new SKBitmap(new SKImageInfo(AlignedSize, AlignedSize, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(aligned);
        canvas.Clear(SKColors.Black);
        canvas.SetMatrix(new SKMatrix(a, -b, tx, b, a, ty, 0, 0, 1));
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
        canvas.DrawBitmap(image, 0, 0, paint);
        canvas.Flush();
        return aligned;
    }

    // ================================================================= utilitas gambar

    private static DenseTensor<float> ToTensor(SKBitmap bitmap, bool bgr)
    {
        int w = bitmap.Width, h = bitmap.Height, plane = w * h;
        var data = new float[3 * plane];
        var pixels = bitmap.GetPixelSpan(); // Rgba8888: R, G, B, A per piksel (gambar opak, premul = apa adanya)
        for (var i = 0; i < plane; i++)
        {
            float r = pixels[i * 4], g = pixels[i * 4 + 1], b = pixels[i * 4 + 2];
            data[i] = bgr ? b : r;
            data[plane + i] = g;
            data[2 * plane + i] = bgr ? r : b;
        }
        return new DenseTensor<float>(data, [1, 3, h, w]);
    }

    /// <summary>Decode JPEG/PNG ke Rgba8888 dengan orientasi EXIF diterapkan; null bila bukan gambar.</summary>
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
        // Matriks yang memetakan piksel tersimpan ke posisi tegak (x' = sx·x + kx·y + tx, y' = ky·x + sy·y + ty).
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
