namespace Lumikeep.Core.Engine;

public static partial class Ops
{
    /// <summary>
    /// Heuristic five-point face finder for a frontal head-and-shoulders portrait (no model):
    /// eyes are the two darkest valleys in the upper face band, one in each half of the head, level and
    /// symmetric; the mouth is the darkest horizontal valley below them; the nose sits between.
    /// Returns null unless the geometry is plausible — callers then fall back to photo lines.
    /// A face-detection model (e.g. YuNet) can supply the same points more reliably.
    /// </summary>
    public static FaceLandmarks? EstimateFaceLandmarks(Raster src, PortraitLayout layout, Mask? subject = null)
    {
        var r = FitWithin(src, 512);
        int W = r.Width, H = r.Height;
        var p = r.Pixels;
        var L = new double[W * H];
        for (int i = 0; i < L.Length; i++) L[i] = (0.299 * p[i * 4] + 0.587 * p[i * 4 + 1] + 0.114 * p[i * 4 + 2]) / 255;
        double headW = layout.HeadWidth * W;
        if (headW < 24) return null;
        // Valley map: how much darker a pixel is than its surroundings, smoothed to feature size.
        var local = BlurField(L, W, H, headW * 0.12);
        var D = new double[L.Length];
        for (int i = 0; i < L.Length; i++) D[i] = Math.Max(0, local[i] - L[i]);
        D = BlurField(D, W, H, headW * 0.05);
        var sm = subject?.Resized(W, H).Data;

        int top = (int)(layout.HeadTop * H), shoulder = (int)(layout.ShoulderY * H), headH = shoulder - top;
        double cx = (layout.HeadLeft + layout.HeadRight) / 2 * W;
        int bandTop = top + (int)(headH * 0.25), bandBot = top + (int)(headH * 0.55);

        (int x, int y, double v) Best(double xFrom, double xTo, int yFrom, int yTo, double expectX)
        {
            (int x, int y, double v) b = (-1, -1, 0);
            for (int y = Math.Max(0, yFrom); y < Math.Min(H, yTo); y++)
                for (int x = Math.Max(0, (int)xFrom); x < Math.Min(W, (int)xTo); x++)
                {
                    int i = y * W + x;
                    if (sm is not null && sm[i] < 128) continue;
                    // Prior: eyes sit about a fifth of the head width either side of its centre (brow frowns and the nose bridge also form valleys).
                    double prior = Math.Exp(-Math.Pow((x - expectX) / (headW * 0.12), 2));
                    if (D[i] * prior > b.v) b = (x, y, D[i] * prior);
                }
            return b;
        }

        // Search each half, skipping the centre (nose bridge) and the outer edges (hair, ears).
        var le = Best(cx - headW * 0.36, cx - headW * 0.07, bandTop, bandBot, cx - headW * 0.19);
        var re = Best(cx + headW * 0.07, cx + headW * 0.36, bandTop, bandBot, cx + headW * 0.19);
        if (le.x < 0 || re.x < 0) return null;
        double d = re.x - le.x;
        if (d < headW * 0.25 || d > headW * 0.65) return null;                // implausible spacing
        if (Math.Abs(re.y - le.y) > d * 0.25) return null;                    // not level: tilted or wrong
        if (Math.Abs((le.x + re.x) / 2.0 - cx) > headW * 0.15) return null;   // not symmetric about the head
        if (Math.Min(le.v, re.v) < 0.015) return null;                         // no real dark features
        double ey = (le.y + re.y) / 2.0, mx = (le.x + re.x) / 2.0;

        // Mouth: row with the strongest valley under the eyes.
        int mouthY = -1; double mouthV = 0;
        // Search below the nose shadow; faces put the mouth about 1.15 eye-distances under the eyes.
        for (int y = (int)(ey + d * 0.95); y < Math.Min(H, (int)(ey + d * 1.45)); y++)
        {
            double s = 0; int n = 0;
            for (int x = (int)(mx - d * 0.3); x <= (int)(mx + d * 0.3); x++) { if (x < 0 || x >= W) continue; s += D[y * W + x]; n++; }
            double score = n == 0 ? 0 : s / n * Math.Exp(-Math.Pow((y - ey - d * 1.15) / (d * 0.2), 2));
            if (score > mouthV) { mouthV = score; mouthY = y; }
        }
        if (mouthY < 0) mouthY = (int)(ey + d * 1.0);
        double noseY = ey + (mouthY - ey) * 0.56;
        double halfMouth = d * 0.5;
        return new FaceLandmarks(le.x / (double)W, le.y / (double)H, re.x / (double)W, re.y / (double)H,
            mx / W, noseY / H, (mx - halfMouth) / W, mouthY / (double)H, (mx + halfMouth) / W, mouthY / (double)H);
    }
}
