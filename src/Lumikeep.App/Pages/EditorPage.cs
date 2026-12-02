using System.Text.Json.Nodes;
using Lumikeep.App.Controls;
using Lumikeep.App.Theme;
using Lumikeep.Core.Commands;
using Lumikeep.Core.Engine;
using Microsoft.Maui.Controls.Shapes;

namespace Lumikeep.App.Pages;

/// <summary>Editor tool groups in dock order. The assistant comes first: describing the change is the main way to edit.</summary>
public enum ToolCategory { Ai, Adjust, Color, Effects, Crop, Smart, Layers }

/// <summary>
/// The editing workspace. Phone (&lt; 900 px): top bar, canvas, sliding tool panel, 7-item dock.
/// Desktop: top bar, tool rail + panel on the left, canvas in the middle, layers + AI chat on the right.
/// Every control issues the same validated commands as the AI, so manual and AI edits share one history.
/// </summary>
public sealed partial class EditorPage : ContentPage
{
    private const double WideBreakpoint = 900;
    private readonly EditorController _controller = App.Services.Controller;
    private readonly PhotoCanvas _canvas = new();
    private readonly Grid _root = new();
    private readonly Grid _topBar;
    private readonly Grid _canvasHost;
    private readonly Border _panelHost;
    private readonly ContentView _panelContent = new();
    private readonly Grid _dock;
    private readonly VerticalStackLayout _rail;
    private readonly Dictionary<ToolCategory, View> _panels = new();
    private readonly Dictionary<ToolCategory, Border> _dockItems = new();
    private readonly Dictionary<ToolCategory, Border> _railItems = new();
    private readonly LayersPanel _layers;
    private readonly ChatPanel _chat;
    private readonly Label _title = new() { FontFamily = "OpenSansSemibold", LineBreakMode = LineBreakMode.TailTruncation, VerticalOptions = LayoutOptions.Center };
    private readonly Label _subtitle = new() { FontSize = 12, VerticalOptions = LayoutOptions.Center };
    private readonly IconButton _undo, _redo;
    private readonly Border _busyPill;
    private readonly Label _toast = new() { TextColor = Colors.White, FontSize = 13, HorizontalTextAlignment = TextAlignment.Center };
    private readonly Border _toastHost;
    private readonly Border _selectionBanner;
    private ToolCategory? _active = ToolCategory.Ai;
    private bool? _wide;
    private bool _rendering, _dirty;
    private Raster? _lastOriginal;
    private CancellationTokenSource? _toastCts;

    public EditorPage()
    {
        Shell.SetNavBarIsVisible(this, false);
        Shell.SetBackButtonBehavior(this, new BackButtonBehavior { IsVisible = false, IsEnabled = false });
        Title = "Editor";
        // Selected-tab colours are picked in code; re-pick them when the system theme changes.
        Application.Current!.RequestedThemeChanged += (_, _) => MainThread.BeginInvokeOnMainThread(PaintTabs);
        _layers = new LayersPanel(Run);
        _chat = new ChatPanel();

        // ---- top bar ----
        var back = new IconButton { Icon = Icons.Back, Label = "Back" };
        back.Clicked += async (_, _) => await GoBackAsync();
        _undo = new IconButton { Icon = Icons.UndoArc, Label = "Undo" };
        _undo.Clicked += async (_, _) => await Run("undo", null);
        _redo = new IconButton { Icon = Icons.RedoArc, Label = "Redo" };
        _redo.Clicked += async (_, _) => await Run("redo", null);
        var save = new IconButton { Icon = Icons.Save, Label = "Save project" };
        save.Clicked += async (_, _) => await SaveProjectAsync();
        var export = new IconButton { Icon = Icons.Export, Label = "Export", IsPrimary = true };
        export.Clicked += async (_, _) => await ExportAsync();
        var titles = new VerticalStackLayout { Spacing = 0, VerticalOptions = LayoutOptions.Center, Children = { _title, _subtitle } };
        Tokens.Bind(_subtitle, Label.TextColorProperty, "TextSecondary");
        _topBar = new Grid
        {
            Padding = new Thickness(6, 4, 12, 4),
            ColumnSpacing = 2,
            ColumnDefinitions =
            [
                new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto),
            ],
        };
        Tokens.Bind(_topBar, BackgroundColorProperty, "BackgroundSurface");
        _topBar.Add(back, 0);
        _topBar.Add(titles, 1);
        _topBar.Add(_undo, 2);
        _topBar.Add(_redo, 3);
        _topBar.Add(save, 4);
        _topBar.Add(export, 5);

