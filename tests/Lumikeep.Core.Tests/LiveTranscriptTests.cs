using Lumikeep.Core.Ai;
using Lumikeep.Core.Engine;
using Xunit.Abstractions;

namespace Lumikeep.Core.Tests;

/// <summary>
/// Live AI transcript through the gateway (real free models). Runs only when LUMIKEEP_LIVE=1 and LUMIKEEP_GATEWAY_URL are set.
/// Prints every step so a human can judge whether the model used the on-device understanding sensibly.
/// </summary>
public class LiveTranscriptTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("This photo looks too dark and dull. Fix it.", false)]
    [InlineData("blur the background so the person stands out, then add a cinematic look", false)]
    [InlineData("make it look like a watercolor painting", false)]
    [InlineData("add a dog next to the person", true)]
    public async Task Live_model_edits_with_text_only(string prompt, bool expectNoEdit)
    {
        var url = Environment.GetEnvironmentVariable("LUMIKEEP_GATEWAY_URL");
        if (Environment.GetEnvironmentVariable("LUMIKEEP_LIVE") != "1" || string.IsNullOrEmpty(url)) return;

        var transport = new GatewayTransport(new HttpClient(), url, "lumikeep-live-test", () => Task.FromResult<string?>(null));
        // Dark, muted version of the sample scene with a figure.
        var scene = Ops.Saturation(Ops.Exposure(SegmentationSceneTests.Scene(600, 450), -1.2), -0.5);
        var c = TestImages.Controller(out _, scene);
        var a = new AssistantService(c, () => transport, () => AiModels.Defaults[0].Id);

        await a.SendAsync(prompt);

        output.WriteLine($"PROMPT: {prompt}");
        foreach (var e in a.Entries.Skip(1)) output.WriteLine($"  [{e.Role}{(e.IsStep ? (e.Ok ? " ok" : " FAIL") : "")}] {e.Text}");
        output.WriteLine($"  layers: {string.Join(", ", c.Document!.State.Layers.Select(l => l.Name))}");
        output.WriteLine($"  payload chars: {a.SentPayloadLog.Sum(p => p.Length)}; rounds: {a.SentPayloadLog.Count}");

        Assert.DoesNotContain(a.Entries, e => e.IsError);
        foreach (var p in a.SentPayloadLog) PrivacyGuard.AssertTextOnly(System.Text.Json.Nodes.JsonNode.Parse(p));
        if (expectNoEdit) Assert.Single(c.Document.State.Layers); // unsupported request must not fake an edit
        else Assert.Contains(a.Entries, e => e.IsStep && e.Ok && e.ToolName != "model");
    }
}
