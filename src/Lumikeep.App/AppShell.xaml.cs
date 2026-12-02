namespace Lumikeep.App;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
        Routing.RegisterRoute("editor", typeof(Pages.EditorPage));
        Routing.RegisterRoute("settings", typeof(Pages.SettingsPage));
        Routing.RegisterRoute("aicontext", typeof(Pages.AiContextPage));
    }
}
