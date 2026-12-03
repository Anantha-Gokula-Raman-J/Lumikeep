namespace Lumikeep.Core.Engine;

/// <summary>Five face points (fractions of the image size), the same set a face detector such as YuNet returns.</summary>
public sealed record FaceLandmarks(double LeftEyeX, double LeftEyeY, double RightEyeX, double RightEyeY, double NoseX, double NoseY, double MouthLeftX, double MouthLeftY, double MouthRightX, double MouthRightY);

/// <summary>Where the head and shoulders are in a portrait, as fractions of the image size.</summary>
public sealed record PortraitLayout(double HeadTop, double HeadLeft, double HeadRight, double ShoulderY)
{
    public double HeadWidth => HeadRight - HeadLeft;
}

/// <summary>On-device parse of a photo: subject, portrait layout, face points and region map (at <see cref="Width"/> x <see cref="Height"/>).</summary>
public sealed record PortraitParse(int Width, int Height, Mask Subject, bool PlainBackground, bool Monochrome, PortraitLayout? Layout, FaceLandmarks? Face, CelRegion[] Regions, double[] Luma)
{
    /// <summary>All faces the on-device face model found, largest first (empty without a model).</summary>
    public IReadOnlyList<DetectedFace> Faces { get; init; } = [];

    /// <summary>Name of the face model that supplied <see cref="Face"/>, or null when the points were estimated or supplied.</summary>
    public string? FaceModel { get; init; }

    /// <summary>A face model is installed and ran on this image (so an empty <see cref="Faces"/> means it found none).</summary>
    public bool FaceModelRan { get; init; }
}

/// <summary>Region classes used by the cel-anime style.</summary>
public enum CelRegion : byte { Background = 0, Skin = 1, Hair = 2, Clothes = 3, Other = 4 }

public static partial class Ops
{
    /// <summary>
    /// Hand-drawn anime look built from regions instead of filters, fully on device:
    /// edge-preserving smoothing → background / skin / hair / clothes regions (portrait layout + tone) →
    /// flat cel colours with two or three hard-edged tones per region → painted sky with cumulus clouds behind a
    /// plain background → clean ink outlines on region borders and strong facial lines.
    /// A <paramref name="layout"/> can be supplied; otherwise it is detected from the subject silhouette.
    /// </summary>
    public static Raster CelAnime(Raster src, PortraitLayout? layout = null, FaceLandmarks? face = null) => CelAnimeCore(src, layout, face, out _);

    internal static Raster CelAnimeCore(Raster src, PortraitLayout? layout, FaceLandmarks? face, out CelRegion[] labels)
    {
        var w = FitWithin(src, 1024);
        int W = w.Width, H = w.Height, side = Math.Max(W, H);

        var parse = ParsePortrait(w, layout, face, out var smooth);
        // Black-and-white photos that are not portraits have no regions to colour: use the painted gradient look.
        if (parse.Monochrome && parse.Layout is null) { labels = parse.Regions; return AnimePainting(src); }
        layout = parse.Layout; face = parse.Face; labels = parse.Regions;
        var L = parse.Luma; bool mono = parse.Monochrome, plainBackground = parse.PlainBackground;

        // 4) Cel colours. Tone bands follow a broader light shape (big shadow shapes, not texture).
        var Lt = BlurField(L, W, H, Math.Max(2.0, side / 160.0));
        if (face is not null)
        {
            // Anime faces carry only a few large shadow shapes: simplify light inside the face oval.
            var Lb = BlurField(L, W, H, Math.Max(4.0, side / 55.0));
            var o = FaceOval(face, W, H);
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    double r = Math.Sqrt(Math.Pow((x - o.cx) / o.rx, 2) + Math.Pow((y - o.cy) / o.ry, 2));
                    double k = 1 - Smooth(0.6, 1.25, r);
                    if (k > 0) { int i = y * W + x; Lt[i] += (Lb[i] - Lt[i]) * k; }
                }
        }
        var cel = mono ? CelMono(Lt, labels, W, H) : CelColor(smooth, Lt, labels, W, H);

        // 5) Background.
        Raster bgLayer = plainBackground || mono ? PaintedSky(W, H, layout) : GhibliGrade(smooth);
        var subjSoft = FeatherMask(new Mask(W, H, labels.Select(l => l == CelRegion.Background ? (byte)0 : (byte)255).ToArray()), 1.0);
        var composed = BlendMasked(bgLayer, cel, subjSoft);

        // 6) Ink: region borders + strong interior lines inside skin (eyes, brows, nose, mouth), taken from a
        //    lightly smoothed image so facial features survive.
        var detail = Kuwahara(w, Math.Max(2, side / 400)).Pixels;
        var Ld = new double[W * H];
        for (int i = 0; i < Ld.Length; i++) Ld[i] = (0.299 * detail[i * 4] + 0.587 * detail[i * 4 + 1] + 0.114 * detail[i * 4 + 2]) / 255;
        var inked = InkLines(composed, Ld, labels, W, H, side, layout, face);
        if (face is not null) inked = DrawFace(inked, face, side);

