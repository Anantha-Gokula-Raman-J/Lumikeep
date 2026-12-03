using System.Text.Json.Nodes;
using Lumikeep.Core.Commands;
using Lumikeep.Core.Document;
using Lumikeep.Core.Engine;

namespace Lumikeep.Core.Tests;

/// <summary>A user's editing session from the panels: open, adjust, crop, layers, export, stop.</summary>
public class EditingSessionTests
{
    private static JsonObject J(string json) => (JsonObject)JsonNode.Parse(json)!;

    private static async Task<Raster> Shown(EditorController c) => (await c.RenderCompositeAsync())!;

    private static bool Differs(Raster a, Raster b) => a.Width != b.Width || !a.Pixels.AsSpan().SequenceEqual(b.Pixels);

    [Fact]
    public async Task Opening_a_photo_file_editing_it_and_closing_it()
    {
        var host = new FakeHost();
        var c = new EditorController(new CommandRegistry(), host);
        int changes = 0;
        c.DocumentChanged += (_, _) => changes++;
        var jpeg = Codec.Encode(TestImages.Gradient(240, 180), ImageFormat.Jpeg, 90);

        await c.OpenBytesAsync(jpeg, "IMG_0001.jpg");
        Assert.Equal("IMG_0001.jpg", c.Document!.State.Name);
        Assert.Equal(240, c.Document.State.Width);
        Assert.False(c.IsBusy);
        Assert.Same(c.Document.State.Original!.Raster, c.OriginalRaster); // hold-to-compare shows the untouched photo

        Assert.True((await c.ExecuteAsync("adjust_exposure", J("""{"stops":1}"""))).Ok);
        Assert.Same(c.Document.State.Original!.Raster, c.OriginalRaster);

        c.Close();
        Assert.Null(c.Document);
        Assert.Null(c.OriginalRaster);
        Assert.Null(await c.RenderCompositeAsync());
        Assert.True(changes >= 3);
        var after = await c.ExecuteAsync("adjust_brightness", J("""{"amount":0.2}"""));
        Assert.False(after.Ok);
        Assert.Equal("Open a photo first.", after.Message);
        c.Close(); // closing twice is harmless
    }

    [Fact]
    public async Task A_damaged_file_cannot_be_opened_and_says_why()
    {
        var c = new EditorController(new CommandRegistry(), new FakeHost());
        var ex = await Assert.ThrowsAsync<EngineException>(() => c.OpenBytesAsync("not a photo, just text"u8.ToArray(), "notes.jpg"));
        Assert.Equal("Unsupported or corrupt image file.", ex.Message);
        Assert.Null(c.Document);
    }

    public static TheoryData<string, string> PanelEdits => new()
    {
        { "adjust_exposure", """{"stops":0.7}""" },
        { "adjust_highlights", """{"amount":-0.6}""" },
        { "adjust_shadows", """{"amount":0.6}""" },
        { "adjust_saturation", """{"amount":0.5}""" },
        { "adjust_vibrance", """{"amount":0.6}""" },
        { "adjust_tint", """{"amount":0.5}""" },
        { "adjust_color_balance", """{"red":0.3,"green":-0.2,"blue":0.1}""" },
        { "auto_enhance", """{"strength":1}""" },
        { "apply_sharpen", """{"amount":1.5}""" },
        { "reduce_noise", """{"amount":1}""" },
        { "apply_vignette", """{"amount":0.8,"softness":0.5}""" },
    };

    [Theory]
    [MemberData(nameof(PanelEdits))]
    public async Task Every_adjust_and_effect_slider_changes_the_photo_and_keeps_the_original(string tool, string args)
    {
        var photo = TestImages.SubjectOnBackground(96, 72, new Rgba(90, 120, 150), new Rgba(210, 140, 90));
        var c = TestImages.Controller(out _, photo);
        var before = await Shown(c);
        var r = await c.ExecuteAsync(tool, J(args));
        Assert.True(r.Ok, r.Message);
        Assert.True(Differs(before, await Shown(c)), $"{tool} changed nothing");
        Assert.Equal(photo.Pixels, c.Document!.State.Original!.Raster.Pixels);
    }

    [Fact]
    public async Task Vignette_darkens_the_corners_more_than_the_centre()
    {
        var c = TestImages.Controller(out _, Raster.Filled(81, 61, new Rgba(200, 200, 200)));
        await c.ExecuteAsync("apply_vignette", J("""{"amount":1,"softness":1}"""));
        var shown = await Shown(c);
        Assert.True(shown[0, 0].R < shown[40, 30].R - 40);
    }

