namespace Lumikeep.Core.Engine;

public static partial class Ops
{
    /// <summary>Crop using a normalized rectangle (0..1). The rectangle is clamped into bounds.</summary>
    public static Raster CropNormalized(Raster src, double x, double y, double w, double h)
    {
        int px = (int)Math.Round(Math.Clamp(x, 0, 1) * src.Width);
        int py = (int)Math.Round(Math.Clamp(y, 0, 1) * src.Height);
        int pw = (int)Math.Round(Math.Clamp(w, 0, 1) * src.Width);
        int ph = (int)Math.Round(Math.Clamp(h, 0, 1) * src.Height);
        return Crop(src, px, py, pw, ph);
    }

    public static Raster Crop(Raster src, int x, int y, int w, int h)
    {
        x = Math.Clamp(x, 0, src.Width - 1);
        y = Math.Clamp(y, 0, src.Height - 1);
        w = Math.Clamp(w, 1, src.Width - x);
        h = Math.Clamp(h, 1, src.Height - y);
        var d = new byte[w * h * 4];
        for (int row = 0; row < h; row++)
            Buffer.BlockCopy(src.Pixels, ((y + row) * src.Width + x) * 4, d, row * w * 4, w * 4);
        return new Raster(w, h, d);
    }

    public static Mask Crop(Mask m, int x, int y, int w, int h)
    {
        x = Math.Clamp(x, 0, m.Width - 1);
        y = Math.Clamp(y, 0, m.Height - 1);
        w = Math.Clamp(w, 1, m.Width - x);
        h = Math.Clamp(h, 1, m.Height - y);
        var d = new byte[w * h];
        for (int row = 0; row < h; row++)
            Buffer.BlockCopy(m.Data, (y + row) * m.Width + x, d, row * w, w);
        return new Mask(w, h, d);
    }

