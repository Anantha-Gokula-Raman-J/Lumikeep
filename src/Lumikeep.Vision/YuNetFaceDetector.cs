using Lumikeep.Core.Engine;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Lumikeep.Vision;

/// <summary>
/// YuNet face detector (OpenCV Zoo, MIT, face_detection_yunet_2023mar.onnx) run with ONNX Runtime (MIT), fully on device.
/// The image is letterboxed to the model's fixed 640x640 input (BGR, 0-255, NCHW); the anchor-free outputs
/// (cls/obj/bbox/kps at strides 8, 16, 32) are decoded as in OpenCV's FaceDetectorYN, then filtered by score and NMS.
/// </summary>
public sealed class YuNetFaceDetector : IFaceDetector, IDisposable
{
    public const string ModelFile = "face_detection_yunet_2023mar.onnx";
    private static readonly int[] Strides = [8, 16, 32];

    private readonly InferenceSession _session;
    private readonly string _input;
    private readonly int _inW, _inH;

    public string Name => "YuNet";
    public double ScoreThreshold { get; init; } = 0.6;
    public double NmsThreshold { get; init; } = 0.3;
    public int MaxFaces { get; init; } = 20;

    public YuNetFaceDetector(byte[] model)
    {
        var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, IntraOpNumThreads = 2 };
        _session = new InferenceSession(model, options);
        var meta = _session.InputMetadata.First();
        _input = meta.Key;
        var dims = meta.Value.Dimensions;
        _inH = dims.Length == 4 && dims[2] > 0 ? dims[2] : 640;
        _inW = dims.Length == 4 && dims[3] > 0 ? dims[3] : 640;
    }

    /// <summary>Loads the model on first use (keeps app start fast); returns no faces if the model cannot be loaded.</summary>
    public static IFaceDetector Lazy(Func<Stream> open) => new LazyDetector(open);

    public IReadOnlyList<DetectedFace> Detect(Raster image)
    {
        int W = image.Width, H = image.Height;
        if (W < 8 || H < 8) return [];
        double scale = Math.Min((double)_inW / W, (double)_inH / H);
        int rw = Math.Max(1, (int)Math.Round(W * scale)), rh = Math.Max(1, (int)Math.Round(H * scale));
        var small = Ops.Resize(image, rw, rh);

        // Letterbox into the top-left corner; padding stays 0 (black). BGR order, no normalisation (as OpenCV feeds YuNet).
        var t = new DenseTensor<float>([1, 3, _inH, _inW]);
        var px = small.Pixels;
        for (int y = 0; y < rh; y++)
            for (int x = 0; x < rw; x++)
            {
                int i = (y * rw + x) * 4;
                double a = px[i + 3] / 255.0; // transparent pixels read as black, like the padding
                t[0, 0, y, x] = (float)(px[i + 2] * a);
                t[0, 1, y, x] = (float)(px[i + 1] * a);
                t[0, 2, y, x] = (float)(px[i] * a);
            }

        using var results = _session.Run([NamedOnnxValue.CreateFromTensor(_input, t)]);
        var outputs = results.ToDictionary(r => r.Name, r => r.AsEnumerable<float>().ToArray());

        var found = new List<(double x, double y, double w, double h, double s, double[] k)>();
        foreach (int s in Strides)
        {
            if (!outputs.TryGetValue($"cls_{s}", out var cls) || !outputs.TryGetValue($"obj_{s}", out var obj)
                || !outputs.TryGetValue($"bbox_{s}", out var box) || !outputs.TryGetValue($"kps_{s}", out var kps)) continue;
            int cols = _inW / s, rows = _inH / s;
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    int idx = r * cols + c;
                    if (idx >= cls.Length) break;
                    double score = Math.Sqrt(Math.Clamp(cls[idx], 0, 1) * Math.Clamp(obj[idx], 0, 1));
                    if (score < ScoreThreshold) continue;
                    double cx = (c + box[idx * 4]) * s, cy = (r + box[idx * 4 + 1]) * s;
                    double bw = Math.Exp(box[idx * 4 + 2]) * s, bh = Math.Exp(box[idx * 4 + 3]) * s;
                    var k = new double[10];
                    for (int n = 0; n < 5; n++)
                    {
                        k[n * 2] = (kps[idx * 10 + n * 2] + c) * s;
                        k[n * 2 + 1] = (kps[idx * 10 + n * 2 + 1] + r) * s;
                    }
                    found.Add((cx - bw / 2, cy - bh / 2, bw, bh, score, k));
                }
        }

        // Greedy non-maximum suppression.
        var keep = new List<(double x, double y, double w, double h, double s, double[] k)>();
        foreach (var f in found.OrderByDescending(f => f.s))
        {
            if (keep.Any(k => IoU(k, f) > NmsThreshold)) continue;
            keep.Add(f);
            if (keep.Count >= MaxFaces) break;
        }

        double Nx(double v) => Math.Clamp(v / scale / W, 0, 1);
        double Ny(double v) => Math.Clamp(v / scale / H, 0, 1);
        return keep
            .OrderByDescending(f => f.w * f.h)
            .Select(f =>
            {
                // YuNet order: the person's right eye, left eye, nose tip, right and left mouth corners.
                // Store them by image side (smaller x first) so a mirrored or turned face still reads correctly.
                var k = f.k;
                var (e1, e2) = k[0] <= k[2] ? ((k[0], k[1]), (k[2], k[3])) : ((k[2], k[3]), (k[0], k[1]));
                var (m1, m2) = k[6] <= k[8] ? ((k[6], k[7]), (k[8], k[9])) : ((k[8], k[9]), (k[6], k[7]));
                var lm = new FaceLandmarks(Nx(e1.Item1), Ny(e1.Item2), Nx(e2.Item1), Ny(e2.Item2), Nx(k[4]), Ny(k[5]),
                    Nx(m1.Item1), Ny(m1.Item2), Nx(m2.Item1), Ny(m2.Item2));
                double x0 = Nx(f.x), y0 = Ny(f.y), x1 = Nx(f.x + f.w), y1 = Ny(f.y + f.h);
                return new DetectedFace(x0, y0, x1 - x0, y1 - y0, f.s, lm);
            })
            .ToList();
    }

    private static double IoU((double x, double y, double w, double h, double s, double[] k) a, (double x, double y, double w, double h, double s, double[] k) b)
    {
        double ix = Math.Max(0, Math.Min(a.x + a.w, b.x + b.w) - Math.Max(a.x, b.x));
        double iy = Math.Max(0, Math.Min(a.y + a.h, b.y + b.h) - Math.Max(a.y, b.y));
        double inter = ix * iy, union = a.w * a.h + b.w * b.h - inter;
        return union <= 0 ? 0 : inter / union;
    }

    public void Dispose() => _session.Dispose();

    private sealed class LazyDetector(Func<Stream> open) : IFaceDetector
    {
        private readonly Lazy<YuNetFaceDetector?> _inner = new(() =>
        {
            try
            {
                using var s = open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                return new YuNetFaceDetector(ms.ToArray());
            }
            catch { return null; }
        }, LazyThreadSafetyMode.ExecutionAndPublication);

        public string Name => "YuNet";

        public IReadOnlyList<DetectedFace> Detect(Raster image) =>
            _inner.Value is { } d ? d.Detect(image) : throw new InvalidOperationException("Face model unavailable.");
    }
}
