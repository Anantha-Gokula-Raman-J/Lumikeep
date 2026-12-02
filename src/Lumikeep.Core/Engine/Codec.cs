using System.Runtime.InteropServices;
using SkiaSharp;

namespace Lumikeep.Core.Engine;

public enum ImageFormat { Png, Jpeg, Webp }

/// <summary>Image decode/encode and text rasterization through SkiaSharp (MIT). Runs fully on device.</summary>
public static class Codec
{
    public const int MaxSourceSide = 20000;

    /// <summary>Decodes PNG/JPEG/WebP/GIF/BMP/HEIF (where the platform supports it), applies EXIF orientation and downscales to maxSide.</summary>
    public static Raster Decode(byte[] bytes, int maxSide = 4096)
    {
        if (bytes is null || bytes.Length < 8) throw new EngineException("The file is empty or not an image.");
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data) ?? throw new EngineException("Unsupported or corrupt image file.");
        var info = codec.Info;
        if (info.Width > MaxSourceSide || info.Height > MaxSourceSide)
            throw new EngineException($"Image is too large ({info.Width}x{info.Height}); the limit is {MaxSourceSide} px per side.");

        // Ask the codec for a cheaper sampled decode when the image is much larger than needed.
        float scale = Math.Min(1f, (float)maxSide / Math.Max(info.Width, info.Height));
        var dims = codec.GetScaledDimensions(scale);
        var decodeInfo = new SKImageInfo(dims.Width, dims.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bmp = new SKBitmap(decodeInfo);
        var result = codec.GetPixels(decodeInfo, bmp.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            // Fall back to a full decode for codecs that cannot sample.
            using var full = SKBitmap.Decode(data) ?? throw new EngineException("Unsupported or corrupt image file.");
            return Oriented(FromBitmap(full), codec.EncodedOrigin, maxSide);
        }
        return Oriented(FromBitmap(bmp), codec.EncodedOrigin, maxSide);
    }

    private static Raster Oriented(Raster r, SKEncodedOrigin origin, int maxSide)
    {
        r = origin switch
        {
            SKEncodedOrigin.TopRight => Ops.Flip(r, true),
            SKEncodedOrigin.BottomRight => Ops.Rotate(r, 180),
            SKEncodedOrigin.BottomLeft => Ops.Flip(r, false),
            SKEncodedOrigin.LeftTop => Ops.Flip(Ops.Rotate(r, 90), true),
            SKEncodedOrigin.RightTop => Ops.Rotate(r, 90),
            SKEncodedOrigin.RightBottom => Ops.Flip(Ops.Rotate(r, 270), true),
            SKEncodedOrigin.LeftBottom => Ops.Rotate(r, 270),
            _ => r,
        };
        return Ops.FitWithin(r, maxSide);
    }

    public static Raster FromBitmap(SKBitmap bmp)
    {
        var px = new byte[bmp.Width * bmp.Height * 4];
        if (bmp.ColorType == SKColorType.Rgba8888 && bmp.AlphaType == SKAlphaType.Unpremul && bmp.RowBytes == bmp.Width * 4)
        {
            Marshal.Copy(bmp.GetPixels(), px, 0, px.Length);
        }
        else
        {
            // Let Skia convert colour type and alpha (canvases cannot target unpremultiplied surfaces).
            var info = new SKImageInfo(bmp.Width, bmp.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            var handle = GCHandle.Alloc(px, GCHandleType.Pinned);
            try
            {
                using var pixmap = bmp.PeekPixels();
                if (pixmap is null || !pixmap.ReadPixels(info, handle.AddrOfPinnedObject(), info.RowBytes))
                    throw new EngineException("Could not convert image pixels.");
            }
            finally { handle.Free(); }
        }
        return new Raster(bmp.Width, bmp.Height, px);
    }

    /// <summary>Creates an SKBitmap (RGBA, unpremultiplied) that owns a copy of the raster pixels.</summary>
    public static SKBitmap ToBitmap(Raster r)
    {
        var bmp = new SKBitmap(new SKImageInfo(r.Width, r.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Marshal.Copy(r.Pixels, 0, bmp.GetPixels(), r.Pixels.Length);
        bmp.NotifyPixelsChanged();
        return bmp;
    }

    public static byte[] Encode(Raster r, ImageFormat format, int quality = 92)
    {
        if (format == ImageFormat.Jpeg) r = Ops.Flatten(r, new Rgba(255, 255, 255));
        using var bmp = ToBitmap(r);
        using var image = SKImage.FromBitmap(bmp);
        var skFormat = format switch
        {
            ImageFormat.Jpeg => SKEncodedImageFormat.Jpeg,
            ImageFormat.Webp => SKEncodedImageFormat.Webp,
            _ => SKEncodedImageFormat.Png,
        };
        using var data = image.Encode(skFormat, Math.Clamp(quality, 1, 100))
            ?? throw new EngineException($"Could not encode {format}.");
        return data.ToArray();
    }

    public static string Extension(ImageFormat f) => f switch { ImageFormat.Jpeg => "jpg", ImageFormat.Webp => "webp", _ => "png" };

    /// <summary>Renders text onto a transparent layer of the given size. Position is the normalized text centre.</summary>
    public static Raster RenderText(int width, int height, string text, double x, double y, double sizeFraction, Rgba color, bool bold, bool shadow)
    {
        using var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.Transparent);
            float size = (float)(Math.Clamp(sizeFraction, 0.01, 0.5) * Math.Min(width, height));
            using var typeface = SKTypeface.FromFamilyName(null, bold ? SKFontStyle.Bold : SKFontStyle.Normal) ?? SKTypeface.Default;
            using var font = new SKFont(typeface, size);
            using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(color.R, color.G, color.B, color.A) };
            var lines = text.Replace("\r", "").Split('\n');
            float lineH = size * 1.2f;
            float top = (float)(y * height) - lineH * lines.Length / 2 + size * 0.9f;
            for (int i = 0; i < lines.Length; i++)
            {
                float tw = font.MeasureText(lines[i]);
                float tx = (float)(x * width) - tw / 2, ty = top + i * lineH;
                if (shadow)
                {
                    using var sp = new SKPaint { IsAntialias = true, Color = new SKColor(0, 0, 0, 140), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, size * 0.06f) };
                    canvas.DrawText(lines[i], tx + size * 0.04f, ty + size * 0.05f, font, sp);
                }
                canvas.DrawText(lines[i], tx, ty, font, paint);
            }
        }
        return FromBitmap(bmp);
    }
}
