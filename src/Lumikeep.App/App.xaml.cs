using Lumikeep.App.Services;

namespace Lumikeep.App;

public partial class App : Application
{
    public static AppServices Services { get; } = new();

    public App()
    {
        InitializeComponent();
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(new AppShell()) { Title = "Lumikeep" };
#if WINDOWS
        window.Width = 1360;
        window.Height = 860;
        window.MinimumWidth = 420;
        window.MinimumHeight = 560;
#endif
        return window;
    }

    protected override void OnSleep()
    {
        // Autosave the open document when the app goes to the background (app-private storage only).
        var doc = Services.Controller.Document;
        if (doc is not null && doc.CanUndo) _ = Services.Projects.SaveAsync(doc);
        base.OnSleep();
    }
}
