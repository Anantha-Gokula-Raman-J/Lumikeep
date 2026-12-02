using Lumikeep.Core.Engine;

namespace Lumikeep.App.Pages;

public partial class HomePage : ContentPage
{
    private static bool _initialized;

    public HomePage()
    {
        InitializeComponent();
        Application.Current!.RequestedThemeChanged += (_, _) => MainThread.BeginInvokeOnMainThread(() => { if (_initialized) RefreshAi(); });
        OpenButton.Clicked += async (_, _) => await OpenPhotoAsync(camera: false);
        CameraButton.Clicked += async (_, _) => await OpenPhotoAsync(camera: true);
        SampleButton.Clicked += async (_, _) => await OpenSampleAsync();
        SettingsButton.Clicked += (_, _) => OnSettings(this, EventArgs.Empty);
        AiButton.Clicked += (_, _) => OnSettings(this, EventArgs.Empty);
        ContinueButton.Clicked += async (_, _) => await Shell.Current.GoToAsync("editor");
        // One reading column, the same left and right edges at every width; centred on wide windows.
        Root.MaximumWidthRequest = 640;
        Root.HorizontalOptions = LayoutOptions.Center;
        SizeChanged += (_, _) => { if (Width > 0) Root.WidthRequest = Math.Min(Width, 640); };
        if (!MediaPicker.Default.IsCaptureSupported)
        {
            // No camera (Windows desktop): the sample button takes the whole second row.
            CameraButton.IsVisible = false;
            Grid.SetColumn(SampleButton, 0);
            Grid.SetColumnSpan(SampleButton, 2);
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!_initialized)
        {
            _initialized = true;
            await App.Services.InitAsync();
        }
        RefreshAi();
        var doc = App.Services.Controller.Document;
        ContinueCard.IsVisible = doc is not null;
        if (doc is not null)
        {
            ContinueName.Text = doc.State.Name;
            _ = LoadContinueThumbAsync();
        }
        await RefreshRecentAsync();
    }

    /// <summary>AI card: which service answers, whether it is ready, and the one next step.</summary>
    private void RefreshAi()
    {
        var s = App.Services.Settings;
        ModeLabel.Text = App.Services.ModeLabel;
        var ready = App.Services.AiReady;
        var offline = s.EffectiveMode == Core.Settings.AiMode.Offline;
        StatusText.Text = offline ? "On device" : ready ? "Ready" : "Needs a key";
        var light = !Theme.Tokens.IsDark;
        StatusPill.BackgroundColor = Theme.Tokens.Res(light ? (ready && !offline ? "LightSuccessMuted" : "LightNeutralFill") : (ready && !offline ? "DarkSuccessMuted" : "DarkNeutralFill"));
        StatusText.TextColor = Theme.Tokens.TextPrimary;
        AiHint.Text = offline
            ? "Common edits work offline. Connect OpenAI, Claude, Gemini or another service with your own API key for anything you can describe."
            : ready ? "Your photo is never sent. Only text goes to " + (s.Mode == Core.Settings.AiMode.Gateway ? "your gateway" : s.Provider.Name) + "."
            : "Add your " + s.Provider.Name + " API key to start. Until then, the on-device assistant handles common edits.";
        AiButton.Text = offline || !ready ? "Connect an AI service" : "Change AI service";
        AutomationProperties.SetName(AiButton, AiButton.Text);
    }

    private async Task LoadContinueThumbAsync()
    {
        try
        {
            var r = await App.Services.Controller.RenderCompositeAsync(160);
            if (r is null) return;
            var bytes = await Task.Run(() => Codec.Encode(r, Core.Engine.ImageFormat.Jpeg, 80));
            ContinueThumb.Source = ImageSource.FromStream(() => new MemoryStream(bytes));
        }
        catch { /* thumbnail is decoration only */ }
    }

    private async Task RefreshRecentAsync()
    {
        var recent = await App.Services.Projects.RecentAsync();
        RecentList.ItemsSource = recent;
        RecentList.IsVisible = recent.Count > 0;
        EmptyRecent.IsVisible = recent.Count == 0;
    }

    private async Task OpenPhotoAsync(bool camera)
    {
        try
        {
            FileResult? file;
            if (camera) file = await MediaPicker.Default.CapturePhotoAsync();
            else
            {
                var results = await MediaPicker.Default.PickPhotosAsync(new MediaPickerOptions { SelectionLimit = 1, Title = "Choose a photo" });
                file = results?.FirstOrDefault();
            }
            if (file is null) return;
            SetBusy(true);
            byte[] bytes;
            await using (var stream = await file.OpenReadAsync())
            using (var ms = new MemoryStream())
            {
                await stream.CopyToAsync(ms);
                bytes = ms.ToArray();
            }
            await App.Services.Controller.OpenBytesAsync(bytes, DocumentName(file.FileName));
            App.Services.Assistant.Clear();
            await Shell.Current.GoToAsync("editor");
        }
        catch (EngineException ex) { await DisplayAlertAsync("Can't open this photo", ex.Message, "OK"); }
        catch (PermissionException) { await DisplayAlertAsync("Permission needed", "Allow photo or camera access to continue.", "OK"); }
        catch (Exception ex) { await DisplayAlertAsync("Something went wrong", ex.Message, "OK"); }
        finally { SetBusy(false); }
    }

