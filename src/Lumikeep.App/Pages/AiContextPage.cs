using Lumikeep.App.Controls;
using Lumikeep.App.Theme;

namespace Lumikeep.App.Pages;

/// <summary>
/// Transparency view: shows exactly what text the AI receives for the current photo — the on-device understanding,
/// the document metadata and the last payload sent. No pixels are ever part of it.
/// </summary>
public sealed class AiContextPage : ContentPage
{
    private readonly Label _understanding = new() { LineBreakMode = LineBreakMode.WordWrap };
    private readonly Label _payload = new() { FontFamily = "monospace", FontSize = 11, LineBreakMode = LineBreakMode.CharacterWrap };
    private readonly Label _stats = new() { FontSize = 12 };

    public AiContextPage()
    {
        Shell.SetNavBarIsVisible(this, false);
        Shell.SetBackButtonBehavior(this, new BackButtonBehavior { IsVisible = false, IsEnabled = false });
        var back = new IconButton { Icon = Icons.Back, Label = "Back" };
        back.Clicked += async (_, _) => await Shell.Current.GoToAsync("..");
        var header = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)], ColumnSpacing = 8, Padding = new Thickness(6, 6) };
        header.Add(back);
        header.Add(new Label { Text = "What the AI sees", Style = (Style)Application.Current!.Resources["H3"], VerticalOptions = LayoutOptions.Center }, 1);
        Tokens.Bind(_stats, Label.TextColorProperty, "TextSecondary");

        Content = new Grid
        {
            RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star)],
            Children =
            {
                header,
                new ScrollView
                {
                    Content = new VerticalStackLayout
                    {
                        Padding = new Thickness(16, 4, 16, 24), Spacing = 12, HorizontalOptions = LayoutOptions.Center, StyleId = "column",
                        Children =
                        {
                            Card(new VerticalStackLayout
                            {
                                Spacing = 6,
                                Children =
                                {
                                    new Label { Text = "On-device understanding", Style = (Style)Application.Current!.Resources["H3"] },
                                    Kit.Text("Computed on this phone or PC from the pixels, then turned into words and numbers. This text is all the AI learns about your photo.", "Secondary"),
                                    _understanding,
                                },
                            }),
                            Card(new VerticalStackLayout
                            {
                                Spacing = 6,
                                Children =
                                {
                                    new Label { Text = "Exact request text", Style = (Style)Application.Current!.Resources["H3"] },
                                    _stats,
                                    _payload,
                                },
                            }),
                        },
                    },
                },
            },
        };
        Grid.SetRow((BindableObject)((Grid)Content).Children[1], 1);
        Kit.CenterColumn(this, 860);
    }

    private static Border Card(View v) => new() { Style = (Style)Application.Current!.Resources["Card"], Content = v };

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        var assistant = App.Services.Assistant;
        _understanding.Text = "Analysing on device…";
        _understanding.Text = await assistant.GetImageUnderstandingAsync();
        var last = assistant.SentPayloadLog.LastOrDefault();
        if (last is null)
        {
            var preview = await assistant.BuildContextAsync();
            _stats.Text = $"Nothing sent yet. This is the context that would be sent with your next message ({preview.Length:N0} characters, text only).";
            _payload.Text = preview;
        }
        else
        {
            _stats.Text = $"Last request: {last.Length:N0} characters of text. Images attached: 0. Checked by the privacy guard before sending.";
            _payload.Text = last.Length > 12000 ? last[..12000] + "…" : last;
        }
    }
}
