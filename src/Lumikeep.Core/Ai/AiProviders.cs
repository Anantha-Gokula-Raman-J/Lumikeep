using Lumikeep.Core.Settings;

namespace Lumikeep.Core.Ai;

/// <summary>How a provider is called on the wire.</summary>
public enum ProviderProtocol { None, OpenAiChat, AnthropicMessages, Gateway }

/// <summary>
/// One AI service the user can connect with their own API key. Only text is ever sent to any of them.
/// </summary>
public sealed record AiProviderInfo(
    AiMode Mode,
    string Name,
    string Tagline,
    ProviderProtocol Protocol,
    string Endpoint,
    string KeyPrefix,
    string KeyPage,
    string DefaultModel,
    IReadOnlyList<AiModelInfo> SuggestedModels,
    bool FreeOnly = false,
    bool NeedsKey = true,
    bool NeedsBaseUrl = false);

public static class AiProviders
{
    public const string AnthropicVersion = "2023-06-01";

    public static readonly AiProviderInfo Offline = new(AiMode.Offline, "On-device only", "Works offline. Understands common edits.",
        ProviderProtocol.None, "", "", "", "offline-planner", [], NeedsKey: false);

    public static readonly AiProviderInfo OpenAI = new(AiMode.OpenAI, "OpenAI", "ChatGPT models with your OpenAI API key.",
        ProviderProtocol.OpenAiChat, "https://api.openai.com/v1/chat/completions", "sk-", "platform.openai.com/api-keys", "gpt-5-mini",
        [new("gpt-5-mini", "GPT-5 mini"), new("gpt-5", "GPT-5"), new("gpt-4.1-mini", "GPT-4.1 mini")]);

    public static readonly AiProviderInfo Anthropic = new(AiMode.Anthropic, "Anthropic", "Claude models with your Anthropic API key.",
        ProviderProtocol.AnthropicMessages, "https://api.anthropic.com/v1/messages", "sk-ant-", "console.anthropic.com/settings/keys", "claude-opus-5-5",
        [new("claude-opus-5-5", "Claude Opus 5.5"), new("claude-sonnet-5-5", "Claude Sonnet 5.5"), new("claude-haiku-5-5", "Claude Haiku 5.5")]);

    public static readonly AiProviderInfo Gemini = new(AiMode.Gemini, "Google Gemini", "Gemini models with your Google AI Studio key.",
        ProviderProtocol.OpenAiChat, "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions", "AIza", "aistudio.google.com/apikey", "gemini-2.5-flash",
        [new("gemini-2.5-flash", "Gemini 2.5 Flash"), new("gemini-2.5-pro", "Gemini 2.5 Pro")]);

    public static readonly AiProviderInfo OpenRouter = new(AiMode.OpenRouter, "OpenRouter", "Free models from many labs with one key.",
        ProviderProtocol.OpenAiChat, OpenRouterTransport.Endpoint, "sk-or-", "openrouter.ai/keys", AiModels.Defaults[0].Id, AiModels.Defaults, FreeOnly: true);

    public static readonly AiProviderInfo Custom = new(AiMode.Custom, "Other provider", "Any OpenAI-compatible API: Groq, Mistral, DeepSeek, Ollama and more.",
        ProviderProtocol.OpenAiChat, "", "", "", "", [], NeedsBaseUrl: true);

    public static readonly AiProviderInfo Gateway = new(AiMode.Gateway, "Self-hosted gateway", "A Lumikeep gateway that keeps the key off this device.",
        ProviderProtocol.Gateway, "", "", "", AiModels.Defaults[0].Id, AiModels.Defaults, FreeOnly: true, NeedsKey: false, NeedsBaseUrl: true);

    /// <summary>Display order in Settings: the services most people hold a key for come first.</summary>
    public static readonly IReadOnlyList<AiProviderInfo> All = [OpenAI, Anthropic, Gemini, OpenRouter, Custom, Gateway, Offline];

    public static AiProviderInfo For(AiMode mode) => All.First(p => p.Mode == mode);

    /// <summary>Guesses the provider from a pasted key's prefix; null when it cannot tell.</summary>
    public static AiMode? Detect(string? key)
    {
        var k = key?.Trim() ?? "";
        if (k.StartsWith("sk-ant-", StringComparison.Ordinal)) return AiMode.Anthropic;
        if (k.StartsWith("sk-or-", StringComparison.Ordinal)) return AiMode.OpenRouter;
        if (k.StartsWith("AIza", StringComparison.Ordinal)) return AiMode.Gemini;
        if (k.StartsWith("sk-", StringComparison.Ordinal)) return AiMode.OpenAI;
        return null;
    }

    /// <summary>A model id is allowed for the provider (OpenRouter and the gateway: free models only).</summary>
    public static bool Allows(AiProviderInfo p, string? model) =>
        !string.IsNullOrWhiteSpace(model) && model.Length <= 120 && !model.Any(char.IsWhiteSpace) && (!p.FreeOnly || AiModelInfo.LooksFree(model));

    /// <summary>Normalises a custom base URL to its chat-completions endpoint ("https://api.groq.com/openai/v1" → ".../chat/completions").</summary>
    public static string? ChatEndpoint(string? baseUrl)
    {
        var u = baseUrl?.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(u) || !Uri.TryCreate(u, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && IsLocalHost(uri.Host))) return null;
        return u.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase) ? u : u + "/chat/completions";
    }

    /// <summary>Plain http is allowed only to this machine or the Android emulator host.</summary>
    public static bool IsLocalHost(string host) => host is "localhost" or "127.0.0.1" or "10.0.2.2" or "[::1]" or "::1";
}
