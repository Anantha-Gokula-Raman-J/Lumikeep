using System.Text.Json.Nodes;
using Lumikeep.Core.Ai;
using Lumikeep.Core.Commands;
using Lumikeep.Core.Document;
using Lumikeep.Core.Engine;

namespace Lumikeep.Core.Tests;

/// <summary>In-memory preferences and secure storage (the app uses MAUI Preferences and SecureStorage).</summary>
public sealed class MemoryStore : Settings.IKeyValueStore, Settings.ISecretStore
{
    private readonly Dictionary<string, string?> _d = new();
    public string? Get(string key) => _d.GetValueOrDefault(key);
    public void Set(string key, string? value) => _d[key] = value;
    public Task<string?> GetAsync(string key) => Task.FromResult(Get(key));
    public Task SetAsync(string key, string? value) { Set(key, value); return Task.CompletedTask; }
}

public sealed class FakeHost : IEditorHost
{
    public bool ConfirmAnswer { get; set; } = true;
    public int ConfirmCalls { get; private set; }
    public List<(string name, int bytes)> Saved { get; } = [];

    public Task<bool> ConfirmAsync(string title, string message) { ConfirmCalls++; return Task.FromResult(ConfirmAnswer); }
    public Task<string> SaveExportAsync(byte[] bytes, string fileName, string mimeType) { Saved.Add((fileName, bytes.Length)); return Task.FromResult(fileName); }
}

/// <summary>Scripted transport: returns queued replies and records what it was sent.</summary>
public sealed class ScriptedTransport(params Func<JsonArray, ChatReply>[] replies) : IChatTransport
{
    private int _i;
    public List<JsonArray> Sent { get; } = [];
    public string DisplayName => "scripted";
    public bool IsNetwork { get; init; } = true;

    public Task<ChatReply> CompleteAsync(JsonArray messages, JsonArray tools, string model, CancellationToken ct)
    {
        PrivacyGuard.AssertTextOnly(messages);
        Sent.Add((JsonArray)messages.DeepClone());
        if (_i >= replies.Length) throw new AiException("model_unavailable", "script exhausted");
        return Task.FromResult(replies[_i++](messages));
    }

    public static ChatReply Calls(params (string name, string args)[] calls)
    {
        var arr = new JsonArray();
        int i = 0;
        foreach (var (name, args) in calls)
            arr.Add(new JsonObject { ["id"] = $"c{++i}", ["type"] = "function", ["function"] = new JsonObject { ["name"] = name, ["arguments"] = args } });
        return new ChatReply(new JsonObject { ["role"] = "assistant", ["content"] = null, ["tool_calls"] = arr }, "m:free", false, []);
    }

    public static ChatReply Text(string text, string model = "m:free") =>
        new(new JsonObject { ["role"] = "assistant", ["content"] = text }, model, false, []);
}

public static class TestImages
{
    /// <summary>Grey background with a coloured square in the centre.</summary>
    public static Raster SubjectOnBackground(int w = 120, int h = 90, Rgba? bg = null, Rgba? fg = null)
    {
        var b = bg ?? new Rgba(200, 200, 205);
        var f = fg ?? new Rgba(200, 40, 40);
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                bool inside = x > w * 0.3 && x < w * 0.7 && y > h * 0.25 && y < h * 0.75;
                var c = inside ? f : b;
                int i = (y * w + x) * 4;
                px[i] = c.R; px[i + 1] = c.G; px[i + 2] = c.B; px[i + 3] = 255;
            }
        return new Raster(w, h, px);
    }

    public static Raster Gradient(int w = 64, int h = 48)
    {
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                px[i] = (byte)(x * 255 / (w - 1)); px[i + 1] = (byte)(y * 255 / (h - 1)); px[i + 2] = 128; px[i + 3] = 255;
            }
        return new Raster(w, h, px);
    }

    public static EditorController Controller(out FakeHost host, Raster? image = null)
    {
        host = new FakeHost();
        var c = new EditorController(new CommandRegistry(), host);
        c.Attach(ImageDocument.FromImage(image ?? SubjectOnBackground(), "test"));
        return c;
    }

    public static double MeanLuma(Raster r)
    {
        double s = 0;
        for (int i = 0; i < r.Pixels.Length; i += 4) s += 0.299 * r.Pixels[i] + 0.587 * r.Pixels[i + 1] + 0.114 * r.Pixels[i + 2];
        return s / (r.Pixels.Length / 4);
    }
}
