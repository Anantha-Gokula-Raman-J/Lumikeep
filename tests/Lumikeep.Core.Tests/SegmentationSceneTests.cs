using Lumikeep.Core.Engine;
using Xunit.Abstractions;

namespace Lumikeep.Core.Tests;

public class SegmentationSceneTests(ITestOutputHelper output)
{
    /// <summary>Sky/grass scene with a figure left of centre and a bright sun on the right (mirrors the app's sample photo).</summary>
    internal static Raster Scene(int w = 600, int h = 450)
    {
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double t = (double)y / h, r, g, b;
                if (y < h * 0.62) { r = 70 + 150 * t; g = 90 + 90 * t; b = 150 + 40 * t; }
                else { double gy = (y - h * 0.62) / (h * 0.38); r = 40 + 30 * gy; g = 90 - 20 * gy; b = 45 - 10 * gy; }
                double dx = x - w * 0.72, dy = y - h * 0.36, d = Math.Sqrt(dx * dx + dy * dy);
                if (d < h * 0.09) { r = 250; g = 200; b = 120; }
                else if (d < h * 0.2) { double k = 1 - (d - h * 0.09) / (h * 0.11); r += 60 * k; g += 35 * k; }
                double fx = (x - w * 0.38) / (w * 0.06), fy = (y - h * 0.55) / (h * 0.2);
                bool head = (x - w * 0.38) * (x - w * 0.38) + (y - h * 0.33) * (y - h * 0.33) < (h * 0.05) * (h * 0.05);
                if (head || (fx * fx + fy * fy < 1 && y > h * 0.37)) { r = 180; g = 70; b = 60; }
                int i = (y * w + x) * 4;
                px[i] = (byte)Math.Clamp(r, 0, 255); px[i + 1] = (byte)Math.Clamp(g, 0, 255); px[i + 2] = (byte)Math.Clamp(b, 0, 255); px[i + 3] = 255;
            }
        return new Raster(w, h, px);
    }

    [Fact]
    public void Segmentation_prefers_the_figure_over_background_gradients()
    {
        var img = Scene();
        var m = Ops.SegmentSubject(img);
        int w = img.Width, h = img.Height;
        byte At(double fx, double fy) => m.Data[(int)(fy * h) * w + (int)(fx * w)];
        output.WriteLine($"coverage {m.Coverage:P1} figure {At(0.38, 0.55)} head {At(0.38, 0.33)} sun {At(0.72, 0.36)} sky {At(0.1, 0.1)} grass {At(0.1, 0.9)}");
        Assert.True(At(0.38, 0.55) > 200, "figure body selected");
        Assert.True(At(0.1, 0.1) < 40, "sky not selected");
        Assert.True(At(0.1, 0.9) < 40, "grass not selected");
    }
}
