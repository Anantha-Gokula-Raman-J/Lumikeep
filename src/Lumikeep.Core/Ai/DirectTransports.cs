using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Lumikeep.Core.Ai;

/// <summary>
/// Any OpenAI-compatible chat-completions API called with the user's own key (OpenAI, Google Gemini, Groq, Mistral, DeepSeek, Ollama...).
/// One model, the user's choice; no failover between paid models. Text only, through <see cref="ChatTransportBase.PostJsonAsync"/>.
/// </summary>
public sealed class OpenAiCompatibleTransport(HttpClient http, string providerName, string? endpoint, Func<Task<string?>> apiKey, bool keyRequired = true)
    : ChatTransportBase(http)
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(90);
    public override string DisplayName => providerName;

    public override async Task<ChatReply> CompleteAsync(JsonArray messages, JsonArray tools, string model, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) throw new AiException("custom_endpoint_missing", $"No API address is set for {providerName}.");
        if (string.IsNullOrWhiteSpace(model)) throw new AiException("invalid_request", "Choose a model in Settings.");
        var key = await apiKey();
        if (keyRequired && string.IsNullOrWhiteSpace(key)) throw new AiException("api_key_missing", $"No {providerName} API key is set.");

        // No temperature: reasoning models (GPT-5 family) accept only the default.
        var body = new JsonObject { ["model"] = model, ["messages"] = messages.DeepClone() };
        if (tools.Count > 0) { body["tools"] = tools.DeepClone(); body["tool_choice"] = "auto"; }
        var headers = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(key)) headers["Authorization"] = $"Bearer {key}";

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var json = await PostJsonAsync(endpoint, body, headers, Timeout, ct);
        var msg = json["choices"]?[0]?["message"] as JsonObject;
        if (msg is null || (string.IsNullOrWhiteSpace(msg["content"]?.ToString()) && msg["tool_calls"] is not JsonArray { Count: > 0 }))
            throw new AiException("empty_response", "The model returned an empty reply.");
        var used = json["model"]?.ToString() is { Length: > 0 } m ? m : model;
        return new ChatReply(msg, used, false, [new ModelAttempt(used, "ok", sw.ElapsedMilliseconds)]);
    }
}

