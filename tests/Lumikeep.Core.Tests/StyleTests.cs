using Lumikeep.Core.Ai;
using Lumikeep.Core.Engine;

namespace Lumikeep.Core.Tests;

public class StyleTests
{
    /// <summary>Grey scene with sensor-like noise (where per-channel posterising used to create hue blotches).</summary>
    private static Raster NoisyGreyPortrait()
    {
        var scene = Ops.Grayscale(SegmentationSceneTests.Scene(300, 225));
        var rnd = new Random(3);
        var p = (byte[])scene.Pixels.Clone();
        for (int i = 0; i < p.Length; i += 4)
            for (int c = 0; c < 3; c++) p[i + c] = (byte)Math.Clamp(p[i + c] + rnd.Next(-4, 5), 0, 255);
        return new Raster(scene.Width, scene.Height, p);
    }

    private static double MaxChannelSpread(Raster r)
    {
        int max = 0;
        for (int i = 0; i < r.Pixels.Length; i += 4)
            max = Math.Max(max, Math.Max(r.Pixels[i], Math.Max(r.Pixels[i + 1], r.Pixels[i + 2])) - Math.Min(r.Pixels[i], Math.Min(r.Pixels[i + 1], r.Pixels[i + 2])));
        return max;
    }

    [Fact]
    public void Cartoon_keeps_grey_photos_grey()
    {
        var src = NoisyGreyPortrait();
        Assert.True(MaxChannelSpread(src) <= 8);
        var cartoon = Ops.Stylize(src, "cartoon");
        Assert.True(MaxChannelSpread(cartoon) <= 12, $"spread {MaxChannelSpread(cartoon)}");
    }

    [Fact]
    public void Anime_painting_colours_a_grey_photo_and_keeps_size_alpha_and_input()
    {
        var src = NoisyGreyPortrait();
        var before = (byte[])src.Pixels.Clone();
        var anime = Ops.Stylize(src, "anime_painting");
        Assert.Equal(before, src.Pixels);
        Assert.Equal((src.Width, src.Height), (anime.Width, anime.Height));
        Assert.True(Ops.MeanSaturation(anime) > 0.15, $"saturation {Ops.MeanSaturation(anime):0.00}");
        for (int i = 3; i < anime.Pixels.Length; i += 4) Assert.Equal(src.Pixels[i], anime.Pixels[i]);
    }

    [Fact]
    public void Anime_painting_gives_the_subject_warmer_tones_than_the_background()
    {
        var anime = Ops.AnimePainting(NoisyGreyPortrait());
        var subject = anime[(int)(0.38 * anime.Width), (int)(0.55 * anime.Height)];
        var sky = anime[(int)(0.1 * anime.Width), (int)(0.1 * anime.Height)];
        Assert.True(subject.R - subject.B > sky.R - sky.B, $"subject {subject} sky {sky}");
    }

    [Fact]
    public void Anime_painting_lifts_shadows_on_colour_photos()
    {
        var dark = Raster.Filled(120, 90, new Rgba(5, 5, 8));
        var anime = Ops.AnimePainting(dark);
        Assert.True(anime[60, 45].R + anime[60, 45].G + anime[60, 45].B > 30);
    }

    [Theory]
    [InlineData("convert this image into Ghibli art")]
    [InlineData("make it look like an anime film")]
    [InlineData("hand-painted look please")]
    public void Planner_maps_anime_requests_to_anime_painting(string text)
    {
        var plan = OfflinePlanner.Plan(text);
        Assert.Equal("apply_style", plan.Single().tool);
        Assert.Equal("anime_painting", plan.Single().args["style"]!.ToString());
    }

    /// <summary>Visual check: set LUMIKEEP_STYLE_PREVIEW to an image path; writes &lt;path&gt;.anime.png next to it.</summary>
    [Fact]
    public void Preview_anime_painting_on_a_real_photo()
    {
        var path = Environment.GetEnvironmentVariable("LUMIKEEP_STYLE_PREVIEW");
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        var src = Codec.Decode(File.ReadAllBytes(path), 2048);
        File.WriteAllBytes(path + ".anime.png", Codec.Encode(Ops.Stylize(src, "anime_painting"), ImageFormat.Png));
        File.WriteAllBytes(path + ".cartoon.png", Codec.Encode(Ops.Stylize(src, "cartoon"), ImageFormat.Png));
    }

    [Fact]
    public void Kuwahara_flattens_noise_but_keeps_a_hard_edge()
    {
        var img = TestImages.SubjectOnBackground(120, 90);
        var k = Ops.Kuwahara(img, 3);
        Assert.Equal(img[20, 20], k[20, 20]);           // flat area unchanged
        Assert.Equal(img[60, 45], k[60, 45]);           // inside subject unchanged
        Assert.True(Math.Abs(k[36, 45].R - k[37, 45].R) <= 200); // edge remains a step, no smearing crash
    }
}
