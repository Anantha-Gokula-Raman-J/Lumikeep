using Lumikeep.Core.Ai;
using Lumikeep.Core.Analysis;
using Lumikeep.Core.Commands;
using Lumikeep.Core.Engine;
using Lumikeep.Core.Settings;
using System.Text.Json.Nodes;

namespace Lumikeep.Core.Tests;

/// <summary>Real photo files from phones and cameras, what the device reads from them, and every style.</summary>
public class PhotoFileTests
{
    /// <summary>A 40x20 grey photo with a red block in its stored top-left corner.</summary>
    private static Raster CornerMarked()
    {
        var r = Raster.Filled(40, 20, new Rgba(128, 128, 128));
        for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) { int i = (y * 40 + x) * 4; r.Pixels[i] = 230; r.Pixels[i + 1] = 20; r.Pixels[i + 2] = 20; }
        return r;
    }

    /// <summary>Inserts an EXIF APP1 segment with the given Orientation tag, as phone cameras do.</summary>
    private static byte[] WithExifOrientation(byte[] jpeg, int orientation)
    {
        byte[] tiff = [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0, 0, 0, 0, 0];
        var payload = "Exif\0\0"u8.ToArray().Concat(tiff).ToArray();
        int len = payload.Length + 2;
        byte[] header = [0xFF, 0xE1, (byte)(len >> 8), (byte)(len & 0xFF)];
        return [.. jpeg[..2], .. header, .. payload, .. jpeg[2..]];
    }

    private static bool IsRed(Rgba c) => c.R > 170 && c.G < 90;

    [Theory]
    [InlineData(1, 40, 20, "top-left")]
    [InlineData(2, 40, 20, "top-right")]
    [InlineData(3, 40, 20, "bottom-right")]
    [InlineData(4, 40, 20, "bottom-left")]
    [InlineData(5, 20, 40, "top-left")]
    [InlineData(6, 20, 40, "top-right")]
    [InlineData(7, 20, 40, "bottom-right")]
    [InlineData(8, 20, 40, "bottom-left")]
    public void Phone_photos_open_the_right_way_up(int orientation, int w, int h, string corner)
    {
        var file = WithExifOrientation(Codec.Encode(CornerMarked(), ImageFormat.Jpeg, 100), orientation);
        var r = Codec.Decode(file);
        Assert.Equal((w, h), (r.Width, r.Height));
        var (x, y) = corner switch
        {
            "top-left" => (2, 2), "top-right" => (w - 3, 2), "bottom-right" => (w - 3, h - 3), _ => (2, h - 3),
        };
        Assert.True(IsRed(r[x, y]), $"orientation {orientation}: expected the red corner at {corner}, got {r[x, y]}");
    }

    [Fact]
    public void A_panorama_wider_than_20000_pixels_is_refused_with_a_reason()
    {
        var png = Codec.Encode(Raster.Filled(20_001, 2, new Rgba(90, 120, 160)), ImageFormat.Png);
        var ex = Assert.Throws<EngineException>(() => Codec.Decode(png));
        Assert.Equal("Image is too large (20001x2); the limit is 20000 px per side.", ex.Message);
    }

    [Fact]
    public void A_photo_cut_off_mid_download_still_opens_or_says_it_is_corrupt()
    {
        var full = Codec.Encode(TestImages.Gradient(300, 200), ImageFormat.Jpeg, 90);
        var cut = full[..(full.Length / 2)];
        try
        {
            var r = Codec.Decode(cut);
            Assert.Equal((300, 200), (r.Width, r.Height)); // the part that arrived is shown
        }
        catch (EngineException ex) { Assert.Equal("Unsupported or corrupt image file.", ex.Message); }
    }

    [Fact]
    public void A_purple_and_pink_photo_is_described_in_those_words()
    {
        var px = Raster.Filled(60, 40, new Rgba(150, 60, 220)); // purple
        for (int y = 0; y < 40; y++) for (int x = 30; x < 60; x++) { int i = (y * 60 + x) * 4; px.Pixels[i] = 235; px.Pixels[i + 1] = 110; px.Pixels[i + 2] = 175; } // pink
        var text = ImageAnalyzer.Analyze(px).ToAiText();
        Assert.Contains("purple", text);
        Assert.Contains("pink", text);
    }

    [Fact]
    public async Task Hiding_every_layer_leaves_an_empty_canvas_the_ai_is_told_about()
    {
        var c = TestImages.Controller(out _);
        var id = c.Document!.State.Original!.Id;
        await c.ExecuteAsync("set_layer_visibility", new JsonObject { ["layer_id"] = id, ["visible"] = false });
        var r = await c.ExecuteAsync("analyze_image");
        Assert.Contains("scene guess: empty canvas", r.Data!["analysis"]!.ToString());
        Assert.Contains("empty (fully transparent)", r.Data!["analysis"]!.ToString());
    }

    [Fact]
    public async Task Every_style_adds_a_styled_layer_over_a_colour_photo()
    {
        var photo = TestImages.SubjectOnBackground(96, 72, new Rgba(70, 130, 180), new Rgba(230, 170, 60));
        foreach (var style in Ops.Styles)
        {
            var c = TestImages.Controller(out _, photo);
            var r = await c.ExecuteAsync("apply_style", new JsonObject { ["style"] = style });
            Assert.True(r.Ok, $"{style}: {r.Message}");
            var layer = c.Document!.State.Find(r.Data!["layer_id"]!.ToString())!;
            Assert.Equal($"Style: {style.Replace('_', ' ')}", layer.Name);
            Assert.False(layer.Raster.Pixels.AsSpan().SequenceEqual(photo.Pixels), $"{style} changed nothing");
        }
    }

    [Fact]
    public void Ghibli_style_on_a_colour_portrait_uses_flat_cel_colours_and_ink()
    {
        var portrait = PortraitTests.ColorPortrait(new Rgba(214, 168, 140));
        var cel = Ops.Stylize(portrait, "anime_painting", 1);
        Assert.Equal((portrait.Width, portrait.Height), (cel.Width, cel.Height));
        // Cel shading: far fewer distinct colours than the photo-like input after smoothing.
        var colours = new HashSet<int>();
        for (int i = 0; i < cel.Pixels.Length; i += 4) colours.Add(cel.Pixels[i] << 16 | cel.Pixels[i + 1] << 8 | cel.Pixels[i + 2]);
        Assert.True(colours.Count < 4000, $"{colours.Count} colours");
        // Ink lines: some pixels are much darker than any part of the input.
        Assert.Contains(Enumerable.Range(0, cel.Pixels.Length / 4), i => cel.Pixels[i * 4] + cel.Pixels[i * 4 + 1] + cel.Pixels[i * 4 + 2] < 150);
    }

    [Fact]
    public void Settings_show_a_tagline_key_page_and_key_hint_for_every_service()
    {
        foreach (var p in AiProviders.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Tagline), p.Name);
            if (p.NeedsKey && p.Mode is not AiMode.Custom and not AiMode.Gateway)
            {
                Assert.False(string.IsNullOrWhiteSpace(p.KeyPage), p.Name);
                Assert.False(string.IsNullOrWhiteSpace(p.KeyPrefix), p.Name);
            }
        }
        Assert.False(AiProviders.Offline.NeedsKey);
    }

    /// <summary>A yellow notepad on a wooden desk: ruled pen lines plus a few stray pen dots.</summary>
    private static Raster NotebookOnDesk()
    {
        var px = new byte[320 * 240 * 4];
        for (int y = 0; y < 240; y++)
            for (int x = 0; x < 320; x++)
            {
                bool page = x >= 60 && x < 260 && y >= 40 && y < 200;
                bool rule = y >= 50 && (y - 50) % 24 < 3;                  // long ruled pen lines, 3 px
                bool dot = (x - 80) % 37 < 2 && (y - 62) % 24 < 2;        // small pen specks between them
                var c = !page ? new Rgba(120, 72, 40) : rule || dot ? new Rgba(40, 50, 110) : new Rgba(250, 222, 96);
                int i = (y * 320 + x) * 4;
                px[i] = c.R; px[i + 1] = c.G; px[i + 2] = c.B; px[i + 3] = 255;
            }
        return new Raster(320, 240, px);
    }

    [Fact]
    public async Task Ghibli_style_on_a_notepad_keeps_its_ruled_lines_as_ink()
    {
        var c = TestImages.Controller(out _, NotebookOnDesk());
        var res = await c.ExecuteAsync("apply_style", (JsonObject)JsonNode.Parse("""{"style":"anime_painting"}""")!);
        Assert.True(res.Ok, res.Message);
        var cel = c.Document!.State.Layers[^1].Raster;
        Assert.Equal((320, 240), (cel.Width, cel.Height));
        // Inside the page: the ruled lines survive as ink (darker than the paper around them).
        int Luma(Rgba p) => (p.R * 3 + p.G * 6 + p.B) / 10;
        Assert.True(Luma(cel[160, 147]) + 15 < Luma(cel[160, 156]), $"line {cel[160, 147]} vs paper {cel[160, 156]}");
    }

    [Fact]
    public async Task Cutting_out_an_empty_transparent_sticker_sheet_selects_the_centre()
    {
        var empty = new Raster(200, 150, new byte[200 * 150 * 4]); // a PNG with nothing on it yet
        var c = TestImages.Controller(out _, empty);
        Assert.True((await c.ExecuteAsync("segment_subject")).Ok);
        var mask = c.Document!.State.SubjectMask!;
        // Nothing to cut out, so the centre of the sheet is selected (an ellipse) and the corners are not.
        Assert.Equal(255, mask.Data[75 * 200 + 100]);
        Assert.Equal(0, mask.Data[0]);
        Assert.InRange(mask.Coverage, 0.3, 0.5);
    }
}
