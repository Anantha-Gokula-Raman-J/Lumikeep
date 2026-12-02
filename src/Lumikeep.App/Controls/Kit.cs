using System.Windows.Input;
using Lumikeep.App.Theme;
using Microsoft.Maui.Controls.Shapes;
using MauiPath = Microsoft.Maui.Controls.Shapes.Path;

namespace Lumikeep.App.Controls;

/// <summary>Round icon button drawn from a stroke path. Sets AutomationId/Name so QA and screen readers can find it.</summary>
public class IconButton : Border
{
    public static readonly BindableProperty IconProperty = BindableProperty.Create(nameof(Icon), typeof(string), typeof(IconButton), "",
        propertyChanged: (b, _, n) => ((IconButton)b)._path.Data = (Geometry?)new PathGeometryConverter().ConvertFromInvariantString((string)n));
    public static readonly BindableProperty CommandProperty = BindableProperty.Create(nameof(Command), typeof(ICommand), typeof(IconButton));
    public static readonly BindableProperty LabelProperty = BindableProperty.Create(nameof(Label), typeof(string), typeof(IconButton), "",
        propertyChanged: (b, _, n) => ((IconButton)b).ApplyLabel((string)n));
    public static readonly BindableProperty IsPrimaryProperty = BindableProperty.Create(nameof(IsPrimary), typeof(bool), typeof(IconButton), false,
        propertyChanged: (b, _, _) => ((IconButton)b).ApplyStyle());

    private readonly MauiPath _path;
    // A transparent real Button on top gives keyboard focus, TalkBack/Narrator semantics and a UIA Invoke pattern.
    private readonly Button _hit = new()
    {
        BackgroundColor = Colors.Transparent, BorderWidth = 0, Padding = 0, Text = "", CornerRadius = 22,
        MinimumHeightRequest = 0, MinimumWidthRequest = 0, HorizontalOptions = LayoutOptions.Fill, VerticalOptions = LayoutOptions.Fill,
    };
    public event EventHandler? Clicked;

    public string Icon { get => (string)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public bool IsPrimary { get => (bool)GetValue(IsPrimaryProperty); set => SetValue(IsPrimaryProperty, value); }

    public IconButton()
    {
        WidthRequest = 44;
        HeightRequest = 44;
        Padding = 0;
        StrokeThickness = 0;
        StrokeShape = new RoundRectangle { CornerRadius = 22 };
        BackgroundColor = Colors.Transparent;
        _path = new MauiPath
        {
            StrokeThickness = 1.8,
            StrokeLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Aspect = Stretch.Uniform,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            WidthRequest = 22,
            HeightRequest = 22,
        };
        ApplyStyle();
        _path.InputTransparent = true;
        Content = new Grid { Children = { _path, _hit } };
        _hit.Clicked += (_, _) => Invoke();
    }

    /// <summary>Icon size inside the round hit area (default 22).</summary>
    public double IconSize { get => _path.WidthRequest; set => _path.WidthRequest = _path.HeightRequest = value; }

    private void Invoke()
    {
        if (!IsEnabled) return;
        Clicked?.Invoke(this, EventArgs.Empty);
        if (Command?.CanExecute(null) == true) Command.Execute(null);
    }

    private void ApplyLabel(string label)
    {
        AutomationProperties.SetName(_hit, label);
        SemanticProperties.SetDescription(_hit, label);
        _hit.AutomationId = label;
        ToolTipProperties.SetText(_hit, label);
    }

    private void ApplyStyle()
    {
        if (IsPrimary)
        {
            Background = Tokens.BrandGradient;
            _path.Stroke = Colors.White;
        }
        else
        {
            Background = null;
            BackgroundColor = Colors.Transparent;
            _path.SetAppThemeColor(MauiPath.StrokeProperty, Tokens.Res("LightTextPrimary"), Tokens.Res("DarkTextPrimary"));
        }
    }

    protected override void OnPropertyChanged(string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (propertyName == nameof(IsEnabled)) { Opacity = IsEnabled ? 1 : 0.35; _hit.IsEnabled = IsEnabled; }
    }

    /// <summary>Overrides the stroke colour (e.g. on the always-dark canvas chrome).</summary>
    public IconButton WithStroke(Color c) { _path.Stroke = c; return this; }
}

/// <summary>Small factory helpers so code-built panels stay consistent with the tokens.</summary>
public static class Kit
{
    public static Label Text(string text, string? style = null, double? size = null)
    {
        var l = new Label { Text = text, LineBreakMode = LineBreakMode.WordWrap };
        if (style is not null && Application.Current!.Resources.TryGetValue(style, out var s)) l.Style = (Style)s;
        if (size is { } sz) l.FontSize = sz;
        return l;
    }

