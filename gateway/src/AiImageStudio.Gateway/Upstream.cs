using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace AiImageStudio.Gateway;

public sealed class UpstreamException(HttpStatusCode status, string code, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    public string Code { get; } = code;
    /// <summary>True when another model may succeed (model unavailable, rate limited, upstream 5xx).</summary>
    public bool Retryable => Code is "model_unavailable" or "rate_limited" or "upstream_unavailable" or "model_timeout" or "empty_response";
}

public interface IChatUpstream
{
    Task<JsonObject> CompleteAsync(string model, JsonArray messages, JsonArray? tools, CancellationToken ct);
}

/// <summary>Forwards OpenAI-compatible chat completions to OpenRouter.</summary>
public sealed class OpenRouterUpstream(HttpClient http, IOptions<GatewayOptions> options) : IChatUpstream
{
    public async Task<JsonObject> CompleteAsync(string model, JsonArray messages, JsonArray? tools, CancellationToken ct)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.OpenRouterApiKey))
            throw new UpstreamException(HttpStatusCode.ServiceUnavailable, "api_key_missing", "OpenRouter API key is not configured on the gateway.");

        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = messages.DeepClone(),
        };
        if (tools is { Count: > 0 })
        {
            body["tools"] = tools.DeepClone();
            body["tool_choice"] = "auto";
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, o.OpenRouterBaseUrl.TrimEnd('/') + "/chat/completions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.OpenRouterApiKey);
        req.Headers.TryAddWithoutValidation("HTTP-Referer", o.AppReferer);
        req.Headers.TryAddWithoutValidation("X-Title", o.AppTitle);

        HttpResponseMessage resp;
        try
        {
            resp = await http.SendAsync(req, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new UpstreamException(HttpStatusCode.BadGateway, "upstream_unavailable", "OpenRouter is unreachable: " + ex.Message);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new UpstreamException(HttpStatusCode.GatewayTimeout, "model_timeout", "OpenRouter timed out.");
        }

        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            var msg = TryErrorMessage(text) ?? resp.ReasonPhrase ?? "error";
            throw resp.StatusCode switch
            {
                HttpStatusCode.Unauthorized => new UpstreamException(HttpStatusCode.BadGateway, "invalid_api_key", "OpenRouter rejected the API key: " + msg),
                HttpStatusCode.PaymentRequired => new UpstreamException(HttpStatusCode.PaymentRequired, "quota_exhausted", "OpenRouter credits exhausted: " + msg),
                HttpStatusCode.TooManyRequests => new UpstreamException(HttpStatusCode.TooManyRequests, "rate_limited", "OpenRouter rate limit: " + msg),
                // e.g. "only available on agentic harnesses", region or moderation blocks: this model can't serve us, others may.
                HttpStatusCode.Forbidden => new UpstreamException(HttpStatusCode.BadGateway, "model_unavailable", "Model refused the request: " + msg),
                HttpStatusCode.NotFound or HttpStatusCode.BadRequest when msg.Contains("model", StringComparison.OrdinalIgnoreCase)
                    => new UpstreamException(HttpStatusCode.BadGateway, "model_unavailable", "Model unavailable: " + msg),
                _ => new UpstreamException(HttpStatusCode.BadGateway, "upstream_unavailable", $"OpenRouter error {(int)resp.StatusCode}: {msg}"),
            };
        }

        var json = JsonNode.Parse(text) as JsonObject
                   ?? throw new UpstreamException(HttpStatusCode.BadGateway, "upstream_unavailable", "OpenRouter returned invalid JSON.");
        if (json["error"] is JsonObject err)
            throw new UpstreamException(HttpStatusCode.BadGateway, "model_unavailable", err["message"]?.GetValue<string>() ?? "upstream error");
        return json;
    }

    private static string? TryErrorMessage(string text)
    {
        try { return JsonNode.Parse(text)?["error"]?["message"]?.GetValue<string>(); }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// Deterministic offline planner that imitates an OpenRouter tool-calling response. Used in tests and
/// local development before an API key is available. It maps keywords to the app's registered tools.
/// </summary>
public sealed class MockUpstream : IChatUpstream
{
    public Task<JsonObject> CompleteAsync(string model, JsonArray messages, JsonArray? tools, CancellationToken ct)
    {
        var last = messages.LastOrDefault() as JsonObject;
        var role = last?["role"]?.GetValue<string>();
        JsonObject message;

        if (role == "tool")
        {
            // Summarise tool results after the round trip.
            var results = messages.OfType<JsonObject>().Reverse().TakeWhile(m => m["role"]?.GetValue<string>() == "tool")
                .Select(m => m["content"]?.GetValue<string>() ?? "").Reverse().ToList();
            var failed = results.Any(r => r.Contains("\"ok\":false"));
            message = new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = failed
                    ? "Some steps could not be completed locally. Your original layer is unchanged."
                    : $"Done. I ran {results.Count} local operation(s); the original layer is preserved and you can undo or reject the result.",
            };
        }
        else
        {
            var text = (last?["content"]?.GetValue<string>() ?? "").ToLowerInvariant();
            var available = tools?.OfType<JsonObject>().Select(t => t["function"]?["name"]?.GetValue<string>()).Where(n => n != null).ToHashSet()
                            ?? new HashSet<string?>();
            var calls = Plan(text).Where(c => available.Count == 0 || available.Contains(c.name)).ToList();
            if (calls.Count == 0)
            {
                message = new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = "Could you clarify what you would like to change? For example: brighten, blur the background, remove the background, or turn it into an anime illustration.",
                };
            }
            else
            {
                var arr = new JsonArray();
                var i = 0;
                foreach (var (name, args) in calls)
                {
                    arr.Add(new JsonObject
                    {
                        ["id"] = $"call_{i++}",
                        ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = name, ["arguments"] = args.ToJsonString() },
                    });
                }
                message = new JsonObject { ["role"] = "assistant", ["content"] = null, ["tool_calls"] = arr };
            }
        }

        var resp = new JsonObject
        {
            ["id"] = "mock-" + Guid.NewGuid().ToString("N")[..8],
            ["model"] = model,
            ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["message"] = message, ["finish_reason"] = message.ContainsKey("tool_calls") ? "tool_calls" : "stop" }),
            ["usage"] = new JsonObject { ["prompt_tokens"] = 100, ["completion_tokens"] = 20, ["total_tokens"] = 120, ["cost"] = 0 },
        };
        return Task.FromResult(resp);
    }

    private static IEnumerable<(string name, JsonObject args)> Plan(string t)
    {
        bool Has(params string[] words) => words.Any(t.Contains);

        if (Has("undo")) { yield return ("undo", new JsonObject()); yield break; }
        if (Has("redo")) { yield return ("redo", new JsonObject()); yield break; }

        if (Has("remove the background", "remove background", "background removal"))
            yield return ("remove_background", new JsonObject { ["target"] = "active" });
        else if (Has("blur the background", "background blurry", "blurry background", "blur background"))
        {
            yield return ("segment_subject", new JsonObject { ["target"] = "active" });
            yield return ("apply_blur", new JsonObject { ["radius"] = 8, ["target"] = "background" });
        }
        else if (Has("blur"))
            yield return ("apply_blur", new JsonObject { ["radius"] = 4, ["target"] = "active" });

        if (Has("anime", "watercolor", "watercolour", "cartoon", "sketch", "painting", "illustration"))
        {
            var style = Has("watercolor", "watercolour") ? "watercolor" : Has("cartoon") ? "cartoon" : Has("sketch") ? "sketch" : Has("painting") && !Has("anime") ? "digital_painting" : "anime";
            yield return ("generate_image_variation", new JsonObject
            {
                ["prompt"] = t,
                ["style"] = style,
                ["strength"] = 0.6,
                ["target"] = "active",
            });
        }
        if (Has("sunset", "cinematic", "color grade", "colour grade", "warm", "teal"))
            yield return ("apply_color_grade", new JsonObject { ["preset"] = Has("sunset", "warm") ? "sunset" : "cinematic", ["intensity"] = 0.7, ["target"] = "active" });
        if (Has("brighter", "brighten", "brightness"))
            yield return ("adjust_brightness", new JsonObject { ["amount"] = Has("darker", "darken") ? -0.2 : 0.2, ["target"] = "active" });
        else if (Has("darker", "darken"))
            yield return ("adjust_brightness", new JsonObject { ["amount"] = -0.2, ["target"] = "active" });
        if (Has("contrast"))
            yield return ("adjust_contrast", new JsonObject { ["amount"] = 0.25, ["target"] = "active" });
        if (Has("saturat", "vivid", "vibrant"))
            yield return ("adjust_saturation", new JsonObject { ["amount"] = 0.3, ["target"] = "active" });
        if (Has("sharpen", "sharper"))
            yield return ("apply_sharpen", new JsonObject { ["amount"] = 0.6, ["target"] = "active" });
        if (Has("grayscale", "black and white", "monochrome"))
            yield return ("adjust_saturation", new JsonObject { ["amount"] = -1.0, ["target"] = "active" });
        if (Has("remove the person", "remove the object", "erase"))
            yield return ("inpaint_region", new JsonObject { ["x"] = 0.4, ["y"] = 0.3, ["width"] = 0.2, ["height"] = 0.4, ["target"] = "active" });
        if (Has("rotate"))
            yield return ("rotate_image", new JsonObject { ["degrees"] = 90 });
        if (Has("flip", "mirror"))
            yield return ("flip_image", new JsonObject { ["direction"] = "horizontal" });
        if (Has("export", "save as"))
            yield return ("export_image", new JsonObject { ["format"] = Has("jpg", "jpeg") ? "jpeg" : Has("webp") ? "webp" : "png", ["quality"] = 90 });
    }
}
