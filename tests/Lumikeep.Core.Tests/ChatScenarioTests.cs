using System.Net;
using System.Text.Json.Nodes;
using Lumikeep.Core.Ai;
using Lumikeep.Core.Engine;

namespace Lumikeep.Core.Tests;

/// <summary>What a user sees in the chat: on-device requests, stopping, errors, limits and network trouble.</summary>
public class ChatScenarioTests
{
    // ---------------- the on-device assistant understands everyday phrases ----------------

    /// <summary>(phrase, tool, argument, expected value: a number sign "+"/"-", or an exact value).</summary>
    public static TheoryData<string, string, string, string> Phrases => new()
    {
        // "Too X" means less X. These used to push the photo the wrong way.
        { "it's too bright", "adjust_brightness", "amount", "-" },
        { "the photo is too dark", "adjust_brightness", "amount", "+" },
        { "the sky is too bright", "adjust_highlights", "amount", "-" },
        { "too warm", "adjust_warmth", "amount", "-" },
        { "skin looks too orange", "adjust_warmth", "amount", "-" },
        { "it feels too cold", "adjust_warmth", "amount", "+" },
        { "less warm", "adjust_warmth", "amount", "-" },
        { "a bit cooler", "adjust_warmth", "amount", "-" },
        { "way too saturated", "adjust_saturation", "amount", "-" },
        { "make it more colorful", "adjust_saturation", "amount", "+" },
        { "desaturate it", "adjust_saturation", "amount", "-" },
        { "too much contrast", "adjust_contrast", "amount", "-" },
        { "add some punch", "adjust_contrast", "amount", "+" },
        { "it's overexposed", "adjust_exposure", "stops", "-" },
        { "it's underexposed", "adjust_exposure", "stops", "+" },
        { "much darker", "adjust_brightness", "amount", "-" },
        { "too green", "adjust_tint", "amount", "+" },
        { "skin is too pink", "adjust_tint", "amount", "-" },
        { "lift the shadows", "adjust_shadows", "amount", "+" },
        { "deepen the shadows", "adjust_shadows", "amount", "-" },
        { "boost the vibrance", "adjust_vibrance", "amount", "+" },
        // Background, selection and geometry.
        { "make the background white", "replace_background", "color", "white" },
        { "make the background brighter", "adjust_brightness", "target", "background" },
        { "change the background to #ff8800", "replace_background", "color", "#ff8800" },
        { "select the subject", "segment_subject", "", "" },
        { "rotate 15°", "rotate_image", "degrees", "15" },
        { "rotate left", "rotate_image", "degrees", "-90" },
        { "turn it upside down", "rotate_image", "degrees", "180" },
        { "flip it vertically", "flip_image", "direction", "vertical" },
        { "crop it for an instagram story", "crop_to_aspect", "ratio", "9:16" },
        { "crop 16:9", "crop_to_aspect", "ratio", "16:9" },
        { "crop 7:5", "crop_to_aspect", "ratio", "1:1" },
        { "widescreen", "crop_to_aspect", "ratio", "16:9" },
        { "portrait crop", "crop_to_aspect", "ratio", "4:5" },
        { "less vignette", "apply_vignette", "amount", "0.15" },
        { "remove the grain", "reduce_noise", "amount", "+" },
        { "add a caption 'Hello Goa'", "add_text", "text", "Hello Goa" },
        { "what do you see?", "analyze_image", "", "" },
        { "save it", "export_image", "format", "jpeg" },
        // Styles and looks.
        { "pop art please", "apply_style", "style", "pop_art" },
        { "make it 8-bit pixel art", "apply_style", "style", "pixel_art" },
        { "duotone", "apply_style", "style", "duotone" },
        { "pencil drawing in colour", "apply_style", "style", "pencil_color" },
        { "oil painting", "apply_style", "style", "oil_painting" },
        { "like a comic", "apply_style", "style", "cartoon" },
        { "dramatic black and white", "apply_color_grade", "preset", "noir" },
        { "sepia", "apply_color_grade", "preset", "sepia" },
        { "old photo look", "apply_color_grade", "preset", "vintage" },
        { "teal and orange", "apply_color_grade", "preset", "teal_orange" },
        { "golden hour", "apply_color_grade", "preset", "golden_hour" },
        { "faded", "apply_color_grade", "preset", "fade" },
        { "matte finish", "apply_color_grade", "preset", "matte" },
    };

