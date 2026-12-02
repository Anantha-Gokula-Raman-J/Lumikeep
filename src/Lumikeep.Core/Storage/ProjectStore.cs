using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Lumikeep.Core.Document;
using Lumikeep.Core.Engine;

namespace Lumikeep.Core.Storage;

public sealed class ProjectFormatException(string message) : Exception(message);

public sealed record ProjectSummary(string Id, string Name, int Width, int Height, DateTime UpdatedAt, string ThumbnailPath);

/// <summary>
/// Versioned, app-private project storage. No cloud backup and no pixels in JSON.
/// <code>
/// projects/index.json             recent list
/// projects/&lt;id&gt;/project.json      format, version, size, layers
/// projects/&lt;id&gt;/layers/&lt;id&gt;.png   lossless layer pixels
/// projects/&lt;id&gt;/masks/&lt;id&gt;.png    layer masks and _subject.png
/// projects/&lt;id&gt;/thumb.jpg         ≤ 360 px preview for Home
/// </code>
/// Saves are atomic: written to &lt;id&gt;.tmp, the current folder becomes &lt;id&gt;.old, then .tmp is moved into place.
/// </summary>
public sealed class ProjectStore(string root)
{
    public const string Format = "lumikeep-project";
    public const int Version = 1;
    private readonly string _dir = Path.Combine(root, "projects");
    private readonly SemaphoreSlim _lock = new(1, 1);

    public string ThumbnailPath(string id) => Path.Combine(_dir, id, "thumb.jpg");

    public async Task<ProjectSummary> SaveAsync(ImageDocument doc)
    {
        await _lock.WaitAsync();
        try
        {
            Directory.CreateDirectory(_dir);
            var s = doc.State;
            string final = Path.Combine(_dir, doc.Id), tmp = final + ".tmp", old = final + ".old";
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            Directory.CreateDirectory(Path.Combine(tmp, "layers"));
            Directory.CreateDirectory(Path.Combine(tmp, "masks"));

            await Task.Run(() =>
            {
                var layers = new JsonArray();
                foreach (var l in s.Layers)
                {
                    File.WriteAllBytes(Path.Combine(tmp, "layers", l.Id + ".png"), Codec.Encode(l.Raster, ImageFormat.Png));
                    if (l.Mask is not null) File.WriteAllBytes(Path.Combine(tmp, "masks", l.Id + ".png"), Codec.Encode(Ops.MaskToRaster(l.Mask), ImageFormat.Png));
                    var p = new JsonObject();
                    foreach (var (k, v) in l.Params) p[k] = v;
                    layers.Add(new JsonObject
                    {
                        ["id"] = l.Id, ["name"] = l.Name, ["kind"] = l.Kind.ToString(), ["opacity"] = l.Opacity,
                        ["visible"] = l.Visible, ["hasMask"] = l.Mask is not null, ["params"] = p,
                    });
                }
                if (s.SubjectMask is not null)
                    File.WriteAllBytes(Path.Combine(tmp, "masks", "_subject.png"), Codec.Encode(Ops.MaskToRaster(s.SubjectMask), ImageFormat.Png));
                var json = new JsonObject
                {
                    ["format"] = Format, ["version"] = Version, ["name"] = s.Name, ["width"] = s.Width, ["height"] = s.Height,
                    ["activeLayerId"] = s.ActiveLayerId, ["layers"] = layers, ["updatedAt"] = DateTime.UtcNow.ToString("O"),
                };
                File.WriteAllText(Path.Combine(tmp, "project.json"), json.ToJsonString());
                var composite = Ops.Composite(s.Width, s.Height, s.Layers.Select(l => new CompositeInput(Ops.FitWithin(l.Raster, 720), l.Opacity, l.Mask, l.Visible)).ToList(), null);
                File.WriteAllBytes(Path.Combine(tmp, "thumb.jpg"), Codec.Encode(Ops.FitWithin(composite, 360), ImageFormat.Jpeg, 82));
            });

            if (Directory.Exists(old)) Directory.Delete(old, true);
            if (Directory.Exists(final)) Directory.Move(final, old);
            Directory.Move(tmp, final);
            if (Directory.Exists(old)) Directory.Delete(old, true);

            var summary = new ProjectSummary(doc.Id, s.Name, s.Width, s.Height, DateTime.UtcNow, ThumbnailPath(doc.Id));
            await UpdateIndexAsync(list => { list.RemoveAll(p => p.Id == doc.Id); list.Insert(0, summary); });
            return summary;
        }
        finally { _lock.Release(); }
    }

