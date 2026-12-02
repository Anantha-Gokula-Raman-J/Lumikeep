using System.Text.Json.Nodes;
using Lumikeep.App.Controls;
using Lumikeep.App.Theme;
using Lumikeep.Core.Ai;
using Lumikeep.Core.Settings;
using Microsoft.Maui.Controls.Shapes;

namespace Lumikeep.App.Pages;

/// <summary>
/// Settings. Hierarchy: the AI service (pick a provider, then its key, model and a test), privacy, editing, about.
/// Keys go to secure storage per provider and are never shown again.
/// </summary>
public sealed class SettingsPage : ContentPage
{
    private readonly AppSettings _s = App.Services.Settings;
    private readonly Switch _localOnly = new() { VerticalOptions = LayoutOptions.Center };
    private readonly VerticalStackLayout _providerList = new() { Spacing = 0 };
    private readonly Dictionary<AiMode, (Grid row, Ellipse dot, Label badge)> _rows = new();

    // detail panel of the selected provider
    private readonly Label _detailTitle = new() { FontFamily = "OpenSansSemibold", FontSize = 16 };
    private readonly Label _detailHint = new() { LineBreakMode = LineBreakMode.WordWrap };
    private readonly VerticalStackLayout _keyBox = new() { Spacing = 8 };
    private readonly Label _keyLabel = new() { Text = "API key", FontFamily = "OpenSansSemibold" };
    private readonly Entry _apiKey = new() { IsPassword = true, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
    private readonly Label _keyState = new() { LineBreakMode = LineBreakMode.WordWrap };
    private readonly Border _detectBox;
    private readonly Label _detectText = new() { LineBreakMode = LineBreakMode.WordWrap, VerticalOptions = LayoutOptions.Center };
    private readonly Button _detectUse;
    private readonly Button _removeKey;
    private readonly VerticalStackLayout _urlBox = new() { Spacing = 8 };
    private readonly Label _urlLabel = new() { FontFamily = "OpenSansSemibold" };
    private readonly Entry _url = new() { Keyboard = Keyboard.Url, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
    private readonly VerticalStackLayout _modelBox = new() { Spacing = 8 };
    private readonly FlexLayout _modelChips = new() { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
    private readonly Entry _modelId = new() { Placeholder = "Model ID", IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
    private readonly Label _modelNote = new() { LineBreakMode = LineBreakMode.WordWrap };
    private readonly Label _testResult = new() { LineBreakMode = LineBreakMode.WordWrap };
    private readonly Button _test;
    private readonly Border _detail;
    private readonly Picker _resolution = new() { Title = "Working resolution", ItemsSource = new[] { "2048 px (faster)", "3072 px (balanced)", "4096 px (detail)" } };
    private AiMode? _detected;
    private bool _loading;

    public SettingsPage()
    {
        Shell.SetNavBarIsVisible(this, false);
        Shell.SetBackButtonBehavior(this, new BackButtonBehavior { IsVisible = false, IsEnabled = false });
        Title = "Settings";
        Application.Current!.RequestedThemeChanged += (_, _) => MainThread.BeginInvokeOnMainThread(() => { SyncRows(); SyncModels(); });
        var res = Application.Current!.Resources;
        var back = new IconButton { Icon = Icons.Back, Label = "Back" };
        back.Clicked += async (_, _) => await Shell.Current.GoToAsync("..");
        var header = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)], ColumnSpacing = 4, Padding = new Thickness(6, 6) };
        header.Add(back);
        var title = new Label { Text = "Settings", Style = (Style)res["H2"], VerticalOptions = LayoutOptions.Center };
        SemanticProperties.SetHeadingLevel(title, SemanticHeadingLevel.Level1);
        header.Add(title, 1);

        foreach (var l in new[] { _detailHint, _keyState, _modelNote, _testResult }) { l.Style = (Style)res["Secondary"]; }
        Name(_localOnly, "Never use online AI");
        Name(_apiKey, "API key");
        Name(_url, "API address");
        Name(_modelId, "Model ID");
        Name(_resolution, "Working resolution");

        // provider list: one selectable row per service
        foreach (var p in AiProviders.All) _providerList.Children.Add(ProviderRow(p));

        // key
        var saveKey = Kit.Action("Save key", async () => await SaveKeyAsync(), primary: true);
        _removeKey = Kit.Action("Remove", async () => { await _s.SetKeyAsync(_s.Mode, null); SyncDetail(); SyncRows(); });
        _removeKey.Style = (Style)res["OutlineButton"];
        var keyButtons = new HorizontalStackLayout { Spacing = 8, Children = { saveKey, _removeKey } };
        _detectUse = Kit.Action("Use it there", async () => await UseDetectedAsync());
        _detectUse.Style = (Style)res["OutlineButton"];
        _detectUse.HorizontalOptions = LayoutOptions.Start;
        var detectGrid = new VerticalStackLayout { Spacing = 8, Children = { _detectText, _detectUse } };
        _detectBox = new Border { StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 10 }, Padding = new Thickness(12, 8), Content = detectGrid, IsVisible = false };
        Tokens.Bind(_detectBox, BackgroundColorProperty, "BrandMuted");
        _keyBox.Children.Add(_keyLabel);
        _keyBox.Children.Add(Field(_apiKey));
        _keyBox.Children.Add(_detectBox);
        _keyBox.Children.Add(keyButtons);
        _keyBox.Children.Add(_keyState);

        // address (custom provider, gateway)
        var saveUrl = Kit.Action("Save address", () => SaveUrl());
        saveUrl.Style = (Style)res["OutlineButton"];
        _urlBox.Children.Add(_urlLabel);
        _urlBox.Children.Add(Field(_url));
        _urlBox.Children.Add(saveUrl);

        // model
        var saveModel = Kit.Action("Use model", () => SaveModel(_modelId.Text));
        saveModel.Style = (Style)res["OutlineButton"];
        var modelRow = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)], ColumnSpacing = 8 };
        modelRow.Add(Field(_modelId));
        modelRow.Add(saveModel, 1);
        _modelBox.Children.Add(new Label { Text = "Model", FontFamily = "OpenSansSemibold" });
        _modelBox.Children.Add(_modelChips);
        _modelBox.Children.Add(modelRow);
        _modelBox.Children.Add(_modelNote);

        _test = Kit.Action("Test connection", async () => await TestAsync());
        _test.Style = (Style)res["OutlineButton"];
        _test.HorizontalOptions = LayoutOptions.Start;

        _detail = new Border
        {
            Style = (Style)res["Card"],
            Content = new VerticalStackLayout { Spacing = 16, Children = { new VerticalStackLayout { Spacing = 4, Children = { _detailTitle, _detailHint } }, _urlBox, _keyBox, _modelBox, _test, _testResult } },
        };

        _localOnly.Toggled += (_, e) => { if (!_loading) { _s.Update(localOnly: e.Value); SyncRows(); SyncDetail(); } };
        _resolution.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            int r = _resolution.SelectedIndex switch { 0 => 2048, 2 => 4096, _ => 3072 };
            _s.Update(workingResolution: r);
            App.Services.Controller.MaxWorkingSide = r;
        };

        var localRow = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)], ColumnSpacing = 12 };
        localRow.Add(new VerticalStackLayout
        {
            Spacing = 2,
            Children = { new Label { Text = "Never use online AI", FontFamily = "OpenSansSemibold" }, Kit.Text("Turns off every network request. The on-device assistant handles all requests.", "Secondary") },
        });
        localRow.Add(_localOnly, 1);

        var column = new VerticalStackLayout
        {
            Padding = new Thickness(20, 4, 20, 32), Spacing = 10, HorizontalOptions = LayoutOptions.Center, StyleId = "column",
            Children =
            {
                Eyebrow("AI service"),
                Kit.Text("Choose who answers your requests. Your photo is never sent, only text.", "Secondary"),
                new Border { Style = (Style)res["Card"], Padding = 0, Content = _providerList },
                Spacer(4),
                _detail,
                Spacer(12),
                Eyebrow("Privacy"),
                Card(localRow,
                    Divider(),
                    Bullet("Photos are decoded, analysed and edited only on this device."),
                    Bullet("The AI receives text: your request, the edit tools, layer names and sizes, and an on-device summary."),
                    Bullet("A privacy guard blocks images, base64, file paths and content links in every request."),
                    Bullet("Projects stay in app-private storage with no cloud backup."),
                    Bullet("API keys live in secure storage, never in settings files or logs.")),
                Spacer(12),
                Eyebrow("Editing"),
                Card(_resolution, Kit.Text("Higher resolution keeps more detail; edits take longer on older phones.", "Secondary")),
                Spacer(12),
                Eyebrow("About"),
                Card(new Label { Text = "Lumikeep 1.0", FontFamily = "OpenSansSemibold" },
                    Kit.Text("Built with .NET MAUI, SkiaSharp and ONNX Runtime (MIT). Face model: YuNet (MIT). Typeface: Open Sans (Apache-2.0). Design tokens adapted from Astryx by Meta (MIT). Original icons.", "Secondary")),
            },
        };
        var grid = new Grid { RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star)] };
        grid.Add(header, 0, 0);
        grid.Add(new ScrollView { Content = column }, 0, 1);
        Content = grid;
        Kit.CenterColumn(this, 680);
    }

    private static void Name(VisualElement v, string name)
    {
        AutomationProperties.SetName(v, name);
        SemanticProperties.SetDescription(v, name);
        v.AutomationId = name;
    }

    /// <summary>"an OpenAI", "a Google Gemini".</summary>
    internal static string Article(string name) => ("AEIOU".Contains(char.ToUpperInvariant(name[0])) ? "an " : "a ") + name;

    private static Label Eyebrow(string text)
    {
        var l = new Label { Text = text.ToUpperInvariant(), Style = (Style)Application.Current!.Resources["Eyebrow"] };
        SemanticProperties.SetHeadingLevel(l, SemanticHeadingLevel.Level2);
        return l;
    }
    private static BoxView Spacer(double h) => new() { HeightRequest = h, Color = Colors.Transparent };

    private static BoxView Divider()
    {
        var b = new BoxView { HeightRequest = 1 };
        Tokens.Bind(b, BoxView.ColorProperty, "Border");
        return b;
    }

    private static Border Card(params View[] children)
    {
        var stack = new VerticalStackLayout { Spacing = 12 };
        foreach (var c in children) stack.Children.Add(c);
        return new Border { Style = (Style)Application.Current!.Resources["Card"], Content = stack };
    }

    /// <summary>Entry inside a bordered field so it reads as an input on both platforms.</summary>
    internal static Border Field(Entry e)
    {
        var b = new Border { StrokeThickness = 1, StrokeShape = new RoundRectangle { CornerRadius = 10 }, Padding = new Thickness(12, 0), Content = e };
        Tokens.Bind(b, Border.StrokeProperty, "BorderEmphasized");
        Tokens.Bind(b, BackgroundColorProperty, "BackgroundMuted");
        return b;
    }

    private static View Bullet(string text)
    {
        var g = new Grid { ColumnDefinitions = [new ColumnDefinition(24), new ColumnDefinition(GridLength.Star)] };
        g.Add(new Label { Text = "✓", TextColor = Tokens.BrandAlt, FontFamily = "OpenSansSemibold" });
        g.Add(new Label { Text = text, LineBreakMode = LineBreakMode.WordWrap }, 1);
        return g;
    }

    /// <summary>A selectable provider row: radio dot, name, one line on what it is, and a "Key saved" badge. A real Button carries the click and the accessible name.</summary>
    private View ProviderRow(AiProviderInfo p)
    {
        var dot = new Ellipse { WidthRequest = 18, HeightRequest = 18, StrokeThickness = 2, VerticalOptions = LayoutOptions.Center };
        var name = new Label { Text = p.Name, FontFamily = "OpenSansSemibold" };
        var tagline = Kit.Text(p.Tagline, "Secondary");
        var badge = new Label { FontSize = 12, FontFamily = "OpenSansSemibold", VerticalOptions = LayoutOptions.Center };
        var row = new Grid
        {
            ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
            ColumnSpacing = 12, Padding = new Thickness(14, 12), MinimumHeightRequest = 56,
        };
        row.Add(dot);
        row.Add(new VerticalStackLayout { Spacing = 1, VerticalOptions = LayoutOptions.Center, Children = { name, tagline } }, 1);
        row.Add(badge, 2);
        var hit = new Button { BackgroundColor = Colors.Transparent, BorderWidth = 0, Text = "", CornerRadius = 0, Padding = 0, MinimumHeightRequest = 0 };
        Name(hit, p.Name);
        hit.Clicked += (_, _) => Select(p.Mode);
        row.Add(hit, 0);
        Grid.SetColumnSpan(hit, 3);
        _rows[p.Mode] = (row, dot, badge);
        if (p.Mode == AiMode.Offline) return row;
        var wrap = new VerticalStackLayout { Spacing = 0, Children = { row, Divider() } };
        return wrap;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _loading = true;
        _localOnly.IsToggled = _s.LocalOnly;
        _resolution.SelectedIndex = _s.WorkingResolution switch { <= 2048 => 0, >= 4096 => 2, _ => 1 };
        _loading = false;
        SyncRows();
        SyncDetail();
    }

    private void Select(AiMode mode)
    {
        if (_s.LocalOnly) return;
        _s.Update(mode: mode);
        _apiKey.Text = "";
        _testResult.Text = "";
        _detectBox.IsVisible = false;
        SyncRows();
        SyncDetail();
    }

    private void SyncRows()
    {
        foreach (var (mode, (row, dot, badge)) in _rows)
        {
            bool on = !_s.LocalOnly && _s.Mode == mode || _s.LocalOnly && mode == AiMode.Offline;
            dot.Stroke = on ? new SolidColorBrush(Tokens.Brand) : new SolidColorBrush(Tokens.Res(Tokens.IsDark ? "DarkBorderEmphasized" : "LightBorderEmphasized"));
            dot.Fill = on ? new SolidColorBrush(Tokens.Brand) : null;
            row.BackgroundColor = on ? Tokens.Res(Tokens.IsDark ? "DarkBrandMuted" : "LightBrandMuted") : Colors.Transparent;
            row.Opacity = _s.LocalOnly && mode != AiMode.Offline ? 0.45 : 1;
            var p = AiProviders.For(mode);
            badge.Text = p.NeedsKey && _s.HasKey(mode) ? "Key saved" : mode == AiMode.Custom && _s.IsReady(mode) ? "Set up" : "";
            badge.TextColor = Tokens.Res(Tokens.IsDark ? "DarkSuccess" : "LightSuccess");
        }
    }

    private void SyncDetail()
    {
        var mode = _s.EffectiveMode;
        var p = AiProviders.For(mode);
        _detailTitle.Text = mode == AiMode.Offline ? "On-device assistant" : p.Name;
        _detailHint.Text = mode switch
        {
            AiMode.Offline => _s.LocalOnly
                ? "Online AI is turned off in Privacy below. The on-device assistant understands common edits: brighter, warmer, blur the background, black and white, crop square, styles."
                : "Understands common edits: brighter, warmer, blur the background, black and white, crop square, styles. Nothing goes online.",
            AiMode.OpenRouter => $"Create a free key at {p.KeyPage}. Only free models are used; if one is busy, Lumikeep tries the next free model with the same text.",
            AiMode.Custom => "Any service with an OpenAI-compatible chat API. Enter its base address (it ends in /v1), your key if it needs one, and a model ID.",
            AiMode.Gateway => "A Lumikeep gateway (the gateway/ folder) holds the API key on your server and accepts text only.",
            _ => $"Create a key at {p.KeyPage}. Requests are billed to your {p.Name} account.",
        };
        _keyBox.IsVisible = mode is not (AiMode.Offline);
        _keyLabel.Text = mode switch { AiMode.Gateway => "Access token (optional)", AiMode.Custom => "API key (if the service needs one)", _ => "API key" };
        _apiKey.Placeholder = mode switch { AiMode.Gateway => "Token", AiMode.Custom => "Key", _ => p.KeyPrefix + "…" };
        _keyState.Text = _s.HasKey(mode)
            ? "A key is saved in this device's secure storage. It is never shown again."
            : "No key saved yet.";
        _removeKey.IsVisible = _s.HasKey(mode);
        _urlBox.IsVisible = p.NeedsBaseUrl;
        _urlLabel.Text = mode == AiMode.Gateway ? "Gateway address" : "API address";
        _url.Placeholder = mode == AiMode.Gateway ? "http://10.0.2.2:5296" : "https://api.groq.com/openai/v1";
        _url.Text = mode == AiMode.Gateway ? _s.GatewayUrl : _s.CustomBaseUrl;
        _modelBox.IsVisible = mode != AiMode.Offline;
        _test.IsVisible = mode != AiMode.Offline;
        _testResult.IsVisible = mode != AiMode.Offline;
        SyncModels();
    }

    private void SyncModels()
    {
        var p = _s.Provider;
        _modelChips.Children.Clear();
        var current = _s.Model;
        foreach (var m in p.SuggestedModels.Take(6))
        {
            var chip = Kit.Chip(m.DisplayName, () => SaveModel(m.Id), "Model " + m.DisplayName);
            chip.Margin = new Thickness(0, 0, 8, 8);
            chip.LineBreakMode = LineBreakMode.NoWrap;
            FlexLayout.SetShrink(chip, 0);
            if (m.Id == current)
            {
                chip.BorderColor = Tokens.Brand;
                chip.BackgroundColor = Tokens.Res(Tokens.IsDark ? "DarkBrandMuted" : "LightBrandMuted");
            }
            _modelChips.Children.Add(chip);
        }
        _modelChips.IsVisible = _modelChips.Children.Count > 0;
        _modelId.Text = current;
        _modelNote.Text = p.FreeOnly
            ? "Free models only (IDs end in :free). Paid models are refused."
            : "Pick one above or type any model ID your account can use.";
    }

    private void SaveModel(string? id)
    {
        var before = _s.Model;
        _s.Update(model: id ?? "");
        _testResult.Text = _s.Model == before && id?.Trim() != before
            ? (_s.Provider.FreeOnly ? "That model is not free, so it was not saved." : "Enter a model ID without spaces.")
            : $"Model set to {_s.Model}.";
        SyncModels();
    }

    private void SaveUrl()
    {
        var text = _url.Text ?? "";
        if (_s.Mode == AiMode.Gateway) { _s.Update(gatewayUrl: text); _testResult.Text = "Gateway address saved."; }
        else if (AiProviders.ChatEndpoint(text) is null) _testResult.Text = "Use an https address (http only for this computer).";
        else { _s.Update(customBaseUrl: text); _testResult.Text = "Address saved."; }
        SyncRows();
    }

    private async Task SaveKeyAsync()
    {
        var key = _apiKey.Text?.Trim();
        if (string.IsNullOrEmpty(key)) { _keyState.Text = "Paste a key first."; return; }
        // A key from another service is the most common mistake; offer to file it under the right one.
        var detected = AiProviders.Detect(key);
        if (detected is { } d && d != _s.Mode && _s.Mode is not (AiMode.Custom or AiMode.Gateway))
        {
            _detected = d;
            _detectText.Text = $"This looks like {Article(AiProviders.For(d).Name)} key, not {Article(_s.Provider.Name)} key.";
            _detectUse.Text = $"Use for {AiProviders.For(d).Name}";
            AutomationProperties.SetName(_detectUse, _detectUse.Text);
            _detectBox.IsVisible = true;
            _keyState.Text = "Not saved yet.";
            return;
        }
        await _s.SetKeyAsync(_s.Mode, key);
        _apiKey.Text = "";
        _detectBox.IsVisible = false;
        SyncRows();
        SyncDetail();
    }

    private async Task UseDetectedAsync()
    {
        if (_detected is not { } d) return;
        await _s.SetKeyAsync(d, _apiKey.Text);
        _apiKey.Text = "";
        _detectBox.IsVisible = false;
        _s.Update(mode: d);
        SyncRows();
        SyncDetail();
    }

    private async Task TestAsync()
    {
        _testResult.Text = "Testing…";
        _test.IsEnabled = false;
        try
        {
            var transport = App.Services.CurrentTransport();
            if (transport is GatewayTransport g)
            {
                _testResult.Text = await g.HealthAsync(default);
                return;
            }
            var msgs = new JsonArray { new JsonObject { ["role"] = "user", ["content"] = "Reply with the single word: ready" } };
            var reply = await transport.CompleteAsync(msgs, [], _s.Model, default);
            _testResult.Text = $"Connected. {reply.Model} answered" + (reply.FallbackUsed ? " after a failover" : "") + ". Only text was sent.";
        }
        catch (AiException ex) { _testResult.Text = ex.UserMessage; }
        catch (Exception ex) { _testResult.Text = "Failed: " + ex.Message; }
        finally { _test.IsEnabled = true; }
    }
}
