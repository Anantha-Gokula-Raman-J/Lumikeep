using System.Text.Json.Nodes;
using Lumikeep.Core.Commands;
using Lumikeep.Core.Document;
using Lumikeep.Core.Engine;

namespace Lumikeep.Core.Tests;

public class CommandTests
{
    private static JsonObject J(string json) => (JsonObject)JsonNode.Parse(json)!;
    private static readonly CommandRegistry Registry = new();

    private static DocumentState Doc() => ImageDocument.FromImage(TestImages.Gradient()).State;

    [Fact]
    public void Unknown_tool_param_type_and_range_are_rejected()
    {
        var d = Doc();
        Assert.Throws<ValidationException>(() => Registry.Validate("format_disk", null, d));
        Assert.Throws<ValidationException>(() => Registry.Validate("adjust_brightness", J("""{"amount":0.2,"evil":1}"""), d));
        Assert.Throws<ValidationException>(() => Registry.Validate("adjust_brightness", J("""{"amount":"lots"}"""), d));
        Assert.Throws<ValidationException>(() => Registry.Validate("adjust_brightness", J("""{"amount":5}"""), d));
        Assert.Throws<ValidationException>(() => Registry.Validate("adjust_brightness", J("{}"), d));
        Assert.Throws<ValidationException>(() => Registry.Validate("apply_color_grade", J("""{"preset":"rm -rf"}"""), d));
    }

    [Fact]
    public void Numeric_strings_are_coerced_and_defaults_applied()
    {
        var c = Registry.Validate("rotate_image", J("""{"degrees":"90"}"""), Doc());
        Assert.Equal(90.0, c.Num("degrees"));
        var b = Registry.Validate("apply_blur", J("""{"radius":3}"""), Doc());
        Assert.Equal("active", b.Str("target"));
    }

    [Fact]
    public void Layer_aliases_map_to_target_and_ids_must_exist()
    {
        var d = Doc();
        var id = d.Layers[0].Id;
        var c = Registry.Validate("apply_blur", J($$"""{"radius":3,"layer_id":"{{id}}"}"""), d);
        Assert.Equal(id, c.Str("target"));
        Assert.Throws<ValidationException>(() => Registry.Validate("apply_blur", J("""{"radius":3,"target":"layer_nope"}"""), d));
    }

    [Fact]
    public void Original_layer_is_protected_and_rects_must_fit()
    {
        var d = Doc();
        Assert.Throws<ValidationException>(() => Registry.Validate("remove_layer", J($$"""{"layer_id":"{{d.Layers[0].Id}}"}"""), d));
        Assert.Throws<ValidationException>(() => Registry.Validate("crop_image", J("""{"x":0.5,"y":0,"width":0.8,"height":1}"""), d));
        Assert.Throws<ValidationException>(() => Registry.Validate("replace_background", J("""{"mode":"gradient","color":"red"}"""), d));
    }

    [Fact]
    public void Every_tool_exports_a_strict_schema()
    {
        foreach (var t in ToolCatalog.All)
        {
            var schema = t.ToOpenAiTool();
            Assert.False(schema["function"]!["parameters"]!["additionalProperties"]!.GetValue<bool>());
        }
        Assert.Equal(ToolCatalog.All.Count, ToolCatalog.ByName.Count); // unique names
    }

    [Fact]
    public async Task Edits_on_the_original_go_to_one_working_copy_and_undo_in_one_step()
    {
        var c = TestImages.Controller(out _);
        var original = c.Document!.State.Original!;
        var originalPixels = (byte[])original.Raster.Pixels.Clone();

        var r1 = await c.ExecuteAsync("adjust_brightness", J("""{"amount":0.3}"""));
        Assert.True(r1.Ok, r1.Message);
        Assert.Equal(2, c.Document.State.Layers.Count);
        Assert.Equal(originalPixels, c.Document.State.Original!.Raster.Pixels);

        var r2 = await c.ExecuteAsync("adjust_contrast", J("""{"amount":0.3}"""));
        Assert.True(r2.Ok);
        Assert.Equal(2, c.Document.State.Layers.Count); // edits chain on the same copy

        Assert.True(c.Document.Undo());
        Assert.True(c.Document.Undo());
        Assert.Single(c.Document.State.Layers); // copy + first edit = one step
        Assert.False(c.Document.CanUndo);
    }

    [Fact]
    public async Task Region_edits_only_touch_the_background()
    {
        var c = TestImages.Controller(out _, TestImages.SubjectOnBackground(160, 120));
        var before = c.Document!.State.Original!.Raster;
        var r = await c.ExecuteAsync("adjust_brightness", J("""{"amount":-0.8,"target":"background"}"""));
        Assert.True(r.Ok, r.Message);
        var edited = c.Document.State.Layers.Last().Raster;
        Assert.True(edited[5, 5].R < before[5, 5].R - 50);           // background darkened
        Assert.InRange(Math.Abs(edited[80, 60].R - before[80, 60].R), 0, 12); // subject kept
        Assert.NotNull(c.Document.State.SubjectMask);
    }

