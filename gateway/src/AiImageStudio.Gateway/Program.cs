using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiImageStudio.Gateway;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
builder.Services.Configure<GatewayOptions>(builder.Configuration.GetSection("Gateway"));
builder.Services.AddSingleton<UsageTracker>();
builder.Services.AddSingleton<ModelHealth>();
builder.Services.AddHttpClient<OpenRouterUpstream>(c => c.Timeout = TimeSpan.FromSeconds(90));
builder.Services.AddSingleton<MockUpstream>();
builder.Services.AddTransient<IChatUpstream>(sp =>
{
    var mode = sp.GetRequiredService<IOptions<GatewayOptions>>().Value.Mode;
    return string.Equals(mode, "Live", StringComparison.OrdinalIgnoreCase)
        ? sp.GetRequiredService<OpenRouterUpstream>()
        : sp.GetRequiredService<MockUpstream>();
});

var app = builder.Build();

// Never log request bodies: they may contain user prompts. Only status lines are logged by default.

app.MapGet("/health", (IOptions<GatewayOptions> o) => Results.Ok(new
{
    status = "ok",
    mode = o.Value.Mode,
    apiKeyConfigured = !string.IsNullOrWhiteSpace(o.Value.OpenRouterApiKey),
    acceptsImages = false,
}));

var v1 = app.MapGroup("/v1").AddEndpointFilter(async (ctx, next) =>
{
    var o = ctx.HttpContext.RequestServices.GetRequiredService<IOptions<GatewayOptions>>().Value;
    if (o.AccessTokens.Count > 0)
    {
        var auth = ctx.HttpContext.Request.Headers.Authorization.ToString();
        var token = auth.StartsWith("Bearer ", StringComparison.Ordinal) ? auth[7..] : "";
        if (!o.AccessTokens.Contains(token))
            return Error(HttpStatusCode.Unauthorized, "unauthorized", "Missing or invalid gateway access token.");
    }
    return await next(ctx);
});

v1.MapGet("/models", (IOptions<GatewayOptions> o) => Results.Ok(new
{
    defaultModel = o.Value.DefaultModel,
    models = o.Value.Models.Select(m => new { m.Id, m.DisplayName, m.Free, m.SupportsTools, m.Fallbacks }),
}));

v1.MapGet("/usage", (HttpContext http, UsageTracker usage, IOptions<GatewayOptions> o) =>
{
    var client = ClientId(http);
    var u = usage.Get(client);
    return Results.Ok(new
    {
        clientId = client,
        day = u.Day.ToString("yyyy-MM-dd"),
        requests = u.Requests,
        dailyLimit = o.Value.MaxRequestsPerClientPerDay,
        remaining = Math.Max(0, o.Value.MaxRequestsPerClientPerDay - u.Requests),
        promptTokens = u.PromptTokens,
        completionTokens = u.CompletionTokens,
        costUsd = u.CostUsd,
    });
});

