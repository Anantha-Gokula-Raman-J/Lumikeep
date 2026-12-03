using System.Globalization;
using System.Text;
using Lumikeep.Core.Engine;

namespace Lumikeep.Core.Analysis;

public sealed record ColorShare(string Name, double Share, string Hex);

/// <summary>
/// What Lumikeep understands about a photo, computed entirely on the device.
/// Only this text-level summary (numbers and words) is ever shown to the AI; never pixels.
/// </summary>
public sealed record ImageAnalysis
{
    public int Width { get; init; }
    public int Height { get; init; }
    public string Orientation { get; init; } = "";
    public double Brightness { get; init; }        // mean luminance 0..1
    public double Contrast { get; init; }          // luminance std-dev 0..~0.5
    public double ShadowClip { get; init; }        // share of near-black pixels
    public double HighlightClip { get; init; }     // share of near-white pixels
    public string Exposure { get; init; } = "";
    public double Saturation { get; init; }        // mean HSV saturation 0..1
    public string ColorLevel { get; init; } = "";
    public double WarmCoolBias { get; init; }      // +warm / -cool, -1..1
    public string ColorCast { get; init; } = "";
    public double Sharpness { get; init; }         // Laplacian variance (normalized)
    public string Focus { get; init; } = "";
    public string Noise { get; init; } = "";
    public double SkinShare { get; init; }
    public double SkyShare { get; init; }
    public double GreeneryShare { get; init; }
    public double SubjectCoverage { get; init; }
    public string SubjectPosition { get; init; } = "";
    public string SceneGuess { get; init; } = "";
    public IReadOnlyList<ColorShare> DominantColors { get; init; } = [];
    public IReadOnlyList<string> Suggestions { get; init; } = [];
    /// <summary>Structure found on the device: layout, face, regions, background, light. Words only.</summary>
    public IReadOnlyList<string> Structure { get; init; } = [];