    [Fact]
    public async Task Every_look_preset_can_be_applied()
    {
        foreach (var preset in Ops.ColorGradePresets)
        {
            var c = TestImages.Controller(out _, TestImages.Gradient());
            var before = await Shown(c);
            var r = await c.ExecuteAsync("apply_color_grade", new JsonObject { ["preset"] = preset, ["intensity"] = 1 });
            Assert.True(r.Ok, $"{preset}: {r.Message}");
            Assert.True(Differs(before, await Shown(c)), $"{preset} changed nothing");
        }
    }

    [Fact]
    public async Task Crop_rotate_flip_and_resize_keep_the_selection_aligned_and_undo_back_to_the_start()
    {
        var c = TestImages.Controller(out _, TestImages.SubjectOnBackground(120, 90));
        var start = await Shown(c);
        Assert.True((await c.ExecuteAsync("segment_subject")).Ok);

        Assert.Equal("crop done, canvas is now 96x72", (await c.ExecuteAsync("crop_image", J("""{"x":0.1,"y":0.1,"width":0.8,"height":0.8}"""))).Message);
        Assert.Equal((96, 72), (c.Document!.State.SubjectMask!.Width, c.Document.State.SubjectMask.Height));

        Assert.True((await c.ExecuteAsync("crop_to_aspect", J("""{"ratio":"1:1"}"""))).Ok);   // wide photo → trims the sides
        Assert.Equal((72, 72), (c.Document.State.Width, c.Document.State.Height));
        Assert.True((await c.ExecuteAsync("crop_to_aspect", J("""{"ratio":"16:9"}"""))).Ok);  // square → trims top and bottom
        Assert.Equal(72, c.Document.State.Width);
        Assert.Equal(40, c.Document.State.Height);

        foreach (var deg in new[] { 90, 180, 270, -90 })
            Assert.True((await c.ExecuteAsync("rotate_image", new JsonObject { ["degrees"] = deg })).Ok, $"rotate {deg}");
        Assert.Equal((40, 72), (c.Document.State.Width, c.Document.State.Height));
        Assert.True((await c.ExecuteAsync("rotate_image", J("""{"degrees":7}"""))).Ok); // straighten
        Assert.Equal(c.Document.State.Width, c.Document.State.SubjectMask!.Width);

        var beforeFlip = await Shown(c);
        Assert.True((await c.ExecuteAsync("flip_image", J("""{"direction":"vertical"}"""))).Ok);
        var flipped = await Shown(c);
        Assert.Equal(beforeFlip[3, 0], flipped[3, flipped.Height - 1]);
        Assert.True((await c.ExecuteAsync("flip_image", J("""{"direction":"horizontal"}"""))).Ok);

        Assert.Equal("resize done, canvas is now 20x36", (await c.ExecuteAsync("resize_image", J("""{"width":20}"""))).Message);
        Assert.Equal("resize done, canvas is now 50x50", (await c.ExecuteAsync("resize_image", J("""{"width":50,"height":50}"""))).Message);

        while ((await c.ExecuteAsync("undo")).Ok) { }
        Assert.False(Differs(start, await Shown(c)));
        Assert.Equal("nothing to undo", (await c.ExecuteAsync("undo")).Message);
        Assert.True(c.Document.CanRedo);
        Assert.Equal("redone", (await c.ExecuteAsync("redo")).Message);
        while ((await c.ExecuteAsync("redo")).Ok) { }
        Assert.Equal("nothing to redo", (await c.ExecuteAsync("redo")).Message);
        Assert.Equal((50, 50), (c.Document.State.Width, c.Document.State.Height));
    }

    [Fact]
    public async Task A_huge_resize_is_refused_before_it_runs()
    {
        var c = TestImages.Controller(out _, TestImages.Gradient(400, 300));
        var r = await c.ExecuteAsync("resize_image", J("""{"width":8000}"""));
        Assert.False(r.Ok);
        Assert.Contains("40 megapixels", r.Message);
    }

    [Fact]
    public async Task Erasing_an_object_fills_it_from_its_surroundings()
    {
        var c = TestImages.Controller(out _, TestImages.SubjectOnBackground(120, 90));
        var r = await c.ExecuteAsync("inpaint_region", J("""{"x":0.25,"y":0.2,"width":0.5,"height":0.6}"""));
        Assert.True(r.Ok, r.Message);
        var centre = (await Shown(c))[60, 45];
        Assert.True(centre.R < 230 && centre.G > 120, $"the red square should be gone, got {centre}");
    }

