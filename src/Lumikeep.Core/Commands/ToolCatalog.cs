using Lumikeep.Core.Engine;

namespace Lumikeep.Core.Commands;

/// <summary>Every command Lumikeep can run. One definition drives the AI tool schema, the UI and validation.</summary>
public static class ToolCatalog
{
    private static readonly string[] Regions = ["active", "subject", "background"];

    private static TargetParam Target(string desc = "Which pixels to edit.") => new("target", desc, Regions);
    private static TargetParam LayerTarget(string desc = "Layer to act on.") => new("layer_id", desc, ["active"]);
    private static NumberParam Amount(string desc, double def = 0.3) => new("amount", desc, -1, 1, def, Required: true);

    public static readonly IReadOnlyList<ToolDefinition> All =
    [
        // ---- Analysis (read-only) ----
        new("analyze_image", "analysis",
            "Re-run the on-device analysis of the current composite and return a text summary (exposure, colour, focus, subject, scene). Pixels never leave the device.",
            [], MutatesDocument: false),

        // ---- History ----
        new("undo", "history", "Undo the last edit.", [], MutatesDocument: true),
        new("redo", "history", "Redo the last undone edit.", [], MutatesDocument: true),

        // ---- Light & colour ----
        new("adjust_brightness", "adjust", "Brighten (+) or darken (-) the image. 0.15 is subtle, 0.4 is strong.", [Amount("Brightness change -1..1."), Target()]),
        new("adjust_exposure", "adjust", "Change exposure in photographic stops (+1 doubles the light).",
            [new NumberParam("stops", "Exposure change in stops.", -3, 3, 0.5, Required: true), Target()]),
        new("adjust_contrast", "adjust", "Increase (+) or decrease (-) contrast.", [Amount("Contrast change -1..1."), Target()]),
        new("adjust_highlights", "adjust", "Recover (-) or brighten (+) the highlights.", [Amount("Highlights change -1..1.", -0.3), Target()]),
        new("adjust_shadows", "adjust", "Lift (+) or deepen (-) the shadows.", [Amount("Shadows change -1..1."), Target()]),
        new("adjust_saturation", "color", "Increase (+) or decrease (-) colour saturation. -1 is black and white.", [Amount("Saturation change -1..1."), Target()]),
        new("adjust_vibrance", "color", "Boost (+) muted colours more than saturated ones; good for natural-looking colour.", [Amount("Vibrance change -1..1."), Target()]),
        new("adjust_warmth", "color", "Warm (+, more orange) or cool (-, more blue) the white balance.", [Amount("Warmth change -1..1.", 0.25), Target()]),
        new("adjust_tint", "color", "Shift tint toward magenta (+) or green (-).", [Amount("Tint change -1..1.", 0.1), Target()]),
        new("adjust_color_balance", "color", "Shift individual red, green and blue channels.",
            [new NumberParam("red", "Red shift -1..1.", -1, 1, 0), new NumberParam("green", "Green shift -1..1.", -1, 1, 0), new NumberParam("blue", "Blue shift -1..1.", -1, 1, 0), Target()]),
        new("apply_color_grade", "color", "Apply a colour grade preset.",
            [new EnumParam("preset", "Grade preset.", Ops.ColorGradePresets, Required: true), new NumberParam("intensity", "Strength 0..1.", 0, 1, 0.8), Target()]),
        new("auto_enhance", "color", "One-tap enhancement based on on-device statistics (levels, white balance, vibrance).",
            [new NumberParam("strength", "Strength 0..1.", 0, 1, 0.8), Target()]),

        // ---- Detail & effects ----
        new("apply_blur", "detail", "Blur pixels. For a portrait look use target 'background'.",
            [new NumberParam("radius", "Blur radius in pixels.", 0.5, 80, 8, Required: true), Target()]),
        new("apply_sharpen", "detail", "Sharpen details (unsharp mask).", [new NumberParam("amount", "Sharpen strength 0..3.", 0, 3, 0.8, Required: true), Target()]),
        new("reduce_noise", "detail", "Reduce noise/grain while keeping edges.", [new NumberParam("amount", "Strength 0..1.", 0, 1, 0.5, Required: true), Target()]),
        new("apply_vignette", "detail", "Darken the edges to draw the eye to the centre.",
            [new NumberParam("amount", "Strength 0..1.", 0, 1, 0.4, Required: true), new NumberParam("softness", "Edge softness 0.05..1.", 0.05, 1, 0.5)]),

        // ---- Geometry (applies to every layer) ----
        new("crop_image", "transform", "Crop to a rectangle given as fractions of the canvas (0..1).",
            [new NumberParam("x", "Left edge 0..1.", 0, 1, Required: true), new NumberParam("y", "Top edge 0..1.", 0, 1, Required: true),
             new NumberParam("width", "Width 0..1.", 0.01, 1, Required: true), new NumberParam("height", "Height 0..1.", 0.01, 1, Required: true)]),
        new("crop_to_aspect", "transform", "Centre-crop to an aspect ratio.",
            [new EnumParam("ratio", "Aspect ratio.", ["1:1", "4:5", "5:4", "3:2", "2:3", "4:3", "3:4", "16:9", "9:16"], Required: true)]),
        new("resize_image", "transform", "Resize the canvas. Give width in pixels; height keeps the aspect ratio unless given.",
            [new NumberParam("width", "New width in pixels.", 16, 8000, Integer: true, Required: true), new NumberParam("height", "New height in pixels (optional).", 16, 8000, Integer: true)]),
        new("rotate_image", "transform", "Rotate clockwise by degrees. 90/180/270 are lossless; small angles straighten (with a slight zoom).",
            [new NumberParam("degrees", "Clockwise degrees -360..360.", -360, 360, 90, Required: true)]),
        new("flip_image", "transform", "Mirror the image.", [new EnumParam("direction", "Flip direction.", ["horizontal", "vertical"], "horizontal", Required: true)]),

        // ---- Smart (on-device segmentation / inpainting / stylizer) ----
        new("segment_subject", "smart", "Detect the main subject on the device and store it as the current selection (used by target 'subject'/'background').", []),
        new("remove_background", "smart", "Cut out the subject onto a transparent background (the original is hidden, not deleted).", []),
        new("replace_background", "smart", "Keep the subject and replace the background.",
            [new EnumParam("mode", "Background type.", ["color", "gradient", "blur"], "blur", Required: true),
             new StringParam("color", "Colour for color/gradient mode (#RRGGBB or name).", 30, IsColor: true),
             new StringParam("color2", "Second colour for gradient mode.", 30, IsColor: true),
             new NumberParam("blur_radius", "Blur radius for blur mode.", 2, 80, 18)]),
        new("inpaint_region", "smart", "Erase an object inside a rectangle (fractions 0..1) and fill it from its surroundings.",
            [new NumberParam("x", "Left 0..1.", 0, 1, Required: true), new NumberParam("y", "Top 0..1.", 0, 1, Required: true),
             new NumberParam("width", "Width 0..1.", 0.005, 1, Required: true), new NumberParam("height", "Height 0..1.", 0.005, 1, Required: true)]),
        new("apply_style", "smart", "Create a stylized version as a new layer (the original stays below).",
            [new EnumParam("style", "Style.", Ops.Styles, Required: true), new NumberParam("strength", "Strength 0..1.", 0, 1, 1)]),

        // ---- Text ----
        new("add_text", "text", "Add a text layer.",
            [new StringParam("text", "The text to draw.", 120, Required: true),
             new NumberParam("x", "Horizontal centre 0..1.", 0, 1, 0.5), new NumberParam("y", "Vertical centre 0..1.", 0, 1, 0.85),
             new NumberParam("size", "Text height as a fraction of the shorter canvas side.", 0.02, 0.4, 0.08),
             new StringParam("color", "Text colour.", 30, "#FFFFFF", IsColor: true), new BoolParam("bold", "Bold text.", true), new BoolParam("shadow", "Drop shadow.", true)]),

        // ---- Layers ----
        new("add_layer", "layers", "Add a new layer above the active one.",
            [new EnumParam("kind", "Empty or solid colour.", ["empty", "color"], "empty"), new StringParam("color", "Fill colour for kind=color.", 30, IsColor: true), new StringParam("name", "Layer name.", 40)]),
        new("remove_layer", "layers", "Delete a layer. The original layer cannot be deleted (hide it instead).", [LayerTarget()], Destructive: true),
        new("duplicate_layer", "layers", "Duplicate a layer.", [LayerTarget()]),
        new("rename_layer", "layers", "Rename a layer.", [LayerTarget(), new StringParam("name", "New name.", 40, Required: true)]),
        new("set_layer_visibility", "layers", "Show or hide a layer.", [LayerTarget(), new BoolParam("visible", "Visible?", Required: true)]),
        new("set_layer_opacity", "layers", "Set layer opacity.", [LayerTarget(), new NumberParam("opacity", "Opacity 0..1.", 0, 1, Required: true)]),
        new("reorder_layer", "layers", "Move a layer in the stack.", [LayerTarget(), new EnumParam("direction", "Where to move it.", ["up", "down", "top", "bottom"], Required: true)]),
        new("select_layer", "layers", "Make a layer the active layer.", [new TargetParam("layer_id", "Layer to select.", [], null, Required: true)], MutatesDocument: false),

        // ---- Output ----
        new("export_image", "output", "Save the edited image to the device gallery/pictures folder.",
            [new EnumParam("format", "File format.", ["png", "jpeg", "webp"], "jpeg"), new NumberParam("quality", "Quality 1..100 (jpeg/webp).", 1, 100, 92, Integer: true)], MutatesDocument: false),
    ];

    public static readonly IReadOnlyDictionary<string, ToolDefinition> ByName = All.ToDictionary(t => t.Name);
}