    public async Task<ImageDocument> LoadAsync(string id)
    {
        string final = Path.Combine(_dir, id), old = final + ".old";
        if (!Directory.Exists(final) && Directory.Exists(old)) Directory.Move(old, final); // recover an interrupted save
        var file = Path.Combine(final, "project.json");
        if (!File.Exists(file)) throw new ProjectFormatException("Project not found.");
        JsonObject json;
        try { json = JsonNode.Parse(await File.ReadAllTextAsync(file)) as JsonObject ?? throw new ProjectFormatException("Project file is corrupt."); }
        catch (System.Text.Json.JsonException) { throw new ProjectFormatException("Project file is corrupt."); }
        if (json["format"]?.ToString() != Format) throw new ProjectFormatException("Not a Lumikeep project.");
        if ((json["version"]?.GetValue<int>() ?? 0) > Version) throw new ProjectFormatException("This project was saved by a newer Lumikeep version.");

        return await Task.Run(() =>
        {
            var layers = ImmutableList.CreateBuilder<Layer>();
            foreach (var node in json["layers"]!.AsArray())
            {
                var lid = node!["id"]!.ToString();
                var raster = Codec.Decode(File.ReadAllBytes(Path.Combine(final, "layers", lid + ".png")), int.MaxValue);
                Mask? mask = null;
                var maskFile = Path.Combine(final, "masks", lid + ".png");
                if (node["hasMask"]?.GetValue<bool>() == true && File.Exists(maskFile)) mask = Ops.RasterAlphaToMask(Codec.Decode(File.ReadAllBytes(maskFile), int.MaxValue));
                var p = ImmutableDictionary<string, string>.Empty;
                if (node["params"] is JsonObject po) foreach (var (k, v) in po) p = p.SetItem(k, v?.ToString() ?? "");
                layers.Add(new Layer
                {
                    Id = lid, Name = node["name"]!.ToString(), Kind = Enum.Parse<LayerKind>(node["kind"]!.ToString()), Raster = raster,
                    Opacity = node["opacity"]?.GetValue<double>() ?? 1, Visible = node["visible"]?.GetValue<bool>() ?? true, Mask = mask, Params = p,
                });
            }
            Mask? subject = null;
            var subjectFile = Path.Combine(final, "masks", "_subject.png");
            if (File.Exists(subjectFile)) subject = Ops.RasterAlphaToMask(Codec.Decode(File.ReadAllBytes(subjectFile), int.MaxValue));
            var state = new DocumentState
            {
                Width = json["width"]!.GetValue<int>(), Height = json["height"]!.GetValue<int>(), Layers = layers.ToImmutable(),
                ActiveLayerId = json["activeLayerId"]?.ToString(), SubjectMask = subject, Name = json["name"]?.ToString() ?? "Untitled",
            };
            return new ImageDocument(state, id);
        });
    }

    public async Task<IReadOnlyList<ProjectSummary>> RecentAsync()
    {
        var list = await ReadIndexAsync();
        return list.Where(p => Directory.Exists(Path.Combine(_dir, p.Id)) || Directory.Exists(Path.Combine(_dir, p.Id + ".old")))
                   .OrderByDescending(p => p.UpdatedAt).ToList();
    }

    public async Task DeleteAsync(string id)
    {
        await _lock.WaitAsync();
        try
        {
            foreach (var d in new[] { id, id + ".old", id + ".tmp" })
            {
                var path = Path.Combine(_dir, d);
                if (Directory.Exists(path)) Directory.Delete(path, true);
            }
            await UpdateIndexAsync(list => list.RemoveAll(p => p.Id == id));
        }
        finally { _lock.Release(); }
    }

    private async Task<List<ProjectSummary>> ReadIndexAsync()
    {
        var file = Path.Combine(_dir, "index.json");
        if (!File.Exists(file)) return [];
        try
        {
            var arr = JsonNode.Parse(await File.ReadAllTextAsync(file)) as JsonArray ?? [];
            return arr.OfType<JsonObject>().Select(o => new ProjectSummary(
                o["id"]!.ToString(), o["name"]?.ToString() ?? "Untitled", o["width"]?.GetValue<int>() ?? 0, o["height"]?.GetValue<int>() ?? 0,
                DateTime.TryParse(o["updatedAt"]?.ToString(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t : DateTime.MinValue,
                ThumbnailPath(o["id"]!.ToString()))).ToList();
        }
        catch { return []; }
    }

    private async Task UpdateIndexAsync(Action<List<ProjectSummary>> change)
    {
        var list = await ReadIndexAsync();
        change(list);
        var arr = new JsonArray(list.Take(100).Select(p => (JsonNode)new JsonObject
        {
            ["id"] = p.Id, ["name"] = p.Name, ["width"] = p.Width, ["height"] = p.Height, ["updatedAt"] = p.UpdatedAt.ToString("O"),
        }).ToArray());
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "index.json");
        await File.WriteAllTextAsync(file + ".tmp", arr.ToJsonString());
        File.Move(file + ".tmp", file, true);
    }
}