    [Fact]
    public async Task Background_blur_and_gradient_backgrounds_keep_the_subject()
    {
        var c = TestImages.Controller(out _, TestImages.SubjectOnBackground(120, 90));
        var blur = await c.ExecuteAsync("replace_background", J("""{"mode":"blur","blur_radius":20}"""));
        Assert.Equal("background blurred behind the subject", blur.Message);
        Assert.Contains(c.Document!.State.Layers, l => l.Name == "Blurred background");

        var c2 = TestImages.Controller(out _, TestImages.SubjectOnBackground(120, 90));
        var grad = await c2.ExecuteAsync("replace_background", J("""{"mode":"gradient","color":"navy","color2":"#ffcc00"}"""));
        Assert.Equal("background replaced with a gradient", grad.Message);
        var shown = await Shown(c2);
        Assert.True(shown[2, 2].B > shown[2, 87].B, "gradient runs from navy at the top to yellow at the bottom");
        Assert.Equal(new Rgba(200, 40, 40), shown[60, 45]); // the subject is untouched

        var missing = await c2.ExecuteAsync("replace_background", J("""{"mode":"color"}"""));
        Assert.Equal("replace_background mode 'color' needs 'color'.", missing.Message);
    }

    [Fact]
    public async Task Blurring_the_background_of_a_plain_photo_with_no_clear_subject_keeps_the_centre_sharp()
    {
        // A white wall or a clear sky: nothing stands out, so the centre of the frame is treated as the subject.
        var c = TestImages.Controller(out _, Raster.Filled(120, 90, new Rgba(235, 235, 230)));
        Assert.True((await c.ExecuteAsync("replace_background", J("""{"mode":"blur","blur_radius":10}"""))).Ok);
        var mask = c.Document!.State.SubjectMask!;
        Assert.True(mask.Data[45 * mask.Width + 60] > 200, "centre is the subject");
        Assert.True(mask.Data[2 * mask.Width + 2] < 50, "corners are background");
    }

    [Fact]
    public async Task Auto_enhance_on_an_empty_layer_does_nothing_harmful()
    {
        var c = TestImages.Controller(out _);
        var empty = (await c.ExecuteAsync("add_layer", J("""{"kind":"empty"}""")))!.Data!["layer_id"]!.ToString();
        var r = await c.ExecuteAsync("auto_enhance", new JsonObject { ["strength"] = 1, ["target"] = empty });
        Assert.True(r.Ok, r.Message);
        Assert.All(c.Document!.State.Find(empty)!.Raster.Pixels.Where((_, i) => i % 4 == 3), a => Assert.Equal(0, a));
    }

