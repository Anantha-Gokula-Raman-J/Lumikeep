using Lumikeep.Core.Settings;

namespace Lumikeep.Core.Ai;

/// <summary>
/// Picks the chat transport for the effective AI mode on every turn, so a change in Settings applies to the next request.
/// The Anthropic transport is reused because it remembers thinking blocks between rounds.
/// </summary>
public sealed class TransportFactory(AppSettings settings, HttpClient http, FailoverPolicy policy, IChatTransport offline)
{
    private AnthropicTransport? _anthropic;

    public IChatTransport Current() => settings.EffectiveMode switch
    {
        AiMode.OpenAI => new OpenAiCompatibleTransport(http, "OpenAI", AiProviders.OpenAI.Endpoint, () => settings.KeyAsync(AiMode.OpenAI)),
        AiMode.Gemini => new OpenAiCompatibleTransport(http, "Google Gemini", AiProviders.Gemini.Endpoint, () => settings.KeyAsync(AiMode.Gemini)),
        AiMode.Custom => new OpenAiCompatibleTransport(http, "your provider", AiProviders.ChatEndpoint(settings.CustomBaseUrl), () => settings.KeyAsync(AiMode.Custom), keyRequired: false),
        AiMode.Anthropic => _anthropic ??= new AnthropicTransport(http, () => settings.KeyAsync(AiMode.Anthropic)),
        AiMode.OpenRouter => new OpenRouterTransport(http, () => settings.KeyAsync(AiMode.OpenRouter), AiModels.Defaults.Select(m => m.Id).ToList(), policy),
        AiMode.Gateway => new GatewayTransport(http, settings.GatewayUrl, settings.ClientId, settings.GatewayTokenAsync),
        _ => offline,
    };

    /// <summary>Model id sent with the next request.</summary>
    public string CurrentModel() => settings.EffectiveMode == AiMode.Offline ? "offline-planner" : settings.Model;

    /// <summary>Short status line for the chat header, e.g. "Claude Opus 5.5 · Anthropic".</summary>
    public static string Label(AppSettings s)
    {
        if (s.EffectiveMode == AiMode.Offline) return s.LocalOnly ? "On-device only (locked)" : "On-device only";
        var p = AiProviders.For(s.EffectiveMode);
        var model = p.SuggestedModels.FirstOrDefault(m => m.Id == s.Model)?.DisplayName ?? s.Model;
        return string.IsNullOrEmpty(model) ? p.Name : $"{model} · {p.Name}";
    }
}
