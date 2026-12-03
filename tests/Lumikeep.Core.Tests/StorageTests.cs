using System.Text.Json.Nodes;
using Lumikeep.Core.Ai;
using Lumikeep.Core.Settings;
using Lumikeep.Core.Storage;

namespace Lumikeep.Core.Tests;

public class StorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lumikeep_tests_" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public async Task A_corrupt_recent_list_shows_an_empty_home_and_the_next_save_repairs_it()
    {
        var store = new ProjectStore(_root);
        var c = TestImages.Controller(out _);
        await store.SaveAsync(c.Document!);
        File.WriteAllText(Path.Combine(_root, "projects", "index.json"), "{ half-written json");

        Assert.Empty(await store.RecentAsync()); // Home still opens, just without the list

        await store.SaveAsync(c.Document!);
        Assert.Single(await store.RecentAsync());
    }

    [Fact]
    public async Task Project_roundtrips_layers_and_keeps_json_small()
    {
        var c = TestImages.Controller(out _);
        await c.ExecuteAsync("adjust_brightness", (JsonObject)JsonNode.Parse("""{"amount":0.3}""")!);
        await c.ExecuteAsync("segment_subject");
        var store = new ProjectStore(_root);
        var summary = await store.SaveAsync(c.Document!);
        Assert.True(File.Exists(summary.ThumbnailPath));
        var json = new FileInfo(Path.Combine(_root, "projects", c.Document!.Id, "project.json"));
        Assert.True(json.Length < 4000);

        var loaded = await store.LoadAsync(c.Document.Id);
        Assert.Equal(c.Document.State.Layers.Count, loaded.State.Layers.Count);
        Assert.Equal(c.Document.State.Layers[1].Raster.Pixels, loaded.State.Layers[1].Raster.Pixels);
        Assert.NotNull(loaded.State.SubjectMask);
        Assert.Single(await store.RecentAsync());

        await store.DeleteAsync(c.Document.Id);
        Assert.Empty(await store.RecentAsync());
    }

    [Fact]
    public async Task Interrupted_save_is_recovered_and_corrupt_projects_are_reported()
    {
        var c = TestImages.Controller(out _);
        var store = new ProjectStore(_root);
        await store.SaveAsync(c.Document!);
        var dir = Path.Combine(_root, "projects", c.Document!.Id);
        Directory.Move(dir, dir + ".old"); // crash between the two renames
        var loaded = await store.LoadAsync(c.Document.Id);
        Assert.Single(loaded.State.Layers);

        File.WriteAllText(Path.Combine(dir, "project.json"), "{not json");
        await Assert.ThrowsAsync<ProjectFormatException>(() => store.LoadAsync(c.Document.Id));
    }

    [Fact]
    public async Task Settings_keep_secrets_out_of_prefs_and_drop_paid_models()
    {
        var prefs = new MemoryStore();
        var secrets = new MemoryStore();
        prefs.Set("lumikeep.settings", """{"mode":"OpenRouter","model":"openai/gpt-5"}""");
        var s = new AppSettings(prefs, secrets, "http://10.0.2.2:5296");
        await s.LoadAsync();
        Assert.Equal(AiMode.OpenRouter, s.Mode);
        Assert.True(AiModelInfo.LooksFree(s.Model));

        await s.SetApiKeyAsync("sk-or-secret");
        Assert.True(s.HasApiKey);
        Assert.DoesNotContain("sk-or-secret", prefs.Get("lumikeep.settings"));
        s.Update(localOnly: true);
        Assert.Equal(AiMode.Offline, s.EffectiveMode);
    }
}
