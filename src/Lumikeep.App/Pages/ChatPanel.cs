using Lumikeep.App.Controls;
using Lumikeep.App.Theme;
using Lumikeep.Core.Ai;
using Microsoft.Maui.Controls.Shapes;

namespace Lumikeep.App.Pages;

/// <summary>
/// Conversational editing: header with mode, the message list (user, assistant, a step card for every local command,
/// errors), the review bar (keep or reject the whole AI turn), suggestions and the composer.
/// </summary>
public sealed class ChatPanel : ContentView
{
    private static readonly string[] Suggestions =
    [
        "Fix the lighting", "Make it warmer and brighter", "Blur the background", "Black and white, dramatic",
        "Remove the background", "Crop square", "Make it look cinematic", "Turn it into a watercolor",
    ];

    private readonly AssistantService _assistant = App.Services.Assistant;
    private readonly CollectionView _list;
    private readonly Entry _input = new() { Placeholder = "Describe an edit…", ReturnType = ReturnType.Send };
    private readonly IconButton _send = new() { Icon = Icons.Send, Label = "Send", IsPrimary = true };
    private readonly IconButton _stop = new() { Icon = Icons.Close, Label = "Stop", IsVisible = false };
    private readonly Border _review;
    private readonly Label _modeLabel = new() { FontSize = 12, LineBreakMode = LineBreakMode.TailTruncation };
    private readonly Ellipse _statusDot = new() { WidthRequest = 8, HeightRequest = 8, VerticalOptions = LayoutOptions.Center };
    private readonly ScrollView _empty;
    private readonly Border _setup;
    private readonly Label _setupText = new() { FontSize = 13, LineBreakMode = LineBreakMode.WordWrap, VerticalOptions = LayoutOptions.Center };

    public event EventHandler<string>? ToastRequested;

