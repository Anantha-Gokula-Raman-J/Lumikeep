using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using AiImageStudio.Gateway;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AiImageStudio.Gateway.Tests;

/// <summary>Scripted upstream for deterministic tests; records everything forwarded.</summary>
public sealed class ScriptedUpstream : IChatUpstream
{
    public List<(string model, string payload)> Calls { get; } = new();
    public List<(string model, string messages)> Messages { get; } = new();
    public Func<string, JsonArray, JsonObject>? Respond { get; set; }

    /// <summary>Optional per-model latency (honours cancellation, like a hung HTTP call).</summary>
    public Func<string, TimeSpan>? Delay { get; set; }

    public async Task<JsonObject> CompleteAsync(string model, JsonArray messages, JsonArray? tools, CancellationToken ct)
    {
        Calls.Add((model, messages.ToJsonString() + (tools?.ToJsonString() ?? "")));
        Messages.Add((model, messages.ToJsonString()));
        var d = Delay?.Invoke(model) ?? TimeSpan.Zero;
        if (d > TimeSpan.Zero) await Task.Delay(d, ct);
        return Respond!(model, messages);
    }

    public static JsonObject Text(string model, string text) => new()
    {
        ["model"] = model,
        ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = text }, ["finish_reason"] = "stop" }),
        ["usage"] = new JsonObject { ["prompt_tokens"] = 10, ["completion_tokens"] = 5, ["cost"] = 0.001 },
    };
}

public sealed class GatewayFactory : WebApplicationFactory<Program>
{
    public ScriptedUpstream? Scripted { get; init; }
    public Dictionary<string, string?> Settings { get; init; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        foreach (var (k, v) in Settings) builder.UseSetting(k, v);
        if (Scripted != null)
            builder.ConfigureServices(s =>
            {
                s.RemoveAll<IChatUpstream>();
                s.AddSingleton<IChatUpstream>(Scripted);
            });
    }
}

public class GatewayTests
{
    private const string FreeModel = "nvidia/nemotron-3.5-super-vl:free";
    private const string SecondFree = "liquid/lfm-3-1.7b:free";
    private const string PaidModel = "openai/gpt-4o-mini";

    /// <summary>Adds a paid model to the catalog (index after the 11 free entries).</summary>
    private static Dictionary<string, string?> WithPaidModel(bool freeOnly) => new()
    {
        ["Gateway:Models:11:Id"] = PaidModel,
        ["Gateway:Models:11:Free"] = "false",
        ["Gateway:FreeOnly"] = freeOnly ? "true" : "false",
    };

    private static JsonObject Chat(string text, string? model = null, bool allowPaid = false) => new()
    {
        ["model"] = model ?? FreeModel,
        ["allowPaid"] = allowPaid,
        ["messages"] = new JsonArray(
            new JsonObject { ["role"] = "system", ["content"] = "You operate a local image editor via tools." },
            new JsonObject { ["role"] = "user", ["content"] = text }),
        ["tools"] = new JsonArray(Tool("apply_blur"), Tool("remove_background"), Tool("segment_subject"), Tool("generate_image_variation"), Tool("adjust_brightness"), Tool("apply_color_grade")),
    };

