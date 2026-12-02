using System.ComponentModel;
using System.Text.Json.Nodes;
using Lumikeep.Core.Ai;

namespace Lumikeep.Core.Settings;

/// <summary>Which AI answers chat requests. Values are stored by name; keep existing names stable.</summary>
public enum AiMode { Offline, OpenRouter, Gateway, OpenAI, Anthropic, Gemini, Custom }

public interface IKeyValueStore
{
    string? Get(string key);
    void Set(string key, string? value);
}

public interface ISecretStore
{
    Task<string?> GetAsync(string key);
    Task SetAsync(string key, string? value);
}

public sealed class MemoryStore : IKeyValueStore, ISecretStore
{
    private readonly Dictionary<string, string?> _d = new();
    public string? Get(string key) => _d.GetValueOrDefault(key);
    public void Set(string key, string? value) => _d[key] = value;
    public Task<string?> GetAsync(string key) => Task.FromResult(Get(key));
    public Task SetAsync(string key, string? value) { Set(key, value); return Task.CompletedTask; }
}

/// <summary>
/// Non-secret preferences as JSON in platform preferences. Each provider's API key and the gateway token go to secure storage
/// (Android Keystore / Windows DPAPI via MAUI SecureStorage) and are never written to preferences or logs.
/// </summary>
public sealed class AppSettings : INotifyPropertyChanged
{
    private const string PrefsKey = "lumikeep.settings";
    /// <summary>Secret name of the OpenRouter key (kept from v1 so existing keys survive).</summary>
    public const string ApiKeySecret = "openrouter_api_key";
    public const string GatewayTokenSecret = "gateway_token";

    private readonly IKeyValueStore _prefs;
    private readonly ISecretStore _secrets;
    private readonly Dictionary<AiMode, string> _models = new();
    private readonly HashSet<AiMode> _keys = new();

    public AiMode Mode { get; private set; } = AiMode.Offline;
    public bool LocalOnly { get; private set; }
    public string GatewayUrl { get; private set; }
    public string CustomBaseUrl { get; private set; } = "";
    public int WorkingResolution { get; private set; } = 3072;
    public string ClientId { get; private set; } = Guid.NewGuid().ToString("N");
    public bool HasGatewayToken { get; private set; }

    public AiMode EffectiveMode => LocalOnly ? AiMode.Offline : Mode;
    public AiProviderInfo Provider => AiProviders.For(Mode);
    /// <summary>Model of the selected provider.</summary>
    public string Model => ModelFor(Mode);
    /// <summary>A key is stored for the selected provider.</summary>
    public bool HasApiKey => HasKey(Mode);
    public IReadOnlyList<AiModelInfo> Models => Provider.SuggestedModels;

    public event PropertyChangedEventHandler? PropertyChanged;

    public AppSettings(IKeyValueStore prefs, ISecretStore secrets, string defaultGatewayUrl)
    {
        _prefs = prefs;
        _secrets = secrets;
        GatewayUrl = defaultGatewayUrl;
    }

    public static string SecretName(AiMode mode) => mode switch
    {
        AiMode.OpenRouter => ApiKeySecret,
        AiMode.Gateway => GatewayTokenSecret,
        _ => mode.ToString().ToLowerInvariant() + "_api_key",
    };

    public string ModelFor(AiMode mode)
    {
        var p = AiProviders.For(mode);
        return _models.TryGetValue(mode, out var m) && AiProviders.Allows(p, m) ? m : p.DefaultModel;
    }

    public bool HasKey(AiMode mode) => mode == AiMode.Gateway ? HasGatewayToken : _keys.Contains(mode);

    /// <summary>The provider can answer: offline always; key providers need a key; custom needs an endpoint and a model.</summary>
    public bool IsReady(AiMode mode) => mode switch
    {
        AiMode.Offline => true,
        AiMode.Custom => AiProviders.ChatEndpoint(CustomBaseUrl) is not null && ModelFor(mode).Length > 0,
        AiMode.Gateway => Uri.TryCreate(GatewayUrl, UriKind.Absolute, out _),
        _ => HasKey(mode),
    };

