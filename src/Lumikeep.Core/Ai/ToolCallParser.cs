using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Lumikeep.Core.Ai;

public sealed record ParsedToolCall(string Id, string Name, JsonObject? Args, string? Error);

/// <summary>Parses OpenAI-style tool calls, tolerating the quirks free models produce.</summary>
public static partial class ToolCallParser
{
    [GeneratedRegex(@"```(?:json)?\s*([\s\S]*?)```")]
    private static partial Regex Fenced();

    public static List<ParsedToolCall> Parse(JsonObject message)
    {
        var result = new List<ParsedToolCall>();
        if (message["tool_calls"] is JsonArray calls)
        {
            int i = 0;
            foreach (var call in calls)
            {
                i++;
                var fn = call?["function"];
                var name = fn?["name"]?.ToString() ?? call?["name"]?.ToString();
                var id = call?["id"]?.ToString() ?? $"call_{i}";
                if (string.IsNullOrWhiteSpace(name)) { result.Add(new ParsedToolCall(id, "?", null, "tool call without a name")); continue; }
                var (args, err) = ParseArgs(fn?["arguments"] ?? call?["arguments"]);
                result.Add(new ParsedToolCall(id, name.Trim(), args, err));
            }
            return result;
        }

        // Some models write the call into the text content instead.
        var content = message["content"]?.ToString();
        if (string.IsNullOrWhiteSpace(content)) return result;
        var candidates = new List<string>();
        foreach (Match m in Fenced().Matches(content)) candidates.Add(m.Groups[1].Value);
        if (candidates.Count == 0 && (content.TrimStart().StartsWith('{') || content.TrimStart().StartsWith('['))) candidates.Add(content);
        int n = 0;
        foreach (var c in candidates)
        {
            JsonNode? node;
            try { node = JsonNode.Parse(c); } catch { continue; }
            IEnumerable<JsonNode?> items = node is JsonArray arr ? arr : [node];
            foreach (var item in items)
            {
                if (item is not JsonObject o) continue;
                var name = o["name"]?.ToString() ?? o["tool"]?.ToString() ?? o["function"]?["name"]?.ToString();
                if (name is null) continue;
                var (args, err) = ParseArgs(o["arguments"] ?? o["parameters"] ?? o["args"] ?? o["function"]?["arguments"]);
                result.Add(new ParsedToolCall($"inline_{++n}", name, args, err));
            }
        }
        return result;
    }

    private static (JsonObject? args, string? error) ParseArgs(JsonNode? raw)
    {
        switch (raw)
        {
            case null: return (new JsonObject(), null);
            case JsonObject o: return ((JsonObject)o.DeepClone(), null);
            case JsonValue v when v.TryGetValue<string>(out var s):
                s = s.Trim();
                if (s.Length == 0 || s == "null") return (new JsonObject(), null);
                var fenced = Fenced().Match(s);
                if (fenced.Success) s = fenced.Groups[1].Value;
                try
                {
                    return JsonNode.Parse(s) is JsonObject parsed ? (parsed, null) : (null, "arguments must be a JSON object");
                }
                catch (Exception) { return (null, "arguments are not valid JSON"); }
            default: return (null, "arguments must be a JSON object");
        }
    }
}