    /// <summary>Resize with area averaging when shrinking and bilinear filtering when enlarging.</summary>
    public static Raster Resize(Raster src, int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width == src.Width && height == src.Height) return src;
        if (width < src.Width / 2 && height < src.Height / 2)
        {
            // Box pre-shrink by an integer factor keeps detail without aliasing.
            int f = Math.Max(1, Math.Min(src.Width / width, src.Height / height));
            if (f > 1) src = BoxShrink(src, f);
        }
        var s = src.Pixels;
        var d = new byte[width * height * 4];
        double sx = (double)src.Width / width, sy = (double)src.Height / height;
        int sw = src.Width, sh = src.Height;
        Parallel.For(0, height, y =>
        {
            double fy = Math.Clamp((y + 0.5) * sy - 0.5, 0, sh - 1);
            int y0 = (int)fy, y1 = Math.Min(y0 + 1, sh - 1);
            double ty = fy - y0;
            for (int x = 0; x < width; x++)
            {
                double fx = Math.Clamp((x + 0.5) * sx - 0.5, 0, sw - 1);
                int x0 = (int)fx, x1 = Math.Min(x0 + 1, sw - 1);
                double tx = fx - x0;
                int i00 = (y0 * sw + x0) * 4, i01 = (y0 * sw + x1) * 4, i10 = (y1 * sw + x0) * 4, i11 = (y1 * sw + x1) * 4;
                int o = (y * width + x) * 4;
                for (int c = 0; c < 4; c++)
                {
                    double a = s[i00 + c] * (1 - tx) + s[i01 + c] * tx;
                    double b = s[i10 + c] * (1 - tx) + s[i11 + c] * tx;
                    d[o + c] = C(a * (1 - ty) + b * ty);
                }
            }
        });
        return new Raster(width, height, d);
    }

    private static Raster BoxShrink(Raster src, int f)
    {
        int w = src.Width / f, h = src.Height / f;
        var s = src.Pixels;
        var d = new byte[w * h * 4];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                int sr = 0, sg = 0, sb = 0, sa = 0;
                for (int dy = 0; dy < f; dy++)
                    for (int dx = 0; dx < f; dx++)
                    {
                        int i = ((y * f + dy) * src.Width + x * f + dx) * 4;
                        sr += s[i]; sg += s[i + 1]; sb += s[i + 2]; sa += s[i + 3];
                    }
                int n = f * f, o = (y * w + x) * 4;
                d[o] = (byte)(sr / n); d[o + 1] = (byte)(sg / n); d[o + 2] = (byte)(sb / n); d[o + 3] = (byte)(sa / n);
            }
        });
        return new Raster(w, h, d);
    }

    /// <summary>Scales down so the longest side is at most maxSide (never enlarges).</summary>
    public static Raster FitWithin(Raster src, int maxSide)
    {
        int longest = Math.Max(src.Width, src.Height);
        if (longest <= maxSide) return src;
        double k = (double)maxSide / longest;
        return Resize(src, Math.Max(1, (int)Math.Round(src.Width * k)), Math.Max(1, (int)Math.Round(src.Height * k)));
    }

    /// <summary>Rotates clockwise. Multiples of 90° are exact; other angles use bilinear sampling on the same canvas.</summary>
    public static Raster Rotate(Raster src, double degrees)
    {
        double norm = ((degrees % 360) + 360) % 360;
        if (Math.Abs(norm) < 1e-9) return src;
        if (Math.Abs(norm - 90) < 1e-9) return Rotate90(src, 1);
        if (Math.Abs(norm - 180) < 1e-9) return Rotate90(src, 2);
        if (Math.Abs(norm - 270) < 1e-9) return Rotate90(src, 3);
        return RotateFree(src, norm);
    }

    private static Raster Rotate90(Raster src, int turns)
    {
        int w = src.Width, h = src.Height;
        int nw = turns % 2 == 1 ? h : w, nh = turns % 2 == 1 ? w : h;
        var s = src.Pixels;
        var d = new byte[s.Length];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                (int nx, int ny) = turns switch
                {
                    1 => (h - 1 - y, x),
                    2 => (w - 1 - x, h - 1 - y),
                    _ => (y, w - 1 - x),
                };
                Buffer.BlockCopy(s, (y * w + x) * 4, d, (ny * nw + nx) * 4, 4);
            }
        });
        return new Raster(nw, nh, d);
    }

    public static Mask Rotate(Mask m, double degrees)
    {
        var asRaster = MaskToRaster(m);
        var rotated = Rotate(asRaster, degrees);
        return RasterAlphaToMask(rotated);
    }

    private static Raster RotateFree(Raster src, double degrees)
    {
        double rad = degrees * Math.PI / 180, cos = Math.Cos(rad), sin = Math.Sin(rad);
        int w = src.Width, h = src.Height;
        double cx = (w - 1) / 2.0, cy = (h - 1) / 2.0;
        // Zoom so no empty corners appear (straighten behaviour).
        double zoom = Math.Abs(cos) + Math.Abs(sin) * Math.Max((double)w / h, (double)h / w);
        var s = src.Pixels;
        var d = new byte[s.Length];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                double dx = (x - cx) / zoom, dy = (y - cy) / zoom;
                double sx = cos * dx + sin * dy + cx, sy = -sin * dx + cos * dy + cy;
                int o = (y * w + x) * 4;
                if (sx < 0 || sy < 0 || sx > w - 1 || sy > h - 1) continue;
                int x0 = (int)sx, y0 = (int)sy, x1 = Math.Min(x0 + 1, w - 1), y1 = Math.Min(y0 + 1, h - 1);
                double tx = sx - x0, ty = sy - y0;
                for (int c = 0; c < 4; c++)
                {
                    double a = s[(y0 * w + x0) * 4 + c] * (1 - tx) + s[(y0 * w + x1) * 4 + c] * tx;
                    double b = s[(y1 * w + x0) * 4 + c] * (1 - tx) + s[(y1 * w + x1) * 4 + c] * tx;
                    d[o + c] = C(a * (1 - ty) + b * ty);
                }
            }
        });
        return new Raster(w, h, d);
    }

    public static Raster Flip(Raster src, bool horizontal)
    {
        int w = src.Width, h = src.Height;
        var s = src.Pixels;
        var d = new byte[s.Length];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                int nx = horizontal ? w - 1 - x : x, ny = horizontal ? y : h - 1 - y;
                Buffer.BlockCopy(s, (y * w + x) * 4, d, (ny * w + nx) * 4, 4);
            }
        });
        return new Raster(w, h, d);
    }

    public static Mask Flip(Mask m, bool horizontal) => RasterAlphaToMask(Flip(MaskToRaster(m), horizontal));

    public static Mask Resize(Mask m, int width, int height) => m.Resized(width, height);

    internal static Raster MaskToRaster(Mask m)
    {
        var d = new byte[m.Width * m.Height * 4];
        for (int i = 0; i < m.Data.Length; i++) d[i * 4 + 3] = m.Data[i];
        return new Raster(m.Width, m.Height, d);
    }

    internal static Mask RasterAlphaToMask(Raster r)
    {
        var d = new byte[r.Width * r.Height];
        for (int i = 0; i < d.Length; i++) d[i] = r.Pixels[i * 4 + 3];
        return new Mask(r.Width, r.Height, d);
    }

    /// <summary>Rectangular mask from a normalized rectangle.</summary>
    public static Mask RectMask(int width, int height, double x, double y, double w, double h)
    {
        var d = new byte[width * height];
        int x0 = (int)Math.Floor(Math.Clamp(x, 0, 1) * width), y0 = (int)Math.Floor(Math.Clamp(y, 0, 1) * height);
        int x1 = (int)Math.Ceiling(Math.Clamp(x + w, 0, 1) * width), y1 = (int)Math.Ceiling(Math.Clamp(y + h, 0, 1) * height);
        for (int yy = y0; yy < y1; yy++)
            for (int xx = x0; xx < x1; xx++) d[yy * width + xx] = 255;
        return new Mask(width, height, d);
    }

    /// <summary>Normalized crop rectangle with the given aspect ratio, centred and as large as possible.</summary>
    public static (double x, double y, double w, double h) AspectRect(int width, int height, double aspect)
    {
        double current = (double)width / height;
        if (current > aspect)
        {
            double w = aspect / current;
            return ((1 - w) / 2, 0, w, 1);
        }
        double h = current / aspect;
        return (0, (1 - h) / 2, 1, h);
    }
}