        // ---- canvas + floating chrome ----
        _canvas.SelectionCompleted += async (_, r) => await OnEraseSelectionAsync(r);
        var zoomOut = new IconButton { Icon = Icons.ZoomOut, Label = "Zoom out" }.WithStroke(Colors.White);
        zoomOut.Clicked += (_, _) => _canvas.ZoomBy(1 / 1.4f);
        var fit = new IconButton { Icon = Icons.ZoomFit, Label = "Fit to screen" }.WithStroke(Colors.White);
        fit.Clicked += (_, _) => _canvas.Fit();
        var zoomIn = new IconButton { Icon = Icons.ZoomIn, Label = "Zoom in" }.WithStroke(Colors.White);
        zoomIn.Clicked += (_, _) => _canvas.ZoomBy(1.4f);
        var compare = new IconButton { Icon = Icons.Compare, Label = "Compare with original" }.WithStroke(Colors.White);
        compare.Clicked += (_, _) => ToggleCompare();
        var pill = new Border
        {
            StrokeThickness = 0, BackgroundColor = Color.FromArgb("#B3141416"), StrokeShape = new RoundRectangle { CornerRadius = 24 },
            Padding = new Thickness(4, 0), HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.End, Margin = new Thickness(0, 0, 0, 12),
            Content = new HorizontalStackLayout { Spacing = 0, Children = { zoomOut, fit, zoomIn, compare } },
        };
        _busyPill = new Border
        {
            StrokeThickness = 0, BackgroundColor = Color.FromArgb("#CC141416"), StrokeShape = new RoundRectangle { CornerRadius = 18 },
            Padding = new Thickness(14, 8), HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Start, Margin = new Thickness(0, 12, 0, 0), IsVisible = false,
            Content = new HorizontalStackLayout
            {
                Spacing = 8,
                Children = { new ActivityIndicator { IsRunning = true, WidthRequest = 18, HeightRequest = 18, Color = Tokens.BrandAlt }, new Label { Text = "Working on device…", TextColor = Colors.White, FontSize = 13, VerticalOptions = LayoutOptions.Center } },
            },
        };
        _toastHost = new Border
        {
            StrokeThickness = 0, BackgroundColor = Color.FromArgb("#E6141416"), StrokeShape = new RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(14, 10), HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.End, Margin = new Thickness(16, 0, 16, 72),
            IsVisible = false, Content = _toast, MaximumWidthRequest = 520,
        };
        var cancelSel = new Button { Text = "Cancel", Padding = new Thickness(12, 4), MinimumHeightRequest = 34, FontSize = 13, BackgroundColor = Color.FromArgb("#33FFFFFF"), TextColor = Colors.White };
        cancelSel.Clicked += (_, _) => SetSelectionMode(false);
        _selectionBanner = new Border
        {
            StrokeThickness = 0, BackgroundColor = Tokens.Brand, StrokeShape = new RoundRectangle { CornerRadius = 12 }, IsVisible = false,
            Padding = new Thickness(14, 6), HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Start, Margin = new Thickness(12, 12, 12, 0),
            Content = new HorizontalStackLayout { Spacing = 10, Children = { new Label { Text = "Drag over the object to erase", TextColor = Colors.White, VerticalOptions = LayoutOptions.Center }, cancelSel } },
        };
        _canvasHost = new Grid { BackgroundColor = Tokens.Res("CanvasBackdrop") };
        _canvasHost.Add(_canvas);
        _canvasHost.Add(pill);
        _canvasHost.Add(_busyPill);
        _canvasHost.Add(_selectionBanner);
        _canvasHost.Add(_toastHost);

