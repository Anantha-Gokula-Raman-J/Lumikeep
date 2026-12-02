namespace Lumikeep.Core.Engine;

public static partial class Ops
{
    /// <summary>
    /// Soft hand-painted anime look, fully on device (no generative model):
    /// painterly Kuwahara smoothing → gentle palette (B&amp;W photos are coloured through soft subject/background
    /// gradient maps) → lifted shadows and soft cel tones → highlight bloom → thin warm line art.
    /// Works at ≤ 1024 px and upscales; the painted look tolerates it and memory stays small on phones.
    /// </summary>
    public static Raster AnimePainting(Raster src)
    {
        var w = FitWithin(src, 1024);
        int side = Math.Max(w.Width, w.Height);
        var paint = Blur(Kuwahara(w, Math.Max(2, side / 220)), 0.8);

        // ---- colour ----
        bool mono = MeanSaturation(w) < 0.1;
        Raster colored;
        if (mono)
        {
            var subject = PortraitSubjectMask(w);
            // Subject: indigo shadows → warm peach mids → cream lights. Background: slate → pale sky → warm paper.
            Rgba s0 = new(62, 56, 92), s1 = new(206, 150, 124), s2 = new(255, 236, 214);
            Rgba b0 = new(84, 108, 150), b1 = new(170, 204, 226), b2 = new(248, 243, 228);
            var p = paint.Pixels; var m = subject.Data;
            var d = new byte[p.Length];
            Parallel.For(0, paint.Height, y =>
            {
                for (int x = 0; x < paint.Width; x++)
                {
                    int pi = y * paint.Width + x, i = pi * 4;
                    double t = (0.299 * p[i] + 0.587 * p[i + 1] + 0.114 * p[i + 2]) / 255;
                    double ts = 0.08 + 0.90 * t; // lifted shadows, no blown skin
                    // Background: keep it in the sky range (never flat paper white), a little bluer towards the top.
                    double tb = 0.30 + 0.55 * t - 0.12 * (1 - (double)y / paint.Height);
                    // Subject: darks (hair, dark clothes) stay navy; mid-tones become warm skin; lights cream.
                    var (sr, sg, sb) = Ramp(ts, SubjectRamp);
                    var (br, bg, bb) = GradientMap(tb, b0, b1, b2);
                    double k = m[pi] / 255.0;
                    d[i] = C(br + (sr - br) * k); d[i + 1] = C(bg + (sg - bg) * k); d[i + 2] = C(bb + (sb - bb) * k); d[i + 3] = p[i + 3];
                }
            });
            colored = new Raster(paint.Width, paint.Height, d);
        }
        else
        {
            colored = Warmth(Highlights(Saturation(Vibrance(paint, 0.35), 0.1), 0.1), 0.12);
            colored = ApplyLut(colored, Lut(v => 18 + v * 0.93)); // matte, no crushed blacks
        }

        // ---- soft cel tones + bloom ----
        var cel = Mix(colored, PosterizeLuma(colored, 6), 0.45);
        var bright = MapRgb(cel, (r, g, b) =>
        {
            double l = (0.299 * r + 0.587 * g + 0.114 * b) / 255;
            double k = Math.Max(0, l - 0.72) / 0.28;
            return (r * k, g * k, b * k);
        });
        var glow = Blur(bright, Math.Max(3, side / 80.0));
        var cp = cel.Pixels; var gp = glow.Pixels;
        var lit = new byte[cp.Length];
        for (int i = 0; i < cp.Length; i += 4)
        {
            lit[i] = C(cp[i] + gp[i] * 0.25); lit[i + 1] = C(cp[i + 1] + gp[i + 1] * 0.25); lit[i + 2] = C(cp[i + 2] + gp[i + 2] * 0.25); lit[i + 3] = cp[i + 3];
        }

        // ---- thin warm line art (difference of Gaussians on luma) ----
        var gray = Grayscale(paint);
        var g1 = Blur(gray, 1.2).Pixels; var g2 = Blur(gray, 2.2).Pixels;
        var outPx = new byte[lit.Length];
        Rgba ink = new(58, 40, 52);
        for (int i = 0; i < lit.Length; i += 4)
        {
            double dog = g1[i] - g2[i];
            double s = Math.Clamp((-dog - 2) / 6, 0, 1) * 0.85;
            outPx[i] = C(lit[i] * (1 - s) + ink.R * s); outPx[i + 1] = C(lit[i + 1] * (1 - s) + ink.G * s); outPx[i + 2] = C(lit[i + 2] * (1 - s) + ink.B * s);
            outPx[i + 3] = lit[i + 3];
        }
        var result = Resize(new Raster(paint.Width, paint.Height, outPx), src.Width, src.Height);

        // Keep the source alpha exactly (cut-outs stay cut-outs).
        var rp = (byte[])result.Pixels.Clone();
        for (int i = 3; i < rp.Length; i += 4) rp[i] = src.Pixels[i];
        return new Raster(src.Width, src.Height, rp);
    }