    public static Button Chip(string text, Action onClick, string? automation = null)
    {
        var b = new Button { Text = text, Style = (Style)Application.Current!.Resources["ChipButton"] };
        b.Clicked += (_, _) => onClick();
        AutomationProperties.SetName(b, automation ?? text); SemanticProperties.SetDescription(b, automation ?? text);
        b.AutomationId = automation ?? text;
        return b;
    }

    public static Button Action(string text, Action onClick, bool primary = false)
    {
        var b = new Button { Text = text };
        if (primary) b.Style = (Style)Application.Current!.Resources["PrimaryButton"];
        b.Clicked += (_, _) => onClick();
        AutomationProperties.SetName(b, text); SemanticProperties.SetDescription(b, text);
        b.AutomationId = text;
        return b;
    }

    /// <summary>Wraps children in a horizontally scrolling chip row.</summary>
    public static ScrollView ChipRow(IEnumerable<View> chips)
    {
        var row = new HorizontalStackLayout { Spacing = 8 };
        foreach (var c in chips) row.Children.Add(c);
        return new ScrollView { Orientation = ScrollOrientation.Horizontal, HorizontalScrollBarVisibility = ScrollBarVisibility.Never, Content = row };
    }

    /// <summary>Centres the view marked StyleId="column" and caps its width (fills on phones).</summary>
    public static void CenterColumn(ContentPage page, double max) =>
        page.SizeChanged += (_, _) =>
        {
            var col = page.GetVisualTreeDescendants().OfType<View>().FirstOrDefault(v => v.StyleId == "column");
            if (col is not null && page.Width > 0) col.WidthRequest = Math.Min(page.Width, max);
        };

    public static Label SectionTitle(string text) =>
        new() { Text = text.ToUpperInvariant(), Style = (Style)Application.Current!.Resources["Eyebrow"], Margin = new Thickness(0, 8, 0, 2) };
}

/// <summary>Label + value pill + slider + Apply. The slider resets to zero after applying, so edits stack like layers of adjustment.</summary>
public sealed class ValueSlider : VerticalStackLayout
{
    private readonly Slider _slider;
    private readonly Label _value;
    private readonly Button _apply;
    private readonly double _default;
    private readonly Func<double, string> _format;

    public double Value => _slider.Value;

    public ValueSlider(string label, double min, double max, double start, Func<double, Task> apply, Func<double, string>? format = null)
    {
        Spacing = 2;
        _default = start;
        _format = format ?? (v => (v > 0 ? "+" : "") + Math.Round(v * 100) + "");
        _value = new Label { Style = (Style)Application.Current!.Resources["Secondary"], HorizontalOptions = LayoutOptions.End, VerticalOptions = LayoutOptions.Center };
        _slider = new Slider { Minimum = min, Maximum = max, Value = start, VerticalOptions = LayoutOptions.Center };
        AutomationProperties.SetName(_slider, label); SemanticProperties.SetDescription(_slider, label);
        _slider.AutomationId = "slider_" + label;
        _apply = new Button { Text = "Apply", Padding = new Thickness(14, 4), MinimumHeightRequest = 36, FontSize = 13 };
        AutomationProperties.SetName(_apply, "Apply " + label); SemanticProperties.SetDescription(_apply, "Apply " + label);
        _apply.AutomationId = "Apply " + label;
        _apply.Clicked += async (_, _) =>
        {
            var v = _slider.Value;
            if (Math.Abs(v - _default) < 1e-6 && min < 0) return;
            await apply(v);
            if (min < 0) _slider.Value = _default;
        };
        _slider.ValueChanged += (_, e) => _value.Text = _format(e.NewValue);
        _value.Text = _format(start);

        var header = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)] };
        header.Add(new Label { Text = label, VerticalOptions = LayoutOptions.Center });
        header.Add(_value, 1);
        var row = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)], ColumnSpacing = 8 };
        row.Add(_slider);
        row.Add(_apply, 1);
        Children.Add(header);
        Children.Add(row);
    }
}