    /// <summary>Compact, human-readable text used in the AI context message.</summary>
    public string ToAiText()
    {
        static string P(double v) => (v * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
        static string N(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        sb.Append($"size {Width}x{Height} ({Orientation}); scene guess: {SceneGuess}. ");
        sb.Append($"Exposure: {Exposure} (mean brightness {N(Brightness)}, contrast {N(Contrast)}, crushed shadows {P(ShadowClip)}, blown highlights {P(HighlightClip)}). ");
        sb.Append($"Color: {ColorLevel} saturation ({N(Saturation)}), {ColorCast} (warm/cool bias {N(WarmCoolBias)}). ");
        sb.Append("Dominant colors: ").Append(string.Join(", ", DominantColors.Select(c => $"{c.Name} {P(c.Share)}"))).Append(". ");
        sb.Append($"Focus: {Focus}; noise: {Noise}. ");
        sb.Append($"Likely subject: {P(SubjectCoverage)} of the frame, {SubjectPosition}. ");
        if (ColorLevel.StartsWith("black-and-white")) sb.Append("Colour-based skin/sky/greenery detection skipped (no colour).");
        else         sb.Append($"Skin-like colours {P(SkinShare)} (colour only, not a person count), sky-like area {P(SkyShare)}, greenery {P(GreeneryShare)}.");
        if (Structure.Count > 0) sb.Append(" Structure: ").Append(string.Join("; ", Structure)).Append('.');
        if (Suggestions.Count > 0) sb.Append(" On-device suggestions: ").Append(string.Join("; ", Suggestions)).Append('.');
        return sb.ToString();
    }
}

/// <summary>Heuristic, deterministic, offline image understanding.</summary>
public static class ImageAnalyzer
{
    /// <param name="full">Pixels to analyse (may be a downscaled preview).</param>
    /// <param name="documentWidth">Real document width to report (defaults to the raster width).</param>
    /// <param name="documentHeight">Real document height to report.</param>
    public static ImageAnalysis Analyze(Raster full, int? documentWidth = null, int? documentHeight = null)
    {
        var a = AnalyzePixels(full);
        if (documentWidth is { } dw && documentHeight is { } dh) a = a with { Width = dw, Height = dh };
        return a;
    }

    private static ImageAnalysis AnalyzePixels(Raster full)
    {
        var r = Ops.FitWithin(full, 384);
        int w = r.Width, h = r.Height;
        var p = r.Pixels;
        int n = 0;
        double sumL = 0, sumL2 = 0, sumS = 0, sumBias = 0;
        int shadow = 0, highlight = 0, skin = 0, green = 0, skyTop = 0, topCount = 0;
        var lum = new double[w * h];
        var colorBuckets = new Dictionary<string, (int count, double r, double g, double b)>();

        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int pi = y * w + x, i = pi * 4;
                if (p[i + 3] < 32) { lum[pi] = double.NaN; continue; }
                double R = p[i], G = p[i + 1], B = p[i + 2];
                double l = (0.299 * R + 0.587 * G + 0.114 * B) / 255;
                lum[pi] = l;
                sumL += l; sumL2 += l * l; n++;
                if (l < 0.03) shadow++;
                if (l > 0.97) highlight++;
                var (hue, sat, val) = Hsv(R, G, B);
                sumS += sat;
                sumBias += (R - B) / 255.0;
                if (IsSkin(R, G, B)) skin++;
                if (hue is >= 70 and <= 170 && sat > 0.25 && val > 0.15) green++;
                if (y < h / 3)
                {
                    topCount++;
                    if ((hue is >= 185 and <= 250 && sat > 0.15 && val > 0.45) || (sat < 0.12 && val > 0.85)) skyTop++;
                }
                var name = ColorName(hue, sat, val);
                colorBuckets.TryGetValue(name, out var bucket);
                colorBuckets[name] = (bucket.count + 1, bucket.r + R, bucket.g + G, bucket.b + B);
            }

        if (n == 0)
        {
            return new ImageAnalysis
            {
                Width = full.Width, Height = full.Height, Orientation = OrientationOf(full),
                Exposure = "empty (fully transparent)", SceneGuess = "empty canvas", ColorLevel = "none", ColorCast = "none",
                Focus = "n/a", Noise = "n/a", SubjectPosition = "none",
            };
        }

        double mean = sumL / n;
        double std = Math.Sqrt(Math.Max(0, sumL2 / n - mean * mean));
        double shadowClip = (double)shadow / n, highlightClip = (double)highlight / n;
        double satMean = sumS / n;
        double bias = Math.Clamp(sumBias / n * 2.5, -1, 1);
        double sharp = LaplacianVariance(lum, w, h);
        double noise = NoiseEstimate(lum, w, h);

        string exposure = mean < 0.22 ? "very dark / underexposed"
            : mean < 0.36 ? "somewhat dark"
            : mean > 0.78 ? "very bright / overexposed"
            : mean > 0.64 ? "bright" : "balanced";
        if (highlightClip > 0.08) exposure += ", highlights clipping";
        if (shadowClip > 0.12) exposure += ", shadows crushed";

        bool mono = satMean < 0.1; // same threshold the styles use
        string colorLevel = mono ? "black-and-white (monochrome)" : satMean < 0.2 ? "muted" : satMean < 0.42 ? "natural" : "vivid";
        string cast = bias > 0.18 ? "warm cast" : bias < -0.18 ? "cool/blue cast" : "neutral white balance";
        string focus = sharp < 0.0009 ? "soft / possibly blurry" : sharp < 0.003 ? "moderately sharp" : "sharp";
        string noiseLevel = noise < 0.012 ? "low" : noise < 0.03 ? "moderate" : "high";


        var mask = Ops.SegmentSubject(r);
        double coverage = mask.Coverage;
        string position = SubjectPosition(mask);

        double skinShare = (double)skin / n, greenShare = (double)green / n, skyShare = topCount == 0 || mono ? 0 : (double)skyTop / topCount;
        var structure = DescribeStructure(r, out bool person, out double personShare, out bool faceModelRan);
        if (person) coverage = personShare; // the portrait mask includes a body that touches the frame

        string scene;
        if (!person && satMean < 0.08 && std > 0.3 && mean > 0.55 && coverage < 0.1) scene = "document or text on paper";
        else if (mean < 0.22 && highlightClip < 0.05) scene = "night or low-light";
        // Skin-coloured pixels alone (wood, coffee, fur, autumn leaves, roofs) are not people; that guess is only
        // used when no face model ran. With a model, people need a face it found or a head-and-shoulders shape it confirmed.
        else if (person || (!faceModelRan && skinShare > 0.08 && coverage is > 0.12 and < 0.75)) scene = mono ? "portrait / people (black-and-white)" : "portrait / people";
        else if (skyShare > 0.35 || (greenShare > 0.3 && coverage < 0.25)) scene = "outdoor landscape"; // a big subject on grass is the subject
        else if (coverage is > 0.08 and < 0.5) scene = "distinct main subject (object, animal or product)";
        else scene = "general photo";

        var dominant = colorBuckets
            .OrderByDescending(kv => kv.Value.count)
            .Take(5)
            .Where(kv => (double)kv.Value.count / n >= 0.03)
            .Select(kv => new ColorShare(kv.Key, (double)kv.Value.count / n,
                new Rgba((byte)(kv.Value.r / kv.Value.count), (byte)(kv.Value.g / kv.Value.count), (byte)(kv.Value.b / kv.Value.count)).ToHex()))
            .ToList();

        var suggestions = new List<string>();
        if (mean < 0.36) suggestions.Add("brighten or raise exposure");
        if (mean > 0.72 || highlightClip > 0.08) suggestions.Add("recover highlights / lower exposure");
        if (std < 0.14) suggestions.Add("add contrast");
        if (!mono && satMean < 0.2) suggestions.Add("boost vibrance");
        if (bias > 0.25) suggestions.Add("cool the white balance slightly");
        if (bias < -0.25) suggestions.Add("warm the white balance slightly");
        if (sharp < 0.0009) suggestions.Add("sharpen");
        if (noise >= 0.03) suggestions.Add("reduce noise");
        if (scene.StartsWith("portrait")) suggestions.Add("blur the background to separate the subject");

        return new ImageAnalysis
        {
            Width = full.Width, Height = full.Height, Orientation = OrientationOf(full),
            Brightness = mean, Contrast = std, ShadowClip = shadowClip, HighlightClip = highlightClip, Exposure = exposure,
            Saturation = satMean, ColorLevel = colorLevel, WarmCoolBias = bias, ColorCast = cast,
            Sharpness = sharp, Focus = focus, Noise = noiseLevel,
            SkinShare = skinShare, SkyShare = skyShare, GreeneryShare = greenShare,
            SubjectCoverage = coverage, SubjectPosition = position, SceneGuess = scene,
            DominantColors = dominant, Suggestions = suggestions, Structure = structure,
        };
    }

    /// <summary>Layout, face, regions, background and light in words, from <c>Ops.ParsePortrait</c>. No pixels leave this method.</summary>
    private static List<string> DescribeStructure(Raster r, out bool person, out double subjectShare, out bool faceModelRan)
    {
        static string P(double v) => (v * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
        var parse = Ops.ParsePortrait(r);
        int W = parse.Width, H = parse.Height, n = W * H;
        var px = r.Pixels; var L = parse.Luma; var reg = parse.Regions;
        var outList = new List<string>();
        faceModelRan = parse.FaceModelRan;
        bool sizedFace = parse.Faces.Any(f => f.Width >= 0.04);
        var layout = ConfirmedLayout(parse, r, sizedFace);
        person = layout is not null || sizedFace;

        static string Tone(double l) => l < 0.25 ? "dark" : l < 0.6 ? "mid-tone" : "light";
        string Describe(CelRegion c, out double share)
        {
            double sr = 0, sg = 0, sb = 0, sl = 0; int cnt = 0;
            for (int i = 0; i < n; i++) if (reg[i] == c) { sr += px[i * 4]; sg += px[i * 4 + 1]; sb += px[i * 4 + 2]; sl += L[i]; cnt++; }
            share = (double)cnt / n;
            if (cnt == 0) return "";
            var (h, s, v) = Hsv(sr / cnt, sg / cnt, sb / cnt);
            if (parse.Monochrome) return Tone(sl / cnt);
            string name = ColorName(h, s, v); // already says "dark …"/"pale …" or is a grey name when that applies
            return name.StartsWith("dark ") || name.StartsWith("pale ") || name is "black" or "white" || name.EndsWith("gray") ? name : $"{Tone(sl / cnt)} {name}";
        }

        string bgWords = Describe(CelRegion.Background, out var bgShare);
        subjectShare = 1 - bgShare;
        outList.Add(parse.PlainBackground
            ? $"plain {bgWords} backdrop behind the subject ({P(bgShare)} of frame, easy to replace)"
            : $"detailed background ({P(bgShare)} of frame)");

        if (layout is { } lay)
        {
            double hc = (lay.HeadLeft + lay.HeadRight) / 2;
            string where = hc < 0.4 ? "left" : hc > 0.6 ? "right" : "centre";
            outList.Add($"head-and-shoulders portrait of one person, head at top {where} (head width {P(lay.HeadWidth)} of frame, top of head at {P(lay.HeadTop)} height), shoulders at {P(lay.ShoulderY)} height");
            string hair = Describe(CelRegion.Hair, out var hairShare);
            string clothes = Describe(CelRegion.Clothes, out var clothesShare);
            Describe(CelRegion.Skin, out var skinShare);
            int below = 0;
            for (int y = (int)(lay.ShoulderY * H); y < H; y++) for (int x = 0; x < W; x++) if (reg[y * W + x] == CelRegion.Skin) below++;
            var parts = new List<string>();
            if (hairShare > 0.005) parts.Add($"{hair} hair {P(hairShare)}");
            if (clothesShare > 0.01) parts.Add($"{clothes} clothing {P(clothesShare)}");
            parts.Add($"skin areas {P(skinShare)}");
            if ((double)below / n > 0.03) parts.Add($"bare skin below the shoulders {P((double)below / n)} (arms or hands)");
            outList.Add("regions: " + string.Join(", ", parts));
        }
        else outList.Add("no head-and-shoulders shape found");

        if (parse.FaceModel is not null || parse.Faces.Count > 0) outList.Add(DescribeFaces(parse));
        else if (parse.FaceModelRan) outList.Add("no faces found by the on-device face model");

        // An estimated face only exists because of a silhouette; drop it when that silhouette was not confirmed.
        if (parse.Face is { } f && (parse.FaceModel is not null || layout is not null))
        {
            double eyeY = (f.LeftEyeY + f.RightEyeY) / 2, spacing = f.RightEyeX - f.LeftEyeX;
            // Light direction: compare the two halves of the face either side of the nose.
            double left = 0, right = 0; int ln = 0, rn = 0;
            double fx0 = f.LeftEyeX - spacing * 0.6, fx1 = f.RightEyeX + spacing * 0.6;
            double fy0 = eyeY - spacing * 0.3, fy1 = (f.MouthLeftY + f.MouthRightY) / 2;
            bool useRegions = layout is not null;
            for (int y = (int)(fy0 * H); y < (int)(fy1 * H); y++)
                for (int x = (int)(fx0 * W); x < (int)(fx1 * W); x++)
                {
                    if (x < 0 || y < 0 || x >= W || y >= H || (useRegions && reg[y * W + x] != CelRegion.Skin)) continue;
                    if (x < f.NoseX * W) { left += L[y * W + x]; ln++; } else { right += L[y * W + x]; rn++; }
                }
            double dl = ln == 0 || rn == 0 ? 0 : left / ln - right / rn;
            string light = dl > 0.06 ? "light from the viewer's left" : dl < -0.06 ? "light from the viewer's right" : "light roughly frontal";
            outList.Add(parse.FaceModel is null
                ? $"one face found (estimated), frontal, eyes level at {P(eyeY)} height, eye spacing {P(spacing)} of width; {light}"
                : $"main face: eyes at {P(eyeY)} height, eye spacing {P(spacing)} of width, mouth at {P((f.MouthLeftY + f.MouthRightY) / 2)} height; {light}");
        }
        return outList;
    }

    /// <summary>
    /// The silhouette's head-and-shoulders layout, only when it plausibly is a person. A silhouette alone matches animals,
    /// houses and trees, so: the head must be narrower than 60 % of the frame, and either the face model found a face
    /// (when it ran), or — without a model — the head area of a colour photo must be mostly skin-coloured.
    /// </summary>
    private static PortraitLayout? ConfirmedLayout(PortraitParse parse, Raster r, bool sizedFace)
    {
        if (parse.Layout is not { } lay || lay.HeadWidth > 0.6) return null;
        if (parse.FaceModelRan) return sizedFace ? lay : null;
        if (parse.Monochrome) return lay; // no colour to check; keep the shape
        int W = r.Width, H = r.Height, skin = 0, cnt = 0;
        int x0 = (int)(lay.HeadLeft * W), x1 = (int)(lay.HeadRight * W);
        int y0 = (int)(lay.HeadTop * H), y1 = (int)(lay.ShoulderY * H);
        var px = r.Pixels;
        for (int y = Math.Max(0, y0); y < Math.Min(H, y1); y++)
            for (int x = Math.Max(0, x0); x < Math.Min(W, x1); x++)
            {
                int i = (y * W + x) * 4;
                if (px[i + 3] < 128) continue;
                cnt++;
                if (IsSkin(px[i], px[i + 1], px[i + 2])) skin++;
            }
        return cnt > 0 && (double)skin / cnt >= 0.15 ? lay : null;
    }

    /// <summary>Faces from the on-device face model in words: count, where, how big, tilt and turn. Positions only — no pixels.</summary>
    private static string DescribeFaces(PortraitParse parse)
    {
        static string P(double v) => (v * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
        // Tiny, low-confidence hits are usually texture (flowers, foliage); keep small faces only when the model is sure.
        var faces = parse.Faces.Where(f => f.Width >= 0.015 && (f.Width >= 0.04 || f.Score >= 0.8)).ToList();
        string model = parse.FaceModel ?? FaceDetection.Detector?.Name ?? "face model";
        if (faces.Count == 0) return $"no faces found by the on-device face model ({model})";
        int W = parse.Width, H = parse.Height;
        string One(DetectedFace d)
        {
            double cx = d.X + d.Width / 2, cy = d.Y + d.Height / 2;
            string hz = cx < 0.36 ? "left" : cx > 0.64 ? "right" : "centre";
            string vt = cy < 0.36 ? "top" : cy > 0.64 ? "bottom" : "middle";
            string size = d.Width >= 0.25 ? "large" : d.Width >= 0.1 ? "medium" : "small";
            var l = d.Landmarks;
            double dx = (l.RightEyeX - l.LeftEyeX) * W, dy = (l.RightEyeY - l.LeftEyeY) * H;
            double tilt = Math.Atan2(dy, dx) * 180 / Math.PI;
            double turn = dx <= 0 ? 0 : ((l.NoseX - (l.LeftEyeX + l.RightEyeX) / 2) * W) / dx;
            var pose = new List<string>();
            pose.Add(turn > 0.18 ? "turned toward the viewer's right" : turn < -0.18 ? "turned toward the viewer's left" : "facing the camera");
            if (Math.Abs(tilt) >= 8) pose.Add($"head tilted {Math.Abs(tilt):0}° {(tilt > 0 ? "clockwise" : "anticlockwise")}");
            return $"{size} face at {vt} {hz} (face {P(d.Width)} of width, {P(d.Height)} of height), {string.Join(", ", pose)}";
        }
        var shown = faces.Take(4).Select(One).ToList();
        string more = faces.Count > 4 ? $"; plus {faces.Count - 4} smaller faces" : "";
        string count = faces.Count == 1 ? "one face" : $"{faces.Count} faces";
        return $"{count} found by the on-device face model ({model}): {string.Join("; ", shown)}{more}";
    }

    private static string OrientationOf(Raster r) =>
        Math.Abs(r.Width - r.Height) <= Math.Max(r.Width, r.Height) * 0.05 ? "square" : r.Width > r.Height ? "landscape" : "portrait";

    private static string SubjectPosition(Mask m)
    {
        double sx = 0, sy = 0, total = 0;
        for (int y = 0; y < m.Height; y++)
            for (int x = 0; x < m.Width; x++)
            {
                double v = m.Data[y * m.Width + x];
                sx += x * v; sy += y * v; total += v;
            }
        if (total <= 0) return "not detected";
        double cx = sx / total / m.Width, cy = sy / total / m.Height;
        string hz = cx < 0.4 ? "left" : cx > 0.6 ? "right" : "center";
        string vt = cy < 0.4 ? "upper" : cy > 0.6 ? "lower" : "middle";
        return vt == "middle" && hz == "center" ? "centered" : $"{vt} {hz}";
    }

    private static double LaplacianVariance(double[] lum, int w, int h)
    {
        double sum = 0, sum2 = 0; int n = 0;
        for (int y = 1; y < h - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                double c = lum[y * w + x];
                double v = lum[y * w + x - 1] + lum[y * w + x + 1] + lum[(y - 1) * w + x] + lum[(y + 1) * w + x] - 4 * c;
                if (double.IsNaN(v)) continue;
                sum += v; sum2 += v * v; n++;
            }
        if (n == 0) return 0;
        double m = sum / n;
        return sum2 / n - m * m;
    }

    /// <summary>Median absolute deviation of fine detail in flat regions — a cheap sensor-noise proxy.</summary>
    private static double NoiseEstimate(double[] lum, int w, int h)
    {
        var diffs = new List<double>();
        for (int y = 1; y < h - 1; y += 2)
            for (int x = 1; x < w - 1; x += 2)
            {
                double c = lum[y * w + x];
                double avg = (lum[y * w + x - 1] + lum[y * w + x + 1] + lum[(y - 1) * w + x] + lum[(y + 1) * w + x]) / 4;
                double grad = Math.Abs(lum[y * w + x + 1] - lum[y * w + x - 1]) + Math.Abs(lum[(y + 1) * w + x] - lum[(y - 1) * w + x]);
                if (double.IsNaN(avg) || double.IsNaN(c) || grad > 0.08) continue; // skip edges
                diffs.Add(Math.Abs(c - avg));
            }
        if (diffs.Count == 0) return 0;
        diffs.Sort();
        return diffs[diffs.Count / 2] * 1.4826;
    }

    internal static (double hue, double sat, double val) Hsv(double r, double g, double b)
    {
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double hue = 0;
        if (d > 0)
        {
            if (max == r) hue = 60 * (((g - b) / d) % 6);
            else if (max == g) hue = 60 * ((b - r) / d + 2);
            else hue = 60 * ((r - g) / d + 4);
        }
        if (hue < 0) hue += 360;
        return (hue, max <= 0 ? 0 : d / max, max / 255);
    }

    private static bool IsSkin(double r, double g, double b)
    {
        // Classic YCbCr skin range (works across a wide range of skin tones in normal light).
        double cb = 128 - 0.168736 * r - 0.331264 * g + 0.5 * b;
        double cr = 128 + 0.5 * r - 0.418688 * g - 0.081312 * b;
        double y = 0.299 * r + 0.587 * g + 0.114 * b;
        return y > 40 && cb is >= 77 and <= 127 && cr is >= 133 and <= 173;
    }

    private static string ColorName(double hue, double sat, double val)
    {
        if (val < 0.16) return "black";
        if (sat < 0.12) return val > 0.85 ? "white" : val > 0.55 ? "light gray" : "dark gray";
        string baseName = hue switch
        {
            < 15 or >= 345 => "red",
            < 40 => sat < 0.5 && val < 0.7 ? "brown" : "orange",
            < 65 => "yellow",
            < 160 => "green",
            < 190 => "teal",
            < 250 => "blue",
            < 290 => "purple",
            _ => "pink",
        };
        if (val < 0.4) return "dark " + baseName;
        if (sat < 0.3 && val > 0.75) return "pale " + baseName;
        return baseName;
    }
}
