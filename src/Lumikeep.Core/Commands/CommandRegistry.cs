using System.Text.Json.Nodes;
using Lumikeep.Core.Document;
using Lumikeep.Core.Engine;

namespace Lumikeep.Core.Commands;

public sealed record ValidatedCommand(ToolDefinition Tool, IReadOnlyDictionary<string, object?> Args)
{
    public double Num(string name) => Convert.ToDouble(Args[name]);
    public double? NumOrNull(string name) => Args.TryGetValue(name, out var v) && v is not null ? Convert.ToDouble(v) : null;
    public string Str(string name) => (string)Args[name]!;
    public string? StrOrNull(string name) => Args.TryGetValue(name, out var v) ? v as string : null;
    public bool Bool(string name) => (bool)Args[name]!;
}

/// <summary>
/// The validation gate. No command reaches the controller without passing here: unknown tools, unknown params,
/// wrong types, out-of-range values and non-existent layers are rejected.
/// </summary>
public sealed class CommandRegistry
{
    public IReadOnlyList<ToolDefinition> Tools { get; }

    public CommandRegistry(IReadOnlyList<ToolDefinition>? tools = null) => Tools = tools ?? ToolCatalog.All;

    public JsonArray OpenAiTools() => new(Tools.Select(t => (JsonNode)t.ToOpenAiTool()).ToArray());

    public ValidatedCommand Validate(string name, JsonObject? raw, DocumentState? doc)
    {
        var tool = Tools.FirstOrDefault(t => t.Name == name) ?? throw new ValidationException($"Unknown command '{name}'.");
        if (tool.RequiresDocument && doc is null) throw new ValidationException("Open a photo first.");
        raw ??= new JsonObject();

        // Models often say layer/layer_id/target interchangeably; map to what the tool expects.
        var input = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in raw) input[k] = v;
        var names = tool.Params.Select(p => p.Name).ToHashSet();
        foreach (var alias in new[] { "layer", "layer_id", "target", "layerId" })
        {
            if (!input.ContainsKey(alias) || names.Contains(alias)) continue;
            var dest = names.Contains("target") ? "target" : names.Contains("layer_id") ? "layer_id" : null;
            if (dest is not null && !input.ContainsKey(dest)) { input[dest] = input[alias]?.DeepClone(); input.Remove(alias); }
        }

        var unknown = input.Keys.Where(k => !names.Contains(k)).ToList();
        if (unknown.Count > 0) throw new ValidationException($"Unknown parameter(s) for {name}: {string.Join(", ", unknown)}.");

        var args = new Dictionary<string, object?>();
        foreach (var p in tool.Params)
        {
            if (input.TryGetValue(p.Name, out var v) && v is not null) args[p.Name] = p.Validate(v);
            else if (p.Required) throw new ValidationException($"Missing required parameter '{p.Name}' for {name}.");
            else args[p.Name] = p.Default;
        }

        // Layer ids must exist in the live document.
        if (doc is not null)
        {
            foreach (var p in tool.Params.OfType<TargetParam>())
            {
                if (args[p.Name] is not string s) continue;
                if (p.Keywords.Contains(s)) continue;
                if (doc.Find(s) is null) throw new ValidationException($"No layer with id '{s}'. Valid ids: {string.Join(", ", doc.Layers.Select(l => l.Id))}.");
            }
        }

        var cmd = new ValidatedCommand(tool, args);
        CrossValidate(cmd, doc);
        return cmd;
    }

    private static void CrossValidate(ValidatedCommand cmd, DocumentState? doc)
    {
        switch (cmd.Tool.Name)
        {
            case "crop_image":
            case "inpaint_region":
                if (cmd.Num("x") + cmd.Num("width") > 1 + 1e-4 || cmd.Num("y") + cmd.Num("height") > 1 + 1e-4)
                    throw new ValidationException("The rectangle must fit inside the canvas (x + width ≤ 1 and y + height ≤ 1).");
                break;
            case "remove_layer":
                var id = ResolveLayerId(cmd, doc);
                if (doc?.Find(id ?? "")?.IsOriginal == true)
                    throw new ValidationException("The original layer is protected and cannot be deleted; hide it with set_layer_visibility instead.");
                if (doc?.Layers.Count <= 1) throw new ValidationException("Cannot delete the only layer.");
                break;
            case "reorder_layer":
                // The original is the base of the stack: moved up, it would cover every edit above it.
                if (doc?.Find(ResolveLayerId(cmd, doc) ?? "")?.IsOriginal == true)
                    throw new ValidationException("The original photo stays at the bottom of the layers; hide it with set_layer_visibility instead.");
                break;
            case "replace_background":
                var mode = cmd.Str("mode");
                if (mode is "color" or "gradient" && cmd.StrOrNull("color") is null)
                    throw new ValidationException($"replace_background mode '{mode}' needs 'color'.");
                if (mode == "gradient" && cmd.StrOrNull("color2") is null)
                    throw new ValidationException("replace_background mode 'gradient' needs 'color2'.");
                break;
            case "add_layer":
                if (cmd.Str("kind") == "color" && cmd.StrOrNull("color") is null)
                    throw new ValidationException("add_layer kind 'color' needs 'color'.");
                break;
            case "resize_image":
                if (doc is not null)
                {
                    var w = cmd.Num("width");
                    var h = cmd.NumOrNull("height") ?? Math.Round(w * doc.Height / doc.Width);
                    if (w * h > 40_000_000) throw new ValidationException("Resulting image is too large (max 40 megapixels).");
                }
                break;
        }
    }

    public static string? ResolveLayerId(ValidatedCommand cmd, DocumentState? doc)
    {
        var raw = cmd.StrOrNull("layer_id") ?? cmd.StrOrNull("target");
        return raw is null or "active" ? doc?.ActiveLayer?.Id : raw;
    }
}
