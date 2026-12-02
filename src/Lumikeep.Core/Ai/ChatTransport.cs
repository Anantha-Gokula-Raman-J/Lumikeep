using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Lumikeep.Core.Ai;

public sealed class AiException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;

    public string UserMessage => Code switch
    {
        "api_key_missing" => "Add your API key in Settings, or switch to on-device only.",
        "invalid_api_key" or "unauthorized" or "authentication_error" => "The API key was rejected. Check it in Settings.",
        "quota_exhausted" or "insufficient_quota" or "rate_limited" or "rate_limit_exceeded" => "The AI service quota is used up for now. Try again later or switch to on-device only.",
        "refused" => "The model declined this request. Try different wording.",
        "custom_endpoint_missing" => "Add the provider's API address in Settings.",
        "network" => "No connection to the AI service. On-device editing still works.",
        "privacy_violation" => "Blocked by the privacy guard: only text may leave the device.",
        "paid_model_not_allowed" => "OpenRouter here uses free models only.",
        _ => Message,
    };
}

public sealed record ModelAttempt(string Model, string Outcome, long ElapsedMs);

public sealed record ChatReply(JsonObject Message, string Model, bool FallbackUsed, IReadOnlyList<ModelAttempt> Attempts, string? FailedModel = null, string? FailureCode = null);

public interface IChatTransport
{
    string DisplayName { get; }
    bool IsNetwork { get; }
    Task<ChatReply> CompleteAsync(JsonArray messages, JsonArray tools, string model, CancellationToken ct);
}

/// <summary>Timeouts, attempt limits and cooldowns shared by direct and gateway transports.</summary>
public sealed class FailoverPolicy
{
    public TimeSpan ModelTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromSeconds(100);
    public int MaxAttempts { get; init; } = 5;
    public TimeSpan Cooldown { get; init; } = TimeSpan.FromMinutes(2);
    private readonly Dictionary<string, DateTime> _failedAt = new();

    public static readonly HashSet<string> Retryable =
        ["model_timeout", "model_unavailable", "empty_response", "upstream_unavailable", "rate_limited", "invalid_response"];

    public void Failed(string model) { lock (_failedAt) _failedAt[model] = DateTime.UtcNow; }
    public void Succeeded(string model) { lock (_failedAt) _failedAt.Remove(model); }

    /// <summary>Healthy models keep their order; models that failed recently go to the back.</summary>
    public List<string> Order(IEnumerable<string> candidates)
    {
        var list = candidates.Distinct().ToList();
        lock (_failedAt)
        {
            var now = DateTime.UtcNow;
            return list.OrderBy(m => _failedAt.TryGetValue(m, out var t) && now - t < Cooldown ? 1 : 0).ToList();
        }
    }
}

/// <summary>Base for network transports. <see cref="PostJsonAsync"/> is the only network POST and always runs the privacy guard.</summary>
public abstract class ChatTransportBase(HttpClient http) : IChatTransport
{
    protected HttpClient Http { get; } = http;
    public abstract string DisplayName { get; }
    public bool IsNetwork => true;
    public abstract Task<ChatReply> CompleteAsync(JsonArray messages, JsonArray tools, string model, CancellationToken ct);

