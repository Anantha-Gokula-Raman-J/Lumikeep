using Lumikeep.Core.Ai;
using Lumikeep.Core.Commands;
using Lumikeep.Core.Settings;
using Lumikeep.Core.Engine;
using Lumikeep.Core.Storage;
using Lumikeep.Vision;

namespace Lumikeep.App.Services;

/// <summary>Composition root: one controller, one assistant and one project store for the app's lifetime.</summary>
public sealed class AppServices
{
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly FailoverPolicy _policy = new();
    private readonly OfflinePlanner _offline = new();
    private readonly TransportFactory _transports;

    public AppSettings Settings { get; }
    public EditorController Controller { get; }
    public AssistantService Assistant { get; }
    public ProjectStore Projects { get; }

    public AppServices()
    {
        string defaultGateway = DeviceInfo.Platform == DevicePlatform.Android && DeviceInfo.DeviceType == DeviceType.Virtual
            ? "http://10.0.2.2:5296" : "http://localhost:5296";
        Settings = new AppSettings(new PreferencesStore(), new SecureSecretStore(), defaultGateway);
        Controller = new EditorController(new CommandRegistry(), new MauiEditorHost());
        Projects = new ProjectStore(FileSystem.AppDataDirectory);
        _transports = new TransportFactory(Settings, _http, _policy, _offline);
        Assistant = new AssistantService(Controller, CurrentTransport, _transports.CurrentModel, _offline);
        // On-device face model (YuNet, MIT) shipped in the app package; loaded on first use, never downloaded at run time.
        FaceDetection.Detector = YuNetFaceDetector.Lazy(() =>
            FileSystem.OpenAppPackageFileAsync("models/" + YuNetFaceDetector.ModelFile).GetAwaiter().GetResult());
    }

    public async Task InitAsync()
    {
        await Settings.LoadAsync();
        Controller.MaxWorkingSide = Settings.WorkingResolution;
        // Warm the face model off the UI thread so the first analysis does not pay the load cost.
        _ = Task.Run(() => FaceDetection.TryDetect(Raster.Filled(64, 64, new Rgba(128, 128, 128))));
    }

    public IChatTransport CurrentTransport() => _transports.Current();

    /// <summary>"Claude Opus 5.5 · Anthropic", "On-device only"...</summary>
    public string ModeLabel => TransportFactory.Label(Settings);

    /// <summary>The selected provider has what it needs (key, address) to answer.</summary>
    public bool AiReady => Settings.IsReady(Settings.EffectiveMode);
}