    public async Task LoadAsync()
    {
        try
        {
            if (_prefs.Get(PrefsKey) is { } raw && JsonNode.Parse(raw) is JsonObject j)
            {
                if (Enum.TryParse<AiMode>(j["mode"]?.ToString(), out var m) && Enum.IsDefined(m)) Mode = m;
                LocalOnly = j["localOnly"]?.GetValue<bool>() ?? false;
                GatewayUrl = j["gatewayUrl"]?.ToString() is { Length: > 0 } g ? g : GatewayUrl;
                CustomBaseUrl = j["customBaseUrl"]?.ToString() ?? "";
                if (j["models"] is JsonObject models)
                    foreach (var (k, v) in models)
                        if (Enum.TryParse<AiMode>(k, out var pm) && Enum.IsDefined(pm) && v?.ToString() is { } id && AiProviders.Allows(AiProviders.For(pm), id))
                            _models[pm] = id;
                // v1 stored one free OpenRouter model at the top level; saved paid or delisted models are dropped.
                var model = j["model"]?.ToString();
                if (model is not null && AiModelInfo.LooksFree(model) && AiModels.Defaults.Any(d => d.Id == model))
                {
                    _models.TryAdd(AiMode.OpenRouter, model);
                    _models.TryAdd(AiMode.Gateway, model);
                }
                WorkingResolution = Math.Clamp(j["workingResolution"]?.GetValue<int>() ?? 3072, 1024, 6000);
                ClientId = j["clientId"]?.ToString() is { Length: > 0 } c ? c : ClientId;
            }
        }
        catch { /* corrupt settings → defaults */ }
        _keys.Clear();
        foreach (var p in AiProviders.All.Where(p => p.Mode is not (AiMode.Offline or AiMode.Gateway)))
            if (!string.IsNullOrEmpty(await SafeSecret(SecretName(p.Mode)))) _keys.Add(p.Mode);
        HasGatewayToken = !string.IsNullOrEmpty(await SafeSecret(GatewayTokenSecret));
        Save();
    }

    private async Task<string?> SafeSecret(string key)
    {
        try { return await _secrets.GetAsync(key); } catch { return null; }
    }

    /// <summary>Key for <paramref name="mode"/>, read lazily by the transport for each request.</summary>
    public Task<string?> KeyAsync(AiMode mode) => SafeSecret(SecretName(mode));
    public Task<string?> ApiKeyAsync() => KeyAsync(Mode);
    public Task<string?> GatewayTokenAsync() => SafeSecret(GatewayTokenSecret);

    /// <summary>Stores (or with null/blank removes) the key for <paramref name="mode"/>.</summary>
    public async Task SetKeyAsync(AiMode mode, string? key)
    {
        if (mode == AiMode.Offline) return;
        if (mode == AiMode.Gateway) { await SetGatewayTokenAsync(key); return; }
        var value = string.IsNullOrWhiteSpace(key) ? null : key.Trim();
        await _secrets.SetAsync(SecretName(mode), value);
        if (value is null) _keys.Remove(mode); else _keys.Add(mode);
        Changed(nameof(HasApiKey));
    }

    public Task SetApiKeyAsync(string? key) => SetKeyAsync(Mode, key);

    public async Task SetGatewayTokenAsync(string? token)
    {
        await _secrets.SetAsync(GatewayTokenSecret, string.IsNullOrWhiteSpace(token) ? null : token.Trim());
        HasGatewayToken = !string.IsNullOrWhiteSpace(token);
        Changed(nameof(HasGatewayToken));
    }

    /// <summary>Changes and persists settings. <paramref name="model"/> applies to the selected provider and is ignored when that provider does not allow it.</summary>
    public void Update(AiMode? mode = null, bool? localOnly = null, string? gatewayUrl = null, string? model = null, int? workingResolution = null, string? customBaseUrl = null)
    {
        if (mode is { } m && Enum.IsDefined(m)) Mode = m;
        if (localOnly is { } lo) LocalOnly = lo;
        if (gatewayUrl is not null) GatewayUrl = gatewayUrl.Trim();
        if (customBaseUrl is not null) CustomBaseUrl = customBaseUrl.Trim();
        if (model is not null && AiProviders.Allows(Provider, model.Trim())) _models[Mode] = model.Trim();
        if (workingResolution is { } wr) WorkingResolution = Math.Clamp(wr, 1024, 6000);
        Save();
        Changed(null);
    }

    private void Save()
    {
        var models = new JsonObject();
        foreach (var (k, v) in _models) models[k.ToString()] = v;
        var j = new JsonObject
        {
            ["mode"] = Mode.ToString(), ["localOnly"] = LocalOnly, ["gatewayUrl"] = GatewayUrl, ["customBaseUrl"] = CustomBaseUrl,
            ["models"] = models, ["workingResolution"] = WorkingResolution, ["clientId"] = ClientId, ["catalogVersion"] = AiModels.CatalogVersion,
        };
        _prefs.Set(PrefsKey, j.ToJsonString());
    }

    private void Changed(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