    [Theory]
    [MemberData(nameof(Phrases))]
    public void On_device_assistant_maps_everyday_phrases_to_the_right_edit(string phrase, string tool, string arg, string expected)
    {
        var plan = OfflinePlanner.Plan(phrase);
        var step = plan.FirstOrDefault(p => p.tool == tool);
        Assert.True(step.tool == tool, $"'{phrase}' planned {string.Join(", ", plan.Select(p => p.tool))}");
        if (arg.Length == 0) return;
        var value = step.args[arg]!;
        if (expected is "+" or "-")
            Assert.True(expected == "+" ? value.GetValue<double>() > 0 : value.GetValue<double>() < 0, $"'{phrase}' gave {arg}={value}");
        else
            Assert.Equal(expected, value.ToJsonString().Trim('"'));
    }

    [Fact]
    public void The_sky_being_too_bright_does_not_darken_the_whole_photo()
    {
        var plan = OfflinePlanner.Plan("the sky is too bright");
        Assert.DoesNotContain(plan, p => p.tool == "adjust_brightness");
    }

    [Fact]
    public async Task Too_bright_really_darkens_the_photo_on_the_device()
    {
        var c = TestImages.Controller(out _, Raster.Filled(64, 48, new Rgba(200, 190, 180)));
        var a = new AssistantService(c, () => new OfflinePlanner(), () => "offline-planner");
        await a.SendAsync("it's too bright");
        var after = await c.RenderCompositeAsync();
        Assert.True(TestImages.MeanLuma(after!) < 185, "a too-bright photo must get darker");
        Assert.StartsWith("Done:", a.Entries.Last().Text);
    }

    [Fact]
    public async Task Unknown_requests_get_a_short_help_text_and_no_edit()
    {
        var c = TestImages.Controller(out _);
        var a = new AssistantService(c, () => new OfflinePlanner(), () => "offline-planner");
        await a.SendAsync("write me a poem about it");
        var reply = a.Entries.Last();
        Assert.True(reply.IsAssistant);
        Assert.Contains("Settings", reply.Text);
        Assert.False(c.Document!.CanUndo);
        Assert.False(new OfflinePlanner().IsNetwork);
        Assert.Contains("on device", new OfflinePlanner().DisplayName);
    }

    [Fact]
    public async Task A_step_that_fails_is_reported_in_the_summary()
    {
        var c = TestImages.Controller(out _);
        var a = new AssistantService(c, () => new OfflinePlanner(), () => "offline-planner");
        await a.SendAsync("undo");
        Assert.Contains(a.Entries, e => e.IsStep && !e.Ok && e.Text == "Undo failed: nothing to undo");
        Assert.Equal("0 of 1 steps worked. Problems: nothing to undo.", a.Entries.Last().Text);
    }

    // ---------------- the chat loop ----------------