    /// <summary>
    /// Subject mask for portraits: the background is what a flood fill from the top edge and the upper sides reaches
    /// across smooth, similar pixels; everything else (including a body that touches the bottom or sides of the frame)
    /// is subject. Falls back to <see cref="SegmentSubject"/> when the background is too busy to flood.
    /// </summary>
    internal static Mask PortraitSubjectMask(Raster src)
    {
        var small = FitWithin(src, 256);
        int w = small.Width, h = small.Height;
        var p = small.Pixels;
        var lum = new double[w * h];
        for (int i = 0; i < lum.Length; i++) lum[i] = 0.299 * p[i * 4] + 0.587 * p[i * 4 + 1] + 0.114 * p[i * 4 + 2];

        var seeds = new List<int>();
        for (int x = 0; x < w; x++) seeds.Add(x);
        for (int y = 0; y < (int)(h * 0.6); y++) { seeds.Add(y * w); seeds.Add(y * w + w - 1); }
        double seedMean = seeds.Average(i => lum[i]);

        var bg = new bool[w * h];
        var stack = new Stack<int>();
        foreach (var s in seeds)
            if (!bg[s] && Math.Abs(lum[s] - seedMean) <= 70) { bg[s] = true; stack.Push(s); }
        while (stack.Count > 0)
        {
            int c = stack.Pop(), cx = c % w, cy = c / w;
            void Visit(int nx, int ny)
            {
                if (nx < 0 || ny < 0 || nx >= w || ny >= h) return;
                int n = ny * w + nx;
                if (bg[n] || Math.Abs(lum[n] - lum[c]) > 9 || Math.Abs(lum[n] - seedMean) > 70) return;
                bg[n] = true; stack.Push(n);
            }
            Visit(cx + 1, cy); Visit(cx - 1, cy); Visit(cx, cy + 1); Visit(cx, cy - 1);
        }

        int bgCount = bg.Count(b => b);
        if (bgCount < bg.Length * 0.08) return SegmentSubject(src); // busy background: use the general detector
        var data = new byte[w * h];
        for (int i = 0; i < data.Length; i++) data[i] = bg[i] ? (byte)0 : (byte)255;
        return FeatherMask(new Mask(w, h, data), 1.5).Resized(src.Width, src.Height);
    }

    // Smooth subject ramp: very dark (hair, dark clothes) navy → skin shadow plum-brown → warm skin → cream highlight.
    private static readonly (double t, Rgba c)[] SubjectRamp =
    [
        (0.00, new Rgba(36, 38, 64)), (0.22, new Rgba(58, 60, 94)), (0.36, new Rgba(118, 86, 104)),
        (0.58, new Rgba(206, 150, 124)), (0.80, new Rgba(240, 200, 170)), (1.00, new Rgba(255, 238, 218)),
    ];

    private static (double r, double g, double b) Ramp(double t, (double t, Rgba c)[] stops)
    {
        t = Math.Clamp(t, 0, 1);
        for (int i = 1; i < stops.Length; i++)
        {
            if (t > stops[i].t) continue;
            var (t0, a) = stops[i - 1]; var (t1, b) = stops[i];
            double u = (t - t0) / Math.Max(1e-9, t1 - t0);
            u = u * u * (3 - 2 * u); // smoothstep between stops avoids visible bands
            return (a.R + (b.R - a.R) * u, a.G + (b.G - a.G) * u, a.B + (b.B - a.B) * u);
        }
        var last = stops[^1].c;
        return (last.R, last.G, last.B);
    }

    private static (double r, double g, double b) GradientMap(double t, Rgba c0, Rgba c1, Rgba c2)
    {
        t = Math.Clamp(t, 0, 1);
        if (t < 0.5)
        {
            double u = t / 0.5;
            return (c0.R + (c1.R - c0.R) * u, c0.G + (c1.G - c0.G) * u, c0.B + (c1.B - c0.B) * u);
        }
        double v = (t - 0.5) / 0.5;
        return (c1.R + (c2.R - c1.R) * v, c1.G + (c2.G - c1.G) * v, c1.B + (c2.B - c1.B) * v);
    }

