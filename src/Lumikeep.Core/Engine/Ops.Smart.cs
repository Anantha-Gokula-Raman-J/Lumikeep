namespace Lumikeep.Core.Engine;

public static partial class Ops
{
    /// <summary>
    /// Heuristic on-device subject segmentation:
    /// 1. downscale to ≤ 256 px; 2. k-means (k=3) on border pixels models the background;
    /// 3. per-pixel distance to the nearest background colour plus a centre prior gives a foreground score;
    /// 4. Otsu threshold, keep the largest connected component, fill holes; 5. upsample and feather.
    /// </summary>
    public static Mask SegmentSubject(Raster src)
    {
        var small = FitWithin(src, 256);
        int w = small.Width, h = small.Height;
        var p = small.Pixels;

        // Transparent pixels are background by definition.
        bool hasAlpha = false;
        for (int i = 3; i < p.Length; i += 4) if (p[i] < 250) { hasAlpha = true; break; }

        var border = new List<(double r, double g, double b)>();
        int band = Math.Max(1, Math.Min(w, h) / 20);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (x >= band && x < w - band && y >= band && y < h - band) continue;
                int i = (y * w + x) * 4;
                border.Add((p[i], p[i + 1], p[i + 2]));
            }
        var centers = KMeans(border, 3);