    /// <summary>A model that never answers until the user presses Stop.</summary>
    private sealed class HangingTransport : IChatTransport
    {
        public TaskCompletionSource Started { get; } = new();
        public string DisplayName => "slow model";
        public bool IsNetwork => true;
        public async Task<ChatReply> CompleteAsync(JsonArray messages, JsonArray tools, string model, CancellationToken ct)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        }
    }

    [Fact]
    public async Task Pressing_stop_ends_the_turn_and_frees_the_chat()
    {
        var c = TestImages.Controller(out _);
        var slow = new HangingTransport();
        var a = new AssistantService(c, () => slow, () => "m");
        var turn = a.SendAsync("make it brighter");
        await slow.Started.Task;
        Assert.True(a.Running);
        a.Cancel();
        await turn;
        Assert.Equal("Stopped.", a.Entries.Last().Text);
        Assert.Equal(ChatRole.Info, a.Entries.Last().Role);
        Assert.False(a.Running);
        a.Cancel(); // pressing Stop again after the turn is harmless
    }

    [Fact]
    public async Task A_model_that_keeps_calling_tools_is_stopped_after_a_few_rounds()
    {
        var c = TestImages.Controller(out _);
        var loop = new ScriptedTransport(Enumerable.Repeat<Func<JsonArray, ChatReply>>(_ => ScriptedTransport.Calls(("adjust_brightness", """{"amount":0.05}""")), 3).ToArray());
        var a = new AssistantService(c, () => loop, () => "m:free") { MaxRounds = 3 };
        await a.SendAsync("brighter, keep going");
        Assert.Equal("I stopped after several steps to stay safe. Tell me if you want more changes.", a.Entries.Last().Text);
        Assert.Equal(3, a.Entries.Count(e => e.IsStep && e.Ok));
    }

    [Fact]
    public async Task A_new_conversation_forgets_the_old_one()
    {
        var c = TestImages.Controller(out _);
        var t = new ScriptedTransport(_ => ScriptedTransport.Text("Hi."), _ => ScriptedTransport.Text("Hi again."));
        var a = new AssistantService(c, () => t, () => "m:free");
        await a.SendAsync("first question about bananas");
        a.Clear();
        Assert.Empty(a.Entries);
        await a.SendAsync("second question");
        Assert.DoesNotContain("bananas", t.Sent[1].ToJsonString());
    }

    [Fact]
    public async Task A_rejected_key_shows_a_plain_error_and_the_failed_message_is_not_resent()
    {
        var c = TestImages.Controller(out _);
        int calls = 0;
        var t = new ScriptedTransport(
            _ => { calls++; throw new AiException("invalid_api_key", "401"); },
            _ => { calls++; return ScriptedTransport.Text("ok"); });
        var a = new AssistantService(c, () => t, () => "m:free");
        await a.SendAsync("make it brighter please");
        Assert.Equal("The API key was rejected. Check it in Settings.", a.Entries.Last().Text);
        Assert.True(a.Entries.Last().IsError);
        await a.SendAsync("hello");
        Assert.DoesNotContain("brighter please", t.Sent[1].ToJsonString());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Tool_calls_without_arguments_or_with_list_arguments_are_handled()
    {
        var c = TestImages.Controller(out _);
        var reply = new JsonObject
        {
            ["role"] = "assistant",
            ["tool_calls"] = new JsonArray(
                new JsonObject { ["id"] = "a", ["type"] = "function", ["function"] = new JsonObject { ["name"] = "analyze_image" } },
                new JsonObject { ["id"] = "b", ["type"] = "function", ["function"] = new JsonObject { ["name"] = "adjust_brightness", ["arguments"] = new JsonArray(0.2) } }),
        };
        var t = new ScriptedTransport(_ => new ChatReply(reply, "m:free", false, []), _ => ScriptedTransport.Text("Done."));
        var a = new AssistantService(c, () => t, () => "m:free");
        await a.SendAsync("check it then brighten");
        Assert.Contains(a.Entries, e => e.IsStep && e.Ok && e.ToolName == "analyze_image");
        Assert.Contains(a.Entries, e => e.IsStep && !e.Ok && e.Text.Contains("arguments must be a JSON object"));
    }

    // ---------------- network trouble with a direct API key ----------------

    private sealed class Reply(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { Calls++; return respond(request, ct); }
        public static Reply Status(HttpStatusCode code, string body) =>
            new((_, _) => Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) }));
    }

    private static OpenAiCompatibleTransport OpenAi(HttpMessageHandler h) =>
        new(new HttpClient(h), "OpenAI", "https://api.openai.com/v1/chat/completions", () => Task.FromResult<string?>("sk-test"));

    private static JsonArray Ask() => [new JsonObject { ["role"] = "user", ["content"] = "brighter" }];

    [Theory]
    [InlineData(HttpStatusCode.PaymentRequired, "quota_exhausted")]
    [InlineData(HttpStatusCode.RequestTimeout, "model_timeout")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "payload_too_large")]
    [InlineData(HttpStatusCode.BadRequest, "invalid_request")]
    public async Task Service_errors_become_clear_codes(HttpStatusCode status, string code)
    {
        var ex = await Assert.ThrowsAsync<AiException>(() => OpenAi(Reply.Status(status, "<html>error page</html>")).CompleteAsync(Ask(), [], "gpt-5-mini", default));
        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public async Task No_internet_says_on_device_editing_still_works()
    {
        var h = new Reply((_, _) => throw new HttpRequestException("No such host is known."));
        var ex = await Assert.ThrowsAsync<AiException>(() => OpenAi(h).CompleteAsync(Ask(), [], "gpt-5-mini", default));
        Assert.Equal("network", ex.Code);
        Assert.Equal("No connection to the AI service. On-device editing still works.", ex.UserMessage);
    }

    [Fact]
    public async Task A_privacy_block_explains_that_only_text_may_leave()
    {
        var ex = await Assert.ThrowsAsync<AiException>(() => OpenAi(Reply.Status(HttpStatusCode.OK, "{}"))
            .CompleteAsync([new JsonObject { ["role"] = "user", ["content"] = "data:image/png;base64,iVBORw0KGgo=" }], [], "gpt-5-mini", default));
        Assert.Equal("Blocked by the privacy guard: only text may leave the device.", ex.UserMessage);
    }

    [Fact]
    public async Task OpenRouter_empty_replies_and_outages_try_each_free_model_then_give_up()
    {
        var empty = """{"choices":[{"message":{"role":"assistant","content":"  "}}]}""";
        var h = new Reply((r, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(empty) }));
        var policy = new FailoverPolicy { MaxAttempts = 3 };
        var t = new OpenRouterTransport(new HttpClient(h), () => Task.FromResult<string?>("sk-or-test"), ["a:free", "b:free", "c:free", "d:free"], policy);
        Assert.Equal("OpenRouter", t.DisplayName);
        var ex = await Assert.ThrowsAsync<AiException>(() => t.CompleteAsync(Ask(), [], "a:free", default));
        Assert.Equal("empty_response", ex.Code);
        Assert.Equal(3, h.Calls); // stops at MaxAttempts

        var down = Reply.Status(HttpStatusCode.ServiceUnavailable, """{"error":{"message":"overloaded"}}""");
        var t2 = new OpenRouterTransport(new HttpClient(down), () => Task.FromResult<string?>("sk-or-test"), ["a:free", "b:free"], new FailoverPolicy());
        var ex2 = await Assert.ThrowsAsync<AiException>(() => t2.CompleteAsync(Ask(), [], "a:free", default));
        Assert.Equal("upstream_unavailable", ex2.Code);
        Assert.Equal("overloaded", ex2.UserMessage);
    }

    [Fact]
    public async Task A_model_that_hangs_is_cut_off_by_the_timeout()
    {
        var h = new Reply(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new HttpResponseMessage(); });
        var policy = new FailoverPolicy { ModelTimeout = TimeSpan.FromMilliseconds(200), MaxAttempts = 1 };
        var t = new OpenRouterTransport(new HttpClient(h), () => Task.FromResult<string?>("sk-or-test"), ["a:free"], policy);
        var ex = await Assert.ThrowsAsync<AiException>(() => t.CompleteAsync(Ask(), [], "a:free", default));
        Assert.Equal("model_timeout", ex.Code);
    }

    // ---------------- privacy guard edge cases ----------------

    [Fact]
    public void Encoded_binary_without_an_image_header_is_still_blocked()
    {
        var bytes = Enumerable.Range(0, 120).Select(i => (byte)(i * 37 + 11)).ToArray(); // e.g. an encoded mask or raw pixels
        var ex = Assert.Throws<PrivacyViolationException>(() => PrivacyGuard.InspectString("mask: " + Convert.ToBase64String(bytes)));
        Assert.Contains("base64", ex.Message);
    }

    [Fact]
    public void Long_identifiers_and_plain_words_are_not_mistaken_for_data()
    {
        PrivacyGuard.InspectString(string.Join("_", Enumerable.Repeat("layer_original_copy", 8))); // 150+ chars with underscores
        PrivacyGuard.InspectString(new string('a', 140)); // one letter repeated: no digits, no mixed case
    }

    [Fact]
    public void An_image_part_hidden_at_message_level_is_blocked()
    {
        var msg = JsonNode.Parse("""[{"role":"user","content":"hi","type":"input_image"}]""");
        Assert.Throws<PrivacyViolationException>(() => PrivacyGuard.AssertTextOnly(msg));
    }
}