    internal static double MeanSaturation(Raster r)
    {
        var p = r.Pixels;
        double sum = 0; long n = 0;
        int step = Math.Max(1, (int)Math.Sqrt(r.Width * (double)r.Height / 60_000));
        for (int y = 0; y < r.Height; y += step)
            for (int x = 0; x < r.Width; x += step)
            {
                int i = (y * r.Width + x) * 4;
                double mx = Math.Max(p[i], Math.Max(p[i + 1], p[i + 2])), mn = Math.Min(p[i], Math.Min(p[i + 1], p[i + 2]));
                sum += mx <= 0 ? 0 : (mx - mn) / mx;
                n++;
            }
        return n == 0 ? 0 : sum / n;
    }

    /// <summary>
    /// Posterises luminance only and rescales RGB, so hue is preserved. Per-channel posterising pushes the three
    /// channels of near-grey (JPEG) pixels to different levels, which shows up as purple/green blotches.
    /// </summary>
    public static Raster PosterizeLuma(Raster r, int levels)
    {
        levels = Math.Clamp(levels, 2, 64);
        double step = 1.0 / (levels - 1);
        return MapRgb(r, (R, G, B) =>
        {
            double l = (0.299 * R + 0.587 * G + 0.114 * B) / 255;
            double q = Math.Round(l / step) * step;
            if (l < 1e-3) return (q * 255, q * 255, q * 255);
            double k = q / l;
            // Additive fallback keeps very dark pixels from exploding when scaled.
            return l < 0.06 ? (R + (q - l) * 255, G + (q - l) * 255, B + (q - l) * 255) : (R * k, G * k, B * k);
        });
    }

    /// <summary>Kuwahara filter via integral images: each pixel takes the mean of its least-varied quadrant (painterly, edge-preserving).</summary>
    public static Raster Kuwahara(Raster src, int radius)
    {
        int w = src.Width, h = src.Height, W = w + 1;
        var p = src.Pixels;
        var sr = new long[W * (h + 1)]; var sg = new long[sr.Length]; var sb = new long[sr.Length];
        var sl = new long[sr.Length]; var sl2 = new long[sr.Length];
        for (int y = 0; y < h; y++)
        {
            long rr = 0, gg = 0, bb = 0, ll = 0, ll2 = 0;
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                int l = (299 * p[i] + 587 * p[i + 1] + 114 * p[i + 2]) / 1000;
                rr += p[i]; gg += p[i + 1]; bb += p[i + 2]; ll += l; ll2 += l * l;
                int o = (y + 1) * W + x + 1, up = y * W + x + 1;
                sr[o] = sr[up] + rr; sg[o] = sg[up] + gg; sb[o] = sb[up] + bb; sl[o] = sl[up] + ll; sl2[o] = sl2[up] + ll2;
            }
        }
        long Sum(long[] a, int x0, int y0, int x1, int y1) => a[(y1 + 1) * W + x1 + 1] - a[y0 * W + x1 + 1] - a[(y1 + 1) * W + x0] + a[y0 * W + x0];

        var d = new byte[p.Length];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                double best = double.MaxValue; int bx0 = x, by0 = y, bx1 = x, by1 = y;
                for (int q = 0; q < 4; q++)
                {
                    int x0 = q % 2 == 0 ? Math.Max(0, x - radius) : x, x1 = q % 2 == 0 ? x : Math.Min(w - 1, x + radius);
                    int y0 = q < 2 ? Math.Max(0, y - radius) : y, y1 = q < 2 ? y : Math.Min(h - 1, y + radius);
                    double n = (x1 - x0 + 1) * (y1 - y0 + 1);
                    double mean = Sum(sl, x0, y0, x1, y1) / n;
                    double v = Sum(sl2, x0, y0, x1, y1) / n - mean * mean;
                    if (v < best) { best = v; bx0 = x0; by0 = y0; bx1 = x1; by1 = y1; }
                }
                double cnt = (bx1 - bx0 + 1) * (by1 - by0 + 1);
                int i = (y * w + x) * 4;
                d[i] = C(Sum(sr, bx0, by0, bx1, by1) / cnt);
                d[i + 1] = C(Sum(sg, bx0, by0, bx1, by1) / cnt);
                d[i + 2] = C(Sum(sb, bx0, by0, bx1, by1) / cnt);
                d[i + 3] = p[i + 3];
            }
        });
        return new Raster(w, h, d);
    }
}