v1.MapPost("/chat", async (HttpContext http, IChatUpstream upstream, UsageTracker usage, ModelHealth health, IOptions<GatewayOptions> opt, CancellationToken ct) =>
{
    var o = opt.Value;
    if (http.Request.ContentLength is long len && len > o.MaxRequestBytes)
        return Error(HttpStatusCode.RequestEntityTooLarge, "payload_too_large", "Request too large. The gateway accepts text only.");

    var ctype = http.Request.ContentType ?? "";
    if (!ctype.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
        return Error(HttpStatusCode.UnsupportedMediaType, "unsupported_media_type", "Only application/json text requests are accepted.");

    using var reader = new StreamReader(http.Request.Body);
    var buf = new char[o.MaxRequestBytes + 1];
    var read = await reader.ReadBlockAsync(buf, ct);
    if (read > o.MaxRequestBytes)
        return Error(HttpStatusCode.RequestEntityTooLarge, "payload_too_large", "Request too large. The gateway accepts text only.");

    JsonObject? body;
    try { body = JsonNode.Parse(new string(buf, 0, read)) as JsonObject; }
    catch (JsonException) { body = null; }
    if (body is null) return Error(HttpStatusCode.BadRequest, "invalid_request", "Body must be a JSON object.");

    var violation = PrivacyGuard.Inspect(body);
    if (violation != null)
        return Error(HttpStatusCode.BadRequest, "privacy_violation", "Image data is never accepted by the gateway. " + violation);

    if (body["messages"] is not JsonArray messages || messages.Count == 0)
        return Error(HttpStatusCode.BadRequest, "invalid_request", "'messages' must be a non-empty array.");
    if (messages.Count > o.MaxMessages)
        return Error(HttpStatusCode.BadRequest, "invalid_request", $"At most {o.MaxMessages} messages per request.");
    foreach (var m in messages)
    {
        var role = (m?["role"] as JsonValue)?.TryGetValue<string>(out var r) == true ? r : null;
        if (role is not ("system" or "user" or "assistant" or "tool"))
            return Error(HttpStatusCode.BadRequest, "invalid_request", "Each message needs role system|user|assistant|tool.");
        if (m?["content"] is JsonArray)
            return Error(HttpStatusCode.BadRequest, "privacy_violation", "Multi-part content is not accepted; send plain text.");
    }
    var tools = body["tools"] as JsonArray;
    if (tools != null && tools.Any(t => t?["type"]?.GetValue<string>() != "function" || t?["function"]?["name"] is null))
        return Error(HttpStatusCode.BadRequest, "invalid_request", "Tools must be function definitions with a name.");

    var modelId = (body["model"] as JsonValue)?.GetValue<string>() ?? o.DefaultModel;
    var allowPaid = (body["allowPaid"] as JsonValue)?.TryGetValue<bool>(out var ap) == true && ap;
    var catalog = o.Models.ToDictionary(m => m.Id);
    if (!catalog.TryGetValue(modelId, out var model))
        return Error(HttpStatusCode.NotFound, "model_unknown", $"Model '{modelId}' is not in the gateway catalog.");
    if (!model.Free && o.FreeOnly)
        return Error(HttpStatusCode.Forbidden, "paid_model_not_allowed", $"'{modelId}' is not a free model. This gateway only serves free models.");
    if (!model.Free && !allowPaid)
        return Error(HttpStatusCode.Forbidden, "paid_model_not_allowed", $"'{modelId}' is a paid model. Enable paid models in Settings to use it.");

    var client = ClientId(http);
    if (!usage.TryConsume(client, o.MaxRequestsPerClientPerDay))
        return Error(HttpStatusCode.TooManyRequests, "quota_exhausted", "Daily request quota reached. Manual editing still works offline.");

    // Fallbacks never escalate tier (SRS §4.5); with FreeOnly they are free models only.
    var candidates = Failover.Candidates(model, o, allowPaid, health);
    try
    {
        var result = await Failover.RunAsync(upstream, candidates, messages, tools, o, health, ct);
        var resp = result.Response;
        var u = resp["usage"];
        usage.AddTokens(client,
            (u?["prompt_tokens"] as JsonValue)?.GetValue<int>() ?? 0,
            (u?["completion_tokens"] as JsonValue)?.GetValue<int>() ?? 0,
            u?["cost"] is JsonValue cv && cv.TryGetValue<double>(out var cost) ? cost : 0);
        return Results.Json(new JsonObject
        {
            ["model"] = result.Model.Id,
            ["requestedModel"] = model.Id,
            ["fallbackUsed"] = result.Model.Id != model.Id,
            ["attempts"] = AttemptsJson(result.Attempts),
            ["message"] = resp["choices"]?[0]?["message"]?.DeepClone(),
            ["finishReason"] = resp["choices"]?[0]?["finish_reason"]?.DeepClone(),
            ["usage"] = u?.DeepClone(),
        });
    }
    catch (FailoverExhaustedException ex)
    {
        return Results.Json(new
        {
            error = new { code = ex.Last.Code, message = $"No free model answered ({ex.Attempts.Count} tried). Last: {ex.Last.Message}" },
            attempts = ex.Attempts,
        }, statusCode: (int)ex.Last.Status);
    }
    catch (UpstreamException ex)
    {
        return Error(ex.Status, ex.Code, ex.Message);
    }
});

static JsonArray AttemptsJson(List<Attempt> attempts) =>
    new(attempts.Select(a => (JsonNode)new JsonObject { ["model"] = a.Model, ["outcome"] = a.Outcome, ["elapsedMs"] = a.ElapsedMs }).ToArray());

app.Run();

static string ClientId(HttpContext http)
{
    var id = http.Request.Headers["X-Client-Id"].ToString();
    return string.IsNullOrWhiteSpace(id) || id.Length > 64 ? "anonymous" : id;
}

static IResult Error(HttpStatusCode status, string code, string message) =>
    Results.Json(new { error = new { code, message } }, statusCode: (int)status);

public sealed class UsageTracker
{
    public sealed class Usage
    {
        public DateOnly Day;
        public int Requests;
        public long PromptTokens;
        public long CompletionTokens;
        public double CostUsd;
    }

    private readonly ConcurrentDictionary<string, Usage> _byClient = new();
    private readonly TimeProvider _clock;

    public UsageTracker() : this(TimeProvider.System) { }
    public UsageTracker(TimeProvider clock) => _clock = clock;

    private Usage Current(string client)
    {
        var today = DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);
        var u = _byClient.GetOrAdd(client, _ => new Usage { Day = today });
        lock (u)
        {
            if (u.Day != today) { u.Day = today; u.Requests = 0; u.PromptTokens = 0; u.CompletionTokens = 0; u.CostUsd = 0; }
        }
        return u;
    }

    public Usage Get(string client) => Current(client);

    public bool TryConsume(string client, int limit)
    {
        var u = Current(client);
        lock (u)
        {
            if (u.Requests >= limit) return false;
            u.Requests++;
            return true;
        }
    }

    public void AddTokens(string client, int prompt, int completion, double cost)
    {
        var u = Current(client);
        lock (u) { u.PromptTokens += prompt; u.CompletionTokens += completion; u.CostUsd += cost; }
    }
}

public partial class Program;
