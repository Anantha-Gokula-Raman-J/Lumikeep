using System.Net;
using System.Text.Json.Nodes;
using Lumikeep.Core.Ai;
using Lumikeep.Core.Engine;

namespace Lumikeep.Core.Tests;

public class AiTests
{
    [Theory]
    [InlineData("data:image/png;base64,iVBORw0KGgo=")]
    [InlineData("file:///sdcard/DCIM/cat.jpg")]
    [InlineData("content://media/external/images/media/12")]
    [InlineData("C:\\Users\\me\\Pictures\\holiday.jpg")]
    [InlineData("/storage/emulated/0/DCIM/Camera/IMG_1.jpg")]
    [InlineData("\u0089PNG\r\n")]
    public void Privacy_guard_blocks_image_data_and_paths(string s)
    {
        Assert.Throws<PrivacyViolationException>(() => PrivacyGuard.InspectString(s));
    }

    [Fact]
    public void Privacy_guard_blocks_base64_blobs_multipart_and_image_fields()
    {
        var blob = Convert.ToBase64String(Codec.Encode(TestImages.Gradient(), ImageFormat.Png));
        Assert.Throws<PrivacyViolationException>(() => PrivacyGuard.InspectString("here " + blob));
        Assert.Throws<PrivacyViolationException>(() => PrivacyGuard.AssertTextOnly(JsonNode.Parse("""{"messages":[{"role":"user","content":[{"type":"text","text":"hi"}]}]}""")));
        Assert.Throws<PrivacyViolationException>(() => PrivacyGuard.AssertTextOnly(JsonNode.Parse("""{"image_url":"x"}""")));
    }

    [Fact]
    public void Privacy_guard_allows_normal_instructions_and_bare_export_names()
    {
        PrivacyGuard.InspectString("Make it warmer and blur the background, about 30%.");
        PrivacyGuard.InspectString("""{"ok":true,"message":"exported","file":"Lumikeep_20261201_101010.jpg"}""");
    }

    [Fact]
    public async Task Assistant_sends_text_only_runs_tools_and_reports_steps()
    {
        var c = TestImages.Controller(out _);
        var transport = new ScriptedTransport(
            _ => ScriptedTransport.Calls(("adjust_brightness", """{"amount":0.2}"""), ("adjust_warmth", """{"amount":0.2}""")),
            _ => ScriptedTransport.Text("Brighter and warmer now."));
        var a = new AssistantService(c, () => transport, () => "m:free");
        await a.SendAsync("make it brighter and warmer");

        Assert.Equal(2, a.Entries.Count(e => e.IsStep && e.Ok));
        Assert.Equal("Brighter and warmer now.", a.Entries.Last().Text);
        Assert.True(c.HasPendingReview);

        var first = transport.Sent[0].ToJsonString();
        Assert.Contains("ON-DEVICE IMAGE UNDERSTANDING", first);
        Assert.Contains("layers_top_to_bottom", first);
        Assert.DoesNotContain("base64", first);
        Assert.True(first.Length < 20_000);
        // Second round carries the tool results.
        Assert.Contains("\"role\":\"tool\"", transport.Sent[1].ToJsonString());
    }

    [Fact]
    public async Task Invalid_tool_calls_fail_safely_and_execute_nothing()
    {
        var c = TestImages.Controller(out _);
        var transport = new ScriptedTransport(
            _ => ScriptedTransport.Calls(("delete_all_files", "{}"), ("adjust_brightness", """{"amount":99}"""), ("apply_blur", "not json")),
            _ => ScriptedTransport.Text("Sorry, those failed."));
        var a = new AssistantService(c, () => transport, () => "m:free");
        await a.SendAsync("do something");
        Assert.Equal(3, a.Entries.Count(e => e.IsStep && !e.Ok));
        Assert.Single(c.Document!.State.Layers);
        Assert.False(c.HasPendingReview);
    }

    [Fact]
    public async Task Offline_fallback_finishes_when_online_models_fail()
    {
        var c = TestImages.Controller(out _);
        var failing = new ScriptedTransport(); // throws model_unavailable immediately
        var a = new AssistantService(c, () => failing, () => "m:free", new OfflinePlanner());
        await a.SendAsync("black and white");
        Assert.Contains(a.Entries, e => e.IsStep && e.ToolName == "model");
        Assert.Contains(a.Entries, e => e.IsStep && e.ToolName == "apply_color_grade" && e.Ok);
        Assert.StartsWith("Done", a.Entries.Last().Text);
    }