        var score = new double[w * h];
        double cx = (w - 1) / 2.0, cy = (h - 1) / 2.0, maxR = Math.Sqrt(cx * cx + cy * cy);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int pi = y * w + x, i = pi * 4;
                double best = double.MaxValue;
                foreach (var c in centers)
                {
                    double dr = p[i] - c.r, dg = p[i + 1] - c.g, db = p[i + 2] - c.b;
                    best = Math.Min(best, Math.Sqrt(dr * dr + dg * dg + db * db));
                }
                double colorScore = Math.Min(1, best / 120);
                double dist = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) / maxR;
                double prior = 1 - dist * dist;
                double s = colorScore * 0.75 + prior * 0.25;
                if (hasAlpha) s = p[i + 3] < 128 ? 0 : Math.Max(s, 0.9);
                score[pi] = s;
            }

        double threshold = Otsu(score);
        var bin = new bool[w * h];
        for (int i = 0; i < bin.Length; i++) bin[i] = score[i] > threshold;
        bin = LargestComponent(bin, w, h);
        bin = FillHoles(bin, w, h);

        var data = new byte[w * h];
        for (int i = 0; i < data.Length; i++) data[i] = bin[i] ? (byte)255 : (byte)0;
        var mask = new Mask(w, h, data);
        if (mask.Coverage < 0.01)
        {
            // Nothing distinct found: fall back to a centred ellipse so region edits still behave sensibly.
            mask = EllipseMask(w, h, 0.32, 0.42);
        }
        // Upsample, then restore a crisp edge (bilinear upsampling of a 256 px mask is very soft) and feather lightly.
        var full = mask.Resized(src.Width, src.Height);
        var crisp = new byte[full.Data.Length];
        for (int i = 0; i < crisp.Length; i++) crisp[i] = C((full.Data[i] - 128) * 4.0 + 128);
        return FeatherMask(new Mask(src.Width, src.Height, crisp), Math.Max(0.8, Math.Max(src.Width, src.Height) / 900.0));
    }

    public static Mask EllipseMask(int w, int h, double rx, double ry)
    {
        var d = new byte[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double nx = (x + 0.5) / w - 0.5, ny = (y + 0.5) / h - 0.5;
                if (nx * nx / (rx * rx) + ny * ny / (ry * ry) <= 1) d[y * w + x] = 255;
            }
        return new Mask(w, h, d);
    }

    internal static List<(double r, double g, double b)> KMeans(List<(double r, double g, double b)> pts, int k, int iterations = 8)
    {
        if (pts.Count == 0) return [(0, 0, 0)];
        k = Math.Min(k, pts.Count);
        var centers = new List<(double r, double g, double b)>();
        for (int i = 0; i < k; i++) centers.Add(pts[i * pts.Count / k]);
        var assign = new int[pts.Count];
        for (int it = 0; it < iterations; it++)
        {
            for (int i = 0; i < pts.Count; i++)
            {
                double best = double.MaxValue; int bi = 0;
                for (int c = 0; c < k; c++)
                {
                    double dr = pts[i].r - centers[c].r, dg = pts[i].g - centers[c].g, db = pts[i].b - centers[c].b;
                    double d = dr * dr + dg * dg + db * db;
                    if (d < best) { best = d; bi = c; }
                }
                assign[i] = bi;
            }
            for (int c = 0; c < k; c++)
            {
                double sr = 0, sg = 0, sb = 0; int n = 0;
                for (int i = 0; i < pts.Count; i++) if (assign[i] == c) { sr += pts[i].r; sg += pts[i].g; sb += pts[i].b; n++; }
                if (n > 0) centers[c] = (sr / n, sg / n, sb / n);
            }
        }
        return centers;
    }

    internal static double Otsu(double[] values)
    {
        var hist = new int[256];
        foreach (var v in values) hist[Math.Clamp((int)(v * 255), 0, 255)]++;
        long total = values.Length; double sum = 0;
        for (int i = 0; i < 256; i++) sum += i * hist[i];
        double sumB = 0, best = 0; long wB = 0; int thr = 128;
        for (int t = 0; t < 256; t++)
        {
            wB += hist[t]; if (wB == 0) continue;
            long wF = total - wB; if (wF == 0) break;
            sumB += t * hist[t];
            double mB = sumB / wB, mF = (sum - sumB) / wF;
            double between = (double)wB * wF * (mB - mF) * (mB - mF);
            if (between > best) { best = between; thr = t; }
        }
        return thr / 255.0;
    }

    private static bool[] LargestComponent(bool[] bin, int w, int h)
    {
        var label = new int[bin.Length];
        int bestLabel = 0, bestSize = 0, next = 0;
        var stack = new Stack<int>();
        for (int i = 0; i < bin.Length; i++)
        {
            if (!bin[i] || label[i] != 0) continue;
            next++; int size = 0;
            stack.Push(i); label[i] = next;
            while (stack.Count > 0)
            {
                int c = stack.Pop(); size++;
                int x = c % w, y = c / w;
                void Visit(int nx, int ny)
                {
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h) return;
                    int n = ny * w + nx;
                    if (bin[n] && label[n] == 0) { label[n] = next; stack.Push(n); }
                }
                Visit(x + 1, y); Visit(x - 1, y); Visit(x, y + 1); Visit(x, y - 1);
            }
            if (size > bestSize) { bestSize = size; bestLabel = next; }
        }
        var outp = new bool[bin.Length];
        for (int i = 0; i < bin.Length; i++) outp[i] = label[i] == bestLabel && bestLabel != 0;
        return outp;
    }

    private static bool[] FillHoles(bool[] bin, int w, int h)
    {
        // Flood the background from the border; anything not reached and not foreground is a hole.
        var outside = new bool[bin.Length];
        var stack = new Stack<int>();
        void Seed(int x, int y) { int i = y * w + x; if (!bin[i] && !outside[i]) { outside[i] = true; stack.Push(i); } }
        for (int x = 0; x < w; x++) { Seed(x, 0); Seed(x, h - 1); }
        for (int y = 0; y < h; y++) { Seed(0, y); Seed(w - 1, y); }
        while (stack.Count > 0)
        {
            int c = stack.Pop(); int x = c % w, y = c / w;
            if (x > 0) Seed(x - 1, y);
            if (x < w - 1) Seed(x + 1, y);
            if (y > 0) Seed(x, y - 1);
            if (y < h - 1) Seed(x, y + 1);
        }
        var outp = new bool[bin.Length];
        for (int i = 0; i < bin.Length; i++) outp[i] = !outside[i];
        return outp;
    }

    /// <summary>
    /// Fills the masked region from its surroundings with coarse-to-fine diffusion.
    /// At coarse levels any partly covered pixel counts as a hole so the hole colour cannot bleed in.
    /// </summary>
    public static Raster Inpaint(Raster src, Mask mask)
    {
        var m = mask.Resized(src.Width, src.Height);
        int n = src.Width * src.Height;
        var known = new bool[n];
        for (int i = 0; i < n; i++) known[i] = m.Data[i] < 8;
        var img = new float[n * 4];
        for (int i = 0; i < img.Length; i++) img[i] = src.Pixels[i];
        var filled = InpaintLevel(img, known, src.Width, src.Height);
        var d = new byte[src.Pixels.Length];
        for (int i = 0; i < n; i++)
        {
            double t = m.Data[i] / 255.0; // feathered blend at the hole edge
            for (int c = 0; c < 4; c++) d[i * 4 + c] = C(src.Pixels[i * 4 + c] * (1 - t) + filled[i * 4 + c] * t);
        }
        return new Raster(src.Width, src.Height, d);
    }

    private static float[] InpaintLevel(float[] img, bool[] known, int w, int h)
    {
        var outImg = (float[])img.Clone();
        bool anyHole = false;
        for (int i = 0; i < known.Length; i++) if (!known[i]) { anyHole = true; break; }
        if (!anyHole) return outImg;

        if (w > 8 && h > 8)
        {
            int cw = (w + 1) / 2, ch = (h + 1) / 2;
            var cImg = new float[cw * ch * 4];
            var cKnown = new bool[cw * ch];
            Span<float> sum = stackalloc float[4];
            for (int y = 0; y < ch; y++)
                for (int x = 0; x < cw; x++)
                {
                    int cnt = 0; bool allKnown = true;
                    sum.Clear();
                    for (int dy = 0; dy < 2; dy++)
                        for (int dx = 0; dx < 2; dx++)
                        {
                            int sx = Math.Min(x * 2 + dx, w - 1), sy = Math.Min(y * 2 + dy, h - 1), si = sy * w + sx;
                            if (!known[si]) { allKnown = false; continue; }
                            for (int c = 0; c < 4; c++) sum[c] += img[si * 4 + c];
                            cnt++;
                        }
                    int ci = y * cw + x;
                    cKnown[ci] = allKnown; // threshold 0: partly covered → hole
                    if (cnt > 0) for (int c = 0; c < 4; c++) cImg[ci * 4 + c] = sum[c] / cnt;
                }
            var coarse = InpaintLevel(cImg, cKnown, cw, ch);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (known[i]) continue;
                    int ci = Math.Min(y / 2, ch - 1) * cw + Math.Min(x / 2, cw - 1);
                    for (int c = 0; c < 4; c++) outImg[i * 4 + c] = coarse[ci * 4 + c];
                }
        }
        else
        {
            // Coarsest level: seed holes with the mean of known pixels.
            Span<double> mean = stackalloc double[4]; int cnt = 0;
            for (int i = 0; i < known.Length; i++) if (known[i]) { for (int c = 0; c < 4; c++) mean[c] += img[i * 4 + c]; cnt++; }
            for (int i = 0; i < known.Length; i++)
                if (!known[i]) for (int c = 0; c < 4; c++) outImg[i * 4 + c] = cnt > 0 ? (float)(mean[c] / cnt) : 128;
        }

        // Jacobi diffusion refinement on hole pixels only.
        int iterations = Math.Min(60, 8 + (int)Math.Sqrt(w * h) / 8);
        var next = (float[])outImg.Clone();
        for (int it = 0; it < iterations; it++)
        {
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (known[i]) continue;
                    int l = y * w + Math.Max(x - 1, 0), r = y * w + Math.Min(x + 1, w - 1);
                    int u = Math.Max(y - 1, 0) * w + x, d = Math.Min(y + 1, h - 1) * w + x;
                    for (int c = 0; c < 4; c++)
                        next[i * 4 + c] = (outImg[l * 4 + c] + outImg[r * 4 + c] + outImg[u * 4 + c] + outImg[d * 4 + c]) * 0.25f;
                }
            (outImg, next) = (next, outImg);
        }
        return outImg;
    }

    // ---------------- On-device stylizer ----------------

    public static readonly string[] Styles = ["anime_painting", "sketch", "watercolor", "cartoon", "oil_painting", "pop_art", "pixel_art", "pencil_color", "duotone"];

    public static Raster Stylize(Raster src, string style, double strength = 1)
    {
        Raster outR = style switch
        {
            "anime_painting" => CelAnime(src),
            "sketch" => Sketch(src, colored: false),
            "pencil_color" => Sketch(src, colored: true),
            "watercolor" => Watercolor(src),
            "cartoon" => Cartoon(src),
            "oil_painting" => Saturation(PosterizeLuma(Kuwahara(src, Math.Max(2, Math.Max(src.Width, src.Height) / 300)), 12), 0.2),
            "pop_art" => Contrast(Saturation(PosterizeLuma(src, 4), 0.8), 0.2),
            "pixel_art" => Pixelate(src, Math.Max(4, Math.Max(src.Width, src.Height) / 96)),
            "duotone" => Duotone(src, new Rgba(32, 18, 77), new Rgba(255, 196, 92)),
            _ => throw new EngineException($"Unknown style '{style}'."),
        };
        return Mix(src, outR, strength);
    }

    public static Raster Posterize(Raster r, int levels)
    {
        levels = Math.Clamp(levels, 2, 64);
        double step = 255.0 / (levels - 1);
        var lut = new byte[256];
        for (int i = 0; i < 256; i++) lut[i] = C(Math.Round(i / step) * step);
        return ApplyLut(r, lut);
    }

    public static Raster Pixelate(Raster r, int block)
    {
        var small = Resize(r, Math.Max(1, r.Width / block), Math.Max(1, r.Height / block));
        var d = new byte[r.Pixels.Length];
        Parallel.For(0, r.Height, y =>
        {
            int sy = Math.Min(y * small.Height / r.Height, small.Height - 1);
            for (int x = 0; x < r.Width; x++)
            {
                int sx = Math.Min(x * small.Width / r.Width, small.Width - 1);
                Buffer.BlockCopy(small.Pixels, (sy * small.Width + sx) * 4, d, (y * r.Width + x) * 4, 4);
            }
        });
        return new Raster(r.Width, r.Height, d);
    }

    private static Raster Sketch(Raster src, bool colored)
    {
        var gray = Grayscale(src);
        var blurred = Blur(Invert(gray), Math.Max(2, Math.Max(src.Width, src.Height) / 180.0));
        var g = gray.Pixels; var b = blurred.Pixels;
        var d = new byte[g.Length];
        Parallel.For(0, src.Height, y =>
        {
            int start = y * src.Width * 4, end = start + src.Width * 4;
            for (int i = start; i < end; i += 4)
            {
                double dodge = b[i] >= 255 ? 255 : Math.Min(255, g[i] * 255.0 / (255 - b[i]));
                if (colored)
                {
                    double k = dodge / 255;
                    var s = src.Pixels;
                    d[i] = C(255 - (255 - s[i]) * (1 - k) * 0.9);
                    d[i + 1] = C(255 - (255 - s[i + 1]) * (1 - k) * 0.9);
                    d[i + 2] = C(255 - (255 - s[i + 2]) * (1 - k) * 0.9);
                }
                else { d[i] = d[i + 1] = d[i + 2] = C(dodge); }
                d[i + 3] = src.Pixels[i + 3];
            }
        });
        return new Raster(src.Width, src.Height, d);
    }

    private static Raster Edges(Raster src)
    {
        var g = Grayscale(Blur(src, 1)).Pixels;
        int w = src.Width, h = src.Height;
        var d = new byte[w * h * 4];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                int xl = Math.Max(x - 1, 0), xr = Math.Min(x + 1, w - 1), yu = Math.Max(y - 1, 0), yd = Math.Min(y + 1, h - 1);
                double gx = g[(y * w + xr) * 4] - g[(y * w + xl) * 4];
                double gy = g[(yd * w + x) * 4] - g[(yu * w + x) * 4];
                double mag = Math.Min(255, Math.Sqrt(gx * gx + gy * gy) * 2);
                int i = (y * w + x) * 4;
                d[i] = d[i + 1] = d[i + 2] = C(mag); d[i + 3] = 255;
            }
        });
        return new Raster(w, h, d);
    }

    private static Raster Cartoon(Raster src)
    {
        // Luma-only posterise: per-channel rounding turned grey photos purple/green.
        var flat = PosterizeLuma(Saturation(Denoise(Blur(src, 1.5), 1), MeanSaturation(src) < 0.1 ? 0 : 0.35), 7);
        var e = Edges(src).Pixels;
        var f = flat.Pixels;
        var d = new byte[f.Length];
        for (int i = 0; i < f.Length; i += 4)
        {
            double k = e[i] > 70 ? 0.15 : 1;
            d[i] = C(f[i] * k); d[i + 1] = C(f[i + 1] * k); d[i + 2] = C(f[i + 2] * k); d[i + 3] = f[i + 3];
        }
        return new Raster(src.Width, src.Height, d);
    }

    private static Raster Watercolor(Raster src)
    {
        var soft = PosterizeLuma(Saturation(Blur(Denoise(src, 1), 2.5), 0.15), 10);
        var e = Edges(src).Pixels; var s = soft.Pixels;
        var d = new byte[s.Length];
        for (int i = 0; i < s.Length; i += 4)
        {
            double k = 1 - Math.Min(0.35, e[i] / 255.0 * 0.6);
            // paper-white lift
            d[i] = C((s[i] * k) * 0.92 + 20); d[i + 1] = C((s[i + 1] * k) * 0.92 + 20); d[i + 2] = C((s[i + 2] * k) * 0.92 + 18); d[i + 3] = s[i + 3];
        }
        return new Raster(src.Width, src.Height, d);
    }

    public static Raster Duotone(Raster src, Rgba dark, Rgba light) =>
        MapRgb(src, (R, G, B) =>
        {
            double t = (0.299 * R + 0.587 * G + 0.114 * B) / 255;
            return (dark.R + (light.R - dark.R) * t, dark.G + (light.G - dark.G) * t, dark.B + (light.B - dark.B) * t);
        });
}