    /// <summary>A procedurally drawn sample scene, so the editor can be tried without picking a file.</summary>
    private async Task OpenSampleAsync()
    {
        SetBusy(true);
        try
        {
            var raster = await Task.Run(() => SampleImage.Create(1200, 900));
            App.Services.Controller.Attach(Core.Document.ImageDocument.FromImage(raster, "Sample"));
            App.Services.Assistant.Clear();
            await Shell.Current.GoToAsync("editor");
        }
        finally { SetBusy(false); }
    }

    /// <summary>The Android photo picker can return a bare content id ("38") as the file name; show a readable name instead.</summary>
    internal static string DocumentName(string? fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName ?? "");
        return string.IsNullOrWhiteSpace(name) || !name.Any(char.IsLetter) ? $"Photo {DateTime.Now:MMM d, HH:mm}" : name;
    }

    private void SetBusy(bool busy)
    {
        Busy.IsVisible = Busy.IsRunning = busy;
        OpenButton.IsEnabled = CameraButton.IsEnabled = SampleButton.IsEnabled = !busy;
    }

    private async void OnSettings(object? sender, EventArgs e) => await Shell.Current.GoToAsync("settings");

    private async void OnOpenProject(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not string id) return;
        try
        {
            SetBusy(true);
            var doc = await App.Services.Projects.LoadAsync(id);
            App.Services.Controller.Attach(doc);
            App.Services.Assistant.Clear();
            await Shell.Current.GoToAsync("editor");
        }
        catch (Exception ex) { await DisplayAlertAsync("Can't open project", ex.Message, "OK"); }
        finally { SetBusy(false); }
    }

    private async void OnDeleteProject(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not string id) return;
        if (!await DisplayAlertAsync("Delete project?", "This permanently removes the saved project from this device. Exported photos are not affected.", "Delete", "Cancel")) return;
        await App.Services.Projects.DeleteAsync(id);
        await RefreshRecentAsync();
    }
}

/// <summary>Draws a simple landscape with a subject (sun + figure) for the "Try a sample" button.</summary>
public static class SampleImage
{
    public static Raster Create(int w, int h)
    {
        var px = new byte[w * h * 4];
        var rnd = new Random(7);
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                double t = (double)y / h;
                double r, g, b;
                if (y < h * 0.62)
                {
                    // dusky sky gradient
                    r = 70 + 150 * t; g = 90 + 90 * t; b = 150 + 40 * t;
                }
                else
                {
                    double hill = Math.Sin(x * 0.006) * 18 + Math.Sin(x * 0.017) * 8;
                    double gy = (y - h * 0.62 + hill) / (h * 0.38);
                    r = 40 + 30 * gy; g = 90 - 20 * gy; b = 45 - 10 * gy;
                }
                // sun
                double dx = x - w * 0.72, dy = y - h * 0.36, d = Math.Sqrt(dx * dx + dy * dy);
                if (d < h * 0.09) { r = 250; g = 200; b = 120; }
                else if (d < h * 0.2) { double k = 1 - (d - h * 0.09) / (h * 0.11); r += 60 * k; g += 35 * k; }
                // figure (subject)
                double fx = (x - w * 0.38) / (w * 0.06), fy = (y - h * 0.55) / (h * 0.2);
                bool head = (x - w * 0.38) * (x - w * 0.38) + (y - h * 0.33) * (y - h * 0.33) < (h * 0.05) * (h * 0.05);
                if (head || (fx * fx + fy * fy < 1 && y > h * 0.37)) { r = 180; g = 70; b = 60; }
                int i = (y * w + x) * 4;
                px[i] = (byte)Math.Clamp(r, 0, 255); px[i + 1] = (byte)Math.Clamp(g, 0, 255); px[i + 2] = (byte)Math.Clamp(b, 0, 255); px[i + 3] = 255;
            }
        });
        // light sensor noise
        for (int i = 0; i < px.Length; i += 4)
        {
            int n = rnd.Next(-6, 7);
            for (int c = 0; c < 3; c++) px[i + c] = (byte)Math.Clamp(px[i + c] + n, 0, 255);
        }
        return new Raster(w, h, px);
    }
}
