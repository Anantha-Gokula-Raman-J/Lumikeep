using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Lumikeep.Core.Commands;
using Lumikeep.Core.Document;
using Lumikeep.Core.Engine;

namespace AiImageStudio.Gateway.Tests;

/// <summary>What happens when the Lumikeep app (or a misbehaving client) talks to a self-hosted gateway.</summary>
public class GatewayScenarioTests
{
    private const string FreeModel = "nvidia/nemotron-3.5-super-vl:free";
    private const string SecondFree = "liquid/lfm-3-1.7b:free";

    private static readonly CommandRegistry App = new();

    private static JsonObject AppRequest(string text) => new()
    {
        ["model"] = FreeModel,
        ["messages"] = new JsonArray(
            new JsonObject { ["role"] = "system", ["content"] = "You edit photos with tools." },
            new JsonObject { ["role"] = "user", ["content"] = text }),
        ["tools"] = App.OpenAiTools(),
    };

    private static async Task<(HttpStatusCode status, JsonObject json)> Send(HttpClient c, HttpContent content)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/v1/chat") { Content = content };
        req.Headers.Add("X-Client-Id", "scenario");
        var resp = await c.SendAsync(req);
        return (resp.StatusCode, JsonNode.Parse(await resp.Content.ReadAsStringAsync())!.AsObject());
    }

    private static Task<(HttpStatusCode, JsonObject)> Post(HttpClient c, JsonNode body) =>
        Send(c, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"));

    [Theory]
    [InlineData("remove the background")]
    [InlineData("blur the background")]
    [InlineData("blur it a little")]
    [InlineData("turn it into a watercolor")]
    [InlineData("make it look like a ghibli anime")]
    [InlineData("cartoon please")]
    [InlineData("a pencil sketch")]
    [InlineData("give it an oil painting look")]
    [InlineData("warm sunset colour grade")]
    [InlineData("cinematic teal look")]
    [InlineData("make it brighter")]
    [InlineData("a bit darker")]
    [InlineData("more contrast and more vivid")]
    [InlineData("sharpen it")]
    [InlineData("black and white")]
    [InlineData("erase the object in the middle")]
    [InlineData("rotate and mirror it")]
    [InlineData("export as webp")]
    [InlineData("save as jpg")]
    [InlineData("export")]
    [InlineData("undo")]
    [InlineData("redo")]
    public async Task Mock_mode_only_plans_commands_the_app_accepts(string request)
    {
        // Bug found here: the mock planned tools and values the app does not have (generate_image_variation,
        // preset "sunset", a "target" on segment_subject/remove_background/inpaint_region), so in mock mode
        // "remove the background" or "make it a watercolor" failed validation in the app.
        using var f = new GatewayFactory();
        var (status, json) = await Post(f.CreateClient(), AppRequest(request));
        Assert.Equal(HttpStatusCode.OK, status);
        var calls = json["message"]!["tool_calls"]!.AsArray();
        Assert.NotEmpty(calls);
        var doc = ImageDocument.FromImage(Raster.Filled(64, 48, new Rgba(120, 140, 160)), "photo").State;
        foreach (var call in calls)
        {
            var name = call!["function"]!["name"]!.GetValue<string>();
            var args = JsonNode.Parse(call["function"]!["arguments"]!.GetValue<string>())!.AsObject();
            var validated = App.Validate(name, args, doc); // throws ValidationException if the app would reject it
            Assert.Equal(name, validated.Tool.Name);
        }
    }

    [Fact]
    public async Task Requests_carry_the_lumikeep_name_to_openrouter()
    {
        HttpRequestMessage? sent = null;
        var http = new HttpClient(new CaptureHandler(r => sent = r));
        await new OpenRouterUpstream(http, Microsoft.Extensions.Options.Options.Create(new GatewayOptions { OpenRouterApiKey = "sk-test" }))
            .CompleteAsync("m", new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "hi" }), null, default);
        // Was the old "TomatoStudio" project name, shown in the key owner's OpenRouter activity.
        Assert.Equal("Lumikeep", sent!.Headers.GetValues("X-Title").Single());
        Assert.Contains("Lumikeep", sent.Headers.GetValues("HTTP-Referer").Single());
    }

    private sealed class CaptureHandler(Action<HttpRequestMessage> seen) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            seen(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ScriptedUpstream.Text("m", "ok").ToJsonString()) });
        }
    }

    public static TheoryData<string, string> BadRequests => new()
    {
        { "{ not json", "invalid_request" },
        { """{"messages":[]}""", "invalid_request" },
        { """{"messages":[{"role":"wizard","content":"hi"}]}""", "invalid_request" },
        { """{"messages":[{"role":"user","content":[{"type":"text","text":"hi"}]}]}""", "privacy_violation" },
        { """{"messages":[{"role":"user","content":"hi"}],"tools":[{"type":"function","function":{"description":"no name"}}]}""", "invalid_request" },
        { """{"messages":[{"role":"user","content":"hi","file":"photo"}]}""", "privacy_violation" },
        { """{"messages":[{"role":"user","content":"hi","type":"input_audio"}]}""", "privacy_violation" },
    };

    [Theory]
    [MemberData(nameof(BadRequests))]
    public async Task Malformed_or_non_text_requests_are_refused_before_any_model_call(string body, string code)
    {
        var up = new ScriptedUpstream { Respond = (m, _) => ScriptedUpstream.Text(m, "x") };
        using var f = new GatewayFactory { Scripted = up };
        var (status, json) = await Send(f.CreateClient(), new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(code, json["error"]!["code"]!.GetValue<string>());
        Assert.Empty(up.Calls);
    }

    [Fact]
    public async Task Too_many_messages_are_refused()
    {
        using var f = new GatewayFactory { Settings = { ["Gateway:MaxMessages"] = "2" } };
        var body = AppRequest("brighter");
        body["messages"]!.AsArray().Add(new JsonObject { ["role"] = "user", ["content"] = "and more" });
        var (status, json) = await Post(f.CreateClient(), body);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("At most 2 messages", json["error"]!["message"]!.GetValue<string>());
    }

    /// <summary>A streamed upload with no Content-Length (chunked), so only the read limit can stop it.</summary>
    private sealed class ChunkedContent(string text) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    [Fact]
    public async Task A_chunked_upload_over_the_size_limit_is_refused()
    {
        using var f = new GatewayFactory { Settings = { ["Gateway:MaxRequestBytes"] = "500" } };
        var content = new ChunkedContent(AppRequest(new string('a', 2000)).ToJsonString());
        content.Headers.ContentType = new("application/json");
        var (status, json) = await Send(f.CreateClient(), content);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, status);
        Assert.Equal("payload_too_large", json["error"]!["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_model_with_configured_fallbacks_hands_over_to_them_first()
    {
        var up = new ScriptedUpstream
        {
            Respond = (m, _) => m == FreeModel
                ? throw new UpstreamException(HttpStatusCode.BadGateway, "model_unavailable", "down")
                : ScriptedUpstream.Text(m, "answered by " + m),
        };
        using var f = new GatewayFactory
        {
            Scripted = up,
            Settings = { ["Gateway:Models:0:Fallbacks:0"] = SecondFree, ["Gateway:Models:0:Fallbacks:1"] = "not/in-catalog", ["Gateway:FallbackToAllFree"] = "false" },
        };
        var (status, json) = await Post(f.CreateClient(), AppRequest("brighter"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(SecondFree, json["model"]!.GetValue<string>());
        Assert.Equal(new[] { FreeModel, SecondFree }, up.Calls.Select(c => c.model));
    }
}

/// <summary>OpenRouter failures the gateway must turn into clear, retryable error codes.</summary>
public class OpenRouterFailureTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(respond(request));
    }

    private static Task<JsonObject> Call(Func<HttpRequestMessage, HttpResponseMessage> respond, CancellationToken ct = default) =>
        new OpenRouterUpstream(new HttpClient(new Handler(respond)), Microsoft.Extensions.Options.Options.Create(new GatewayOptions { OpenRouterApiKey = "sk-test" }))
            .CompleteAsync("m", new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "brighter" }), null, ct);

    [Fact]
    public async Task No_internet_is_reported_as_upstream_unavailable()
    {
        var ex = await Assert.ThrowsAsync<UpstreamException>(() => Call(_ => throw new HttpRequestException("No such host is known.")));
        Assert.Equal("upstream_unavailable", ex.Code);
        Assert.Contains("unreachable", ex.Message);
    }

    [Fact]
    public async Task A_hung_connection_is_a_model_timeout()
    {
        var ex = await Assert.ThrowsAsync<UpstreamException>(() => Call(_ => throw new TaskCanceledException("timed out")));
        Assert.Equal("model_timeout", ex.Code);
    }

    [Fact]
    public async Task An_error_inside_a_200_reply_means_the_model_is_unavailable()
    {
        var ex = await Assert.ThrowsAsync<UpstreamException>(() => Call(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"error":{"message":"Provider returned error"}}""", Encoding.UTF8, "application/json"),
        }));
        Assert.Equal("model_unavailable", ex.Code);
        Assert.Contains("Provider returned error", ex.Message);
    }

    [Fact]
    public async Task An_html_error_page_still_gives_a_readable_message()
    {
        var ex = await Assert.ThrowsAsync<UpstreamException>(() => Call(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            ReasonPhrase = "Bad Gateway",
            Content = new StringContent("<html><body>502 Bad Gateway</body></html>", Encoding.UTF8, "text/html"),
        }));
        Assert.Equal("upstream_unavailable", ex.Code);
        Assert.Contains("502: Bad Gateway", ex.Message);
    }
}