        // ---- panels ----
        foreach (var c in Enum.GetValues<ToolCategory>()) _panels[c] = BuildPanel(c);
        _panelHost = new Border { StrokeThickness = 0, Padding = new Thickness(16, 12), Content = _panelContent };
        Tokens.Bind(_panelHost, BackgroundColorProperty, "BackgroundSurface");

        // ---- dock (phone) and rail (desktop) ----
        _dock = new Grid { Padding = new Thickness(4, 2, 4, 6) };
        Tokens.Bind(_dock, BackgroundColorProperty, "BackgroundSurface");
        int col = 0;
        foreach (var c in Enum.GetValues<ToolCategory>())
        {
            _dock.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var item = DockItem(c, compact: true);
            _dockItems[c] = item;
            _dock.Add(item, col++);
        }
        _rail = new VerticalStackLayout { Spacing = 4, Padding = new Thickness(6, 10) };
        Tokens.Bind(_rail, BackgroundColorProperty, "BackgroundSurface");
        foreach (var c in new[] { ToolCategory.Adjust, ToolCategory.Color, ToolCategory.Effects, ToolCategory.Crop, ToolCategory.Smart })
        {
            var item = DockItem(c, compact: false);
            _railItems[c] = item;
            _rail.Children.Add(item);
        }

