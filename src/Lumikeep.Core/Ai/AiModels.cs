namespace Lumikeep.Core.Ai;

public sealed record AiModelInfo(string Id, string DisplayName)
{
    /// <summary>Free OpenRouter models carry the ":free" suffix. Lumikeep never calls paid models.</summary>
    public bool Free => LooksFree(Id);
    public static bool LooksFree(string id) => id.EndsWith(":free", StringComparison.OrdinalIgnoreCase);
}

public static class AiModels
{
    /// <summary>Bump when <see cref="Defaults"/> changes so saved settings pick up the new list.</summary>
    public const int CatalogVersion = 1;

    /// <summary>
    /// Free OpenRouter models with tool calling, in failover order (ranked by the TomatoStudio tool-calling benchmark).
    /// Excluded on purpose: thinkingmachines/inkling-2-small:free (403 for API use) and perplexity/pplx-decider-flash-v1.3:free (delisted).
    /// </summary>
    public static readonly IReadOnlyList<AiModelInfo> Defaults =
    [
        new("nvidia/nemotron-3.5-super-vl:free", "Nemotron 3.5 Super VL"),
        new("liquid/lfm-3-1.7b:free", "Liquid LFM 3 1.7B"),
        new("dots-studio/dots-3-note-preview:free", "dots.3 note preview"),
        new("particle-ai/particle-1:free", "Particle 1"),
        new("baidu/ernie-5.5-flash-preview:free", "ERNIE 5.5 Flash preview"),
        new("cohere/north-mini-code:free", "Cohere North mini code"),
        new("nvidia/nemotron-3.5-lightning:free", "Nemotron 3.5 Lightning"),
        new("google/gemma-4-31b-it:free", "Gemma 4 31B"),
        new("nvidia/nemotron-3-ultra-550b-a55b:free", "Nemotron 3 Ultra 550B"),
        new("inclusionai/ling-3.2-flash:free", "Ling 3.2 Flash"),
        new("google/gemma-4-26b-a4b-it:free", "Gemma 4 26B A4B"),
    ];
}
