using Lumikeep.Core.Analysis;
using Lumikeep.Core.Engine;

namespace Lumikeep.Core.Tests;

/// <summary>On-device portrait understanding (layout, face points, regions) and the cel anime style built on it.</summary>
public class PortraitTests
{
    /// <summary>
    /// Synthetic black-and-white head-and-shoulders photo on a plain light wall:
    /// dark hair cap, light face with dark eyes and mouth, dark shirt reaching the frame edges.
    /// </summary>
    internal static Raster GreyPortrait(int w = 300, int h = 450)
    {
        var p = new byte[w * h * 4];
        double hx = w * 0.5, hy = h * 0.27, rx = w * 0.19, ry = h * 0.17;
        double eyeY = hy - ry * 0.05, eyeDx = rx * 0.45, mouthY = hy + ry * 0.52;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double v = 228; // wall
                bool head = Math.Pow((x - hx) / rx, 2) + Math.Pow((y - hy) / ry, 2) <= 1;
                bool neck = Math.Abs(x - hx) < rx * 0.55 && y > hy && y < h * 0.5;
                bool body = y > h * 0.5 - Math.Max(0, (w * 0.5 - Math.Abs(x - hx)) * 0.15) && y >= h * 0.47;
                if (head || neck) v = 172;
                if (head && y < hy - ry * 0.45) v = 34;                                   // hair
                if (body) v = 30;                                                         // shirt
                if (head && Math.Pow((x - (hx - eyeDx)) / (rx * 0.16), 2) + Math.Pow((y - eyeY) / (ry * 0.07), 2) <= 1) v = 60;
                if (head && Math.Pow((x - (hx + eyeDx)) / (rx * 0.16), 2) + Math.Pow((y - eyeY) / (ry * 0.07), 2) <= 1) v = 60;
                if (head && Math.Abs(y - mouthY) < ry * 0.035 && Math.Abs(x - hx) < rx * 0.3) v = 90;
                int i = (y * w + x) * 4;
                p[i] = p[i + 1] = p[i + 2] = (byte)v; p[i + 3] = 255;
            }
        return new Raster(w, h, p);
    }

    [Fact]
    public void Finds_head_and_shoulders_and_face_points_on_a_portrait()
    {
        var src = GreyPortrait();
        var parse = Ops.ParsePortrait(src);
        Assert.NotNull(parse.Layout);
        var lay = parse.Layout!;
        Assert.InRange(lay.ShoulderY, 0.38, 0.56);
        Assert.InRange((lay.HeadLeft + lay.HeadRight) / 2, 0.42, 0.58);
        Assert.NotNull(parse.Face);
        var f = parse.Face!;
        Assert.True(f.LeftEyeX < 0.5 && f.RightEyeX > 0.5, $"eyes {f.LeftEyeX:0.00} {f.RightEyeX:0.00}");
        Assert.InRange((f.LeftEyeY + f.RightEyeY) / 2, 0.20, 0.32);
        Assert.True(f.MouthLeftY > f.NoseY && f.NoseY > f.LeftEyeY);
        Assert.Contains(CelRegion.Hair, parse.Regions);
        Assert.Contains(CelRegion.Clothes, parse.Regions);
    }

    /// <summary><see cref="GreyPortrait"/> recoloured: head and neck in <paramref name="head"/>, a light green wall behind, dark body.</summary>
    internal static Raster ColorPortrait(Rgba head)
    {
        var g = GreyPortrait();
        var p = (byte[])g.Pixels.Clone();
        for (int i = 0; i < p.Length; i += 4)
        {
            var (r, gg, b) = p[i] switch
            {
                228 => ((byte)185, (byte)215, (byte)140), // wall becomes light green
                172 => (head.R, head.G, head.B),           // face and neck
                _ => (p[i], p[i + 1], p[i + 2]),
            };
            p[i] = r; p[i + 1] = gg; p[i + 2] = b;
        }
        return new Raster(g.Width, g.Height, p);
    }

    [Fact]
    public void A_head_shaped_silhouette_without_skin_is_not_a_person()
    {
        // A grey cat or a rounded roof gives the same silhouette as a person; without skin in the "head" it is not one.
        var fur = ImageAnalyzer.Analyze(ColorPortrait(new Rgba(150, 150, 158))).ToAiText();
        Assert.DoesNotContain("portrait / people", fur);
        Assert.DoesNotContain("head-and-shoulders portrait", fur);
        Assert.DoesNotContain("(estimated)", fur);
        Assert.Contains("no head-and-shoulders shape found", fur);

        var skinSrc = ColorPortrait(new Rgba(214, 168, 140));
        var skin = ImageAnalyzer.Analyze(skinSrc).ToAiText();
        Assert.True(skin.Contains("scene guess: portrait / people"), $"layout {Ops.ParsePortrait(skinSrc).Layout}; {skin}");
        Assert.Contains("head-and-shoulders portrait", skin);
    }

    [Fact]
    public void Landscape_shapes_are_not_reported_as_portraits()
    {
        var sky = Ops.LinearGradient(320, 200, new Rgba(90, 140, 210), new Rgba(40, 120, 60));
        var parse = Ops.ParsePortrait(sky);
        Assert.Null(parse.Face);
        Assert.DoesNotContain("head-and-shoulders portrait", ImageAnalyzer.Analyze(sky).ToAiText());
    }

    [Fact]
    public void Analyzer_describes_a_black_and_white_portrait_in_words_only()
    {
        var text = ImageAnalyzer.Analyze(GreyPortrait()).ToAiText();
        Assert.Contains("portrait / people (black-and-white)", text);
        Assert.Contains("head-and-shoulders portrait", text);
        Assert.Contains("dark hair", text);
        Assert.Contains("dark clothing", text);
        Assert.Contains("plain light backdrop", text);
        Assert.DoesNotContain("sky-like area", text);          // no colour-based sky guesses on B&W
        Assert.DoesNotContain("outdoor landscape", text);
        Assert.True(text.Length < 1500, $"length {text.Length}");
        Assert.DoesNotMatch("[A-Za-z0-9+/]{60,}", text);         // never anything like encoded pixels
    }

    [Fact]
    public void Cel_anime_paints_sky_behind_a_plain_backdrop_and_keeps_size_alpha_and_input()
    {
        var src = GreyPortrait();
        var before = (byte[])src.Pixels.Clone();
        var outR = Ops.Stylize(src, "anime_painting");
        Assert.Equal(before, src.Pixels);
        Assert.Equal(src.Width, outR.Width); Assert.Equal(src.Height, outR.Height);
        var corner = outR[3, 3];
        Assert.True(corner.B > corner.R + 40, $"sky corner {corner}");          // blue sky, not the grey wall
        var face = outR[150, 140];
        Assert.True(face.R > face.B + 20, $"face {face}");                       // warm skin
        var shirt = outR[40, 420];
        Assert.True(shirt.R < 90 && shirt.B >= shirt.R, $"shirt {shirt}");      // dark cool clothing
        for (int i = 3; i < outR.Pixels.Length; i += 4) Assert.Equal(src.Pixels[i], outR.Pixels[i]);
    }

    [Fact]
    public void Supplied_face_points_draw_anime_eyes()
    {
        var src = GreyPortrait();
        var face = new FaceLandmarks(0.415, 0.26, 0.585, 0.26, 0.5, 0.31, 0.43, 0.36, 0.57, 0.36);
        var outR = Ops.CelAnime(src, null, face);
        // The eye is drawn: a white of the eye near the eye centre and a dark iris at it.
        var iris = outR[(int)(0.415 * 300), (int)(0.26 * 450) + 1];
        Assert.True(iris.R < 110, $"iris {iris}");
    }
}