    [Fact]
    public async Task Prompt_with_image_data_is_blocked_before_any_request()
    {
        var c = TestImages.Controller(out _);
        var transport = new ScriptedTransport(_ => ScriptedTransport.Text("x"));
        var a = new AssistantService(c, () => transport, () => "m:free");
        await a.SendAsync("edit data:image/png;base64,AAAA");
        Assert.Empty(transport.Sent);
        Assert.True(a.Entries.Last().IsError);
    }

    [Theory]
    [InlineData("make it brighter and warmer", "adjust_brightness", "adjust_warmth")]
    [InlineData("black and white please", "apply_color_grade")]
    [InlineData("blur the background", "replace_background")]
    [InlineData("remove background", "remove_background")]
    [InlineData("crop square then add text 'Hello'", "crop_to_aspect", "add_text")]
    [InlineData("turn it into a watercolor", "apply_style")]
    [InlineData("auto enhance", "auto_enhance")]
    [InlineData("rotate left", "rotate_image")]
    [InlineData("reduce noise and sharpen a bit", "reduce_noise", "apply_sharpen")]
    public void Offline_planner_maps_phrases_to_tools(string text, params string[] tools)
    {
        var plan = OfflinePlanner.Plan(text);
        Assert.Equal(tools, plan.Select(p => p.tool).ToArray());
        var registry = new Commands.CommandRegistry();
        var doc = Document.ImageDocument.FromImage(TestImages.Gradient()).State;
        foreach (var (tool, args) in plan) registry.Validate(tool, args, doc); // planner output is always valid
    }

    [Fact]
    public void Parser_tolerates_object_args_and_inline_calls()
    {
        var a = ToolCallParser.Parse((JsonObject)JsonNode.Parse("""{"tool_calls":[{"id":"1","function":{"name":"undo","arguments":{}}}]}""")!);
        Assert.Equal("undo", a.Single().Name);
        var b = ToolCallParser.Parse((JsonObject)JsonNode.Parse("{\"content\":\"```json\\n{\\\"name\\\":\\\"redo\\\",\\\"arguments\\\":{}}\\n```\"}")!);
        Assert.Equal("redo", b.Single().Name);
        var c = ToolCallParser.Parse((JsonObject)JsonNode.Parse("""{"tool_calls":[{"id":"1","function":{"name":"undo","arguments":"{bad"}}]}""")!);
        Assert.NotNull(c.Single().Error);
    }

    [Fact]
    public async Task OpenRouter_transport_refuses_paid_models_and_fails_over_with_identical_context()
    {
        var handler = new StubHandler(req =>
        {
            var body = JsonNode.Parse(req.Content!.ReadAsStringAsync().Result)!;
            var model = body["model"]!.ToString();
            if (model == "a:free") return (HttpStatusCode.Forbidden, """{"error":{"code":403,"message":"agentic only"}}""");
            return (HttpStatusCode.OK, """{"choices":[{"message":{"role":"assistant","content":"hi"}}]}""");
        });
        var policy = new FailoverPolicy();
        var t = new OpenRouterTransport(new HttpClient(handler), () => Task.FromResult<string?>("sk-test"), ["a:free", "b:free"], policy);
        var msgs = new JsonArray { new JsonObject { ["role"] = "user", ["content"] = "hello" } };

        await Assert.ThrowsAsync<AiException>(() => t.CompleteAsync(msgs, [], "openai/gpt-5", default));
        var reply = await t.CompleteAsync(msgs, [], "a:free", default);
        Assert.Equal("b:free", reply.Model);
        Assert.True(reply.FallbackUsed);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.Equal(handler.Bodies[0]["messages"]!.ToJsonString(), handler.Bodies[1]["messages"]!.ToJsonString());
        Assert.All(handler.Bodies, b => Assert.DoesNotContain("base64", b.ToJsonString()));
    }

    [Fact]
    public async Task Transport_blocks_payloads_with_image_data_before_sending()
    {
        var handler = new StubHandler(_ => (HttpStatusCode.OK, "{}"));
        var t = new GatewayTransport(new HttpClient(handler), "http://localhost:5296", "client", () => Task.FromResult<string?>(null));
        var msgs = new JsonArray { new JsonObject { ["role"] = "user", ["content"] = "file:///sdcard/a.jpg" } };
        var ex = await Assert.ThrowsAsync<AiException>(() => t.CompleteAsync(msgs, [], "x:free", default));
        Assert.Equal("privacy_violation", ex.Code);
        Assert.Empty(handler.Bodies);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, (HttpStatusCode, string)> f) : HttpMessageHandler
    {
        public List<JsonNode> Bodies { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(JsonNode.Parse(request.Content!.ReadAsStringAsync(ct).Result)!);
            var (code, body) = f(request);
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
        }
    }
}
