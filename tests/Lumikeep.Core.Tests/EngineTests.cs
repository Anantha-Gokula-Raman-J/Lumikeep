using Lumikeep.Core.Analysis;
using Lumikeep.Core.Engine;

namespace Lumikeep.Core.Tests;

public class EngineTests
{
    [Fact]
    public void Operations_never_mutate_their_input()
    {
        var src = TestImages.Gradient();
        var copy = (byte[])src.Pixels.Clone();
        Ops.Brightness(src, 0.5); Ops.Contrast(src, 0.5); Ops.Saturation(src, -1); Ops.Blur(src, 4); Ops.Sharpen(src, 1);
        Ops.Rotate(src, 90); Ops.Rotate(src, 13); Ops.Flip(src, true); Ops.CropNormalized(src, 0.1, 0.1, 0.5, 0.5);
        Ops.ColorGrade(src, "cinematic", 1); Ops.AutoEnhance(src); Ops.Stylize(src, "cartoon"); Ops.Inpaint(src, Ops.RectMask(64, 48, 0.4, 0.4, 0.2, 0.2));
        Assert.Equal(copy, src.Pixels);
    }

    [Fact]
    public void Rotating_four_times_by_90_is_exact()
    {
        var src = TestImages.Gradient();
        var r = Ops.Rotate(Ops.Rotate(Ops.Rotate(Ops.Rotate(src, 90), 90), 90), 90);
        Assert.Equal(src.Pixels, r.Pixels);
        var once = Ops.Rotate(src, 90);
        Assert.Equal((src.Height, src.Width), (once.Width, once.Height));
        // Top-left pixel moves to top-right on a clockwise turn.
        Assert.Equal(src[0, 0], once[once.Width - 1, 0]);
    }

    [Fact]
    public void Crop_clamps_into_bounds()
    {
        var r = Ops.CropNormalized(TestImages.Gradient(64, 48), 0.5, 0.5, 1, 1);
        Assert.Equal(32, r.Width);
        Assert.Equal(24, r.Height);
    }

    [Fact]
    public void Brightness_and_exposure_move_mean_luminance()
    {
        var src = TestImages.Gradient();
        double m = TestImages.MeanLuma(src);
        Assert.True(TestImages.MeanLuma(Ops.Brightness(src, 0.4)) > m + 10);
        Assert.True(TestImages.MeanLuma(Ops.Brightness(src, -0.4)) < m - 10);
        Assert.True(TestImages.MeanLuma(Ops.Exposure(src, 1)) > m + 10);
    }

    [Fact]
    public void Saturation_minus_one_is_grey()
    {
        var g = Ops.Saturation(TestImages.Gradient(), -1);
        for (int i = 0; i < g.Pixels.Length; i += 4)
        {
            Assert.InRange(Math.Abs(g.Pixels[i] - g.Pixels[i + 1]), 0, 1);
            Assert.InRange(Math.Abs(g.Pixels[i] - g.Pixels[i + 2]), 0, 1);
        }
    }

    [Fact]
    public void Segmentation_finds_a_centred_subject()
    {
        var img = TestImages.SubjectOnBackground(160, 120);
        var mask = Ops.SegmentSubject(img);
        Assert.InRange(mask.Coverage, 0.1, 0.3);   // the square covers 0.4*0.5 = 20%
        Assert.True(mask.Data[60 * 160 + 80] > 200); // centre selected
        Assert.True(mask.Data[5 * 160 + 5] < 30);   // corner not selected
    }

    [Fact]
    public void Inpainting_fills_a_hole_from_its_surroundings()
    {
        var img = TestImages.SubjectOnBackground(160, 120);
        var mask = Ops.RectMask(160, 120, 0.28, 0.23, 0.44, 0.54); // cover the red square
        var filled = Ops.Inpaint(img, mask);
        var centre = filled[80, 60];
        Assert.InRange(centre.R, 180, 215); // grey background, not red
        Assert.InRange(centre.G, 180, 215);
    }

    [Fact]
    public void Composite_respects_opacity_visibility_and_mask()
    {
        var red = Raster.Filled(4, 4, new Rgba(255, 0, 0));
        var blue = Raster.Filled(4, 4, new Rgba(0, 0, 255));
        var c = Ops.Composite(4, 4, [new CompositeInput(red), new CompositeInput(blue, 0.5)]);
        Assert.InRange(c[0, 0].R, 120, 135);
        Assert.InRange(c[0, 0].B, 120, 135);
        var hidden = Ops.Composite(4, 4, [new CompositeInput(red), new CompositeInput(blue, 1, null, false)]);
        Assert.Equal(255, hidden[0, 0].R);
    }

    [Fact]
    public void Codec_roundtrips_png_losslessly_and_rejects_garbage()
    {
        var src = TestImages.Gradient();
        var back = Codec.Decode(Codec.Encode(src, ImageFormat.Png));
        Assert.Equal(src.Pixels, back.Pixels);
        Assert.Throws<EngineException>(() => Codec.Decode([1, 2, 3, 4, 5, 6, 7, 8, 9, 10]));
        var jpeg = Codec.Decode(Codec.Encode(src, ImageFormat.Jpeg, 90));
        Assert.Equal(src.Width, jpeg.Width);
    }

    [Fact]
    public void Decode_downscales_to_working_size()
    {
        var big = Raster.Filled(800, 400, new Rgba(10, 20, 30));
        var r = Codec.Decode(Codec.Encode(big, ImageFormat.Png), 200);
        Assert.Equal(200, Math.Max(r.Width, r.Height));
    }

    [Fact]
    public void Text_rendering_produces_visible_pixels()
    {
        var t = Codec.RenderText(200, 100, "Hi", 0.5, 0.5, 0.3, new Rgba(255, 255, 255), true, false);
        Assert.Contains(t.Pixels.Where((_, i) => i % 4 == 3), a => a > 200);
    }

    [Fact]
    public void Analyzer_describes_dark_warm_photo_in_text_only()
    {
        var dark = Raster.Filled(100, 80, new Rgba(60, 35, 15));
        var a = ImageAnalyzer.Analyze(dark);
        Assert.Contains("dark", a.Exposure);
        Assert.Contains("warm", a.ColorCast);
        Assert.Contains("brighten", string.Join(" ", a.Suggestions));
        var text = a.ToAiText();
        Assert.DoesNotContain("base64", text);
        Assert.True(text.Length < 1500);
    }

    [Fact]
    public void Analyzer_locates_the_subject()
    {
        var a = ImageAnalyzer.Analyze(TestImages.SubjectOnBackground(200, 150));
        Assert.Equal("centered", a.SubjectPosition);
        Assert.Contains(a.DominantColors, c => c.Name.Contains("red"));
    }

    [Theory]
    [InlineData("#ff0000", 255, 0, 0)]
    [InlineData("#0f0", 0, 255, 0)]
    [InlineData("white", 255, 255, 255)]
    public void Colors_parse(string s, int r, int g, int b)
    {
        Assert.True(Rgba.TryParse(s, out var c));
        Assert.Equal((r, g, b), (c.R, c.G, c.B));
    }
}