    private static JsonObject Tool(string name) => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = name,
            ["description"] = name,
            ["parameters"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["target"] = new JsonObject { ["type"] = "string" } } },
        },
    };

    private static async Task<(HttpStatusCode, JsonObject)> Post(HttpClient c, JsonNode body, string client = "test-client")
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/v1/chat") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        req.Headers.Add("X-Client-Id", client);
        var resp = await c.SendAsync(req);
        var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync())!.AsObject();
        return (resp.StatusCode, json);
    }

    [Fact]
    public async Task Health_reports_text_only_gateway()
    {
        using var f = new GatewayFactory();
        var json = await f.CreateClient().GetFromJsonAsync<JsonObject>("/health");
        Assert.Equal("ok", json!["status"]!.GetValue<string>());
        Assert.False(json["acceptsImages"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Models_catalog_is_free_only()
    {
        using var f = new GatewayFactory();
        var json = await f.CreateClient().GetFromJsonAsync<JsonObject>("/v1/models");
        var models = json!["models"]!.AsArray();
        Assert.True(models.Count >= 8);
        Assert.All(models, m => Assert.True(m!["free"]!.GetValue<bool>()));
        Assert.All(models, m => Assert.EndsWith(":free", m!["id"]!.GetValue<string>()));
        Assert.Equal(FreeModel, json["defaultModel"]!.GetValue<string>());
    }

    [Fact]
    public async Task Mock_mode_returns_structured_tool_calls_for_editing_instruction()
    {
        using var f = new GatewayFactory();
        var (status, json) = await Post(f.CreateClient(), Chat("Blur the background and make the subject look like an anime character."));
        Assert.Equal(HttpStatusCode.OK, status);
        var calls = json["message"]!["tool_calls"]!.AsArray();
        var names = calls.Select(c => c!["function"]!["name"]!.GetValue<string>()).ToList();
        Assert.Equal(new[] { "segment_subject", "apply_blur", "generate_image_variation" }, names);
        // Arguments are JSON strings (OpenAI format).
        var args = JsonNode.Parse(calls[1]!["function"]!["arguments"]!.GetValue<string>())!;
        Assert.Equal("background", args["target"]!.GetValue<string>());
    }

    [Fact]
    public async Task Mock_mode_summarises_after_tool_results()
    {
        using var f = new GatewayFactory();
        var body = Chat("brighten");
        body["messages"]!.AsArray().Add(new JsonObject { ["role"] = "assistant", ["content"] = null, ["tool_calls"] = new JsonArray(new JsonObject { ["id"] = "call_0", ["type"] = "function", ["function"] = new JsonObject { ["name"] = "adjust_brightness", ["arguments"] = "{}" } }) });
        body["messages"]!.AsArray().Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = "call_0", ["content"] = "{\"ok\":true}" });
        var (status, json) = await Post(f.CreateClient(), body);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Done", json["message"]!["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task Ambiguous_instruction_gets_clarifying_question()
    {
        using var f = new GatewayFactory();
        var (_, json) = await Post(f.CreateClient(), Chat("make it nicer somehow"));
        Assert.Null(json["message"]!["tool_calls"]);
        Assert.Contains("clarify", json["message"]!["content"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("data:image/png;base64,AAAA")]
    [InlineData("here is my photo iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg")]
    [InlineData("file:///storage/emulated/0/DCIM/me.jpg")]
    public async Task Image_payloads_in_text_are_rejected_and_never_forwarded(string content)
    {
        var up = new ScriptedUpstream { Respond = (m, _) => ScriptedUpstream.Text(m, "x") };
        using var f = new GatewayFactory { Scripted = up };
        var (status, json) = await Post(f.CreateClient(), Chat(content));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("privacy_violation", json["error"]!["code"]!.GetValue<string>());
        Assert.Empty(up.Calls);
    }

    [Fact]
    public async Task Multipart_image_content_is_rejected()
    {
        var up = new ScriptedUpstream { Respond = (m, _) => ScriptedUpstream.Text(m, "x") };
        using var f = new GatewayFactory { Scripted = up };
        var body = Chat("hi");
        body["messages"]!.AsArray().Add(new JsonObject
        {
            ["role"] = "user",
            ["content"] = new JsonArray(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "https://x/y.png" } }),
        });
        var (status, json) = await Post(f.CreateClient(), body);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("privacy_violation", json["error"]!["code"]!.GetValue<string>());
        Assert.Empty(up.Calls);
    }

    [Fact]
    public async Task Long_base64_blob_is_rejected()
    {
        using var f = new GatewayFactory();
        var blob = Convert.ToBase64String(new byte[2000].Select((_, i) => (byte)(i * 7)).ToArray());
        var (status, _) = await Post(f.CreateClient(), Chat("look: " + blob));
        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    [Fact]
    public async Task Oversized_body_is_rejected()
    {
        using var f = new GatewayFactory { Settings = { ["Gateway:MaxRequestBytes"] = "1000" } };
        var (status, json) = await Post(f.CreateClient(), Chat(new string('a', 5000)));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, status);
        Assert.Equal("payload_too_large", json["error"]!["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task Free_only_gateway_refuses_paid_models_even_with_permission()
    {
        var up = new ScriptedUpstream { Respond = (m, _) => ScriptedUpstream.Text(m, "x") };
        using var f = new GatewayFactory { Scripted = up, Settings = WithPaidModel(freeOnly: true) };
        var (status, json) = await Post(f.CreateClient(), Chat("blur", PaidModel, allowPaid: true));
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("paid_model_not_allowed", json["error"]!["code"]!.GetValue<string>());
        Assert.Empty(up.Calls);
    }

    [Fact]
    public async Task Paid_model_requires_explicit_permission_when_free_only_is_off()
    {
        using var f = new GatewayFactory { Settings = WithPaidModel(freeOnly: false) };
        var (status, _) = await Post(f.CreateClient(), Chat("blur", PaidModel));
        Assert.Equal(HttpStatusCode.Forbidden, status);
        var (ok, _) = await Post(f.CreateClient(), Chat("blur", PaidModel, allowPaid: true));
        Assert.Equal(HttpStatusCode.OK, ok);
    }

    [Fact]
    public async Task Unknown_model_is_404()
    {
        using var f = new GatewayFactory();
        var (status, json) = await Post(f.CreateClient(), Chat("blur", "nope/nope"));
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("model_unknown", json["error"]!["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task Free_model_never_falls_back_to_paid()
    {
        var up = new ScriptedUpstream
        {
            Respond = (m, _) => m == PaidModel
                ? ScriptedUpstream.Text(m, "paid answered")
                : throw new UpstreamException(HttpStatusCode.BadGateway, "model_unavailable", "down"),
        };
        // Even with FreeOnly off and allowPaid=true, a free primary must not escalate to a paid model.
        var settings = WithPaidModel(freeOnly: false);
        settings["Gateway:MaxAttempts"] = "20";
        using var f = new GatewayFactory { Scripted = up, Settings = settings };
        var (status, json) = await Post(f.CreateClient(), Chat("blur", allowPaid: true));
        Assert.Equal(HttpStatusCode.BadGateway, status);
        Assert.Equal("model_unavailable", json["error"]!["code"]!.GetValue<string>());
        Assert.DoesNotContain(up.Calls, c => c.model == PaidModel);
        Assert.Equal(11, up.Calls.Count); // every free model tried once
        Assert.Equal(11, json["attempts"]!.AsArray().Count);
    }

    [Fact]
    public async Task Free_fallback_is_used_and_reported()
    {
        var up = new ScriptedUpstream
        {
            Respond = (m, _) => m == FreeModel
                ? throw new UpstreamException(HttpStatusCode.BadGateway, "model_unavailable", "gone")
                : ScriptedUpstream.Text(m, "from fallback"),
        };
        using var f = new GatewayFactory { Scripted = up };
        var (status, json) = await Post(f.CreateClient(), Chat("blur"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(json["fallbackUsed"]!.GetValue<bool>());
        Assert.Equal(SecondFree, json["model"]!.GetValue<string>());
        var attempts = json["attempts"]!.AsArray();
        Assert.Equal("model_unavailable", attempts[0]!["outcome"]!.GetValue<string>());
        Assert.Equal("ok", attempts[1]!["outcome"]!.GetValue<string>());
    }

    [Fact]
    public async Task Slow_model_times_out_and_next_model_gets_identical_context()
    {
        var up = new ScriptedUpstream
        {
            Delay = m => m == FreeModel ? TimeSpan.FromSeconds(30) : TimeSpan.Zero,
            Respond = (m, _) => ScriptedUpstream.Text(m, "answered by " + m),
        };
        using var f = new GatewayFactory { Scripted = up, Settings = { ["Gateway:ModelTimeoutSeconds"] = "1" } };
        var body = Chat("Blur the background");
        // Mid-session context: earlier tool call + result must reach the fallback model unchanged.
        body["messages"]!.AsArray().Add(new JsonObject { ["role"] = "assistant", ["content"] = null, ["tool_calls"] = new JsonArray(new JsonObject { ["id"] = "c0", ["type"] = "function", ["function"] = new JsonObject { ["name"] = "segment_subject", ["arguments"] = "{}" } }) });
        body["messages"]!.AsArray().Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = "c0", ["content"] = "{\"ok\":true,\"coverage\":0.3}" });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (status, json) = await Post(f.CreateClient(), body);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), "timeout must cut the slow model off");
        Assert.Equal(SecondFree, json["model"]!.GetValue<string>());
        Assert.Equal("model_timeout", json["attempts"]![0]!["outcome"]!.GetValue<string>());
        Assert.Equal(2, up.Messages.Count);
        Assert.Equal(up.Messages[0].messages, up.Messages[1].messages);
        Assert.Contains("segment_subject", up.Messages[1].messages);
        Assert.Contains("coverage", up.Messages[1].messages);
    }

    [Fact]
    public async Task Empty_reply_counts_as_no_response_and_switches_model()
    {
        var up = new ScriptedUpstream { Respond = (m, _) => m == FreeModel ? ScriptedUpstream.Text(m, "   ") : ScriptedUpstream.Text(m, "real answer") };
        using var f = new GatewayFactory { Scripted = up };
        var (status, json) = await Post(f.CreateClient(), Chat("blur"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("real answer", json["message"]!["content"]!.GetValue<string>());
        Assert.Equal("empty_response", json["attempts"]![0]!["outcome"]!.GetValue<string>());
    }

    [Fact]
    public async Task Recently_failed_model_is_tried_last_on_the_next_request()
    {
        var failPrimary = true;
        var up = new ScriptedUpstream
        {
            Respond = (m, _) => m == FreeModel && failPrimary
                ? throw new UpstreamException(HttpStatusCode.TooManyRequests, "rate_limited", "busy")
                : ScriptedUpstream.Text(m, "ok"),
        };
        using var f = new GatewayFactory { Scripted = up };
        var c = f.CreateClient();
        await Post(c, Chat("blur"));
        up.Calls.Clear();
        var (_, json) = await Post(c, Chat("blur again"));
        // Primary is cooling down, so the healthy fallback answers first with no wasted attempt.
        Assert.Equal(SecondFree, up.Calls[0].model);
        Assert.Single(json["attempts"]!.AsArray());
    }

    [Fact]
    public async Task All_models_failing_returns_attempt_log_and_respects_max_attempts()
    {
        var up = new ScriptedUpstream { Respond = (_, _) => throw new UpstreamException(HttpStatusCode.ServiceUnavailable, "upstream_unavailable", "overloaded") };
        using var f = new GatewayFactory { Scripted = up, Settings = { ["Gateway:MaxAttempts"] = "3" } };
        var (status, json) = await Post(f.CreateClient(), Chat("blur"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal(3, up.Calls.Count);
        Assert.Equal(3, json["attempts"]!.AsArray().Count);
        Assert.Contains("No free model answered", json["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task Invalid_api_key_is_not_retried_and_is_reported()
    {
        var up = new ScriptedUpstream { Respond = (_, _) => throw new UpstreamException(HttpStatusCode.BadGateway, "invalid_api_key", "bad key") };
        using var f = new GatewayFactory { Scripted = up };
        var (status, json) = await Post(f.CreateClient(), Chat("blur"));
        Assert.Equal(HttpStatusCode.BadGateway, status);
        Assert.Equal("invalid_api_key", json["error"]!["code"]!.GetValue<string>());
        Assert.Single(up.Calls);
    }

    [Fact]
    public async Task Daily_quota_is_enforced_and_usage_reported()
    {
        using var f = new GatewayFactory { Settings = { ["Gateway:MaxRequestsPerClientPerDay"] = "2" } };
        var c = f.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Post(c, Chat("blur"), "q")).Item1);
        Assert.Equal(HttpStatusCode.OK, (await Post(c, Chat("blur"), "q")).Item1);
        var (status, json) = await Post(c, Chat("blur"), "q");
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal("quota_exhausted", json["error"]!["code"]!.GetValue<string>());

        using var req = new HttpRequestMessage(HttpMethod.Get, "/v1/usage");
        req.Headers.Add("X-Client-Id", "q");
        var usage = JsonNode.Parse(await (await c.SendAsync(req)).Content.ReadAsStringAsync())!;
        Assert.Equal(2, usage["requests"]!.GetValue<int>());
        Assert.Equal(0, usage["remaining"]!.GetValue<int>());
    }

    [Fact]
    public async Task Access_tokens_are_enforced_when_configured()
    {
        using var f = new GatewayFactory { Settings = { ["Gateway:AccessTokens:0"] = "secret-token" } };
        var c = f.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/v1/models")).StatusCode);
        c.DefaultRequestHeaders.Authorization = new("Bearer", "secret-token");
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/v1/models")).StatusCode);
    }

    [Fact]
    public async Task Live_mode_without_key_reports_missing_key()
    {
        using var f = new GatewayFactory { Settings = { ["Gateway:Mode"] = "Live", ["Gateway:OpenRouterApiKey"] = "" } };
        var (status, json) = await Post(f.CreateClient(), Chat("blur"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("api_key_missing", json["error"]!["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task Non_json_content_type_is_rejected()
    {
        using var f = new GatewayFactory();
        var resp = await f.CreateClient().PostAsync("/v1/chat", new ByteArrayContent(new byte[] { 0x89, 0x50, 0x4E, 0x47 }) { Headers = { ContentType = new("image/png") } });
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, resp.StatusCode);
    }
}

public class OpenRouterUpstreamTests
{
    private sealed class Handler(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Last;
        public string? LastBody;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Last = request;
            LastBody = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static OpenRouterUpstream Make(Handler h) =>
        new(new HttpClient(h), Microsoft.Extensions.Options.Options.Create(new GatewayOptions { OpenRouterApiKey = "sk-test", OpenRouterBaseUrl = "https://openrouter.test/api/v1" }));

    [Fact]
    public async Task Sends_bearer_key_tools_and_text_messages()
    {
        var h = new Handler(HttpStatusCode.OK, ScriptedUpstream.Text("m", "hi").ToJsonString());
        var msgs = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "blur" });
        var tools = new JsonArray(new JsonObject { ["type"] = "function", ["function"] = new JsonObject { ["name"] = "apply_blur" } });
        await Make(h).CompleteAsync("m", msgs, tools, default);
        Assert.Equal("https://openrouter.test/api/v1/chat/completions", h.Last!.RequestUri!.ToString());
        Assert.Equal("Bearer", h.Last.Headers.Authorization!.Scheme);
        var sent = JsonNode.Parse(h.LastBody!)!;
        Assert.Equal("auto", sent["tool_choice"]!.GetValue<string>());
        Assert.Equal("apply_blur", sent["tools"]![0]!["function"]!["name"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "invalid_api_key")]
    [InlineData(HttpStatusCode.PaymentRequired, "quota_exhausted")]
    [InlineData(HttpStatusCode.TooManyRequests, "rate_limited")]
    [InlineData(HttpStatusCode.InternalServerError, "upstream_unavailable")]
    [InlineData(HttpStatusCode.Forbidden, "model_unavailable")]
    public async Task Maps_upstream_errors(HttpStatusCode code, string expected)
    {
        var h = new Handler(code, "{\"error\":{\"message\":\"nope\"}}");
        var ex = await Assert.ThrowsAsync<UpstreamException>(() => Make(h).CompleteAsync("m", new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "x" }), null, default));
        Assert.Equal(expected, ex.Code);
    }

    [Fact]
    public async Task Maps_unknown_model_to_model_unavailable()
    {
        var h = new Handler(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"xyz is not a valid model ID\"}}");
        var ex = await Assert.ThrowsAsync<UpstreamException>(() => Make(h).CompleteAsync("xyz", new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "x" }), null, default));
        Assert.Equal("model_unavailable", ex.Code);
        Assert.True(ex.Retryable);
    }
}
