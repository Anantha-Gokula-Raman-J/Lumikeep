using System.Net;
using System.Text.Json.Nodes;
using Lumikeep.Core.Ai;
using Lumikeep.Core.Settings;

namespace Lumikeep.Core.Tests;

/// <summary>Bring-your-own-key providers: catalog, settings per provider, OpenAI-compatible and Anthropic transports, privacy, fallback.</summary>
public class ProviderTests
{
    private sealed record Sent(Uri Url, Dictionary<string, string> Headers, JsonObject Body);

    /// <summary>Records every request (URL, headers, body) and answers from a script.</summary>
    private sealed class Recorder(params Func<JsonObject, (HttpStatusCode, string)>[] replies) : HttpMessageHandler
    {
        private int _i;
        public List<Sent> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = (JsonObject)JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            var headers = request.Headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => string.Join(",", h.Value));
            Requests.Add(new Sent(request.RequestUri!, headers, body));
            var (code, text) = replies[Math.Min(_i++, replies.Length - 1)](body);
            return new HttpResponseMessage(code) { Content = new StringContent(text) };
        }
    }

    private static Func<Task<string?>> Key(string? k) => () => Task.FromResult(k);
    private static JsonArray UserSays(string text) => [new JsonObject { ["role"] = "user", ["content"] = text }];

    private static JsonArray OneTool() =>
    [
        new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = "adjust_brightness", ["description"] = "Brighten or darken.",
                ["parameters"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["amount"] = new JsonObject { ["type"] = "number" } } },
            },
        },
    ];

    // ---------------- catalog ----------------

    [Theory]
    [InlineData("sk-ant-api03-abc", AiMode.Anthropic)]
    [InlineData("sk-or-v1-abc", AiMode.OpenRouter)]
    [InlineData("sk-proj-abc", AiMode.OpenAI)]
    [InlineData("sk-abc", AiMode.OpenAI)]
    [InlineData("AIzaSyAbc", AiMode.Gemini)]
    [InlineData("  sk-ant-x  ", AiMode.Anthropic)]
    public void Pasted_keys_are_recognised_by_prefix(string key, AiMode expected) => Assert.Equal(expected, AiProviders.Detect(key));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("gsk_groq_key")]
    [InlineData("hello")]
    public void Unknown_keys_are_not_guessed(string? key) => Assert.Null(AiProviders.Detect(key));

    [Fact]
    public void Catalog_lists_the_main_providers_first_and_every_mode_once()
    {
        Assert.Equal(new[] { AiMode.OpenAI, AiMode.Anthropic, AiMode.Gemini, AiMode.OpenRouter }, AiProviders.All.Take(4).Select(p => p.Mode));
        Assert.Equal(Enum.GetValues<AiMode>().Order(), AiProviders.All.Select(p => p.Mode).Order());
        foreach (var p in AiProviders.All.Where(p => p.Protocol != ProviderProtocol.None && p.Mode != AiMode.Custom))
        {
            Assert.StartsWith("https://", p.Endpoint.Length > 0 ? p.Endpoint : "https://");
            Assert.True(AiProviders.Allows(p, p.DefaultModel), p.Name);
            Assert.All(p.SuggestedModels, m => Assert.True(AiProviders.Allows(p, m.Id), m.Id));
        }
        Assert.Equal("claude-opus-5-5", AiProviders.Anthropic.DefaultModel);
        Assert.True(AiProviders.OpenRouter.FreeOnly);
        Assert.False(AiProviders.OpenAI.FreeOnly);
    }

    [Fact]
    public void Model_ids_are_checked_per_provider()
    {
        Assert.True(AiProviders.Allows(AiProviders.OpenAI, "gpt-5-mini"));
        Assert.True(AiProviders.Allows(AiProviders.Custom, "llama-3.3-70b-versatile"));
        Assert.False(AiProviders.Allows(AiProviders.OpenAI, "gpt 5"));
        Assert.False(AiProviders.Allows(AiProviders.OpenAI, ""));
        Assert.False(AiProviders.Allows(AiProviders.OpenAI, new string('a', 121)));
        Assert.False(AiProviders.Allows(AiProviders.OpenRouter, "openai/gpt-5"));
        Assert.True(AiProviders.Allows(AiProviders.OpenRouter, "google/gemma-4-31b-it:free"));
    }

    [Theory]
    [InlineData("https://api.groq.com/openai/v1", "https://api.groq.com/openai/v1/chat/completions")]
    [InlineData("https://api.groq.com/openai/v1/", "https://api.groq.com/openai/v1/chat/completions")]
    [InlineData("https://api.mistral.ai/v1/chat/completions", "https://api.mistral.ai/v1/chat/completions")]
    [InlineData("http://localhost:11434/v1", "http://localhost:11434/v1/chat/completions")]
    [InlineData("http://10.0.2.2:11434/v1", "http://10.0.2.2:11434/v1/chat/completions")]
    [InlineData("http://api.example.com/v1", null)]
    [InlineData("ftp://x/v1", null)]
    [InlineData("not a url", null)]
    [InlineData("", null)]
    public void Custom_addresses_become_chat_endpoints_and_plain_http_is_local_only(string input, string? expected) =>
        Assert.Equal(expected, AiProviders.ChatEndpoint(input));

    // ---------------- settings ----------------

    [Fact]
    public async Task Each_provider_keeps_its_own_key_and_model_and_nothing_secret_reaches_prefs()
    {
        var prefs = new MemoryStore();
        var secrets = new MemoryStore();
        var s = new AppSettings(prefs, secrets, "http://localhost:5296");
        await s.LoadAsync();
        Assert.Equal(AiMode.Offline, s.Mode);
        Assert.True(s.IsReady(AiMode.Offline));

        s.Update(mode: AiMode.OpenAI, model: "gpt-5");
        await s.SetApiKeyAsync("sk-openai-secret");
        s.Update(mode: AiMode.Anthropic, model: "claude-sonnet-5-5");
        await s.SetKeyAsync(AiMode.Anthropic, "sk-ant-secret");
        await s.SetKeyAsync(AiMode.Gemini, "  AIza-secret  ");

        Assert.Equal("gpt-5", s.ModelFor(AiMode.OpenAI));
        Assert.Equal("claude-sonnet-5-5", s.Model);
        Assert.True(s.HasKey(AiMode.OpenAI) && s.HasKey(AiMode.Anthropic) && s.HasKey(AiMode.Gemini));
        Assert.False(s.HasKey(AiMode.OpenRouter));
        Assert.Equal("AIza-secret", await s.KeyAsync(AiMode.Gemini));
        Assert.Equal("sk-ant-secret", secrets.Get("anthropic_api_key"));
        Assert.Equal("sk-openai-secret", secrets.Get("openai_api_key"));
        var json = prefs.Get("lumikeep.settings")!;
        Assert.DoesNotContain("secret", json);

        // reload: everything comes back
        var again = new AppSettings(prefs, secrets, "http://localhost:5296");
        await again.LoadAsync();
        Assert.Equal(AiMode.Anthropic, again.Mode);
        Assert.Equal("gpt-5", again.ModelFor(AiMode.OpenAI));
        Assert.Equal("claude-sonnet-5-5", again.Model);
        Assert.True(again.HasKey(AiMode.Gemini));

        await again.SetKeyAsync(AiMode.Gemini, null);
        Assert.False(again.HasKey(AiMode.Gemini));
        Assert.Null(secrets.Get("gemini_api_key"));
        await again.SetKeyAsync(AiMode.Offline, "ignored");
        Assert.Null(secrets.Get("offline_api_key"));
    }

    [Fact]
    public async Task Version_one_settings_and_keys_carry_over()
    {
        var prefs = new MemoryStore();
        var secrets = new MemoryStore();
        prefs.Set("lumikeep.settings", """{"mode":"OpenRouter","model":"google/gemma-4-31b-it:free","gatewayUrl":"http://x:1"}""");
        secrets.Set("openrouter_api_key", "sk-or-old");
        var s = new AppSettings(prefs, secrets, "http://localhost:5296");
        await s.LoadAsync();
        Assert.Equal(AiMode.OpenRouter, s.Mode);
        Assert.Equal("google/gemma-4-31b-it:free", s.Model);
        Assert.Equal("google/gemma-4-31b-it:free", s.ModelFor(AiMode.Gateway));
        Assert.True(s.HasApiKey);
        Assert.Equal("http://x:1", s.GatewayUrl);
        Assert.Equal("sk-or-old", await s.ApiKeyAsync());
    }

    [Theory]
    [InlineData("""{"mode":"Bogus"}""")]
    [InlineData("""{"mode":"99"}""")]
    [InlineData("{not json")]
    [InlineData("""{"mode":"OpenAI","models":{"OpenAI":"has space","Nope":"x","OpenRouter":"openai/gpt-5"}}""")]
    public async Task Bad_saved_settings_fall_back_to_safe_defaults(string saved)
    {
        var prefs = new MemoryStore();
        prefs.Set("lumikeep.settings", saved);
        var s = new AppSettings(prefs, new MemoryStore(), "http://localhost:5296");
        await s.LoadAsync();
        Assert.True(Enum.IsDefined(s.Mode));
        Assert.Equal(AiProviders.OpenAI.DefaultModel, s.ModelFor(AiMode.OpenAI));
        Assert.Equal(AiProviders.OpenRouter.DefaultModel, s.ModelFor(AiMode.OpenRouter));
    }

    [Fact]
    public async Task Paid_or_malformed_models_are_refused_and_local_only_wins()
    {
        var s = new AppSettings(new MemoryStore(), new MemoryStore(), "http://localhost:5296");
        await s.LoadAsync();
        s.Update(mode: AiMode.OpenRouter, model: "openai/gpt-5");
        Assert.Equal(AiProviders.OpenRouter.DefaultModel, s.Model);
        s.Update(mode: AiMode.OpenAI, model: "two words");
        Assert.Equal(AiProviders.OpenAI.DefaultModel, s.Model);
        s.Update(mode: (AiMode)42);
        Assert.Equal(AiMode.OpenAI, s.Mode);
        s.Update(localOnly: true);
        Assert.Equal(AiMode.Offline, s.EffectiveMode);
        Assert.Equal(AiMode.OpenAI, s.Mode);
    }

    [Fact]
    public async Task Readiness_needs_a_key_or_an_address()
    {
        var s = new AppSettings(new MemoryStore(), new MemoryStore(), "http://localhost:5296");
        await s.LoadAsync();
        Assert.False(s.IsReady(AiMode.OpenAI));
        await s.SetKeyAsync(AiMode.OpenAI, "sk-x");
        Assert.True(s.IsReady(AiMode.OpenAI));

        Assert.False(s.IsReady(AiMode.Custom));
        s.Update(mode: AiMode.Custom, customBaseUrl: "https://api.groq.com/openai/v1");
        Assert.False(s.IsReady(AiMode.Custom)); // no model yet
        s.Update(model: "llama-3.3-70b-versatile");
        Assert.True(s.IsReady(AiMode.Custom));
        s.Update(customBaseUrl: "http://remote.example/v1");
        Assert.False(s.IsReady(AiMode.Custom));

        Assert.True(s.IsReady(AiMode.Gateway));
        s.Update(gatewayUrl: "not a url");
        Assert.False(s.IsReady(AiMode.Gateway));
        await s.SetKeyAsync(AiMode.Gateway, "token");
        Assert.True(s.HasGatewayToken && s.HasKey(AiMode.Gateway));
    }

    // ---------------- OpenAI-compatible transport ----------------

    [Fact]
    public async Task OpenAI_requests_carry_the_key_model_and_tools_but_no_temperature()
    {
        var rec = new Recorder(_ => (HttpStatusCode.OK, """
            {"model":"gpt-5-mini-2026","choices":[{"message":{"role":"assistant","content":null,
             "tool_calls":[{"id":"call_1","type":"function","function":{"name":"adjust_brightness","arguments":"{\"amount\":0.2}"}}]}}]}
            """));
        var t = new OpenAiCompatibleTransport(new HttpClient(rec), "OpenAI", AiProviders.OpenAI.Endpoint, Key("sk-test"));
        var reply = await t.CompleteAsync(UserSays("brighter"), OneTool(), "gpt-5-mini", default);

        var r = Assert.Single(rec.Requests);
        Assert.Equal("https://api.openai.com/v1/chat/completions", r.Url.ToString());
        Assert.Equal("Bearer sk-test", r.Headers["authorization"]);
        Assert.Equal("gpt-5-mini", r.Body["model"]!.ToString());
        Assert.Null(r.Body["temperature"]);
        Assert.Equal("auto", r.Body["tool_choice"]!.ToString());
        Assert.Equal("adjust_brightness", r.Body["tools"]![0]!["function"]!["name"]!.ToString());
        Assert.Equal("gpt-5-mini-2026", reply.Model);
        Assert.False(reply.FallbackUsed);
        Assert.Equal("adjust_brightness", ToolCallParser.Parse(reply.Message).Single().Name);
    }

    [Fact]
    public async Task Without_tools_no_tool_fields_are_sent_and_keyless_custom_services_get_no_auth_header()
    {
        var rec = new Recorder(_ => (HttpStatusCode.OK, """{"choices":[{"message":{"role":"assistant","content":"ready"}}]}"""));
        var t = new OpenAiCompatibleTransport(new HttpClient(rec), "your provider", "http://localhost:11434/v1/chat/completions", Key(null), keyRequired: false);
        var reply = await t.CompleteAsync(UserSays("ping"), [], "llama3", default);
        var r = Assert.Single(rec.Requests);
        Assert.False(r.Headers.ContainsKey("authorization"));
        Assert.Null(r.Body["tools"]);
        Assert.Null(r.Body["tool_choice"]);
        Assert.Equal("llama3", reply.Model);
        Assert.Equal("ready", reply.Message["content"]!.ToString());
    }

    [Fact]
    public async Task OpenAI_compatible_setup_errors_are_raised_before_any_request()
    {
        var rec = new Recorder(_ => (HttpStatusCode.OK, "{}"));
        var http = new HttpClient(rec);
        var noKey = await Assert.ThrowsAsync<AiException>(() => new OpenAiCompatibleTransport(http, "OpenAI", AiProviders.OpenAI.Endpoint, Key(" ")).CompleteAsync(UserSays("x"), [], "gpt-5", default));
        Assert.Equal("api_key_missing", noKey.Code);
        var noUrl = await Assert.ThrowsAsync<AiException>(() => new OpenAiCompatibleTransport(http, "p", null, Key("k")).CompleteAsync(UserSays("x"), [], "m", default));
        Assert.Equal("custom_endpoint_missing", noUrl.Code);
        var noModel = await Assert.ThrowsAsync<AiException>(() => new OpenAiCompatibleTransport(http, "p", "https://a/v1/chat/completions", Key("k")).CompleteAsync(UserSays("x"), [], "", default));
        Assert.Equal("invalid_request", noModel.Code);
        var image = await Assert.ThrowsAsync<AiException>(() => new OpenAiCompatibleTransport(http, "OpenAI", AiProviders.OpenAI.Endpoint, Key("k")).CompleteAsync(UserSays("data:image/png;base64,iVBORw0KGgo="), [], "gpt-5", default));
        Assert.Equal("privacy_violation", image.Code);
        Assert.Empty(rec.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":{"message":"bad key","type":"invalid_request_error","code":"invalid_api_key"}}""", "invalid_api_key")]
    [InlineData(HttpStatusCode.TooManyRequests, """{"error":{"message":"quota","code":"insufficient_quota"}}""", "insufficient_quota")]
    [InlineData(HttpStatusCode.TooManyRequests, """[{"error":{"code":429}}]""", "rate_limited")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "<html>down</html>", "upstream_unavailable")]
    [InlineData(HttpStatusCode.NotFound, """{"error":{"message":"no such model"}}""", "model_unavailable")]
    [InlineData(HttpStatusCode.OK, """{"choices":[{"message":{"role":"assistant","content":""}}]}""", "empty_response")]
    [InlineData(HttpStatusCode.OK, "not json", "invalid_response")]
    public async Task OpenAI_compatible_errors_map_to_codes_with_user_messages(HttpStatusCode status, string body, string code)
    {
        var rec = new Recorder(_ => (status, body));
        var t = new OpenAiCompatibleTransport(new HttpClient(rec), "OpenAI", AiProviders.OpenAI.Endpoint, Key("k"));
        var ex = await Assert.ThrowsAsync<AiException>(() => t.CompleteAsync(UserSays("x"), [], "gpt-5", default));
        Assert.Equal(code, ex.Code);
        Assert.False(string.IsNullOrWhiteSpace(ex.UserMessage));
    }

    [Theory]
    [InlineData("api_key_missing", "API key")]
    [InlineData("invalid_api_key", "rejected")]
    [InlineData("authentication_error", "rejected")]
    [InlineData("insufficient_quota", "quota")]
    [InlineData("refused", "declined")]
    [InlineData("custom_endpoint_missing", "address")]
    [InlineData("network", "connection")]
    [InlineData("paid_model_not_allowed", "free models")]
    public void Error_codes_have_plain_messages_that_never_name_one_provider_as_the_only_option(string code, string expected)
    {
        var msg = new AiException(code, "raw").UserMessage;
        Assert.Contains(expected, msg, StringComparison.OrdinalIgnoreCase);
        if (code != "paid_model_not_allowed") Assert.DoesNotContain("OpenRouter", msg);
    }

    // ---------------- Anthropic transport ----------------

    private const string ClaudeToolUse = """
        {"model":"claude-opus-5-5","stop_reason":"tool_use","content":[
          {"type":"thinking","thinking":"","signature":"EqQBCkYIBBgCKkDsig9xY2ZB0aWxlZDQhVz7Qk3pLhAa8xUo2RkWmPnqTrBVcZ1yuIeHfKdLgJbOsCwXsNtYvMa6iQ5eD7G4"},
          {"type":"text","text":"Brightening."},
          {"type":"tool_use","id":"toolu_01A","name":"adjust_brightness","input":{"amount":0.2}}]}
        """;
    private const string ClaudeText = """{"model":"claude-opus-5-5","stop_reason":"end_turn","content":[{"type":"text","text":"Done, it is brighter."}]}""";

    [Fact]
    public async Task Claude_requests_use_the_messages_api_shape()
    {
        var rec = new Recorder(_ => (HttpStatusCode.OK, ClaudeToolUse));
        var t = new AnthropicTransport(new HttpClient(rec), Key("sk-ant-test"));
        var msgs = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = "You edit photos." },
            new JsonObject { ["role"] = "user", ["content"] = "brighter" },
        };
        var reply = await t.CompleteAsync(msgs, OneTool(), "claude-opus-5-5", default);

        var r = Assert.Single(rec.Requests);
        Assert.Equal("https://api.anthropic.com/v1/messages", r.Url.ToString());
        Assert.Equal("sk-ant-test", r.Headers["x-api-key"]);
        Assert.Equal("2023-06-01", r.Headers["anthropic-version"]);
        Assert.False(r.Headers.ContainsKey("authorization"));
        Assert.Equal("You edit photos.", r.Body["system"]!.ToString());
        Assert.Equal(AnthropicTransport.MaxTokens, r.Body["max_tokens"]!.GetValue<int>());
        Assert.Null(r.Body["temperature"]);
        var m = Assert.Single(r.Body["messages"]!.AsArray());
        Assert.Equal("user", m!["role"]!.ToString());
        var tool = r.Body["tools"]![0]!;
        Assert.Equal("adjust_brightness", tool["name"]!.ToString());
        Assert.Equal("object", tool["input_schema"]!["type"]!.ToString());
        Assert.Null(tool["function"]);
        // server-side refusal fallback on the current Opus
        Assert.Equal("default", r.Body["fallbacks"]!.ToString());
        Assert.Equal("server-side-fallback-2026-07-01", r.Headers["anthropic-beta"]);

        // reply becomes an OpenAI-format message the assistant loop understands
        Assert.Equal("Brightening.", reply.Message["content"]!.ToString());
        var call = ToolCallParser.Parse(reply.Message).Single();
        Assert.Equal(("toolu_01A", "adjust_brightness"), (call.Id, call.Name));
        Assert.Equal(0.2, call.Args!["amount"]!.GetValue<double>());
    }

    [Theory]
    [InlineData("claude-haiku-5-5", false)]
    [InlineData("claude-sonnet-5-5", true)]
    [InlineData("claude-fable-5-2", true)]
    [InlineData("claude-opus-4-8", false)]
    public void Refusal_fallbacks_are_sent_only_to_models_that_take_them(string model, bool expected) =>
        Assert.Equal(expected, AnthropicTransport.SupportsFallbacks(model));

    [Fact]
    public async Task Claude_tool_rounds_send_results_as_one_user_message_and_replay_thinking_unchanged()
    {
        var rec = new Recorder(_ => (HttpStatusCode.OK, ClaudeToolUse), _ => (HttpStatusCode.OK, ClaudeText));
        var t = new AnthropicTransport(new HttpClient(rec), Key("sk-ant-test"));
        var history = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = "sys" }, new JsonObject { ["role"] = "user", ["content"] = "brighter and warmer" } };
        var first = await t.CompleteAsync(history, OneTool(), "claude-haiku-5-5", default);
        Assert.Null(rec.Requests[0].Body["fallbacks"]);

        history.Add(first.Message.DeepClone());
        history.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = "toolu_01A", ["content"] = """{"ok":true}""" });
        history.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = "toolu_01A", ["content"] = """{"ok":false}""" });
        var second = await t.CompleteAsync(history, OneTool(), "claude-haiku-5-5", default);
        Assert.Equal("Done, it is brighter.", second.Message["content"]!.ToString());

        var msgs = rec.Requests[1].Body["messages"]!.AsArray();
        Assert.Equal(new[] { "user", "assistant", "user" }, msgs.Select(m => m!["role"]!.ToString()));
        var assistant = msgs[1]!["content"]!.AsArray();
        Assert.Equal("thinking", assistant[0]!["type"]!.ToString()); // exactly as received, first
        Assert.StartsWith("EqQB", assistant[0]!["signature"]!.ToString());
        Assert.Equal("tool_use", assistant[2]!["type"]!.ToString());
        var results = msgs[2]!["content"]!.AsArray();
        Assert.Equal(2, results.Count);
        Assert.All(results, b => Assert.Equal("tool_result", b!["type"]!.ToString()));
        Assert.Equal("toolu_01A", results[0]!["tool_use_id"]!.ToString());
    }

    [Fact]
    public async Task Claude_history_without_cached_thinking_is_rebuilt_from_tool_calls()
    {
        var rec = new Recorder(_ => (HttpStatusCode.OK, ClaudeText));
        var t = new AnthropicTransport(new HttpClient(rec), Key("k"));
        var history = new JsonArray
        {
            new JsonObject { ["role"] = "user", ["content"] = "" },
            new JsonObject
            {
                ["role"] = "assistant", ["content"] = "",
                ["tool_calls"] = new JsonArray { new JsonObject { ["id"] = "call.1:x", ["type"] = "function", ["function"] = new JsonObject { ["name"] = "adjust_brightness", ["arguments"] = "not json" } } },
            },
            new JsonObject { ["role"] = "tool", ["tool_call_id"] = "call.1:x", ["content"] = "{}" },
            new JsonObject { ["role"] = "assistant", ["content"] = "" },
            new JsonObject { ["role"] = "user", ["content"] = "again" },
        };
        await t.CompleteAsync(history, [], "claude-haiku-5-5", default);
        var body = rec.Requests[0].Body;
        Assert.Null(body["system"]);
        Assert.Null(body["tools"]);
        var msgs = body["messages"]!.AsArray();
        Assert.Equal("(empty)", msgs[0]!["content"]!.ToString());
        var use = msgs[1]!["content"]![0]!;
        Assert.Equal("call_1_x", use["id"]!.ToString()); // ids made safe for the API
        Assert.Empty(use["input"]!.AsObject()); // bad JSON arguments become {}
        Assert.Equal("call_1_x", msgs[2]!["content"]![0]!["tool_use_id"]!.ToString());
        Assert.Equal("Done.", msgs[3]!["content"]![0]!["text"]!.ToString());
    }

    [Fact]
    public async Task Claude_refusals_errors_and_missing_keys_become_clear_codes()
    {
        var missing = await Assert.ThrowsAsync<AiException>(() => new AnthropicTransport(new HttpClient(new Recorder()), Key(null)).CompleteAsync(UserSays("x"), [], "claude-opus-5-5", default));
        Assert.Equal("api_key_missing", missing.Code);

        async Task<string> Code(HttpStatusCode s, string body) =>
            (await Assert.ThrowsAsync<AiException>(() => new AnthropicTransport(new HttpClient(new Recorder(_ => (s, body))), Key("k")).CompleteAsync(UserSays("x"), [], "claude-opus-5-5", default))).Code;

        Assert.Equal("refused", await Code(HttpStatusCode.OK, """{"stop_reason":"refusal","content":[]}"""));
        Assert.Equal("invalid_api_key", await Code(HttpStatusCode.Unauthorized, """{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}"""));
        Assert.Equal("rate_limited", await Code(HttpStatusCode.TooManyRequests, """{"type":"error","error":{"type":"rate_limit_error","message":"slow down"}}"""));
        Assert.Equal("upstream_unavailable", await Code((HttpStatusCode)529, """{"type":"error","error":{"type":"overloaded_error","message":"overloaded"}}"""));
        Assert.Equal("empty_response", await Code(HttpStatusCode.OK, """{"stop_reason":"end_turn","content":[{"type":"text","text":"  "}]}"""));
        Assert.Equal("invalid_response", await Code(HttpStatusCode.OK, """{"stop_reason":"end_turn"}"""));
    }

    [Fact]
    public async Task Claude_payloads_still_pass_the_privacy_guard()
    {
        var rec = new Recorder(_ => (HttpStatusCode.OK, ClaudeText));
        var t = new AnthropicTransport(new HttpClient(rec), Key("k"));
        var ex = await Assert.ThrowsAsync<AiException>(() => t.CompleteAsync(UserSays("look at content://media/external/images/1"), [], "claude-opus-5-5", default));
        Assert.Equal("privacy_violation", ex.Code);
        Assert.Empty(rec.Requests);
    }

    // ---------------- privacy guard: typed blocks ----------------

    [Fact]
    public void Typed_blocks_allow_text_and_tools_only()
    {
        var ok = JsonNode.Parse("""{"messages":[{"role":"user","content":[{"type":"tool_result","tool_use_id":"t","content":"{}"},{"type":"text","text":"hi"}]}]}""");
        PrivacyGuard.AssertTextOnly(ok, typedBlocks: true);
        Assert.Throws<PrivacyViolationException>(() => PrivacyGuard.AssertTextOnly(ok)); // never for OpenAI-format payloads

        foreach (var bad in new[]
        {
            """{"content":[{"type":"image","source":{"type":"base64","media_type":"image/png","data":"x"}}]}""",
            """{"content":[{"type":"document","source":{"type":"text","data":"x"}}]}""",
            """{"content":[{"type":"text","text":"hi","source":"x"}]}""",
            """{"content":["plain string part"]}""",
            """{"content":[{"type":"text","text":"file:///sdcard/a.jpg"}]}""",
        })
            Assert.Throws<PrivacyViolationException>(() => PrivacyGuard.AssertTextOnly(JsonNode.Parse(bad), typedBlocks: true));
    }

    [Fact]
    public void Only_thinking_blocks_received_from_the_provider_skip_inspection_and_only_by_reference()
    {
        var sig = "data:image/png;base64,iVBORw0KGgo="; // a value the guard would block anywhere else
        var thinking = new JsonObject { ["type"] = "thinking", ["thinking"] = "", ["signature"] = sig };
        var payload = new JsonObject { ["content"] = new JsonArray { thinking } };
        var opaque = new HashSet<JsonNode>(ReferenceEqualityComparer.Instance) { thinking };
        PrivacyGuard.AssertTextOnly(payload, typedBlocks: true, opaque);

        // an equal copy is not the received block
        var copy = (JsonObject)thinking.DeepClone();
        Assert.Throws<PrivacyViolationException>(() => PrivacyGuard.AssertTextOnly(new JsonObject { ["content"] = new JsonArray { copy } }, true, opaque));

        // a text block is inspected even if someone put it in the set
        var text = new JsonObject { ["type"] = "text", ["text"] = sig };
        var withText = new HashSet<JsonNode>(ReferenceEqualityComparer.Instance) { text };
        Assert.Throws<PrivacyViolationException>(() => PrivacyGuard.AssertTextOnly(new JsonObject { ["content"] = new JsonArray { text } }, true, withText));
    }

    // ---------------- factory and labels ----------------

    [Fact]
    public async Task The_factory_picks_the_transport_for_the_selected_provider()
    {
        var s = new AppSettings(new MemoryStore(), new MemoryStore(), "http://localhost:5296");
        await s.LoadAsync();
        var offline = new OfflinePlanner();
        var f = new TransportFactory(s, new HttpClient(new Recorder()), new FailoverPolicy(), offline);

        Assert.Same(offline, f.Current());
        Assert.Equal("offline-planner", f.CurrentModel());
        Assert.Equal("On-device only", TransportFactory.Label(s));

        s.Update(mode: AiMode.OpenAI);
        Assert.IsType<OpenAiCompatibleTransport>(f.Current());
        Assert.Equal("GPT-5 mini · OpenAI", TransportFactory.Label(s));
        Assert.Equal("gpt-5-mini", f.CurrentModel());

        s.Update(mode: AiMode.Anthropic);
        var a = f.Current();
        Assert.IsType<AnthropicTransport>(a);
        Assert.Same(a, f.Current()); // reused: it keeps thinking blocks between rounds
        Assert.Equal("Claude Opus 5.5 · Anthropic", TransportFactory.Label(s));

        s.Update(mode: AiMode.Gemini);
        Assert.Equal("Google Gemini", f.Current().DisplayName);
        s.Update(mode: AiMode.OpenRouter);
        Assert.IsType<OpenRouterTransport>(f.Current());
        s.Update(mode: AiMode.Gateway);
        Assert.IsType<GatewayTransport>(f.Current());
        s.Update(mode: AiMode.Custom);
        Assert.IsType<OpenAiCompatibleTransport>(f.Current());
        Assert.Equal("Other provider", TransportFactory.Label(s));
        s.Update(model: "my-model");
        Assert.Equal("my-model · Other provider", TransportFactory.Label(s));

        s.Update(localOnly: true);
        Assert.Same(offline, f.Current());
        Assert.Equal("On-device only (locked)", TransportFactory.Label(s));
    }

    // ---------------- assistant loop ----------------

    [Fact]
    public async Task A_service_without_a_key_answers_on_device_and_nothing_is_logged_as_sent()
    {
        var c = TestImages.Controller(out _);
        var s = new AppSettings(new MemoryStore(), new MemoryStore(), "http://localhost:5296");
        await s.LoadAsync();
        s.Update(mode: AiMode.Anthropic);
        var rec = new Recorder();
        var f = new TransportFactory(s, new HttpClient(rec), new FailoverPolicy(), new OfflinePlanner());
        var a = new AssistantService(c, f.Current, f.CurrentModel, new OfflinePlanner());

        await a.SendAsync("make it brighter");

        Assert.Empty(rec.Requests);
        // The attempt that never left the device is not in the log; only the on-device planner's rounds are.
        Assert.Equal(a.Entries.Count(e => e.IsStep && e.ToolName != "model"), a.SentPayloadLog.Count);
        Assert.Contains(a.Entries, e => e.IsStep && e.ToolName == "model" && e.Text.Contains("not set up"));
        Assert.Contains(a.Entries, e => e.IsStep && e.ToolName == "adjust_brightness" && e.Ok);
        Assert.DoesNotContain(a.Entries, e => e.IsError);
    }

    [Fact]
    public async Task Claude_drives_the_editor_end_to_end_with_text_only()
    {
        var c = TestImages.Controller(out _);
        var before = TestImages.MeanLuma((await c.RenderCompositeAsync())!);
        var rec = new Recorder(_ => (HttpStatusCode.OK, ClaudeToolUse), _ => (HttpStatusCode.OK, ClaudeText));
        var t = new AnthropicTransport(new HttpClient(rec), Key("sk-ant-test"));
        var a = new AssistantService(c, () => t, () => "claude-opus-5-5");

        await a.SendAsync("brighter please");

        Assert.Equal(2, rec.Requests.Count);
        Assert.Contains(a.Entries, e => e.IsStep && e.ToolName == "adjust_brightness" && e.Ok);
        Assert.Equal("Done, it is brighter.", a.Entries.Last(e => e.IsAssistant).Text);
        Assert.True(TestImages.MeanLuma((await c.RenderCompositeAsync())!) > before);
        foreach (var r in rec.Requests)
        {
            var json = r.Body.ToJsonString();
            Assert.Contains("ON-DEVICE IMAGE UNDERSTANDING", r.Body["system"]!.ToString());
            Assert.DoesNotContain("\"image", json);
            Assert.DoesNotContain("iVBOR", json);
        }
        Assert.True(c.HasPendingReview);
    }
}
