using System.Text.Json.Nodes;
using Lumikeep.App.Controls;
using Lumikeep.App.Theme;
using Lumikeep.Core.Commands;
using Lumikeep.Core.Document;
using Microsoft.Maui.Controls.Shapes;

namespace Lumikeep.App.Pages;

/// <summary>Layer stack (top first): select, show/hide, opacity, rename, duplicate, reorder, delete (never the original).</summary>
public sealed class LayersPanel : ContentView
{
    private readonly Func<string, JsonObject?, Task<CommandResult>> _run;
    private readonly VerticalStackLayout _list = new() { Spacing = 6 };
    private readonly VerticalStackLayout _activeTools = new() { Spacing = 8 };
    private int _renderedRevision = -1;

    public LayersPanel(Func<string, JsonObject?, Task<CommandResult>> run)
    {
        _run = run;
        var add = new IconButton { Icon = Icons.Plus, Label = "Add layer" };
        add.Clicked += async (_, _) => await _run("add_layer", EditorPage.Args(("kind", "empty")));
        var header = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)] };
        header.Add(new Label { Text = "Layers", Style = (Style)Application.Current!.Resources["H3"], VerticalOptions = LayoutOptions.Center });
        header.Add(add, 1);
        Content = new ScrollView
        {
            Content = new VerticalStackLayout { Spacing = 10, Padding = new Thickness(16, 12), Children = { header, _list, _activeTools } },
        };
        Tokens.Bind(this, BackgroundColorProperty, "BackgroundSurface");
    }

    private static EditorController Controller => App.Services.Controller;

    public void Refresh()
    {
        var doc = Controller.Document;
        if (doc is null) return;
        if (doc.Revision == _renderedRevision) return;
        _renderedRevision = doc.Revision;
        var s = doc.State;
        _list.Children.Clear();
        for (int i = s.Layers.Count - 1; i >= 0; i--) _list.Children.Add(Row(s, s.Layers[i]));
        BuildActiveTools(s);
    }

    private View Row(DocumentState s, Layer layer)
    {
        bool active = s.ActiveLayer?.Id == layer.Id;
        var eye = new IconButton { Icon = layer.Visible ? Icons.Eye : Icons.EyeOff, Label = (layer.Visible ? "Hide " : "Show ") + layer.Name, WidthRequest = 40, HeightRequest = 40, IconSize = 20 };
        eye.Clicked += async (_, _) => await _run("set_layer_visibility", EditorPage.Args(("layer_id", layer.Id), ("visible", !layer.Visible)));
        var name = new Label { Text = layer.Name, LineBreakMode = LineBreakMode.TailTruncation, FontFamily = active ? "OpenSansSemibold" : "OpenSansRegular" };
        string kind = layer.Kind switch
        {
            LayerKind.Original => "Original · protected",
            _ when layer.WorkingCopyOf is not null => "Your edits",
            LayerKind.Cutout => "Cut-out",
            LayerKind.Fill => "Fill",
            LayerKind.Text => "Text",
            LayerKind.Styled => "Style",
            _ => "Layer",
        };
        var meta = new Label { Text = $"{kind} · {Math.Round(layer.Opacity * 100)}%", FontSize = 12 };
        Tokens.Bind(meta, Label.TextColorProperty, "TextSecondary");
        var g = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)], ColumnSpacing = 6 };
        g.Add(eye);
        g.Add(new VerticalStackLayout { Spacing = 0, VerticalOptions = LayoutOptions.Center, Children = { name, meta } }, 1);
        var border = new Border
        {
            StrokeShape = new RoundRectangle { CornerRadius = 10 }, StrokeThickness = active ? 1.5 : 1, Padding = new Thickness(4, 4, 12, 4), Content = g,
            Stroke = active ? Tokens.Brand : Tokens.Res(Tokens.IsDark ? "DarkBorder" : "LightBorder"),
            BackgroundColor = active ? Tokens.Brand.WithAlpha(0.10f) : Colors.Transparent,
            Opacity = layer.Visible ? 1 : 0.6,
        };
        AutomationProperties.SetName(border, "Layer " + layer.Name); SemanticProperties.SetDescription(border, "Layer " + layer.Name);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await _run("select_layer", EditorPage.Args(("layer_id", layer.Id)));
        border.GestureRecognizers.Add(tap);
        return border;
    }

    private void BuildActiveTools(DocumentState s)
    {
        _activeTools.Children.Clear();
        var layer = s.ActiveLayer;
        if (layer is null) return;
        _activeTools.Children.Add(Kit.SectionTitle("Selected: " + layer.Name));
        var opacity = new Slider { Minimum = 0, Maximum = 1, Value = layer.Opacity };
        AutomationProperties.SetName(opacity, "Layer opacity"); SemanticProperties.SetDescription(opacity, "Layer opacity");
        opacity.DragCompleted += async (_, _) => await _run("set_layer_opacity", EditorPage.Args(("layer_id", layer.Id), ("opacity", Math.Round(opacity.Value, 2))));
        var og = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)], ColumnSpacing = 8 };
        og.Add(new Label { Text = "Opacity", VerticalOptions = LayoutOptions.Center });
        og.Add(opacity, 1);
        _activeTools.Children.Add(og);

        var row = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        void Add(View v) { v.Margin = new Thickness(0, 0, 8, 8); FlexLayout.SetShrink(v, 0); row.Children.Add(v); }
        Add(Kit.Chip("Duplicate", async () => await _run("duplicate_layer", EditorPage.Args(("layer_id", layer.Id)))));
        if (!layer.IsOriginal) // the original stays at the bottom of the stack
        {
            Add(Kit.Chip("Move up", async () => await _run("reorder_layer", EditorPage.Args(("layer_id", layer.Id), ("direction", "up")))));
            Add(Kit.Chip("Move down", async () => await _run("reorder_layer", EditorPage.Args(("layer_id", layer.Id), ("direction", "down")))));
        }
        Add(Kit.Chip("Rename", async () =>
        {
            var page = Application.Current?.Windows.FirstOrDefault()?.Page;
            var name = page is null ? null : await page.DisplayPromptAsync("Rename layer", "New name", initialValue: layer.Name, maxLength: 40);
            if (!string.IsNullOrWhiteSpace(name)) await _run("rename_layer", EditorPage.Args(("layer_id", layer.Id), ("name", name.Trim())));
        }));
        if (!layer.IsOriginal && s.Layers.Count > 1)
            Add(Kit.Chip("Delete", async () => await _run("remove_layer", EditorPage.Args(("layer_id", layer.Id))), "Delete layer"));
        _activeTools.Children.Add(row);
        if (layer.IsOriginal)
            _activeTools.Children.Add(Kit.Text("The original is never modified. Edits go to an \"Edits\" layer above it, so you can always compare or start over.", "Secondary"));
    }
}