        Content = _root;
        SizeChanged += (_, _) => ApplyLayout();
        _controller.DocumentChanged += OnDocumentChanged;
        _controller.BusyChanged += OnBusyChanged;
        _chat.ToastRequested += (_, msg) => ShowToast(msg);
    }

    // ---------------- lifecycle ----------------

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_controller.Document is null) { _ = Shell.Current.GoToAsync(".."); return; }
        _chat.Refresh();
        _layers.Refresh();
        ApplyLayout();
        RefreshChrome();
        RequestRender();
    }

    protected override bool OnBackButtonPressed()
    {
        if (_canvas.SelectionMode) { SetSelectionMode(false); return true; }
        _ = GoBackAsync();
        return true;
    }

    private async Task GoBackAsync()
    {
        var doc = _controller.Document;
        if (doc is not null && doc.CanUndo)
        {
            try { await App.Services.Projects.SaveAsync(doc); } catch { /* best effort autosave */ }
        }
        await Shell.Current.GoToAsync("..");
    }

    // ---------------- layout ----------------

    private void ApplyLayout()
    {
        if (Width <= 0) return;
        bool wide = Width >= WideBreakpoint;
        if (_wide == wide) { UpdatePanelHeight(); return; }
        _wide = wide;
        _root.Children.Clear();
        _root.RowDefinitions.Clear();
        _root.ColumnDefinitions.Clear();
        _panelContent.Content = null;
        foreach (var v in new View[] { _topBar, _canvasHost, _panelHost, _dock, _rail, _layers, _chat }) Detach(v);

        if (wide)
        {
            if (_active is ToolCategory.Layers or ToolCategory.Ai or null) _active = ToolCategory.Adjust;
            _root.RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star)];
            _root.ColumnDefinitions = [new ColumnDefinition(84), new ColumnDefinition(320), new ColumnDefinition(GridLength.Star), new ColumnDefinition(400)];
            _root.Add(_topBar, 0, 0);
            Grid.SetColumnSpan(_topBar, 4);
            _root.Add(_rail, 0, 1);
            _panelHost.HeightRequest = -1;
            _root.Add(_panelHost, 1, 1);
            _root.Add(_canvasHost, 2, 1);
            var right = new Grid { RowDefinitions = [new RowDefinition(new GridLength(2, GridUnitType.Star)), new RowDefinition(new GridLength(3, GridUnitType.Star))], RowSpacing = 1 };
            Tokens.Bind(right, BackgroundColorProperty, "Border");
            right.Add(_layers, 0, 0);
            right.Add(_chat, 0, 1);
            _root.Add(right, 3, 1);
            _layers.IsVisible = _chat.IsVisible = true;
        }
        else
        {
            _root.RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)];
            _root.ColumnDefinitions = [new ColumnDefinition(GridLength.Star)];
            _root.Add(_topBar, 0, 0);
            _root.Add(_canvasHost, 0, 1);
            _root.Add(_panelHost, 0, 2);
            _root.Add(_dock, 0, 3);
        }
        ShowCategory(_active, force: true);
    }

    private static void Detach(View v)
    {
        switch (v.Parent)
        {
            case Layout l: l.Children.Remove(v); break;
            case ContentView cv: cv.Content = null; break;
            case Border b: b.Content = null; break;
            case ScrollView sv: sv.Content = null; break;
        }
    }

    private void UpdatePanelHeight()
    {
        if (_wide == false) _panelHost.HeightRequest = _active is null ? 0 : Math.Round(Height * (_active == ToolCategory.Ai ? 0.5 : 0.36));
    }

    private Border DockItem(ToolCategory c, bool compact)
    {
        var (icon, label) = c switch
        {
            ToolCategory.Adjust => (Icons.Sliders, "Adjust"),
            ToolCategory.Color => (Icons.Palette, "Color"),
            ToolCategory.Effects => (Icons.Wand, "Effects"),
            ToolCategory.Crop => (Icons.Crop, "Crop"),
            ToolCategory.Smart => (Icons.Cutout, "Smart"),
            ToolCategory.Layers => (Icons.Layers, "Layers"),
            _ => (Icons.Sparkle, "AI"),
        };
        var path = new Microsoft.Maui.Controls.Shapes.Path
        {
            Data = (Geometry?)new PathGeometryConverter().ConvertFromInvariantString(icon), StrokeThickness = 1.8, Aspect = Stretch.Uniform,
            WidthRequest = 20, HeightRequest = 20, HorizontalOptions = LayoutOptions.Center, StrokeLineJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round,
        };
        var text = new Label { Text = label, FontSize = 11, HorizontalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.NoWrap };
        var border = new Border
        {
            StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 10 }, Padding = new Thickness(2, 6),
            Content = new VerticalStackLayout { Spacing = 3, Children = { path, text } }, BackgroundColor = Colors.Transparent,
        };
        AutomationProperties.SetName(border, label); SemanticProperties.SetDescription(border, label);
        border.AutomationId = "tab_" + label;
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => ShowCategory(_active == c && _wide == false ? null : c);
        border.GestureRecognizers.Add(tap);
        border.BindingContext = (path, text);
        return border;
    }

    private void ShowCategory(ToolCategory? c, bool force = false)
    {
        if (!force && _active == c) return;
        _active = c;
        var panel = c is null ? null : _panels[c.Value];
        if (panel is not null && panel.Parent != _panelContent) Detach(panel);
        _panelContent.Content = panel;
        _panelHost.IsVisible = c is not null || _wide == true;
        if (_wide == false && c is ToolCategory.Layers) _layers.Refresh();
        if (c is ToolCategory.Ai) _chat.FocusComposer();
        UpdatePanelHeight();
        PaintTabs();
    }

    /// <summary>Tints the selected tab; also run when the system theme changes, since these colours are picked in code.</summary>
    private void PaintTabs()
    {
        foreach (var (cat, item) in _dockItems.Concat(_railItems))
        {
            bool on = cat == _active;
            var (path, text) = ((Microsoft.Maui.Controls.Shapes.Path, Label))item.BindingContext;
            item.BackgroundColor = on ? Tokens.Res(Tokens.IsDark ? "DarkBrandMuted" : "LightBrandMuted") : Colors.Transparent;
            if (on) { path.Stroke = Tokens.BrandText; text.TextColor = Tokens.BrandText; }
            else
            {
                path.SetAppThemeColor(Microsoft.Maui.Controls.Shapes.Path.StrokeProperty, Tokens.Res("LightTextSecondary"), Tokens.Res("DarkTextSecondary"));
                Tokens.Bind(text, Label.TextColorProperty, "TextSecondary");
            }
        }
    }

    public void OpenAi()
    {
        if (_wide == false) ShowCategory(ToolCategory.Ai);
    }

    // ---------------- rendering ----------------

    private void OnDocumentChanged(object? sender, EventArgs e)
    {
        if (_controller.Document is null) return;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            RefreshChrome();
            _layers.Refresh();
            RequestRender();
        });
    }

    private void OnBusyChanged(object? sender, EventArgs e) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _busyPill.IsVisible = _controller.IsBusy;
            RefreshChrome();
        });

    private void RefreshChrome()
    {
        var doc = _controller.Document;
        if (doc is null) return;
        _title.Text = doc.State.Name;
        _subtitle.Text = $"{doc.State.Width} × {doc.State.Height} · {doc.State.Layers.Count} layer{(doc.State.Layers.Count == 1 ? "" : "s")}";
        _undo.IsEnabled = doc.CanUndo && !_controller.IsBusy;
        _redo.IsEnabled = doc.CanRedo && !_controller.IsBusy;
        _chat.RefreshReview();
    }

    private async void RequestRender()
    {
        if (_rendering) { _dirty = true; return; }
        _rendering = true;
        try
        {
            do
            {
                _dirty = false;
                int maxSide = _wide == true ? 2048 : 1600;
                var composite = await _controller.RenderCompositeAsync(maxSide);
                var original = _controller.OriginalRaster;
                if (!ReferenceEquals(original, _lastOriginal))
                {
                    _lastOriginal = original;
                    _canvas.SetCompareImage(original is null ? null : await Task.Run(() => Ops.FitWithin(original, maxSide)));
                }
                _canvas.SetImage(composite);
            } while (_dirty);
        }
        catch (Exception ex) { ShowToast("Preview failed: " + ex.Message); }
        finally { _rendering = false; }
    }

    private void ToggleCompare()
    {
        _canvas.ShowOriginal = !_canvas.ShowOriginal;
        _canvas.InvalidateSurface();
        ShowToast(_canvas.ShowOriginal ? "Showing the original. Tap compare again to return." : "Showing your edit.");
    }

    // ---------------- commands ----------------

    /// <summary>Runs a command through the controller (same path as the AI) and reports failures.</summary>
    internal async Task<CommandResult> Run(string name, JsonObject? args)
    {
        var result = await _controller.ExecuteAsync(name, args);
        if (!result.Ok && !result.Message.StartsWith("busy")) ShowToast(result.Message);
        return result;
    }

    internal static JsonObject Args(params (string key, JsonNode? value)[] kv)
    {
        var o = new JsonObject();
        foreach (var (k, v) in kv) o[k] = v;
        return o;
    }

    private async Task SaveProjectAsync()
    {
        var doc = _controller.Document;
        if (doc is null) return;
        try
        {
            await App.Services.Projects.SaveAsync(doc);
            ShowToast("Project saved privately on this device.");
        }
        catch (Exception ex) { ShowToast("Save failed: " + ex.Message); }
    }

    private async Task ExportAsync()
    {
        var choice = await DisplayActionSheetAsync("Export to Pictures/Lumikeep", "Cancel", null, "JPEG (smaller)", "PNG (lossless, keeps transparency)", "WebP");
        string? format = choice switch { "JPEG (smaller)" => "jpeg", "PNG (lossless, keeps transparency)" => "png", "WebP" => "webp", _ => null };
        if (format is null) return;
        var r = await Run("export_image", Args(("format", format)));
        if (r.Ok) ShowToast($"Saved {r.Data?["file"]} to Pictures/Lumikeep.");
    }

    internal void SetSelectionMode(bool on)
    {
        _canvas.SelectionMode = on;
        _selectionBanner.IsVisible = on;
        if (on && _wide == false) ShowCategory(null);
    }

    private async Task OnEraseSelectionAsync(Rect r)
    {
        SetSelectionMode(false);
        var res = await Run("inpaint_region", Args(("x", r.X), ("y", r.Y), ("width", Math.Max(0.005, r.Width)), ("height", Math.Max(0.005, r.Height))));
        if (res.Ok) ShowToast("Object erased on device. Undo if you don't like it.");
    }

    internal async void ShowToast(string message)
    {
        _toastCts?.Cancel();
        var cts = _toastCts = new CancellationTokenSource();
        _toast.Text = message;
        _toastHost.IsVisible = true;
        try { await Task.Delay(3200, cts.Token); _toastHost.IsVisible = false; }
        catch (TaskCanceledException) { }
    }
}