    [Fact]
    public async Task Ai_destructive_commands_need_confirmation()
    {
        var c = TestImages.Controller(out var host);
        var add = await c.ExecuteAsync("add_layer", J("""{"kind":"color","color":"blue"}"""));
        var id = add.Data!["layer_id"]!.ToString();
        host.ConfirmAnswer = false;
        var denied = await c.ExecuteAsync("remove_layer", J($$"""{"layer_id":"{{id}}"}"""), CommandOrigin.Ai);
        Assert.False(denied.Ok);
        Assert.Equal(2, c.Document!.State.Layers.Count);
        host.ConfirmAnswer = true;
        var ok = await c.ExecuteAsync("remove_layer", J($$"""{"layer_id":"{{id}}"}"""), CommandOrigin.Ai);
        Assert.True(ok.Ok);
        Assert.Equal(2, host.ConfirmCalls);
    }

    [Fact]
    public async Task Geometry_applies_to_every_layer()
    {
        var c = TestImages.Controller(out _, TestImages.Gradient(64, 48));
        await c.ExecuteAsync("add_text", J("""{"text":"Hi"}"""));
        var r = await c.ExecuteAsync("rotate_image", J("""{"degrees":90}"""));
        Assert.True(r.Ok);
        Assert.All(c.Document!.State.Layers, l => Assert.Equal((48, 64), (l.Raster.Width, l.Raster.Height)));
        Assert.Equal((48, 64), (c.Document.State.Width, c.Document.State.Height));
    }

    [Fact]
    public async Task Remove_and_replace_background_hide_but_keep_the_original()
    {
        var c = TestImages.Controller(out _, TestImages.SubjectOnBackground(160, 120));
        var r = await c.ExecuteAsync("replace_background", J("""{"mode":"color","color":"white"}"""));
        Assert.True(r.Ok, r.Message);
        var s = c.Document!.State;
        Assert.False(s.Original!.Visible);
        Assert.Contains(s.Layers, l => l.Kind == LayerKind.Cutout);
        Assert.Contains(s.Layers, l => l.Kind == LayerKind.Fill);
        var composite = Ops.Composite(s.Width, s.Height, EditorController.Inputs(s));
        Assert.True(composite[3, 3].R > 240 && composite[3, 3].B > 240); // white background
        Assert.True(composite[80, 60].R > 150 && composite[80, 60].G < 90); // red subject kept
    }

    [Fact]
    public async Task Review_reject_restores_and_is_itself_undoable()
    {
        var c = TestImages.Controller(out _);
        var before = c.Document!.State;
        c.BeginReview();
        await c.ExecuteAsync("apply_color_grade", J("""{"preset":"mono"}"""), CommandOrigin.Ai);
        Assert.True(c.HasPendingReview);
        c.RejectReview();
        Assert.Same(before, c.Document.State);
        Assert.True(c.Document.Undo()); // undo the rejection
        Assert.NotSame(before, c.Document.State);
    }

    [Fact]
    public async Task Export_reports_a_bare_file_name()
    {
        var c = TestImages.Controller(out var host);
        var r = await c.ExecuteAsync("export_image", J("""{"format":"png"}"""));
        Assert.True(r.Ok, r.Message);
        var file = r.Data!["file"]!.ToString();
        Assert.DoesNotContain("/", file);
        Assert.DoesNotContain("\\", file);
        Assert.Single(host.Saved);
    }

    [Fact]
    public async Task Busy_controller_refuses_a_second_command()
    {
        var c = TestImages.Controller(out _, Raster.Filled(1600, 1200, new Rgba(90, 90, 90)));
        var first = c.ExecuteAsync("apply_blur", J("""{"radius":40}"""));
        var second = await c.ExecuteAsync("adjust_brightness", J("""{"amount":0.1}"""));
        await first;
        Assert.False(second.Ok);
        Assert.StartsWith("busy", second.Message);
    }

    [Fact]
    public async Task Whole_photo_edit_after_background_replace_changes_subject_and_background()
    {
        var c = TestImages.Controller(out _, TestImages.SubjectOnBackground(160, 120));
        await c.ExecuteAsync("replace_background", J("""{"mode":"color","color":"#808080"}"""));
        var bgBefore = c.Document!.State.Layers.First(l => l.Kind == LayerKind.Fill).Raster;
        var r = await c.ExecuteAsync("apply_color_grade", J("""{"preset":"warm","intensity":1}"""), CommandOrigin.Ai);
        Assert.True(r.Ok, r.Message);
        Assert.Contains("'Subject'", r.Message);
        Assert.Contains("'Background'", r.Message);
        var bgAfter = c.Document.State.Layers.First(l => l.Kind == LayerKind.Fill).Raster;
        Assert.True(bgAfter[3, 3].R > bgBefore[3, 3].R + 5, "background was graded too");
        Assert.True(c.Document.Undo()); // one undo step for both layers
        Assert.Same(bgBefore, c.Document.State.Layers.First(l => l.Kind == LayerKind.Fill).Raster);
    }

    [Fact]
    public async Task Style_adds_a_layer_and_keeps_the_photo()
    {
        var c = TestImages.Controller(out _);
        var r = await c.ExecuteAsync("apply_style", J("""{"style":"watercolor"}"""));
        Assert.True(r.Ok, r.Message);
        Assert.Equal(LayerKind.Styled, c.Document!.State.Layers.Last().Kind);
        Assert.True(c.Document.State.Original!.Visible);
    }
}