    [Fact]
    public async Task Working_with_layers_from_the_layers_panel()
    {
        var c = TestImages.Controller(out _);
        var original = c.Document!.State.Original!;
        await c.ExecuteAsync("adjust_brightness", J("""{"amount":0.2}"""));
        var edits = c.Document.State.Layers.Single(l => l.WorkingCopyOf == original.Id);

        // The original cannot be moved: after an edit it is the selected layer, and "Move up" used to bury every edit under it.
        Assert.Equal(original.Id, c.Document.State.ActiveLayerId);
        var up = await c.ExecuteAsync("reorder_layer", new JsonObject { ["layer_id"] = original.Id, ["direction"] = "up" });
        Assert.False(up.Ok);
        Assert.Contains("stays at the bottom", up.Message);

        var blank = await c.ExecuteAsync("add_layer", J("""{"kind":"empty","name":"Notes"}"""));
        Assert.True(blank.Ok, blank.Message);
        var notes = blank.Data!["layer_id"]!.ToString();
        var fill = await c.ExecuteAsync("add_layer", J("""{"kind":"color","color":"#3366ff"}"""));
        Assert.Equal("Color fill", c.Document.State.Find(fill.Data!["layer_id"]!.ToString())!.Name);
        Assert.Equal("add_layer kind 'color' needs 'color'.", (await c.ExecuteAsync("add_layer", J("""{"kind":"color"}"""))).Message);

        Assert.True((await c.ExecuteAsync("rename_layer", new JsonObject { ["layer_id"] = notes, ["name"] = "Sketch" })).Ok);
        Assert.Equal("layer 'Sketch' hidden", (await c.ExecuteAsync("set_layer_visibility", new JsonObject { ["layer_id"] = notes, ["visible"] = "no" })).Message);
        Assert.False(c.Document.State.Find(notes)!.Visible);
        Assert.Equal("layer 'Sketch' shown", (await c.ExecuteAsync("set_layer_visibility", new JsonObject { ["layer_id"] = notes, ["visible"] = true })).Message);
        Assert.Equal("layer 'Sketch' opacity set to 0.4", (await c.ExecuteAsync("set_layer_opacity", new JsonObject { ["layer_id"] = notes, ["opacity"] = 0.4 })).Message);
        Assert.Contains("must be true or false", (await c.ExecuteAsync("set_layer_visibility", new JsonObject { ["layer_id"] = notes, ["visible"] = "maybe" })).Message);

        // Move down as far as it goes: it stops just above the original, never beneath it.
        for (int i = 0; i < 4; i++) await c.ExecuteAsync("reorder_layer", new JsonObject { ["layer_id"] = notes, ["direction"] = "down" });
        Assert.Equal(1, c.Document.State.Layers.FindIndex(l => l.Id == notes));
        Assert.Equal("layer already there", (await c.ExecuteAsync("reorder_layer", new JsonObject { ["layer_id"] = notes, ["direction"] = "bottom" })).Message);
        Assert.Equal("layer moved", (await c.ExecuteAsync("reorder_layer", new JsonObject { ["layer_id"] = notes, ["direction"] = "top" })).Message);
        Assert.Equal(notes, c.Document.State.Layers[^1].Id);
        Assert.Equal("layer moved", (await c.ExecuteAsync("reorder_layer", new JsonObject { ["layer_id"] = edits.Id, ["direction"] = "up" })).Message);

        var dupOriginal = await c.ExecuteAsync("duplicate_layer", new JsonObject { ["layer_id"] = original.Id });
        var copy = c.Document.State.Find(dupOriginal.Data!["layer_id"]!.ToString())!;
        Assert.Equal("Original copy", copy.Name);
        Assert.False(copy.IsOriginal); // a copy of the original is an ordinary, deletable layer
        var dupEdits = await c.ExecuteAsync("duplicate_layer", new JsonObject { ["layer_id"] = edits.Id });
        Assert.Null(c.Document.State.Find(dupEdits.Data!["layer_id"]!.ToString())!.WorkingCopyOf);

        Assert.Equal("layer selected", (await c.ExecuteAsync("select_layer", new JsonObject { ["layer_id"] = notes })).Message);
        Assert.Equal(notes, c.Document.State.ActiveLayerId);
        Assert.Equal("layer deleted", (await c.ExecuteAsync("remove_layer")).Message);
        Assert.Null(c.Document.State.Find(notes));
        Assert.Equal(c.Document.State.Layers[^1].Id, c.Document.State.ActiveLayerId);
    }

    [Fact]
    public async Task Edits_aimed_at_a_named_layer_change_only_that_layer()
    {
        var c = TestImages.Controller(out _);
        var original = c.Document!.State.Original!;
        var text = (await c.ExecuteAsync("add_text", J("""{"text":"2026","bold":"yes","shadow":"off"}""")))!.Data!["layer_id"]!.ToString();
        var textBefore = c.Document.State.Find(text)!.Raster;

        Assert.True((await c.ExecuteAsync("apply_blur", new JsonObject { ["radius"] = 4, ["layer"] = text })).Ok);
        Assert.NotSame(textBefore, c.Document.State.Find(text)!.Raster);
        Assert.DoesNotContain(c.Document.State.Layers, l => l.WorkingCopyOf == original.Id);

        // Naming the original sends the edit to its "Edits" copy; the original itself never changes.
        Assert.True((await c.ExecuteAsync("adjust_contrast", new JsonObject { ["amount"] = 0.3, ["target"] = original.Id })).Ok);
        var edits = c.Document.State.Layers.Single(l => l.WorkingCopyOf == original.Id);
        Assert.True((await c.ExecuteAsync("adjust_warmth", new JsonObject { ["amount"] = 0.3, ["target"] = original.Id })).Ok);
        Assert.NotSame(edits.Raster, c.Document.State.Find(edits.Id)!.Raster);
        Assert.Same(original.Raster, c.Document.State.Original!.Raster);
    }

    [Fact]
    public async Task Model_values_given_as_numbers_or_lists_are_handled()
    {
        var c = TestImages.Controller(out _);
        var r = await c.ExecuteAsync("add_text", J("""{"text":2026}"""));
        Assert.True(r.Ok, r.Message);
        Assert.Equal("2026", c.Document!.State.Find(r.Data!["layer_id"]!.ToString())!.Params["text"]);
        Assert.False((await c.ExecuteAsync("add_text", J("""{"text":["a","b"]}"""))).Ok);
    }