/// <summary>
/// Claude through the Anthropic Messages API with the user's own key. Converts the assistant's OpenAI-format history
/// (system, user, assistant tool_calls, tool results) to Messages content blocks and back. Thinking blocks the API returns
/// are kept in memory and sent back unchanged with the turn they belong to, as the API requires; the privacy guard skips
/// only those exact block objects (by reference). Text and tool blocks are inspected like every other payload.
/// </summary>
public sealed partial class AnthropicTransport(HttpClient http, Func<Task<string?>> apiKey) : ChatTransportBase(http)
{
    public const int MaxTokens = 16000;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);
    public override string DisplayName => "Claude via Anthropic";

    /// <summary>Raw assistant content from earlier responses, keyed by the turn's first tool_use id or its text.</summary>
    private readonly Dictionary<string, JsonArray> _raw = new();

    [GeneratedRegex("[^a-zA-Z0-9_-]")]
    private static partial Regex IdChars();

    internal static string SafeId(string? id) => string.IsNullOrEmpty(id) ? "call" : IdChars().Replace(id, "_");

    /// <summary>Models that take the server-side refusal fallback ("fallbacks": "default").</summary>
    internal static bool SupportsFallbacks(string model) =>
        model is "claude-opus-5-5" or "claude-sonnet-5-5" or "claude-opus-5" || model.StartsWith("claude-fable-5", StringComparison.Ordinal);

    public override async Task<ChatReply> CompleteAsync(JsonArray messages, JsonArray tools, string model, CancellationToken ct)
    {
        var key = await apiKey();
        if (string.IsNullOrWhiteSpace(key)) throw new AiException("api_key_missing", "No Anthropic API key is set.");
        var opaque = new HashSet<JsonNode>(ReferenceEqualityComparer.Instance);
        var (system, converted) = Convert(messages, opaque);
        var body = new JsonObject { ["model"] = model, ["max_tokens"] = MaxTokens, ["messages"] = converted };
        if (system.Length > 0) body["system"] = system;
        if (tools.Count > 0) body["tools"] = ConvertTools(tools);
        var headers = new Dictionary<string, string> { ["x-api-key"] = key, ["anthropic-version"] = AiProviders.AnthropicVersion };
        if (SupportsFallbacks(model))
        {
            body["fallbacks"] = "default";
            headers["anthropic-beta"] = "server-side-fallback-2026-07-01";
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var json = await PostJsonAsync(AiProviders.Anthropic.Endpoint, body, headers, Timeout, ct, typedBlocks: true, opaque: opaque);
        if (json["stop_reason"]?.ToString() == "refusal") throw new AiException("refused", "The model declined this request.");
        var content = json["content"] as JsonArray ?? throw new AiException("invalid_response", "The reply has no content.");
        var msg = ToOpenAiMessage(content);
        if (string.IsNullOrWhiteSpace(msg["content"]?.ToString()) && msg["tool_calls"] is not JsonArray { Count: > 0 })
            throw new AiException("empty_response", "The model returned an empty reply.");
        Remember(msg, content);
        var used = json["model"]?.ToString() is { Length: > 0 } m ? m : model;
        return new ChatReply(msg, used, false, [new ModelAttempt(used, "ok", sw.ElapsedMilliseconds)]);
    }

    private static string? TurnKey(JsonObject openAiAssistant) =>
        openAiAssistant["tool_calls"] is JsonArray { Count: > 0 } calls ? "tool:" + SafeId(calls[0]?["id"]?.ToString())
        : openAiAssistant["content"]?.ToString() is { Length: > 0 } t ? "text:" + t.Trim() : null;

    private void Remember(JsonObject msg, JsonArray content)
    {
        if (!content.Any(b => b?["type"]?.ToString() is "thinking" or "redacted_thinking")) return;
        if (TurnKey(msg) is { } k)
        {
            _raw[k] = (JsonArray)content.DeepClone();
            if (_raw.Count > 64) _raw.Remove(_raw.Keys.First());
        }
    }

    /// <summary>Messages API response blocks → one OpenAI-format assistant message.</summary>
    internal static JsonObject ToOpenAiMessage(JsonArray content)
    {
        var text = string.Join("\n", content.Where(b => b?["type"]?.ToString() == "text").Select(b => b!["text"]?.ToString() ?? "")).Trim();
        var calls = new JsonArray();
        foreach (var b in content.Where(b => b?["type"]?.ToString() == "tool_use"))
            calls.Add(new JsonObject
            {
                ["id"] = b!["id"]?.ToString(), ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = b["name"]?.ToString(), ["arguments"] = (b["input"] ?? new JsonObject()).ToJsonString() },
            });
        var msg = new JsonObject { ["role"] = "assistant", ["content"] = text };
        if (calls.Count > 0) msg["tool_calls"] = calls;
        return msg;
    }

    /// <summary>OpenAI tool definitions → Messages API tools.</summary>
    internal static JsonArray ConvertTools(JsonArray tools)
    {
        var result = new JsonArray();
        foreach (var t in tools)
        {
            var f = t?["function"];
            if (f is null) continue;
            result.Add(new JsonObject
            {
                ["name"] = f["name"]?.ToString(),
                ["description"] = f["description"]?.ToString() ?? "",
                ["input_schema"] = f["parameters"]?.DeepClone() ?? new JsonObject { ["type"] = "object" },
            });
        }
        return result;
    }

    /// <summary>OpenAI-format conversation → (system text, Messages API messages). Consecutive tool results become one user message.</summary>
    internal (string system, JsonArray messages) Convert(JsonArray messages, ISet<JsonNode> opaque)
    {
        var system = new List<string>();
        var result = new JsonArray();
        JsonArray? pendingResults = null;

        void Flush()
        {
            if (pendingResults is null) return;
            result.Add(new JsonObject { ["role"] = "user", ["content"] = pendingResults });
            pendingResults = null;
        }

        foreach (var node in messages)
        {
            if (node is not JsonObject m) continue;
            var role = m["role"]?.ToString();
            var text = m["content"]?.ToString() ?? "";
            switch (role)
            {
                case "system":
                    system.Add(text);
                    break;
                case "tool":
                    pendingResults ??= [];
                    pendingResults.Add(new JsonObject
                    {
                        ["type"] = "tool_result", ["tool_use_id"] = SafeId(m["tool_call_id"]?.ToString()), ["content"] = text,
                    });
                    break;
                case "assistant":
                    Flush();
                    result.Add(new JsonObject { ["role"] = "assistant", ["content"] = AssistantBlocks(m, opaque) });
                    break;
                default:
                    Flush();
                    result.Add(new JsonObject { ["role"] = "user", ["content"] = text.Length > 0 ? text : "(empty)" });
                    break;
            }
        }
        Flush();
        return (string.Join("\n\n", system), result);
    }

    private JsonArray AssistantBlocks(JsonObject m, ISet<JsonNode> opaque)
    {
        if (TurnKey(m) is { } k && _raw.TryGetValue(k, out var raw))
        {
            var copy = (JsonArray)raw.DeepClone();
            foreach (var b in copy)
                if (b is JsonObject bo && bo["type"]?.ToString() is "thinking" or "redacted_thinking") opaque.Add(bo);
            return copy;
        }
        var blocks = new JsonArray();
        var text = m["content"]?.ToString();
        if (!string.IsNullOrWhiteSpace(text)) blocks.Add(new JsonObject { ["type"] = "text", ["text"] = text });
        if (m["tool_calls"] is JsonArray calls)
            foreach (var c in calls)
            {
                JsonNode input;
                try { input = JsonNode.Parse(c?["function"]?["arguments"]?.ToString() ?? "{}") as JsonObject ?? new JsonObject(); }
                catch { input = new JsonObject(); }
                blocks.Add(new JsonObject
                {
                    ["type"] = "tool_use", ["id"] = SafeId(c?["id"]?.ToString()), ["name"] = c?["function"]?["name"]?.ToString(), ["input"] = input,
                });
            }
        if (blocks.Count == 0) blocks.Add(new JsonObject { ["type"] = "text", ["text"] = "Done." });
        return blocks;
    }
}
