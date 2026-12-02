using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AiImageStudio.Gateway;

/// <summary>
/// Enforces the SRS §4.2 / §9.1 privacy boundary: the gateway accepts only text and structured
/// commands. Any message part that is not text, any data URI, any long base64 run and any known
/// image magic prefix is rejected before anything is forwarded upstream.
/// </summary>
public static partial class PrivacyGuard
{
    // Base64 magic prefixes: PNG, JPEG, WebP (RIFF), GIF, BMP.
    private static readonly string[] ImageMagic = { "iVBORw0KGgo", "/9j/", "UklGR", "R0lGOD", "Qk0" };

    [GeneratedRegex(@"data:[a-z]+/[a-z0-9.+-]+;base64", RegexOptions.IgnoreCase)]
    private static partial Regex DataUri();

    [GeneratedRegex(@"[A-Za-z0-9+/=]{400,}")]
    private static partial Regex LongBase64();

    [GeneratedRegex(@"(file|content|blob):/{1,3}", RegexOptions.IgnoreCase)]
    private static partial Regex LocalUri();

    public static string? Inspect(JsonNode? node, string path = "$")
    {
        switch (node)
        {
            case null:
                return null;
            case JsonObject obj:
                foreach (var (key, value) in obj)
                {
                    var k = key.ToLowerInvariant();
                    if (k is "image_url" or "input_image" or "image" or "images" or "input_audio" or "file")
                        return $"{path}.{key}: non-text content parts are not allowed";
                    if (k == "type" && value is JsonValue tv && tv.TryGetValue<string>(out var t) && t != "text" && t != "function" && t != "object" && t != "string" && t != "number" && t != "integer" && t != "boolean" && t != "array")
                        return $"{path}.type: content type '{t}' is not allowed";
                    var r = Inspect(value, $"{path}.{key}");
                    if (r != null) return r;
                }
                return null;
            case JsonArray arr:
                for (var i = 0; i < arr.Count; i++)
                {
                    var r = Inspect(arr[i], $"{path}[{i}]");
                    if (r != null) return r;
                }
                return null;
            case JsonValue v when v.TryGetValue<string>(out var s):
                return InspectString(s, path);
            default:
                return null;
        }
    }

    public static string? InspectString(string s, string path = "$")
    {
        if (DataUri().IsMatch(s)) return $"{path}: data URI detected";
        if (LocalUri().IsMatch(s)) return $"{path}: local file/content URI detected";
        if (LongBase64().IsMatch(s)) return $"{path}: long base64 payload detected";
        foreach (var m in ImageMagic)
        {
            var idx = s.IndexOf(m, StringComparison.Ordinal);
            // Only flag when the magic starts a token that is followed by more base64 (avoids false positives on prose).
            if (idx >= 0 && idx + m.Length + 40 <= s.Length && LongishBase64At(s, idx))
                return $"{path}: encoded image signature detected";
        }
        return null;
    }

    private static bool LongishBase64At(string s, int start)
    {
        var n = 0;
        for (var i = start; i < s.Length && n < 64; i++, n++)
        {
            var c = s[i];
            if (!(char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=')) return false;
        }
        return n >= 64;
    }
}