    public ChatPanel()
    {
        Tokens.Bind(this, BackgroundColorProperty, "BackgroundSurface");
        var res = Application.Current!.Resources;

        // header: what answers (title + status line), and the transparency view as a quiet link
        Tokens.Bind(_modeLabel, Label.TextColorProperty, "TextSecondary");
        var seeButton = new Button { Text = "What the AI sees", FontSize = 13, Style = (Style)res["LinkButton"] };
        AutomationProperties.SetName(seeButton, "What the AI sees"); SemanticProperties.SetDescription(seeButton, "What the AI sees");
        seeButton.AutomationId = "What the AI sees";
        seeButton.Clicked += async (_, _) => await Shell.Current.GoToAsync("aicontext");
        var status = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)], ColumnSpacing = 6 };
        status.Add(_statusDot);
        status.Add(_modeLabel, 1);
        var header = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)], ColumnSpacing = 8, Padding = new Thickness(16, 10, 8, 6) };
        header.Add(new VerticalStackLayout
        {
            Spacing = 2, VerticalOptions = LayoutOptions.Center,
            Children = { new Label { Text = "Assistant", FontFamily = "OpenSansSemibold", FontSize = 16 }, status },
        });
        header.Add(seeButton, 1);

        // setup banner: shown while the chosen service has no key
        var setupButton = new Button { Text = "Add key", Style = (Style)res["PrimaryButton"], Padding = new Thickness(14, 4), MinimumHeightRequest = 44, VerticalOptions = LayoutOptions.Center };
        AutomationProperties.SetName(setupButton, "Add key"); SemanticProperties.SetDescription(setupButton, "Add key"); setupButton.AutomationId = "Add key";
        setupButton.Clicked += async (_, _) => await Shell.Current.GoToAsync("settings");
        var setupGrid = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)], ColumnSpacing = 10 };
        setupGrid.Add(_setupText);
        setupGrid.Add(setupButton, 1);
        _setup = new Border { StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 12 }, Padding = new Thickness(12, 8), Margin = new Thickness(12, 0, 12, 8), Content = setupGrid, IsVisible = false };
        Tokens.Bind(_setup, BackgroundColorProperty, "BrandMuted");

        // start screen: its own ScrollView. As a CollectionView EmptyView it could not scroll on Android and the
        // drag only played the overscroll stretch, which looked like stretched text.
        var chips = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (var s in Suggestions)
        {
            var chip = Kit.Chip(s, async () => await SendAsync(s));
            chip.Margin = new Thickness(0, 0, 8, 8);
            chip.LineBreakMode = LineBreakMode.NoWrap;
            // FlexLayout shrinks items by default; on Android that clipped chip labels ("Fix the…").
            FlexLayout.SetShrink(chip, 0);
            chips.Children.Add(chip);
        }
        _empty = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 6, Padding = new Thickness(16, 4, 16, 12),
                Children =
                {
                    new Label { Text = "What should change?", FontFamily = "OpenSansSemibold", FontSize = 17 },
                    Kit.Text("Describe it in your own words. Each step runs on this device, and you keep or reject the result.", "Secondary"),
                    new BoxView { HeightRequest = 6, Color = Colors.Transparent },
                    chips,
                },
            },
        };

        _list = new CollectionView
        {
            ItemsSource = _assistant.Entries,
            ItemTemplate = new ChatTemplateSelector(),
            SelectionMode = SelectionMode.None,
            ItemsUpdatingScrollMode = ItemsUpdatingScrollMode.KeepLastItemInView,
            Margin = new Thickness(0, 0, 0, 4),
            IsVisible = false,
        };
        var body = new Grid { Children = { _empty, _list } };
        _assistant.Entries.CollectionChanged += (_, _) => MainThread.BeginInvokeOnMainThread(SyncEmpty);

        // review bar
        var reject = new Button { Text = "Reject", Padding = new Thickness(14, 4), MinimumHeightRequest = 36 };
        reject.Clicked += (_, _) => { App.Services.Controller.RejectReview(); RefreshReview(); ToastRequested?.Invoke(this, "AI changes rejected. Undo brings them back."); };
        var accept = new Button { Text = "Accept", Padding = new Thickness(14, 4), MinimumHeightRequest = 36, Style = (Style)Application.Current!.Resources["PrimaryButton"] };
        accept.Clicked += (_, _) => { App.Services.Controller.AcceptReview(); RefreshReview(); };
        AutomationProperties.SetName(reject, "Reject"); SemanticProperties.SetDescription(reject, "Reject"); reject.AutomationId = "Reject";
        AutomationProperties.SetName(accept, "Accept"); SemanticProperties.SetDescription(accept, "Accept"); accept.AutomationId = "Accept";
        var reviewGrid = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto)], ColumnSpacing = 8 };
        reviewGrid.Add(new Label { Text = "Keep the AI changes?", VerticalOptions = LayoutOptions.Center, FontFamily = "OpenSansSemibold" });
        reviewGrid.Add(reject, 1);
        reviewGrid.Add(accept, 2);
        _review = new Border
        {
            StrokeShape = new RoundRectangle { CornerRadius = 12 }, StrokeThickness = 1, Stroke = Tokens.Brand, Padding = new Thickness(12, 6),
            Margin = new Thickness(12, 0, 12, 6), IsVisible = false, Content = reviewGrid, BackgroundColor = Tokens.Brand.WithAlpha(0.08f),
        };

        // composer
        AutomationProperties.SetName(_input, "Message"); SemanticProperties.SetDescription(_input, "Message");
        _input.AutomationId = "Message";
        _input.Completed += async (_, _) => await SendAsync(_input.Text);
        _send.Clicked += async (_, _) => await SendAsync(_input.Text);
        _stop.Clicked += (_, _) => _assistant.Cancel();
        var composerGrid = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto)], ColumnSpacing = 4 };
        composerGrid.Add(_input);
        composerGrid.Add(_stop, 1);
        composerGrid.Add(_send, 2);
        var composer = new Border
        {
            StrokeShape = new RoundRectangle { CornerRadius = 28 }, StrokeThickness = 1, Padding = new Thickness(16, 2, 4, 2), Margin = new Thickness(12, 0, 12, 10), Content = composerGrid,
        };
        Tokens.Bind(composer, Border.StrokeProperty, "BorderEmphasized");
        Tokens.Bind(composer, BackgroundColorProperty, "BackgroundMuted");

        var root = new Grid { RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)] };
        root.Add(header, 0, 0);
        root.Add(_setup, 0, 1);
        root.Add(body, 0, 2);
        root.Add(_review, 0, 3);
        root.Add(composer, 0, 4);
        Content = root;

        _assistant.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(AssistantService.Running)) return;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                _stop.IsVisible = _assistant.Running;
                _send.IsEnabled = !_assistant.Running;
                _input.IsEnabled = !_assistant.Running;
            });
        };
        _assistant.TurnFinished += (_, _) => MainThread.BeginInvokeOnMainThread(RefreshReview);
    }

    public void Refresh()
    {
        var s = App.Services.Settings;
        bool offline = s.EffectiveMode == Core.Settings.AiMode.Offline, ready = App.Services.AiReady;
        _modeLabel.Text = App.Services.ModeLabel + (offline ? "" : " · text only");
        _statusDot.Fill = new SolidColorBrush(offline ? Tokens.TextSecondary : ready ? Tokens.Res(Tokens.IsDark ? "DarkSuccess" : "LightSuccess") : Tokens.Res(Tokens.IsDark ? "DarkWarning" : "LightWarning"));
        _setup.IsVisible = !offline && !ready;
        _setupText.Text = s.EffectiveMode == Core.Settings.AiMode.Custom
            ? "Add your provider's API address in Settings. The on-device assistant answers until then."
            : $"Add your {s.Provider.Name} API key to use it. The on-device assistant answers until then.";
        Tokens.Bind(_setupText, Label.TextColorProperty, "TextPrimary");
        SyncEmpty();
        RefreshReview();
    }

    private void SyncEmpty()
    {
        bool empty = _assistant.Entries.Count == 0;
        _empty.IsVisible = empty;
        _list.IsVisible = !empty;
    }

    public void RefreshReview() => _review.IsVisible = App.Services.Controller.HasPendingReview && !_assistant.Running;

    public void FocusComposer() { /* keep keyboard closed until the user taps; avoids covering the canvas on phones */ }

    private async Task SendAsync(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || _assistant.Running) return;
        _input.Text = "";
        // Accept any previous pending AI turn implicitly when a new request starts.
        App.Services.Controller.AcceptReview();
        _review.IsVisible = false;
        await _assistant.SendAsync(text);
        RefreshReview();
    }
}

