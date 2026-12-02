using Lumikeep.Core.Ai;

namespace Lumikeep.Core.Tests;

/// <summary>
/// End-to-end against a running gateway (gateway/ folder). Runs only when LUMIKEEP_GATEWAY_URL is set, e.g.
/// <c>$env:Gateway__Mode="Mock"; dotnet run --project gateway/src/AiImageStudio.Gateway --launch-profile http</c>
/// then <c>$env:LUMIKEEP_GATEWAY_URL="http://localhost:5296"; dotnet test</c>.
/// </summary>
public class GatewayE2ETests
{
    private static string? Url => Environment.GetEnvironmentVariable("LUMIKEEP_GATEWAY_URL");

    [Fact]
    public async Task Assistant_edits_through_the_real_gateway_with_text_only()
    {
        if (string.IsNullOrEmpty(Url)) return; // not configured: skip silently
        var http = new HttpClient();
        var transport = new GatewayTransport(http, Url!, "lumikeep-e2e", () => Task.FromResult<string?>(null));
        var health = await transport.HealthAsync(default);
        Assert.Contains("ok", health, StringComparison.OrdinalIgnoreCase);

        var c = TestImages.Controller(out _, TestImages.SubjectOnBackground(320, 240));
        var a = new AssistantService(c, () => transport, () => AiModels.Defaults[0].Id);
        await a.SendAsync("make it brighter");
        Assert.DoesNotContain(a.Entries, e => e.IsError);
        Assert.Contains(a.Entries, e => e.IsStep && e.Ok);
        Assert.True(a.Entries.Last().IsAssistant);
        foreach (var p in a.SentPayloadLog)
        {
            try { PrivacyGuard.AssertTextOnly(System.Text.Json.Nodes.JsonNode.Parse(p)); }
            catch (PrivacyViolationException ex) { Assert.Fail(ex.Message + " :: " + p[..Math.Min(4000, p.Length)]); }
        }
    }
}
