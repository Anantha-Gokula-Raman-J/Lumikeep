namespace Lumikeep.Core.Engine;

/// <summary>
/// Pure pixel operations. Inputs are never mutated; every op returns a new raster.
/// Amounts for tonal adjustments are in [-1, 1] unless stated otherwise.
/// </summary>
public static partial class Ops
{
    private static byte C(double v) => v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5);

    /// <summary>Applies a per-pixel RGB function (alpha is preserved).</summary>
    public static Raster MapRgb(Raster src, Func<double, double, double, (double r, double g, double b)> f)
    {
        var s = src.Pixels;
        var d = new byte[s.Length];
        Parallel.For(0, src.Height, y =>
        {
            int row = y * src.Width * 4;
            for (int x = 0; x < src.Width; x++)
            {
                int i = row + x * 4;
                var (r, g, b) = f(s[i], s[i + 1], s[i + 2]);
                d[i] = C(r); d[i + 1] = C(g); d[i + 2] = C(b); d[i + 3] = s[i + 3];
            }
        });
        return new Raster(src.Width, src.Height, d);
    }

    /// <summary>Applies a 256-entry lookup table to every channel.</summary>
    public static Raster ApplyLut(Raster src, byte[] lut) => ApplyLut(src, lut, lut, lut);

    public static Raster ApplyLut(Raster src, byte[] lr, byte[] lg, byte[] lb)
    {
        var s = src.Pixels;
        var d = new byte[s.Length];
        Parallel.For(0, src.Height, y =>
        {
            int row = y * src.Width * 4;
            for (int x = 0; x < src.Width; x++)
            {
                int i = row + x * 4;
                d[i] = lr[s[i]]; d[i + 1] = lg[s[i + 1]]; d[i + 2] = lb[s[i + 2]]; d[i + 3] = s[i + 3];
            }
        });
        return new Raster(src.Width, src.Height, d);
    }

    private static byte[] Lut(Func<double, double> f)
    {
        var t = new byte[256];
        for (int i = 0; i < 256; i++) t[i] = C(f(i));
        return t;
    }

    // ---------------- Tonal adjustments ----------------

    public static Raster Brightness(Raster r, double amount)
    {
        amount = Math.Clamp(amount, -1, 1);
        return ApplyLut(r, Lut(v => amount >= 0 ? v + amount * (255 - v) * 0.85 : v * (1 + amount * 0.85)));
    }

    public static Raster Contrast(Raster r, double amount)
    {
        amount = Math.Clamp(amount, -1, 1);
        double k = amount >= 0 ? 1 + amount * 1.5 : 1 + amount * 0.9;
        return ApplyLut(r, Lut(v => (v - 128) * k + 128));
    }

    /// <summary>Exposure in stops (-3..3), applied in approximately linear light.</summary>
    public static Raster Exposure(Raster r, double stops)
    {
        double m = Math.Pow(2, Math.Clamp(stops, -3, 3));
        return ApplyLut(r, Lut(v => 255 * Math.Pow(Math.Min(1, Math.Pow(v / 255, 2.2) * m), 1 / 2.2)));
    }

    public static Raster Saturation(Raster r, double amount)
    {
        amount = Math.Clamp(amount, -1, 1);
        double k = amount >= 0 ? 1 + amount * 1.5 : 1 + amount;
        return MapRgb(r, (R, G, B) =>
        {
            double l = 0.299 * R + 0.587 * G + 0.114 * B;
            return (l + (R - l) * k, l + (G - l) * k, l + (B - l) * k);
        });
    }

    /// <summary>Vibrance boosts muted colours more than already-saturated ones.</summary>
    public static Raster Vibrance(Raster r, double amount)
    {
        amount = Math.Clamp(amount, -1, 1);
        return MapRgb(r, (R, G, B) =>
        {
            double max = Math.Max(R, Math.Max(G, B)), min = Math.Min(R, Math.Min(G, B));
            double sat = max <= 0 ? 0 : (max - min) / max;
            double k = 1 + amount * (1 - sat) * 1.2;
            double l = 0.299 * R + 0.587 * G + 0.114 * B;
            return (l + (R - l) * k, l + (G - l) * k, l + (B - l) * k);
        });
    }

    /// <summary>Warm (+) or cool (-) white balance shift.</summary>
    public static Raster Warmth(Raster r, double amount)
    {
        amount = Math.Clamp(amount, -1, 1);
        return MapRgb(r, (R, G, B) => (R + amount * 32, G + amount * 6, B - amount * 32));
    }

    /// <summary>Magenta (+) or green (-) tint shift.</summary>
    public static Raster Tint(Raster r, double amount)
    {
        amount = Math.Clamp(amount, -1, 1);
        return MapRgb(r, (R, G, B) => (R + amount * 10, G - amount * 28, B + amount * 10));
    }

    public static Raster ColorBalance(Raster r, double red, double green, double blue) =>
        MapRgb(r, (R, G, B) => (R + Math.Clamp(red, -1, 1) * 60, G + Math.Clamp(green, -1, 1) * 60, B + Math.Clamp(blue, -1, 1) * 60));

    /// <summary>Lifts (+) or deepens (-) the shadows without moving highlights much.</summary>
    public static Raster Shadows(Raster r, double amount)
    {
        amount = Math.Clamp(amount, -1, 1);
        return ApplyLut(r, Lut(v => { double t = 1 - v / 255; return v + amount * t * t * 110; }));
    }

    /// <summary>Recovers (-) or brightens (+) the highlights.</summary>
    public static Raster Highlights(Raster r, double amount)
    {
        amount = Math.Clamp(amount, -1, 1);
        return ApplyLut(r, Lut(v => { double t = v / 255; return v + amount * t * t * 110; }));
    }

    public static Raster Grayscale(Raster r) =>
        MapRgb(r, (R, G, B) => { double l = 0.299 * R + 0.587 * G + 0.114 * B; return (l, l, l); });

    public static Raster Invert(Raster r) => ApplyLut(r, Lut(v => 255 - v));

    /// <summary>Darkens the edges. amount 0..1.</summary>
    public static Raster Vignette(Raster src, double amount, double softness = 0.5)
    {
        amount = Math.Clamp(amount, 0, 1);
        softness = Math.Clamp(softness, 0.05, 1);
        var s = src.Pixels;
        var d = new byte[s.Length];
        double cx = (src.Width - 1) / 2.0, cy = (src.Height - 1) / 2.0;
        double maxD = Math.Sqrt(cx * cx + cy * cy);
        double inner = 1 - softness;
        Parallel.For(0, src.Height, y =>
        {
            for (int x = 0; x < src.Width; x++)
            {
                int i = (y * src.Width + x) * 4;
                double dist = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) / maxD;
                double t = Math.Clamp((dist - inner * 0.7) / (1 - inner * 0.7), 0, 1);
                double k = 1 - amount * t * t * (3 - 2 * t);
                d[i] = C(s[i] * k); d[i + 1] = C(s[i + 1] * k); d[i + 2] = C(s[i + 2] * k); d[i + 3] = s[i + 3];
            }
        });
        return new Raster(src.Width, src.Height, d);
    }

    /// <summary>Linear interpolation between two rasters of the same size (t = 0 → a, 1 → b).</summary>
    public static Raster Mix(Raster a, Raster b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        if (t <= 0) return a;
        if (t >= 1) return b;
        if (a.Width != b.Width || a.Height != b.Height) b = Resize(b, a.Width, a.Height);
        var d = new byte[a.Pixels.Length];
        var pa = a.Pixels; var pb = b.Pixels;
        Parallel.For(0, a.Height, y =>
        {
            int start = y * a.Width * 4, end = start + a.Width * 4;
            for (int i = start; i < end; i++) d[i] = C(pa[i] + (pb[i] - pa[i]) * t);
        });
        return new Raster(a.Width, a.Height, d);
    }

    // ---------------- Colour grades ----------------

    public static readonly string[] ColorGradePresets =
        ["vivid", "warm", "cool", "vintage", "mono", "noir", "sepia", "cinematic", "fade", "golden_hour", "teal_orange", "matte"];

    public static Raster ColorGrade(Raster r, string preset, double intensity)
    {
        Raster graded = preset switch
        {
            "vivid" => Contrast(Vibrance(Saturation(r, 0.25), 0.4), 0.15),
            "warm" => Warmth(Saturation(r, 0.08), 0.45),
            "cool" => Warmth(r, -0.45),
            "vintage" => MapRgb(Contrast(r, -0.2), (R, G, B) => (R * 0.95 + 18, G * 0.9 + 14, B * 0.75 + 22)),
            "mono" => Grayscale(r),
            "noir" => Contrast(Grayscale(r), 0.45),
            "sepia" => MapRgb(r, (R, G, B) => (0.393 * R + 0.769 * G + 0.189 * B, 0.349 * R + 0.686 * G + 0.168 * B, 0.272 * R + 0.534 * G + 0.131 * B)),
            "cinematic" or "teal_orange" => MapRgb(Contrast(r, 0.15), (R, G, B) =>
            {
                double l = (0.299 * R + 0.587 * G + 0.114 * B) / 255;
                double w = l - 0.5; // shadows teal, highlights orange
                return (R + w * 40, G + w * 8, B - w * 44);
            }),
            "fade" => MapRgb(Contrast(r, -0.3), (R, G, B) => (R * 0.88 + 24, G * 0.88 + 24, B * 0.88 + 26)),
            "golden_hour" => Highlights(Warmth(Saturation(r, 0.15), 0.6), 0.15),
            "matte" => ApplyLut(Saturation(r, -0.15), Lut(v => 22 + v * (235 - 22) / 255.0)),
            _ => throw new EngineException($"Unknown colour grade '{preset}'."),
        };
        return Mix(r, graded, intensity);
    }

    /// <summary>
    /// One-tap enhancement driven by on-device statistics: percentile levels stretch,
    /// partial grey-world white balance and a gentle vibrance lift when colours are muted.
    /// </summary>
    public static Raster AutoEnhance(Raster src, double strength = 1)
    {
        strength = Math.Clamp(strength, 0, 1);
        var hist = new int[256];
        double sr = 0, sg = 0, sb = 0, sat = 0; long n = 0;
        var p = src.Pixels;
        int step = Math.Max(1, (int)Math.Sqrt(src.Width * (double)src.Height / 250_000));
        for (int y = 0; y < src.Height; y += step)
            for (int x = 0; x < src.Width; x += step)
            {
                int i = (y * src.Width + x) * 4;
                if (p[i + 3] < 16) continue;
                int l = (int)(0.299 * p[i] + 0.587 * p[i + 1] + 0.114 * p[i + 2]);
                hist[Math.Clamp(l, 0, 255)]++;
                sr += p[i]; sg += p[i + 1]; sb += p[i + 2];
                double mx = Math.Max(p[i], Math.Max(p[i + 1], p[i + 2])), mn = Math.Min(p[i], Math.Min(p[i + 1], p[i + 2]));
                sat += mx <= 0 ? 0 : (mx - mn) / mx;
                n++;
            }
        if (n == 0) return src;
        int lo = Percentile(hist, n, 0.01), hi = Percentile(hist, n, 0.99);
        if (hi - lo < 40) { lo = Math.Max(0, lo - 20); hi = Math.Min(255, hi + 20); }
        double mr = sr / n, mg = sg / n, mb = sb / n, gray = (mr + mg + mb) / 3;
        double kr = 1 + (gray / Math.Max(1, mr) - 1) * 0.5, kg = 1 + (gray / Math.Max(1, mg) - 1) * 0.5, kb = 1 + (gray / Math.Max(1, mb) - 1) * 0.5;
        var stretched = MapRgb(src, (R, G, B) =>
        {
            double S(double v) => (v - lo) * 255.0 / Math.Max(1, hi - lo);
            return (S(R * kr), S(G * kg), S(B * kb));
        });
        double meanSat = sat / n;
        if (meanSat < 0.3) stretched = Vibrance(stretched, (0.3 - meanSat) * 1.6);
        return Mix(src, stretched, strength);
    }

    internal static int Percentile(int[] hist, long total, double q)
    {
        long target = (long)(total * q), acc = 0;
        for (int i = 0; i < hist.Length; i++) { acc += hist[i]; if (acc > target) return i; }
        return hist.Length - 1;
    }

    // ---------------- Blur / sharpen ----------------

    /// <summary>Gaussian-like blur (three box passes, premultiplied alpha). radius in pixels.</summary>
    public static Raster Blur(Raster src, double radius)
    {
        if (radius < 0.5) return src;
        int w = src.Width, h = src.Height;
        var buf = new float[w * h * 4];
        var s = src.Pixels;
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                float a = s[i + 3] / 255f;
                buf[i] = s[i] * a; buf[i + 1] = s[i + 1] * a; buf[i + 2] = s[i + 2] * a; buf[i + 3] = s[i + 3];
            }
        });
        int r = Math.Max(1, (int)Math.Round(radius / 1.7));
        var tmp = new float[buf.Length];
        for (int pass = 0; pass < 3; pass++)
        {
            BoxH(buf, tmp, w, h, r);
            BoxV(tmp, buf, w, h, r);
        }
        var d = new byte[s.Length];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                float a = buf[i + 3];
                float inv = a > 0.5f ? 255f / a : 0;
                d[i] = C(buf[i] * inv); d[i + 1] = C(buf[i + 1] * inv); d[i + 2] = C(buf[i + 2] * inv); d[i + 3] = C(a);
            }
        });
        return new Raster(w, h, d);
    }

    private static void BoxH(float[] src, float[] dst, int w, int h, int r)
    {
        Parallel.For(0, h, y =>
        {
            int row = y * w * 4;
            Span<float> acc = stackalloc float[4];
            for (int c = 0; c < 4; c++)
            {
                float sum = 0;
                for (int k = -r; k <= r; k++) sum += src[row + Math.Clamp(k, 0, w - 1) * 4 + c];
                acc[c] = sum;
            }
            float norm = 1f / (2 * r + 1);
            for (int x = 0; x < w; x++)
            {
                for (int c = 0; c < 4; c++)
                {
                    dst[row + x * 4 + c] = acc[c] * norm;
                    int add = Math.Min(x + r + 1, w - 1), sub = Math.Max(x - r, 0);
                    acc[c] += src[row + add * 4 + c] - src[row + sub * 4 + c];
                }
            }
        });
    }

    private static void BoxV(float[] src, float[] dst, int w, int h, int r)
    {
        Parallel.For(0, w, x =>
        {
            Span<float> acc = stackalloc float[4];
            for (int c = 0; c < 4; c++)
            {
                float sum = 0;
                for (int k = -r; k <= r; k++) sum += src[(Math.Clamp(k, 0, h - 1) * w + x) * 4 + c];
                acc[c] = sum;
            }
            float norm = 1f / (2 * r + 1);
            for (int y = 0; y < h; y++)
            {
                for (int c = 0; c < 4; c++)
                {
                    dst[(y * w + x) * 4 + c] = acc[c] * norm;
                    int add = Math.Min(y + r + 1, h - 1), sub = Math.Max(y - r, 0);
                    acc[c] += src[(add * w + x) * 4 + c] - src[(sub * w + x) * 4 + c];
                }
            }
        });
    }

    /// <summary>Unsharp mask. amount 0..3.</summary>
    public static Raster Sharpen(Raster src, double amount, double radius = 1.5)
    {
        amount = Math.Clamp(amount, 0, 3);
        var blurred = Blur(src, radius);
        var s = src.Pixels; var b = blurred.Pixels;
        var d = new byte[s.Length];
        Parallel.For(0, src.Height, y =>
        {
            int start = y * src.Width * 4, end = start + src.Width * 4;
            for (int i = start; i < end; i += 4)
            {
                d[i] = C(s[i] + (s[i] - b[i]) * amount);
                d[i + 1] = C(s[i + 1] + (s[i + 1] - b[i + 1]) * amount);
                d[i + 2] = C(s[i + 2] + (s[i + 2] - b[i + 2]) * amount);
                d[i + 3] = s[i + 3];
            }
        });
        return new Raster(src.Width, src.Height, d);
    }

    /// <summary>Edge-preserving noise reduction: blur only where local detail is low. amount 0..1.</summary>
    public static Raster Denoise(Raster src, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        var blurred = Blur(src, 1.5 + amount * 3);
        var s = src.Pixels; var b = blurred.Pixels;
        var d = new byte[s.Length];
        double threshold = 10 + amount * 30;
        Parallel.For(0, src.Height, y =>
        {
            int start = y * src.Width * 4, end = start + src.Width * 4;
            for (int i = start; i < end; i += 4)
            {
                double diff = (Math.Abs(s[i] - b[i]) + Math.Abs(s[i + 1] - b[i + 1]) + Math.Abs(s[i + 2] - b[i + 2])) / 3.0;
                double w = amount * Math.Clamp(1 - diff / threshold, 0, 1);
                d[i] = C(s[i] + (b[i] - s[i]) * w);
                d[i + 1] = C(s[i + 1] + (b[i + 1] - s[i + 1]) * w);
                d[i + 2] = C(s[i + 2] + (b[i + 2] - s[i + 2]) * w);
                d[i + 3] = s[i + 3];
            }
        });
        return new Raster(src.Width, src.Height, d);
    }
}
