using System.Net;
using System.Text.Json.Nodes;
using GatewayProgram = Program;
using IChatUpstream = AiImageStudio.Gateway.IChatUpstream;
using UpstreamException = AiImageStudio.Gateway.UpstreamException;
using Lumikeep.Core.Ai;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lumikeep.Core.Tests;

/// <summary>
/// A user who runs the optional self-hosted gateway (gateway/ folder) and points the app at it.
/// The real gateway runs in-process (mock planner, no network, no key), and the app's GatewayTransport talks to it over HTTP.
/// </summary>
public class GatewayE2ETests
{
    private const string Primary = "nvidia/nemotron-3.5-super-vl:free";

    private sealed class Gateway(Dictionary<string, string?>? settings = null, IChatUpstream? upstream = null) : WebApplicationFactory<GatewayProgram>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Gateway:Mode", "Mock");
            foreach (var (k, v) in settings ?? []) builder.UseSetting(k, v);
            if (upstream is not null)
                builder.ConfigureServices(s => { s.RemoveAll<IChatUpstream>(); s.AddSingleton(upstream); });
        }

        public GatewayTransport Transport(string? token = null) =>
            new(CreateClient(), "http://localhost/", "lumikeep-test", () => Task.FromResult(token));
    }

    /// <summary>The first model is down; the next one answers in words.</summary>
    private sealed class FirstModelDown : IChatUpstream
    {
        public List<string> Models { get; } = [];
        public Task<JsonObject> CompleteAsync(string model, JsonArray messages, JsonArray? tools, CancellationToken ct)
        {
            Models.Add(model);
            if (model == Primary) throw new UpstreamException(HttpStatusCode.BadGateway, "model_unavailable", "down for maintenance");
            return Task.FromResult(new JsonObject
            {
                ["model"] = model,
                ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = "It already looks balanced." } }),
            });
        }
    }

    [Fact]
    public async Task Settings_health_check_shows_a_text_only_gateway_in_mock_mode()
    {
        using var g = new Gateway();
        var line = await g.Transport().HealthAsync(default);
        Assert.Equal("Gateway ok · mode Mock · key on server: no · text only", line);
        Assert.Equal("your gateway", g.Transport().DisplayName);
    }

    [Fact]
    public async Task A_wrong_gateway_address_says_it_is_not_reachable()
    {
        var transport = new GatewayTransport(new HttpClient(), "http://127.0.0.1:9/", "lumikeep-test", () => Task.FromResult<string?>(null));
        var ex = await Assert.ThrowsAsync<AiException>(() => transport.HealthAsync(default));
        Assert.Equal("network", ex.Code);
        Assert.StartsWith("Gateway not reachable", ex.Message);
    }

    [Theory]
    [InlineData("make it brighter", "adjust_brightness")]
    [InlineData("remove the background", "remove_background")]
    [InlineData("turn it into a watercolor", "apply_style")]
    public async Task Chat_edits_run_through_the_gateway_with_text_only(string request, string tool)
    {
        using var g = new Gateway();
        var transport = g.Transport();
        var c = TestImages.Controller(out _, TestImages.SubjectOnBackground(160, 120));
        var a = new AssistantService(c, () => transport, () => Primary);

        await a.SendAsync(request);

        Assert.DoesNotContain(a.Entries, e => e.IsError);
        Assert.Contains(a.Entries, e => e.IsStep && e.Ok && e.ToolName == tool);
        Assert.True(a.Entries.Last().IsAssistant);
        Assert.True(c.HasPendingReview, "the user is asked to keep or reject the change");
        foreach (var p in a.SentPayloadLog) Lumikeep.Core.Ai.PrivacyGuard.AssertTextOnly(JsonNode.Parse(p));
    }

    [Fact]
    public async Task When_the_gateway_switches_model_the_chat_says_so()
    {
        var upstream = new FirstModelDown();
        using var g = new Gateway(upstream: upstream);
        var transport = g.Transport();
        var c = TestImages.Controller(out _);
        var a = new AssistantService(c, () => transport, () => Primary);

        await a.SendAsync("does it need anything?");

        var step = Assert.Single(a.Entries, e => e.IsStep && e.ToolName == "model");
        Assert.Contains($"after {Primary} (model_unavailable)", step.Text);
        Assert.Equal("It already looks balanced.", a.Entries.Last().Text);
        Assert.NotEqual(Primary, a.ActiveModel);
        Assert.Equal(Primary, upstream.Models[0]);
    }

    [Fact]
    public async Task A_protected_gateway_needs_the_access_token_from_settings()
    {
        using var g = new Gateway(new() { ["Gateway:AccessTokens:0"] = "family-token" });
        var c = TestImages.Controller(out _);

        var wrong = new AssistantService(c, () => g.Transport("guess"), () => Primary);
        await wrong.SendAsync("make it brighter");
        Assert.Equal("The API key was rejected. Check it in Settings.", wrong.Entries.Last().Text);
        Assert.True(wrong.Entries.Last().IsError);

        var right = new AssistantService(c, () => g.Transport("family-token"), () => Primary);
        await right.SendAsync("make it brighter");
        Assert.Contains(right.Entries, e => e.IsStep && e.Ok && e.ToolName == "adjust_brightness");
    }

    [Fact]
    public async Task The_token_saved_in_settings_is_what_the_gateway_receives()
    {
        using var g = new Gateway(new() { ["Gateway:AccessTokens:0"] = "family-token" });
        var store = new MemoryStore();
        var settings = new Lumikeep.Core.Settings.AppSettings(store, store, "http://localhost/");
        await settings.LoadAsync();
        settings.Update(mode: Lumikeep.Core.Settings.AiMode.Gateway, model: Primary);
        await settings.SetKeyAsync(Lumikeep.Core.Settings.AiMode.Gateway, "  family-token ");
        Assert.True(settings.HasGatewayToken);
        Assert.Equal("family-token", await settings.GatewayTokenAsync());
        Assert.Equal("family-token", await settings.KeyAsync(Lumikeep.Core.Settings.AiMode.Gateway));

        var factory = new TransportFactory(settings, g.CreateClient(), new FailoverPolicy(), new OfflinePlanner());
        var c = TestImages.Controller(out _);
        var a = new AssistantService(c, factory.Current, factory.CurrentModel);
        await a.SendAsync("make it brighter");
        Assert.Contains(a.Entries, e => e.IsStep && e.Ok && e.ToolName == "adjust_brightness");
    }
}
