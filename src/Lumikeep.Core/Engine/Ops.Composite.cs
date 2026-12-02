namespace Lumikeep.Core.Engine;

public readonly record struct CompositeInput(Raster Raster, double Opacity = 1, Mask? Mask = null, bool Visible = true);

public static partial class Ops
{
    /// <summary>Source-over composite, bottom to top, onto a transparent canvas.</summary>
    public static Raster Composite(int width, int height, IEnumerable<CompositeInput> inputs, Rgba? background = null)
    {
        var acc = new float[width * height * 4]; // premultiplied 0..1
        if (background is { } bg)
        {
            float a = bg.A / 255f;
            for (int i = 0; i < acc.Length; i += 4)
            {
                acc[i] = bg.R / 255f * a; acc[i + 1] = bg.G / 255f * a; acc[i + 2] = bg.B / 255f * a; acc[i + 3] = a;
            }
        }
        foreach (var input in inputs)
        {
            if (!input.Visible || input.Opacity <= 0) continue;
            var r = input.Raster.Width == width && input.Raster.Height == height ? input.Raster : Resize(input.Raster, width, height);
            var m = input.Mask?.Resized(width, height);
            var p = r.Pixels;
            float op = (float)Math.Clamp(input.Opacity, 0, 1);
            Parallel.For(0, height, y =>
            {
                for (int x = 0; x < width; x++)
                {
                    int pi = y * width + x, i = pi * 4;
                    float sa = p[i + 3] / 255f * op;
                    if (m is not null) sa *= m.Data[pi] / 255f;
                    if (sa <= 0) continue;
                    float inv = 1 - sa;
                    acc[i] = p[i] / 255f * sa + acc[i] * inv;
                    acc[i + 1] = p[i + 1] / 255f * sa + acc[i + 1] * inv;
                    acc[i + 2] = p[i + 2] / 255f * sa + acc[i + 2] * inv;
                    acc[i + 3] = sa + acc[i + 3] * inv;
                }
            });
        }
        var d = new byte[acc.Length];
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                float a = acc[i + 3];
                if (a <= 0) continue;
                d[i] = C(acc[i] / a * 255); d[i + 1] = C(acc[i + 1] / a * 255); d[i + 2] = C(acc[i + 2] / a * 255); d[i + 3] = C(a * 255);
            }
        });
        return new Raster(width, height, d);
    }

    /// <summary>Takes <paramref name="edited"/> where the mask is selected and <paramref name="original"/> elsewhere.</summary>
    public static Raster BlendMasked(Raster original, Raster edited, Mask mask)
    {
        var m = mask.Resized(original.Width, original.Height);
        if (edited.Width != original.Width || edited.Height != original.Height) edited = Resize(edited, original.Width, original.Height);
        var a = original.Pixels; var b = edited.Pixels;
        var d = new byte[a.Length];
        Parallel.For(0, original.Height, y =>
        {
            for (int x = 0; x < original.Width; x++)
            {
                int pi = y * original.Width + x, i = pi * 4;
                double t = m.Data[pi] / 255.0;
                for (int c = 0; c < 4; c++) d[i + c] = C(a[i + c] + (b[i + c] - a[i + c]) * t);
            }
        });
        return new Raster(original.Width, original.Height, d);
    }

    /// <summary>Multiplies alpha by the mask (used for cut-outs).</summary>
    public static Raster ApplyAlphaMask(Raster src, Mask mask)
    {
        var m = mask.Resized(src.Width, src.Height);
        var d = (byte[])src.Pixels.Clone();
        for (int i = 0; i < m.Data.Length; i++) d[i * 4 + 3] = (byte)(d[i * 4 + 3] * m.Data[i] / 255);
        return new Raster(src.Width, src.Height, d);
    }

    public static Raster LinearGradient(int width, int height, Rgba top, Rgba bottom)
    {
        var d = new byte[width * height * 4];
        Parallel.For(0, height, y =>
        {
            double t = height == 1 ? 0 : (double)y / (height - 1);
            byte r = C(top.R + (bottom.R - top.R) * t), g = C(top.G + (bottom.G - top.G) * t), b = C(top.B + (bottom.B - top.B) * t), a = C(top.A + (bottom.A - top.A) * t);
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                d[i] = r; d[i + 1] = g; d[i + 2] = b; d[i + 3] = a;
            }
        });
        return new Raster(width, height, d);
    }

    /// <summary>Flattens transparency onto a solid colour (used for JPEG export).</summary>
    public static Raster Flatten(Raster src, Rgba bg) =>
        Composite(src.Width, src.Height, [new CompositeInput(src)], bg);

    public static Mask FeatherMask(Mask m, double radius)
    {
        if (radius < 0.5) return m;
        return RasterAlphaToMask(Blur(MaskToRaster(m), radius));
    }
}
