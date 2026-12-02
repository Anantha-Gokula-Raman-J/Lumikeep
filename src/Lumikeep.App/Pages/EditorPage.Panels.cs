using Lumikeep.App.Controls;
using Lumikeep.Core.Engine;

namespace Lumikeep.App.Pages;

public sealed partial class EditorPage
{
    private string _region = "active";

    private View BuildPanel(ToolCategory c) => c switch
    {
        ToolCategory.Adjust => Scroll(AdjustPanel()),
        ToolCategory.Color => Scroll(ColorPanel()),
        ToolCategory.Effects => Scroll(EffectsPanel()),
        ToolCategory.Crop => Scroll(CropPanel()),
        ToolCategory.Smart => Scroll(SmartPanel()),
        ToolCategory.Layers => _layers,
        _ => _chat,
    };

    private static ScrollView Scroll(View content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Default };

    private View RegionPicker()
    {
        // Android shows Title in the picker dialog; WinUI renders it as a duplicate header, so only set it on Android.
        var picker = new Picker { Title = DeviceInfo.Platform == DevicePlatform.Android ? "Apply to" : null, ItemsSource = new[] { "Whole photo", "Subject only", "Background only" }, SelectedIndex = 0 };
        AutomationProperties.SetName(picker, "Apply to"); SemanticProperties.SetDescription(picker, "Apply to");
        picker.SelectedIndexChanged += (_, _) => _region = picker.SelectedIndex switch { 1 => "subject", 2 => "background", _ => "active" };
        var g = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)], ColumnSpacing = 8 };
        g.Add(new Label { Text = "Apply to", VerticalOptions = LayoutOptions.Center, Style = (Style)Application.Current!.Resources["Secondary"] });
        g.Add(picker, 1);
        return g;
    }

    private ValueSlider Amount(string label, string tool, string param = "amount", double min = -1, double max = 1) =>
        new(label, min, max, 0, async v => await Run(tool, Args((param, Math.Round(v, 3)), ("target", _region))));

    private View AdjustPanel() => new VerticalStackLayout
    {
        Spacing = 10,
        Children =
        {
            Kit.SectionTitle("Light"),
            RegionPicker(),
            Amount("Brightness", "adjust_brightness"),
            new ValueSlider("Exposure", -2, 2, 0, async v => await Run("adjust_exposure", Args(("stops", Math.Round(v, 2)), ("target", _region))),
                v => (v > 0 ? "+" : "") + v.ToString("0.0") + " EV"),
            Amount("Contrast", "adjust_contrast"),
            Amount("Highlights", "adjust_highlights"),
            Amount("Shadows", "adjust_shadows"),
        },
    };

    private View ColorPanel()
    {
        var grades = Ops.ColorGradePresets.Select(p =>
            (View)Kit.Chip(Pretty(p), async () => await Run("apply_color_grade", Args(("preset", p), ("intensity", 0.85), ("target", _region))), "grade_" + p));
        return new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Kit.Action("Auto enhance", async () => await Run("auto_enhance", Args(("strength", 0.8), ("target", _region))), primary: true),
                Kit.SectionTitle("Color"),
                RegionPicker(),
                Amount("Warmth", "adjust_warmth"),
                Amount("Tint", "adjust_tint"),
                Amount("Saturation", "adjust_saturation"),
                Amount("Vibrance", "adjust_vibrance"),
                Kit.SectionTitle("Looks"),
                Kit.ChipRow(grades),
            },
        };
    }

    private View EffectsPanel()
    {
        var styles = Ops.Styles.Select(s => (View)Kit.Chip(Pretty(s), async () =>
        {
            var r = await Run("apply_style", Args(("style", s), ("strength", 1.0)));
            if (r.Ok) ShowToast($"{Pretty(s)} added as a new layer. Lower its opacity in Layers to blend.");
        }, "style_" + s));

        var text = new Entry { Placeholder = "Your text", MaxLength = 120 };
        AutomationProperties.SetName(text, "Text to add"); SemanticProperties.SetDescription(text, "Text to add");
        text.AutomationId = "Text to add";
        var colorPicker = new Picker { ItemsSource = new[] { "White", "Black", "Yellow", "Red", "Blue" }, SelectedIndex = 0, Title = "Color", WidthRequest = 110 };
        var textRow = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)], ColumnSpacing = 8 };
        textRow.Add(SettingsPage.Field(text));
        textRow.Add(colorPicker, 1);

        return new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Kit.SectionTitle("Detail"),
                RegionPicker(),
                new ValueSlider("Sharpen", 0, 2, 0.6, async v => await Run("apply_sharpen", Args(("amount", Math.Round(v, 2)), ("target", _region))), v => v.ToString("0.0")),
                new ValueSlider("Blur", 0.5, 40, 6, async v => await Run("apply_blur", Args(("radius", Math.Round(v, 1)), ("target", _region))), v => v.ToString("0") + " px"),
                new ValueSlider("Reduce noise", 0, 1, 0.5, async v => await Run("reduce_noise", Args(("amount", Math.Round(v, 2)), ("target", _region))), v => Math.Round(v * 100) + "%"),
                new ValueSlider("Vignette", 0, 1, 0.4, async v => await Run("apply_vignette", Args(("amount", Math.Round(v, 2)))), v => Math.Round(v * 100) + "%"),
                Kit.SectionTitle("Artistic styles (on device)"),
                Kit.ChipRow(styles),
                Kit.SectionTitle("Text"),
                textRow,
                Kit.Action("Add text", async () =>
                {
                    if (string.IsNullOrWhiteSpace(text.Text)) { ShowToast("Type some text first."); return; }
                    var color = ((string)colorPicker.SelectedItem ?? "White").ToLowerInvariant();
                    var r = await Run("add_text", Args(("text", text.Text.Trim()), ("color", color)));
                    if (r.Ok) text.Text = "";
                }),
            },
        };
    }

    private View CropPanel()
    {
        var ratios = new[] { "1:1", "4:5", "3:2", "4:3", "16:9", "9:16" }
            .Select(r => (View)Kit.Chip(r, async () => await Run("crop_to_aspect", Args(("ratio", r))), "crop_" + r));
        var straighten = new ValueSlider("Straighten", -15, 15, 0, async v => await Run("rotate_image", Args(("degrees", Math.Round(v, 1)))), v => v.ToString("0.0") + "°");
        var buttons = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Children =
            {
                Spaced(Kit.Action("Rotate left", async () => await Run("rotate_image", Args(("degrees", -90))))),
                Spaced(Kit.Action("Rotate right", async () => await Run("rotate_image", Args(("degrees", 90))))),
                Spaced(Kit.Action("Flip horizontal", async () => await Run("flip_image", Args(("direction", "horizontal"))))),
                Spaced(Kit.Action("Flip vertical", async () => await Run("flip_image", Args(("direction", "vertical"))))),
            },
        };
        return new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Kit.SectionTitle("Crop to ratio"),
                Kit.ChipRow(ratios),
                Kit.SectionTitle("Rotate & flip"),
                buttons,
                straighten,
                Kit.SectionTitle("Size"),
                Kit.ChipRow(new[] { 0.5, 0.75 }.Select(k => (View)Kit.Chip($"{k * 100:0}%", async () =>
                {
                    var d = _controller.Document?.State;
                    if (d is null) return;
                    await Run("resize_image", Args(("width", Math.Max(16, (int)Math.Round(d.Width * k)))));
                }, $"resize_{k * 100:0}"))),
            },
        };
    }

    private View SmartPanel()
    {
        var bgColors = new (string label, string color)[] { ("White", "white"), ("Black", "black"), ("Sky", "sky"), ("Beige", "beige") };
        return new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Kit.Text("Smart tools run entirely on this device. Nothing is uploaded.", "Secondary"),
                Kit.SectionTitle("Subject"),
                new FlexLayout
                {
                    Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
                    Children =
                    {
                        Spaced(Kit.Action("Select subject", async () => { var r = await Run("segment_subject", null); if (r.Ok) ShowToast(r.Message + ". Use 'Apply to' in Adjust/Color to edit only it."); })),
                        Spaced(Kit.Action("Remove background", async () => await Run("remove_background", null), primary: true)),
                        Spaced(Kit.Action("Blur background", async () => await Run("replace_background", Args(("mode", "blur"), ("blur_radius", 18))))),
                    },
                },
                Kit.SectionTitle("New background"),
                Kit.ChipRow(bgColors.Select(b => (View)Kit.Chip(b.label, async () => await Run("replace_background", Args(("mode", "color"), ("color", b.color))), "bg_" + b.color))
                    .Append(Kit.Chip("Sunset gradient", async () => await Run("replace_background", Args(("mode", "gradient"), ("color", "#2B1E7A"), ("color2", "#F59E0B"))), "bg_gradient"))),
                Kit.SectionTitle("Erase"),
                Kit.Text("Remove a small object, spot or blemish by dragging a box over it.", "Secondary"),
                Kit.Action("Erase object…", () => SetSelectionMode(true)),
            },
        };
    }

    private static View Spaced(View v) { v.Margin = new Thickness(0, 0, 8, 8); FlexLayout.SetShrink(v, 0); return v; }

    private static string Pretty(string id)
    {
        var s = id.Replace('_', ' ');
        return char.ToUpperInvariant(s[0]) + s[1..];
    }
}