        var result = Resize(inked, src.Width, src.Height);
        var rp = (byte[])result.Pixels.Clone();
        for (int i = 3; i < rp.Length; i += 4) rp[i] = src.Pixels[i];
        return new Raster(src.Width, src.Height, rp);
    }

    /// <summary>
    /// Understands a photo on the device: paint-like smoothing (two Kuwahara passes remove skin texture and stubble
    /// but keep edges), subject mask, plain-background test, head-and-shoulders layout, five face points and a
    /// background / skin / hair / clothes region map. Used by the anime style and by the image analyzer.
    /// </summary>
    public static PortraitParse ParsePortrait(Raster w, PortraitLayout? layout = null, FaceLandmarks? face = null) => ParsePortrait(w, layout, face, out _);

    internal static PortraitParse ParsePortrait(Raster w, PortraitLayout? layout, FaceLandmarks? face, out Raster smooth)
    {
        int W = w.Width, H = w.Height, side = Math.Max(W, H);
        smooth = Blur(Kuwahara(Kuwahara(w, Math.Max(3, side / 150)), Math.Max(2, side / 300)), side / 900.0);
        var sp = smooth.Pixels;
        var L = new double[W * H];
        for (int i = 0; i < L.Length; i++) L[i] = (0.299 * sp[i * 4] + 0.587 * sp[i * 4 + 1] + 0.114 * sp[i * 4 + 2]) / 255;
        var subjMask = PortraitSubjectMask(w);
        var sm = subjMask.Data;
        bool plain = BackgroundIsPlain(L, sm);
        layout ??= DetectPortraitLayout(subjMask);
        IReadOnlyList<DetectedFace> faces = [];
        string? faceModel = null;
        bool modelRan = false;
        if (face is null)
        {
            var detected = FaceDetection.TryDetect(w);
            if (detected is not null)
            {
                modelRan = true;
                // A face model is installed and ran: trust it (no face found means none is drawn).
                faces = detected;
                var main = PickMainFace(detected, layout);
                if (main is not null) { face = main.Landmarks; faceModel = FaceDetection.Detector?.Name; }
            }
            else if (layout is not null) face = EstimateFaceLandmarks(w, layout, subjMask);
        }
        bool mono = MeanSaturation(w) < 0.1;
        var labels = layout is not null ? PortraitRegions(smooth, L, sm, W, H, layout, mono) : ColorRegions(sm);
        labels = ModeFilter(labels, W, H, 5, Math.Max(1.5, side / 400.0));
        return new PortraitParse(W, H, subjMask, plain, mono, layout, face, labels, L) { Faces = faces, FaceModel = faceModel, FaceModelRan = modelRan };
    }

    /// <summary>The face to stylise: inside the portrait head when there is one, else the largest face of reasonable size.</summary>
    private static DetectedFace? PickMainFace(IReadOnlyList<DetectedFace> faces, PortraitLayout? layout)
    {
        var sized = faces.Where(f => f.Width >= 0.04).ToList();
        if (layout is null) return sized.FirstOrDefault();
        return sized.FirstOrDefault(f =>
        {
            double cx = f.X + f.Width / 2;
            return cx > layout.HeadLeft && cx < layout.HeadRight && f.Y + f.Height > layout.HeadTop && f.Y < layout.ShoulderY;
        }) ?? sized.FirstOrDefault();
    }

    /// <summary>
    /// Finds head and shoulders from the subject silhouette: the head is the narrow top of the subject,
    /// the shoulder line is where the silhouette suddenly becomes much wider. Null when the shape is not a portrait.
    /// </summary>
    public static PortraitLayout? DetectPortraitLayout(Mask subject)
    {
        var m = subject.Width > 256 || subject.Height > 256
            ? subject.Resized(Math.Max(1, subject.Width * 256 / Math.Max(subject.Width, subject.Height)), Math.Max(1, subject.Height * 256 / Math.Max(subject.Width, subject.Height)))
            : subject;
        int w = m.Width, h = m.Height;
        var width = new int[h]; var left = new int[h]; var right = new int[h];
        for (int y = 0; y < h; y++)
        {
            left[y] = w; right[y] = -1;
            for (int x = 0; x < w; x++)
                if (m.Data[y * w + x] > 127) { width[y]++; left[y] = Math.Min(left[y], x); right[y] = x; }
        }
        int top = Array.FindIndex(width, c => c > w * 0.04);
        if (top < 0 || top > h * 0.6) return null;
        int probeEnd = Math.Min(h - 1, top + (int)(h * 0.15));
        var headWidths = width[top..(probeEnd + 1)].OrderBy(v => v).ToArray();
        double headW = headWidths[headWidths.Length * 3 / 4];
        if (headW > w * 0.75) return null; // subject fills the frame from the top: not a head-and-shoulders shape
        int shoulder = -1;
        for (int y = probeEnd; y < h; y++)
            if (width[y] > headW * 1.6) { shoulder = y; break; }
        if (shoulder < 0) return null;
        // A head narrows into a neck before the shoulders; blobs and ellipses only widen.
        int headMax = 0, neckMin = int.MaxValue;
        for (int y = top; y < shoulder; y++)
        {
            if (y < top + (shoulder - top) / 2) headMax = Math.Max(headMax, width[y]);
            else neckMin = Math.Min(neckMin, width[y]);
        }
        if (neckMin > headMax * 0.95) return null;
        int l = w, r = -1;
        for (int y = top; y < top + (shoulder - top) * 6 / 10; y++) { if (width[y] == 0) continue; l = Math.Min(l, left[y]); r = Math.Max(r, right[y]); }
        if (r <= l) return null;
        return new PortraitLayout((double)top / h, (double)l / w, (double)(r + 1) / w, (double)shoulder / h);
    }

    private static bool BackgroundIsPlain(double[] L, byte[] sm)
    {
        double s = 0, s2 = 0; long n = 0;
        for (int i = 0; i < L.Length; i += 3)
            if (sm[i] < 64) { s += L[i]; s2 += L[i] * L[i]; n++; }
        if (n < L.Length / 30) return false;
        double mean = s / n, sd = Math.Sqrt(Math.Max(0, s2 / n - mean * mean));
        return sd < 0.09;
    }

    // ---------------- regions ----------------

    private static CelRegion[] PortraitRegions(Raster smooth, double[] L, byte[] sm, int W, int H, PortraitLayout? layout, bool mono)
    {
        var labels = new CelRegion[W * H];
        var subjL = new List<double>();
        for (int i = 0; i < L.Length; i++) if (sm[i] > 127) { labels[i] = CelRegion.Skin; if (i % 3 == 0) subjL.Add(L[i]); }
        if (subjL.Count == 0) return labels;

        // Dark material (hair, dark clothes) vs skin: Otsu on subject luminance, kept in a sane range.
        double tDark = Math.Clamp(Otsu(subjL.ToArray()), 0.12, 0.32);
        bool Dark(int i) => sm[i] > 127 && L[i] < tDark;

        int shoulder = layout is null ? H : (int)(layout.ShoulderY * H);
        int headTop = layout is null ? 0 : (int)(layout.HeadTop * H);
        int hl = layout is null ? 0 : (int)((layout.HeadLeft - layout.HeadWidth * 0.15) * W);
        int hr = layout is null ? W : (int)((layout.HeadRight + layout.HeadWidth * 0.15) * W);
        int faceMid = layout is null ? H : headTop + (shoulder - headTop) * 55 / 100;

        // Hair: dark pixels connected to the top of the head, above the middle of the face.
        var seeds = new List<int>();
        if (layout is not null)
            for (int y = headTop; y < Math.Min(H, headTop + Math.Max(3, (shoulder - headTop) / 12)); y++)
                for (int x = Math.Max(0, hl); x < Math.Min(W, hr); x++)
                    if (Dark(y * W + x)) seeds.Add(y * W + x);
        Flood(seeds, i => Dark(i) && i / W < faceMid && i % W >= hl && i % W < hr, labels, CelRegion.Hair, W, H);

        // Clothes: large dark areas below the shoulder line (seeded at the frame edges and the lower body).
        seeds.Clear();
        int clothesTop = layout is null ? 0 : Math.Max(0, shoulder - (shoulder - headTop) / 8);
        for (int y = clothesTop; y < H; y++)
        {
            int a = y * W, b = y * W + W - 1;
            if (Dark(a)) seeds.Add(a);
            if (Dark(b)) seeds.Add(b);
        }
        for (int y = Math.Max(clothesTop, shoulder); y < H; y += 4)
            for (int x = 0; x < W; x += 4)
                if (Dark(y * W + x) && labels[y * W + x] == CelRegion.Skin) seeds.Add(y * W + x);
        // Under the head the neck is often in deep shadow; clothes there start lower, in a V like a collar.
        int cx = layout is null ? W / 2 : (int)((layout.HeadLeft + layout.HeadRight) / 2 * W);
        double halfHead = layout is null ? 1 : Math.Max(1, layout.HeadWidth * W / 2);
        int collarDepth = layout is null ? 0 : (shoulder - headTop) / 4;
        bool BelowCollar(int i)
        {
            int x = i % W, y = i / W;
            double u = Math.Abs(x - cx) / halfHead;
            if (layout is null || u >= 1) return y >= clothesTop;
            return y >= shoulder + collarDepth * (1 - u);
        }
        seeds.RemoveAll(s => !BelowCollar(s));
        var clothes = new CelRegion[W * H];
        Flood(seeds, i => Dark(i) && BelowCollar(i) && labels[i] == CelRegion.Skin, clothes, CelRegion.Clothes, W, H);
        // Keep only big connected clothes areas; small dark blobs (skin creases) stay skin shadow.
        KeepLargeComponents(clothes, W, H, CelRegion.Clothes, W * H / 400);
        for (int i = 0; i < labels.Length; i++) if (clothes[i] == CelRegion.Clothes) labels[i] = CelRegion.Clothes;

        // The soft silhouette edge is mid-grey and would read as a thin skin-coloured rim around hair and clothes:
        // let hair/clothes grow over skin pixels that touch the background.
        for (int pass = 0; pass < 4; pass++)
        {
            var next = (CelRegion[])labels.Clone();
            for (int y = 1; y < H - 1; y++)
                for (int x = 1; x < W - 1; x++)
                {
                    int i = y * W + x;
                    if (labels[i] != CelRegion.Skin) continue;
                    bool nearBg = false; CelRegion grow = CelRegion.Skin;
                    for (int dy = -2; dy <= 2; dy++)
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            int yy = Math.Clamp(y + dy, 0, H - 1), xx = Math.Clamp(x + dx, 0, W - 1);
                            var n = labels[yy * W + xx];
                            if (n == CelRegion.Background) nearBg = true;
                            else if (n is CelRegion.Hair or CelRegion.Clothes && Math.Abs(dx) + Math.Abs(dy) <= 1) grow = n;
                        }
                    if (nearBg && grow != CelRegion.Skin) next[i] = grow;
                }
            labels = next;
        }

        if (!mono)
        {
            // Colour photos: anything that is not skin-coloured and not hair is "other" (keeps its own colour).
            var p = smooth.Pixels;
            for (int i = 0; i < labels.Length; i++)
                if (labels[i] == CelRegion.Skin && !LooksLikeSkin(p[i * 4], p[i * 4 + 1], p[i * 4 + 2])) labels[i] = CelRegion.Other;
        }
        return labels;
    }

    private static CelRegion[] ColorRegions(byte[] sm)
    {
        var labels = new CelRegion[sm.Length];
        for (int i = 0; i < sm.Length; i++) labels[i] = sm[i] > 127 ? CelRegion.Other : CelRegion.Background;
        return labels;
    }

    internal static bool LooksLikeSkin(double r, double g, double b) =>
        r > 80 && g > 40 && b > 25 && r > g && r > b && r - Math.Min(g, b) > 12 && Math.Abs(r - g) > 8;

    private static void Flood(List<int> seeds, Func<int, bool> accept, CelRegion[] labels, CelRegion value, int W, int H)
    {
        var stack = new Stack<int>();
        foreach (var s in seeds) if (labels[s] != value && accept(s)) { labels[s] = value; stack.Push(s); }
        while (stack.Count > 0)
        {
            int c = stack.Pop(), cx = c % W, cy = c / W;
            if (cx > 0) Try(c - 1);
            if (cx < W - 1) Try(c + 1);
            if (cy > 0) Try(c - W);
            if (cy < H - 1) Try(c + W);
        }
        void Try(int n) { if (labels[n] != value && accept(n)) { labels[n] = value; stack.Push(n); } }
    }

    private static void KeepLargeComponents(CelRegion[] labels, int W, int H, CelRegion value, int minSize)
    {
        var seen = new bool[labels.Length];
        var comp = new List<int>(); var stack = new Stack<int>();
        for (int s = 0; s < labels.Length; s++)
        {
            if (seen[s] || labels[s] != value) continue;
            comp.Clear(); stack.Push(s); seen[s] = true;
            while (stack.Count > 0)
            {
                int c = stack.Pop(); comp.Add(c);
                int cx = c % W, cy = c / W;
                foreach (var n in new[] { cx > 0 ? c - 1 : -1, cx < W - 1 ? c + 1 : -1, cy > 0 ? c - W : -1, cy < H - 1 ? c + W : -1 })
                    if (n >= 0 && !seen[n] && labels[n] == value) { seen[n] = true; stack.Push(n); }
            }
            if (comp.Count < minSize) foreach (var c in comp) labels[c] = CelRegion.Skin;
        }
    }

    /// <summary>Majority vote over blurred one-hot maps: removes speckles and rounds region borders like hand-drawn shapes.</summary>
    private static CelRegion[] ModeFilter(CelRegion[] labels, int W, int H, int classes, double radius)
    {
        var maps = new byte[classes][];
        for (int c = 0; c < classes; c++)
        {
            if (!labels.Contains((CelRegion)c)) continue;
            var px = new byte[W * H * 4];
            for (int i = 0; i < labels.Length; i++) { byte v = labels[i] == (CelRegion)c ? (byte)255 : (byte)0; px[i * 4] = v; px[i * 4 + 3] = 255; }
            maps[c] = Blur(new Raster(W, H, px), radius).Pixels;
        }
        var outL = new CelRegion[labels.Length];
        Parallel.For(0, H, y =>
        {
            for (int x = 0; x < W; x++)
            {
                int i = y * W + x, best = (int)labels[i], bv = -1;
                for (int c = 0; c < classes; c++) if (maps[c] is { } mp && mp[i * 4] > bv) { bv = mp[i * 4]; best = c; }
                outL[i] = (CelRegion)best;
            }
        });
        return outL;
    }

    // ---------------- colour ----------------

    // Tones per region: deep shadow → shadow → base → light (Ghibli-like soft palette).
    private static readonly Rgba[] SkinTones = [new(196, 136, 124), new(228, 174, 150), new(248, 212, 184), new(255, 234, 214)];
    private static readonly Rgba[] HairTones = [new(30, 26, 38), new(44, 38, 52), new(62, 56, 74), new(104, 98, 122)];
    private static readonly Rgba[] ClothesTones = [new(28, 34, 52), new(42, 52, 78), new(62, 76, 108), new(96, 114, 150)];

    private static Raster CelMono(double[] L, CelRegion[] labels, int W, int H)
    {
        // Per-region tone thresholds from the region's own luminance distribution.
        var thresholds = new Dictionary<CelRegion, double[]>();
        foreach (var region in new[] { CelRegion.Skin, CelRegion.Hair, CelRegion.Clothes, CelRegion.Other })
        {
            var vals = new List<double>();
            for (int i = 0; i < L.Length; i += 2) if (labels[i] == region) vals.Add(L[i]);
            if (vals.Count < 20) continue;
            vals.Sort();
            double Q(double q) => vals[(int)(q * (vals.Count - 1))];
            thresholds[region] = region switch
            {
                CelRegion.Skin => [Q(0.10), Q(0.36), Q(0.90)],
                CelRegion.Clothes => [Q(0.20), Q(0.60), Q(0.985)], // few highlights: wet or shiny fabric would look blotchy
                _ => [Q(0.15), Q(0.55), Q(0.93)],
            };
        }
        var d = new byte[W * H * 4];
        Parallel.For(0, H, y =>
        {
            for (int x = 0; x < W; x++)
            {
                int i = y * W + x;
                var region = labels[i];
                var tones = region switch { CelRegion.Hair => HairTones, CelRegion.Clothes => ClothesTones, _ => SkinTones };
                if (!thresholds.TryGetValue(region, out var t)) t = [0.2, 0.45, 0.8];
                var (r, g, b) = ToneOf(L[i], t, tones, 0.012);
                d[i * 4] = C(r); d[i * 4 + 1] = C(g); d[i * 4 + 2] = C(b); d[i * 4 + 3] = 255;
            }
        });
        return new Raster(W, H, d);
    }

    /// <summary>Hard-edged tone bands with a very small soft step (painted, not posterised noise).</summary>
    private static (double r, double g, double b) ToneOf(double l, double[] t, Rgba[] tones, double soft)
    {
        double r = tones[0].R, g = tones[0].G, b = tones[0].B;
        for (int k = 0; k < t.Length; k++)
        {
            double u = Math.Clamp((l - (t[k] - soft)) / (2 * soft), 0, 1);
            u = u * u * (3 - 2 * u);
            var c = tones[k + 1];
            r += (c.R - r) * u; g += (c.G - g) * u; b += (c.B - b) * u;
        }
        return (r, g, b);
    }

    private static Raster CelColor(Raster smooth, double[] L, CelRegion[] labels, int W, int H)
    {
        // Flat colours: k-means palette of the painted image, then 3 tones per palette colour.
        var p = smooth.Pixels;
        var pts = new List<(double r, double g, double b)>();
        int step = Math.Max(1, (int)Math.Sqrt(W * (double)H / 20_000));
        for (int y = 0; y < H; y += step) for (int x = 0; x < W; x += step) { int i = (y * W + x) * 4; pts.Add((p[i], p[i + 1], p[i + 2])); }
        var centers = KMeans(pts, 10, 12);
        var d = new byte[p.Length];
        Parallel.For(0, H, y =>
        {
            for (int x = 0; x < W; x++)
            {
                int i = (y * W + x) * 4;
                int best = 0; double bd = double.MaxValue;
                for (int c = 0; c < centers.Count; c++)
                {
                    double dr = p[i] - centers[c].r, dg = p[i + 1] - centers[c].g, db = p[i + 2] - centers[c].b;
                    double dd = dr * dr + dg * dg + db * db;
                    if (dd < bd) { bd = dd; best = c; }
                }
                var (cr, cg, cb) = centers[best];
                double cl = (0.299 * cr + 0.587 * cg + 0.114 * cb) / 255, dl = L[y * W + x] - cl;
                double k = dl < -0.05 ? 0.78 : dl > 0.07 ? 1.12 : 1.0;
                // Shadows lean cool, lights lean warm, the way painted cels do.
                double rr = cr * k + (k < 1 ? -4 : 6), gg = cg * k, bb = cb * k + (k < 1 ? 10 : -4);
                d[i] = C(rr); d[i + 1] = C(gg); d[i + 2] = C(bb); d[i + 3] = 255;
            }
        });
        return GhibliGrade(new Raster(W, H, d));
    }

    private static Raster GhibliGrade(Raster r) =>
        ApplyLut(Warmth(Saturation(Vibrance(r, 0.25), -0.05), 0.08), Lut(v => 14 + v * 0.94));

    // ---------------- background ----------------

    /// <summary>Painted summer sky: deep blue at the top, pale near the horizon, soft cumulus clouds low in the frame.</summary>
    public static Raster PaintedSky(int W, int H, PortraitLayout? layout = null)
    {
        Rgba top = new(74, 136, 206), mid = new(132, 186, 228), low = new(214, 234, 240);
        Rgba cloudLit = new(255, 253, 246), cloudShade = new(176, 196, 222);
        double scale = 3.2 / Math.Max(W, H);
        var d = new byte[W * H * 4];
        Parallel.For(0, H, y =>
        {
            double v = (double)y / H;
            var (sr, sg, sb) = GradientMap(v * 0.95, top, mid, low);
            for (int x = 0; x < W; x++)
            {
                double nx = x * scale, ny = y * scale * 1.6; // clouds are wider than tall
                double dens = Fbm(nx, ny, 5) + 0.55 * Smooth(0.2, 0.95, v) - 0.2;
                double densAbove = Fbm(nx, ny - 0.06, 5) + 0.55 * Smooth(0.2, 0.95, v - 0.02) - 0.2;
                double cover = Smooth(0.50, 0.56, dens);
                double light = Math.Clamp(0.55 + (dens - densAbove) * 9, 0, 1);
                double cr = cloudShade.R + (cloudLit.R - cloudShade.R) * light;
                double cg = cloudShade.G + (cloudLit.G - cloudShade.G) * light;
                double cb = cloudShade.B + (cloudLit.B - cloudShade.B) * light;
                int i = (y * W + x) * 4;
                d[i] = C(sr + (cr - sr) * cover); d[i + 1] = C(sg + (cg - sg) * cover); d[i + 2] = C(sb + (cb - sb) * cover); d[i + 3] = 255;
            }
        });
        return new Raster(W, H, d);
    }

    private static double Smooth(double a, double b, double x)
    {
        double t = Math.Clamp((x - a) / (b - a), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static double Fbm(double x, double y, int octaves)
    {
        double sum = 0, amp = 0.5, norm = 0;
        for (int o = 0; o < octaves; o++) { sum += amp * ValueNoise(x, y); norm += amp; x = x * 2.03 + 17.1; y = y * 2.03 + 9.7; amp *= 0.5; }
        return sum / norm;
    }

    private static double ValueNoise(double x, double y)
    {
        int xi = (int)Math.Floor(x), yi = (int)Math.Floor(y);
        double fx = x - xi, fy = y - yi;
        fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
        double a = Hash(xi, yi), b = Hash(xi + 1, yi), c = Hash(xi, yi + 1), e = Hash(xi + 1, yi + 1);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + e) * fx * fy;
    }

    private static double Hash(int x, int y)
    {
        uint h = (uint)(x * 374761393 + y * 668265263);
        h = (h ^ (h >> 13)) * 1274126177u;
        return ((h ^ (h >> 16)) & 0xFFFFFF) / (double)0xFFFFFF;
    }

    // ---------------- ink ----------------

    private static double[] BlurField(double[] f, int W, int H, double radius)
    {
        var px = new byte[W * H * 4];
        for (int i = 0; i < f.Length; i++) { px[i * 4] = C(f[i] * 255); px[i * 4 + 3] = 255; }
        var b = Blur(new Raster(W, H, px), radius).Pixels;
        var o = new double[f.Length];
        for (int i = 0; i < o.Length; i++) o[i] = b[i * 4] / 255.0;
        return o;
    }

    private static Raster InkLines(Raster img, double[] L, CelRegion[] labels, int W, int H, int side, PortraitLayout? layout, FaceLandmarks? face)
    {
        // Facial features get finer, more sensitive lines than the body.
        int fTop = layout is null ? -1 : (int)(layout.HeadTop * H), fBot = layout is null ? -1 : (int)(layout.ShoulderY * H);
        int fL = layout is null ? -1 : (int)(layout.HeadLeft * W), fR = layout is null ? -1 : (int)(layout.HeadRight * W);
        var ink = new double[W * H];
        // Region borders (silhouette, hairline, collar, sleeves).
        Parallel.For(1, H - 1, y =>
        {
            for (int x = 1; x < W - 1; x++)
            {
                int i = y * W + x;
                var c = labels[i];
                if (c != labels[i + 1] || c != labels[i + W] || c != labels[i - 1] || c != labels[i - W]) ink[i] = 1;
            }
        });
        // Interior lines in skin: dark valleys of the smoothed luminance (difference of Gaussians), strong ones only.
        var gray = new byte[W * H * 4];
        for (int i = 0; i < L.Length; i++) { byte v = C(L[i] * 255); gray[i * 4] = v; gray[i * 4 + 3] = 255; }
        var gr = new Raster(W, H, gray);
        var g1 = Blur(gr, Math.Max(1.0, side / 700.0)).Pixels; var g2 = Blur(gr, Math.Max(2.5, side / 260.0)).Pixels;
        // With face points, the features are drawn as shapes (DrawFace); photo lines inside the face oval are dropped.
        (double cx, double cy, double rx, double ry, double d)? oval = face is null ? null : FaceOval(face, W, H);
        var interior = new double[W * H];
        for (int i = 0; i < L.Length; i++)
        {
            if (labels[i] != CelRegion.Skin && labels[i] != CelRegion.Other) continue;
            double dog = g1[i * 4] - g2[i * 4];
            int x = i % W, y = i / W;
            if (oval is { } o && Math.Pow((x - o.cx) / o.rx, 2) + Math.Pow((y - o.cy) / o.ry, 2) < 1) continue;
            bool inFace = y >= fTop && y < fBot && x >= fL && x < fR;
            interior[i] = inFace ? Math.Clamp((-dog - 4) / 6, 0, 1) : Math.Clamp((-dog - 9) / 8, 0, 1);
        }
        // Drop specks (stubble, pores, sweat): keep only line pieces of a meaningful length.
        RemoveSmallInk(interior, W, H, Math.Max(12, side / 45));
        for (int i = 0; i < ink.Length; i++) if (interior[i] > ink[i]) ink[i] = interior[i];
        // Thicken slightly and anti-alias.
        var ip = new byte[W * H * 4];
        for (int i = 0; i < ink.Length; i++) { ip[i * 4] = C(ink[i] * 255); ip[i * 4 + 3] = 255; }
        var soft = Blur(new Raster(W, H, ip), Math.Max(0.7, side / 1100.0)).Pixels;
        var p = img.Pixels; var d = new byte[p.Length];
        Rgba inkColor = new(64, 42, 40);
        for (int i = 0; i < ink.Length; i++)
        {
            double a = Math.Min(1, soft[i * 4] / 255.0 * 1.8) * 0.9;
            int k = i * 4;
            d[k] = C(p[k] + (inkColor.R - p[k]) * a); d[k + 1] = C(p[k + 1] + (inkColor.G - p[k + 1]) * a); d[k + 2] = C(p[k + 2] + (inkColor.B - p[k + 2]) * a); d[k + 3] = p[k + 3];
        }
        return new Raster(W, H, d);
    }

    private static void RemoveSmallInk(double[] ink, int W, int H, int minPixels)
    {
        var seen = new bool[ink.Length];
        var comp = new List<int>(); var stack = new Stack<int>();
        for (int s = 0; s < ink.Length; s++)
        {
            if (seen[s] || ink[s] < 0.3) continue;
            comp.Clear(); stack.Push(s); seen[s] = true;
            while (stack.Count > 0)
            {
                int c = stack.Pop(); comp.Add(c);
                int cx = c % W, cy = c / W;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = cx + dx, ny = cy + dy;
                        if (nx < 0 || ny < 0 || nx >= W || ny >= H) continue;
                        int n = ny * W + nx;
                        if (!seen[n] && ink[n] >= 0.3) { seen[n] = true; stack.Push(n); }
                    }
            }
            if (comp.Count < minPixels) foreach (var c in comp) ink[c] = 0;
        }
        for (int i = 0; i < ink.Length; i++) if (ink[i] < 0.3) ink[i] = 0;
    }

    private static (double cx, double cy, double rx, double ry, double d) FaceOval(FaceLandmarks f, int W, int H)
    {
        double ex = (f.LeftEyeX + f.RightEyeX) / 2 * W, ey = (f.LeftEyeY + f.RightEyeY) / 2 * H;
        double my = (f.MouthLeftY + f.MouthRightY) / 2 * H;
        double d = Math.Abs(f.RightEyeX - f.LeftEyeX) * W;
        return (ex, (ey + my) / 2, d * 1.05, (my - ey) / 2 + d * 0.55, d);
    }

    // ---------------- face features from landmarks ----------------

    /// <summary>
    /// Draws simple anime features at the five face points: tapered brows, a heavy upper lash line with a dark iris
    /// and catch-light, a small nose stroke and a short mouth line. This is what face landmarks make possible;
    /// without them the style relies on photo lines.
    /// </summary>
    internal static Raster DrawFace(Raster img, FaceLandmarks f, int side)
    {
        int W = img.Width, H = img.Height;
        var d = (byte[])img.Pixels.Clone();
        double d0 = Math.Abs(f.RightEyeX - f.LeftEyeX) * W; // eye distance in pixels
        Rgba lash = new(40, 30, 36), iris = new(74, 50, 48), browInk = new(46, 36, 44), lip = new(150, 82, 78), noseInk = new(176, 112, 100);

        foreach (var (exN, eyN, sideSign) in new[] { (f.LeftEyeX, f.LeftEyeY, -1.0), (f.RightEyeX, f.RightEyeY, 1.0) })
        {
            double ex = exN * W, ey = eyN * H, ew = d0 * 0.27; // half eye width
            // Eye white, iris, catch-light.
            FillEllipse(d, W, H, ex, ey + ew * 0.05, ew * 0.95, ew * 0.42, new Rgba(250, 246, 240), 1);
            FillEllipse(d, W, H, ex, ey + ew * 0.08, ew * 0.40, ew * 0.46, iris, 1);
            FillEllipse(d, W, H, ex, ey + ew * 0.10, ew * 0.20, ew * 0.24, new Rgba(30, 22, 28), 1);
            FillEllipse(d, W, H, ex - ew * 0.14, ey - ew * 0.08, ew * 0.11, ew * 0.11, new Rgba(255, 255, 255), 1);
            // Upper lash line: thick arc, slightly heavier at the outer corner; thin lower lid.
            double outer = sideSign; // outer corner direction
            StrokeQuad(d, W, H, ex - ew * outer * 1.05, ey + ew * 0.10, ex, ey - ew * 0.55, ex + ew * outer * 1.15, ey - ew * 0.05, ew * 0.13, ew * 0.20, lash);
            StrokeQuad(d, W, H, ex - ew * outer * 0.70, ey + ew * 0.45, ex, ey + ew * 0.62, ex + ew * outer * 0.85, ey + ew * 0.38, ew * 0.04, ew * 0.05, new Rgba(120, 76, 72));
            // Brow: tapered, inner end lower (a determined look, like the photo).
            double by = ey - d0 * 0.30;
            StrokeQuad(d, W, H, ex - outer * d0 * 0.22, by + d0 * 0.06, ex + outer * d0 * 0.05, by - d0 * 0.05, ex + outer * d0 * 0.34, by + d0 * 0.01, d0 * 0.085, d0 * 0.025, browInk);
        }
        // Nose: one small stroke under the tip, shaded side.
        double nx = f.NoseX * W, ny = f.NoseY * H;
        StrokeQuad(d, W, H, nx - d0 * 0.10, ny + d0 * 0.02, nx - d0 * 0.02, ny + d0 * 0.08, nx + d0 * 0.08, ny + d0 * 0.03, d0 * 0.025, d0 * 0.015, noseInk);
        // Mouth: short, gently curved line.
        double mlx = f.MouthLeftX * W, mly = f.MouthLeftY * H, mrx = f.MouthRightX * W, mry = f.MouthRightY * H;
        double mcx = (mlx + mrx) / 2, mcy = (mly + mry) / 2;
        StrokeQuad(d, W, H, mcx - (mrx - mlx) * 0.38, mly + d0 * 0.01, mcx, mcy - d0 * 0.015, mcx + (mrx - mlx) * 0.38, mry + d0 * 0.01, d0 * 0.03, d0 * 0.02, lip);
        return new Raster(W, H, d);
    }

    private static void FillEllipse(byte[] d, int W, int H, double cx, double cy, double rx, double ry, Rgba c, double alpha)
    {
        int x0 = Math.Max(0, (int)(cx - rx - 2)), x1 = Math.Min(W - 1, (int)(cx + rx + 2));
        int y0 = Math.Max(0, (int)(cy - ry - 2)), y1 = Math.Min(H - 1, (int)(cy + ry + 2));
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                double u = (x - cx) / rx, v = (y - cy) / ry;
                double dist = (Math.Sqrt(u * u + v * v) - 1) * Math.Min(rx, ry); // approx. pixels outside the edge
                double a = Math.Clamp(0.5 - dist, 0, 1) * alpha;
                if (a > 0) Over(d, (y * W + x) * 4, c, a);
            }
    }

    /// <summary>Anti-aliased quadratic Bézier stroke whose width tapers from w0 (start/end) to w1 (middle)… or the reverse.</summary>
    private static void StrokeQuad(byte[] d, int W, int H, double ax, double ay, double bx, double by, double cx, double cy, double wMid, double wEnd, Rgba col)
    {
        const int Steps = 24;
        var pts = new (double x, double y, double w)[Steps + 1];
        for (int s = 0; s <= Steps; s++)
        {
            double t = (double)s / Steps, it = 1 - t;
            double x = it * it * ax + 2 * it * t * bx + t * t * cx, y = it * it * ay + 2 * it * t * by + t * t * cy;
            double taper = Math.Sin(Math.PI * t); // 0 at ends, 1 in the middle
            pts[s] = (x, y, wEnd + (wMid - wEnd) * taper);
        }
        double maxW = Math.Max(wMid, wEnd) + 2;
        int x0 = Math.Max(0, (int)(pts.Min(p => p.x) - maxW)), x1 = Math.Min(W - 1, (int)(pts.Max(p => p.x) + maxW));
        int y0 = Math.Max(0, (int)(pts.Min(p => p.y) - maxW)), y1 = Math.Min(H - 1, (int)(pts.Max(p => p.y) + maxW));
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                double best = double.MaxValue;
                for (int s = 0; s < Steps; s++)
                {
                    var (px, py, pw) = pts[s]; var (qx, qy, qw) = pts[s + 1];
                    double vx = qx - px, vy = qy - py, len2 = vx * vx + vy * vy;
                    double t = len2 < 1e-9 ? 0 : Math.Clamp(((x - px) * vx + (y - py) * vy) / len2, 0, 1);
                    double dx = x - (px + vx * t), dy = y - (py + vy * t);
                    double dist = Math.Sqrt(dx * dx + dy * dy) - (pw + (qw - pw) * t) / 2;
                    if (dist < best) best = dist;
                }
                double a = Math.Clamp(0.5 - best, 0, 1);
                if (a > 0) Over(d, (y * W + x) * 4, col, a);
            }
    }

    private static void Over(byte[] d, int k, Rgba c, double a)
    {
        d[k] = C(d[k] + (c.R - d[k]) * a); d[k + 1] = C(d[k + 1] + (c.G - d[k + 1]) * a); d[k + 2] = C(d[k + 2] + (c.B - d[k + 2]) * a);
    }
}
