namespace AiImageStudio.Gateway;

/// <summary>Gateway configuration (section "Gateway"). Text-only proxy to OpenRouter.</summary>
public sealed class GatewayOptions
{
    /// <summary>"Live" forwards to OpenRouter; "Mock" uses the deterministic local planner (no network, for tests/dev).</summary>
    public string Mode { get; set; } = "Mock";
    public string OpenRouterBaseUrl { get; set; } = "https://openrouter.ai/api/v1";
    /// <summary>Shared OpenRouter key. Supply via user-secrets or env var Gateway__OpenRouterApiKey, never commit.</summary>
    public string? OpenRouterApiKey { get; set; }
    /// <summary>Optional bearer tokens clients must present. Empty = open (development only).</summary>
    public List<string> AccessTokens { get; set; } = new();
    public int MaxRequestsPerClientPerDay { get; set; } = 200;
    /// <summary>Hard cap on request body size. Text-only payloads are small; anything larger is suspicious.</summary>
    public int MaxRequestBytes { get; set; } = 256 * 1024;
    public int MaxMessages { get; set; } = 60;
    public string DefaultModel { get; set; } = "nvidia/nemotron-3.5-super-vl:free";

    /// <summary>When true (default) only models flagged Free can ever be called, whatever the client asks.</summary>
    public bool FreeOnly { get; set; } = true;

    /// <summary>Per-model attempt timeout. A model that does not answer in time is abandoned and the next one is tried.</summary>
    public int ModelTimeoutSeconds { get; set; } = 30;

    /// <summary>Overall budget for one /v1/chat call across all fallback attempts.</summary>
    public int TotalTimeoutSeconds { get; set; } = 100;

    /// <summary>Maximum number of models tried for one request.</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>After a model's explicit fallbacks, continue with the remaining free catalog models in order.</summary>
    public bool FallbackToAllFree { get; set; } = true;

    /// <summary>A model that just failed is moved to the back of the queue for this long.</summary>
    public int ModelCooldownSeconds { get; set; } = 120;

    public List<ModelEntry> Models { get; set; } = new();
    public string AppReferer { get; set; } = "https://github.com/Anantha-Gokula-Raman-J/Lumikeep";
    public string AppTitle { get; set; } = "Lumikeep";
}

public sealed class ModelEntry
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool Free { get; set; }
    public bool SupportsTools { get; set; } = true;
    public List<string> Fallbacks { get; set; } = new();
}