/// <summary>Picks a bubble style per chat role.</summary>
public sealed class ChatTemplateSelector : DataTemplateSelector
{
    private readonly DataTemplate _user = new(() => Bubble(ChatRole.User));
    private readonly DataTemplate _assistant = new(() => Bubble(ChatRole.Assistant));
    private readonly DataTemplate _step = new(() => Step());
    private readonly DataTemplate _error = new(() => Bubble(ChatRole.Error));
    private readonly DataTemplate _info = new(() => Bubble(ChatRole.Info));

    protected override DataTemplate OnSelectTemplate(object item, BindableObject container) => ((ChatEntry)item).Role switch
    {
        ChatRole.User => _user,
        ChatRole.Assistant => _assistant,
        ChatRole.Step => _step,
        ChatRole.Error => _error,
        _ => _info,
    };

    private static View Bubble(ChatRole role)
    {
        var label = new Label { LineBreakMode = LineBreakMode.WordWrap };
        label.SetBinding(Label.TextProperty, nameof(ChatEntry.Text));
        var border = new Border { StrokeThickness = 0, Padding = new Thickness(14, 10), Content = label };
        switch (role)
        {
            case ChatRole.User:
                border.Background = Tokens.BrandGradient;
                label.TextColor = Colors.White;
                border.StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(18, 18, 18, 4) };
                border.HorizontalOptions = LayoutOptions.End;
                border.Margin = new Thickness(48, 4, 12, 4);
                break;
            case ChatRole.Assistant:
                Tokens.Bind(border, VisualElement.BackgroundColorProperty, "NeutralFill");
                border.StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(18, 18, 4, 18) };
                border.HorizontalOptions = LayoutOptions.Start;
                border.Margin = new Thickness(12, 4, 40, 4);
                break;
            case ChatRole.Error:
                Tokens.Bind(border, VisualElement.BackgroundColorProperty, "ErrorMuted");
                border.StrokeShape = new RoundRectangle { CornerRadius = 12 };
                border.HorizontalOptions = LayoutOptions.Start;
                border.Margin = new Thickness(12, 4, 40, 4);
                break;
            default:
                label.FontSize = 12;
                Tokens.Bind(label, Label.TextColorProperty, "TextSecondary");
                border.Padding = new Thickness(14, 2);
                border.BackgroundColor = Colors.Transparent;
                break;
        }
        return new ContentView { Content = border };
    }

    private static View Step()
    {
        var icon = new Label { FontSize = 13, FontFamily = "OpenSansSemibold", VerticalOptions = LayoutOptions.Center, WidthRequest = 16 };
        icon.SetBinding(Label.TextProperty, new Binding(nameof(ChatEntry.Ok), converter: new FuncConverter(v => (bool)v! ? "✓" : "✕")));
        icon.SetBinding(Label.TextColorProperty, new Binding(nameof(ChatEntry.Ok), converter: new FuncConverter(v => (bool)v! ? Tokens.BrandAlt : Tokens.Res("DarkError"))));
        var text = new Label { FontSize = 12, LineBreakMode = LineBreakMode.WordWrap, VerticalOptions = LayoutOptions.Center };
        Tokens.Bind(text, Label.TextColorProperty, "TextSecondary");
        text.SetBinding(Label.TextProperty, nameof(ChatEntry.Text));
        var g = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)], ColumnSpacing = 6 };
        g.Add(icon);
        g.Add(text, 1);
        var border = new Border
        {
            StrokeShape = new RoundRectangle { CornerRadius = 10 }, StrokeThickness = 1, Padding = new Thickness(10, 6), Margin = new Thickness(24, 2, 24, 2), Content = g,
            BackgroundColor = Colors.Transparent,
        };
        Tokens.Bind(border, Border.StrokeProperty, "Border");
        return new ContentView { Content = border };
    }
}

public sealed class FuncConverter(Func<object?, object?> f) : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => f(value);
    public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
