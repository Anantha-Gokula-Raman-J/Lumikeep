namespace Lumikeep.Core.Engine;

/// <summary>Thrown for unsupported, corrupt or out-of-range image operations.</summary>
public sealed class EngineException(string message) : Exception(message);

/// <summary>
/// RGBA8 image with straight (non-premultiplied) alpha. Treat as immutable: every operation in
/// <see cref="Ops"/> returns a new buffer, so undo snapshots can share rasters safely.
/// </summary>
public sealed class Raster
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public Raster(int width, int height, byte[] pixels)
    {
        if (width < 1 || height < 1) throw new EngineException($"Invalid raster size {width}x{height}.");
        if (pixels.Length != width * height * 4) throw new EngineException("Pixel buffer does not match raster size.");
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public static Raster Blank(int width, int height) => new(width, height, new byte[width * height * 4]);

    public static Raster Filled(int width, int height, Rgba color)
    {
        var px = new byte[width * height * 4];
        for (int i = 0; i < px.Length; i += 4)
        {
            px[i] = color.R; px[i + 1] = color.G; px[i + 2] = color.B; px[i + 3] = color.A;
        }
        return new Raster(width, height, px);
    }

    public Raster Clone() => new(Width, Height, (byte[])Pixels.Clone());

    public Rgba this[int x, int y]
    {
        get
        {
            int i = (y * Width + x) * 4;
            return new Rgba(Pixels[i], Pixels[i + 1], Pixels[i + 2], Pixels[i + 3]);
        }
    }

    public override string ToString() => $"Raster {Width}x{Height}";
}

/// <summary>8-bit selection mask, 255 = selected.</summary>
public sealed class Mask
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Data { get; }

    public Mask(int width, int height, byte[] data)
    {
        if (data.Length != width * height) throw new EngineException("Mask buffer does not match mask size.");
        Width = width;
        Height = height;
        Data = data;
    }

    public Mask Inverted()
    {
        var d = new byte[Data.Length];
        for (int i = 0; i < d.Length; i++) d[i] = (byte)(255 - Data[i]);
        return new Mask(Width, Height, d);
    }

    /// <summary>Fraction of the mask that is selected (0..1).</summary>
    public double Coverage
    {
        get
        {
            long sum = 0;
            foreach (var v in Data) sum += v;
            return sum / (255.0 * Data.Length);
        }
    }

    /// <summary>Bilinear resize, used when a mask and a raster differ in size.</summary>
    public Mask Resized(int width, int height)
    {
        if (width == Width && height == Height) return this;
        var d = new byte[width * height];
        double sx = (double)Width / width, sy = (double)Height / height;
        Parallel.For(0, height, y =>
        {
            double fy = Math.Max(0, (y + 0.5) * sy - 0.5);
            int y0 = Math.Min((int)fy, Height - 1), y1 = Math.Min(y0 + 1, Height - 1);
            double ty = fy - y0;
            for (int x = 0; x < width; x++)
            {
                double fx = Math.Max(0, (x + 0.5) * sx - 0.5);
                int x0 = Math.Min((int)fx, Width - 1), x1 = Math.Min(x0 + 1, Width - 1);
                double tx = fx - x0;
                double a = Data[y0 * Width + x0] * (1 - tx) + Data[y0 * Width + x1] * tx;
                double b = Data[y1 * Width + x0] * (1 - tx) + Data[y1 * Width + x1] * tx;
                d[y * width + x] = (byte)Math.Clamp(a * (1 - ty) + b * ty + 0.5, 0, 255);
            }
        });
        return new Mask(width, height, d);
    }
}

public readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
{
    /// <summary>Parses #RGB, #RRGGBB, #RRGGBBAA or a small set of colour names.</summary>
    public static bool TryParse(string? text, out Rgba color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().ToLowerInvariant();
        if (Named.TryGetValue(s, out var named)) { color = named; return true; }
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length == 3) s = string.Concat(s.Select(c => $"{c}{c}"));
        if (s.Length is not (6 or 8) || !s.All(Uri.IsHexDigit)) return false;
        byte P(int i) => Convert.ToByte(s.Substring(i, 2), 16);
        color = new Rgba(P(0), P(2), P(4), s.Length == 8 ? P(6) : (byte)255);
        return true;
    }

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    public static readonly IReadOnlyDictionary<string, Rgba> Named = new Dictionary<string, Rgba>
    {
        ["white"] = new(255, 255, 255), ["black"] = new(0, 0, 0), ["red"] = new(220, 38, 38),
        ["green"] = new(22, 163, 74), ["blue"] = new(37, 99, 235), ["yellow"] = new(250, 204, 21),
        ["orange"] = new(249, 115, 22), ["purple"] = new(147, 51, 234), ["pink"] = new(236, 72, 153),
        ["gray"] = new(128, 128, 128), ["grey"] = new(128, 128, 128), ["teal"] = new(13, 148, 136),
        ["sky"] = new(125, 196, 245), ["beige"] = new(236, 222, 196), ["navy"] = new(23, 37, 84),
        ["transparent"] = new(0, 0, 0, 0),
    };
}