    protected async Task<JsonObject> PostJsonAsync(string url, JsonObject body, IDictionary<string, string> headers, TimeSpan timeout, CancellationToken ct,
        bool typedBlocks = false, ISet<JsonNode>? opaque = null)
    {
        try { PrivacyGuard.AssertTextOnly(body, typedBlocks, opaque); }
        catch (PrivacyViolationException ex) { throw new AiException("privacy_violation", ex.Message); }

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        foreach (var (k, v) in headers)
        {
            if (k == "Authorization") req.Headers.Authorization = AuthenticationHeaderValue.Parse(v);
            else req.Headers.TryAddWithoutValidation(k, v);
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        HttpResponseMessage resp;
        try { resp = await Http.SendAsync(req, cts.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new AiException("model_timeout", "The model did not answer in time."); }
        catch (HttpRequestException ex) { throw new AiException("network", $"Network error: {ex.Message}"); }
        using (resp)
        {
            string text;
            try { text = await resp.Content.ReadAsStringAsync(cts.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new AiException("model_timeout", "The model did not answer in time."); }
            JsonObject? json = null;
            try { json = JsonNode.Parse(text) as JsonObject; } catch { /* non-JSON error page */ }
            if (!resp.IsSuccessStatusCode) throw MapHttpError(resp.StatusCode, json, text);
            return json ?? throw new AiException("invalid_response", "The AI service returned an unreadable response.");
        }
    }

    internal static AiException MapHttpError(HttpStatusCode status, JsonObject? json, string raw)
    {
        var err = json?["error"];
        string? code = err?["code"]?.ToString();
        string message = err?["message"]?.ToString() ?? (raw.Length > 200 ? raw[..200] : raw);
        if (code is not null && !int.TryParse(code, out _)) return new AiException(code, message); // gateway error codes
        return (int)status switch
        {
            401 => new AiException("invalid_api_key", message),
            402 => new AiException("quota_exhausted", message),
            403 => new AiException("model_unavailable", message),
            404 => new AiException("model_unavailable", message),
            408 => new AiException("model_timeout", message),
            413 => new AiException("payload_too_large", message),
            429 => new AiException("rate_limited", message),
            >= 500 => new AiException("upstream_unavailable", message),
            _ => new AiException("invalid_request", message),
        };
    }
}

/// <summary>Direct OpenRouter client (user's key, stored in secure storage). Free models only, with failover.</summary>
public sealed class OpenRouterTransport(HttpClient http, Func<Task<string?>> apiKey, IReadOnlyList<string> freeCatalog, FailoverPolicy policy)
    : ChatTransportBase(http)
{
    public const string Endpoint = "https://openrouter.ai/api/v1/chat/completions";
    public override string DisplayName => "OpenRouter";

    public override async Task<ChatReply> CompleteAsync(JsonArray messages, JsonArray tools, string model, CancellationToken ct)
    {
        if (!AiModelInfo.LooksFree(model)) throw new AiException("paid_model_not_allowed", $"'{model}' is not a free model.");
        var key = await apiKey();
        if (string.IsNullOrWhiteSpace(key)) throw new AiException("api_key_missing", "No OpenRouter API key is set.");

        var candidates = policy.Order(new[] { model }.Concat(freeCatalog.Where(AiModelInfo.LooksFree))).Take(policy.MaxAttempts).ToList();
        var attempts = new List<ModelAttempt>();
        var started = DateTime.UtcNow;
        AiException? last = null;
        string? firstFailed = null;
        foreach (var m in candidates)
        {
            if (DateTime.UtcNow - started > policy.TotalTimeout) break;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var body = new JsonObject
            {
                ["model"] = m,
                ["messages"] = messages.DeepClone(), // identical full context on every attempt
                ["tools"] = tools.DeepClone(),
                ["tool_choice"] = "auto",
                ["temperature"] = 0.2,
            };
            try
            {
                var json = await PostJsonAsync(Endpoint, body, new Dictionary<string, string>
                {
                    ["Authorization"] = $"Bearer {key}",
                    ["X-Title"] = "Lumikeep",
                }, policy.ModelTimeout, ct);
                var msg = json["choices"]?[0]?["message"] as JsonObject;
                if (msg is null || (string.IsNullOrWhiteSpace(msg["content"]?.ToString()) && msg["tool_calls"] is not JsonArray { Count: > 0 }))
                    throw new AiException("empty_response", "The model returned an empty reply.");
                policy.Succeeded(m);
                attempts.Add(new ModelAttempt(m, "ok", sw.ElapsedMilliseconds));
                return new ChatReply(msg, m, m != model, attempts, firstFailed, last?.Code);
            }
            catch (AiException ex) when (FailoverPolicy.Retryable.Contains(ex.Code))
            {
                policy.Failed(m);
                attempts.Add(new ModelAttempt(m, ex.Code, sw.ElapsedMilliseconds));
                firstFailed ??= m;
                last = ex;
            }
        }
        throw last ?? new AiException("model_unavailable", "No free model answered.");
    }
}

/// <summary>Client for the Lumikeep/TomatoStudio text-only gateway (POST /v1/chat). The gateway holds the key and does failover.</summary>
public sealed class GatewayTransport(HttpClient http, string baseUrl, string clientId, Func<Task<string?>> token) : ChatTransportBase(http)
{
    public override string DisplayName => "your gateway";

    public override async Task<ChatReply> CompleteAsync(JsonArray messages, JsonArray tools, string model, CancellationToken ct)
    {
        var headers = new Dictionary<string, string> { ["X-Client-Id"] = clientId };
        var t = await token();
        if (!string.IsNullOrWhiteSpace(t)) headers["Authorization"] = $"Bearer {t}";
        var body = new JsonObject { ["model"] = model, ["messages"] = messages.DeepClone(), ["tools"] = tools.DeepClone() };
        var json = await PostJsonAsync(baseUrl.TrimEnd('/') + "/v1/chat", body, headers, TimeSpan.FromSeconds(120), ct);
        var msg = json["message"] as JsonObject ?? throw new AiException("invalid_response", "Gateway reply has no message.");
        var attempts = (json["attempts"] as JsonArray)?.Select(a => new ModelAttempt(
            a?["model"]?.ToString() ?? "?", a?["outcome"]?.ToString() ?? "?", (long)(a?["elapsedMs"]?.GetValue<double>() ?? 0))).ToList() ?? [];
        var used = json["model"]?.ToString() ?? model;
        var failed = attempts.FirstOrDefault(a => a.Outcome != "ok");
        return new ChatReply(msg, used, json["fallbackUsed"]?.GetValue<bool>() ?? used != model, attempts, failed?.Model, failed?.Outcome);
    }

    /// <summary>GET /health — returns a short status line.</summary>
    public async Task<string> HealthAsync(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var text = await Http.GetStringAsync(baseUrl.TrimEnd('/') + "/health", cts.Token);
            var j = JsonNode.Parse(text);
            var key = j?["apiKeyConfigured"] ?? j?["keyConfigured"];
            var images = j?["acceptsImages"]?.ToString() == "false" ? "text only" : "check gateway";
            return $"Gateway {j?["status"]} · mode {j?["mode"]} · key on server: {(key?.ToString() == "true" ? "yes" : "no")} · {images}";
        }
        catch (Exception ex) { throw new AiException("network", $"Gateway not reachable: {ex.Message}"); }
    }
}
