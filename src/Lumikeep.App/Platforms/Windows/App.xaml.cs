using Microsoft.UI.Xaml;

namespace Lumikeep.App.WinUI;

public partial class App : MauiWinUIApplication
{
    public App()
    {
        // Local crash log (never uploaded): %LOCALAPPDATA%\Lumikeep\crash.log
        UnhandledException += (_, e) => CrashLog.Write(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write(e.ExceptionObject as Exception);
        this.InitializeComponent();
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}

internal static class CrashLog
{
    public static void Write(Exception? ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lumikeep");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"), $"{DateTime.Now:O}\n{ex}\n\n");
        }
        catch { }
    }
}