    [Fact]
    public async Task Asking_what_the_ai_sees_runs_an_on_device_analysis()
    {
        var c = TestImages.Controller(out _, TestImages.SubjectOnBackground(160, 120));
        var r = await c.ExecuteAsync("analyze_image");
        Assert.True(r.Ok);
        var text = r.Data!["analysis"]!.ToString();
        Assert.Contains("size 160x120", text);
        Assert.False(c.Document!.CanUndo); // looking changes nothing
    }

    [Theory]
    [InlineData("png", "png", "image/png")]
    [InlineData("webp", "webp", "image/webp")]
    [InlineData("jpeg", "jpg", "image/jpeg")]
    public async Task Exporting_saves_a_real_image_file_in_the_chosen_format(string format, string ext, string mime)
    {
        var host = new MimeHost();
        var c = new EditorController(new CommandRegistry(), host);
        c.Attach(ImageDocument.FromImage(TestImages.Gradient(80, 60), "beach"));
        var r = await c.ExecuteAsync("export_image", new JsonObject { ["format"] = format, ["quality"] = 80 });
        Assert.True(r.Ok, r.Message);
        Assert.Equal($"exported 80x60 {ext.ToUpperInvariant()}", r.Message);
        var (name, bytes, type) = Assert.Single(host.Files);
        Assert.EndsWith("." + ext, name);
        Assert.Equal(mime, type);
        var decoded = Codec.Decode(bytes);
        Assert.Equal((80, 60), (decoded.Width, decoded.Height));
    }

    private sealed class MimeHost : IEditorHost
    {
        public List<(string name, byte[] bytes, string mime)> Files { get; } = [];
        public Exception? Fail { get; init; }
        public Task<bool> ConfirmAsync(string title, string message) => Task.FromResult(true);
        public Task<string> SaveExportAsync(byte[] bytes, string fileName, string mimeType)
        {
            if (Fail is not null) throw Fail;
            Files.Add((fileName, bytes, mimeType));
            return Task.FromResult("/storage/emulated/0/Pictures/Lumikeep/" + fileName);
        }
    }

    [Fact]
    public async Task A_full_storage_during_export_is_reported_and_the_editor_stays_usable()
    {
        var c = new EditorController(new CommandRegistry(), new MimeHost { Fail = new IOException("No space left on device") });
        c.Attach(ImageDocument.FromImage(TestImages.Gradient(), "beach"));
        var r = await c.ExecuteAsync("export_image");
        Assert.False(r.Ok);
        Assert.Equal("edit failed: IOException", r.Message);
        Assert.False(c.IsBusy);
        Assert.True((await c.ExecuteAsync("adjust_brightness", J("""{"amount":0.1}"""))).Ok);
    }

    [Fact]
    public async Task The_exported_file_name_never_includes_the_device_folder()
    {
        var c = new EditorController(new CommandRegistry(), new MimeHost());
        c.Attach(ImageDocument.FromImage(TestImages.Gradient(), "beach"));
        var r = await c.ExecuteAsync("export_image", J("""{"format":"png"}"""));
        Assert.DoesNotContain("/", r.Data!["file"]!.ToString());
    }

    [Fact]
    public async Task Pressing_stop_before_a_slow_edit_starts_leaves_the_photo_unchanged()
    {
        var c = TestImages.Controller(out _);
        var before = c.Document!.State;
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var r = await c.ExecuteAsync("apply_style", J("""{"style":"oil_painting"}"""), CommandOrigin.User, stop.Token);
        Assert.Equal("cancelled", r.Message);
        Assert.Same(before, c.Document.State);
        Assert.False(c.IsBusy);
    }

    [Fact]
    public async Task Keeping_the_ai_changes_ends_the_review()
    {
        var c = TestImages.Controller(out _);
        c.BeginReview();
        await c.ExecuteAsync("adjust_brightness", J("""{"amount":0.3}"""), CommandOrigin.Ai);
        Assert.True(c.HasPendingReview);
        c.AcceptReview();
        Assert.False(c.HasPendingReview);
        c.RejectReview(); // nothing to reject after keeping
        Assert.True(c.Document!.CanUndo);
    }

    [Fact]
    public async Task A_tool_added_to_the_catalog_without_an_editor_action_fails_safely()
    {
        var extra = new ToolDefinition("make_coffee", "Not an editor action.", []);
        var c = new EditorController(new CommandRegistry([.. ToolCatalog.All, extra]), new FakeHost());
        c.Attach(ImageDocument.FromImage(TestImages.Gradient()));
        var r = await c.ExecuteAsync("make_coffee");
        Assert.False(r.Ok);
        Assert.Equal("'make_coffee' is not implemented", r.Message);
    }
}
