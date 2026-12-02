using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Lumikeep.Core.Ai;

public sealed class PrivacyViolationException(string message) : Exception(message);

/// <summary>
/// The privacy boundary. Every outbound AI payload is inspected immediately before the network call.
/// It rejects anything that could carry image data or reveal where the user's photos are stored.
/// </summary>
public static partial class PrivacyGuard
{
    private static readonly string[] ForbiddenKeys =
        ["image", "images", "image_url", "input_image", "image_base64", "b64_json", "file", "file_data", "pixels", "thumbnail", "mask", "attachment", "attachments", "audio", "input_audio"];

    [GeneratedRegex(@"[A-Za-z0-9+/_-]{100,}={0,2}")]
    private static partial Regex Base64Run();

    // Base64 encodings of PNG, JPEG, WebP/RIFF, GIF and HEIF/ftyp headers.
    [GeneratedRegex(@"iVBORw0KGgo|/9j/[0-9A-Za-z+/]{4}|UklGR|R0lGOD|AAAA[A-Za-z0-9+/]{2}ZnR5c")]
    private static partial Regex Base64ImageSignature();

    private static bool LooksLikeBase64(string run) =>
        run.Any(char.IsUpper) && run.Any(char.IsLower) && run.Any(char.IsDigit) && !run.Contains('_');

    [GeneratedRegex(@"\b(file|content|blob|ms-appdata|ms-appx|android\.resource)://", RegexOptions.IgnoreCase)]
    private static partial Regex LocalUri();

    [GeneratedRegex(@"data:[a-z]+/[a-z0-9.+-]+;base64,", RegexOptions.IgnoreCase)]
    private static partial Regex DataUri();

    [GeneratedRegex(@"([A-Za-z]:\\|/storage/|/sdcard/|/data/(user|data)/|/DCIM/|\\Users\\|/Users/|/home/)[^\s""']*", RegexOptions.IgnoreCase)]
    private static partial Regex LocalPath();

    [GeneratedRegex(@"\.(jpe?g|png|webp|heic|heif|gif|bmp|tiff?|dng|raw)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ImageExtension();

    /// <summary>Content block types a typed-block payload (Anthropic Messages) may carry. Anything else, images and documents included, is blocked.</summary>
    public static readonly IReadOnlySet<string> TextBlockTypes = new HashSet<string> { "text", "tool_use", "tool_result", "thinking", "redacted_thinking" };

    /// <summary>Throws <see cref="PrivacyViolationException"/> when the payload is not plain text.</summary>
    /// <param name="typedBlocks">Allow <c>content</c> arrays of typed text and tool blocks (Anthropic Messages). Off for every OpenAI-format payload.</param>
    /// <param name="opaque">Thinking blocks received from the provider in this conversation and sent back unchanged; matched by reference, never by value.</param>
    public static void AssertTextOnly(JsonNode? payload, bool typedBlocks = false, ISet<JsonNode>? opaque = null)
    {
        switch (payload)
        {
            case null: return;
            case JsonObject o:
                if (opaque is not null && opaque.Contains(o) && o["type"]?.ToString() is "thinking" or "redacted_thinking") return;
                foreach (var (key, value) in o)
                {
                    if (ForbiddenKeys.Contains(key.ToLowerInvariant()))
                        throw new PrivacyViolationException($"Blocked: field '{key}' could carry image data.");
                    if (key == "content" && value is JsonArray parts)
                    {
                        if (!typedBlocks) throw new PrivacyViolationException("Blocked: multi-part message content is not allowed (text only).");
                        foreach (var part in parts)
                            if (part is not JsonObject po || !TextBlockTypes.Contains(po["type"]?.ToString() ?? ""))
                                throw new PrivacyViolationException("Blocked: only text and tool blocks may be sent.");
                    }
                    if (key == "type" && value?.ToString() is "image_url" or "input_image" or "image" or "document")
                        throw new PrivacyViolationException("Blocked: image content part.");
                    if (typedBlocks && key == "source")
                        throw new PrivacyViolationException("Blocked: field 'source' could carry image data.");
                    AssertTextOnly(value, typedBlocks, opaque);
                }
                return;
            case JsonArray a:
                foreach (var item in a) AssertTextOnly(item, typedBlocks, opaque);
                return;
            case JsonValue v:
                if (v.TryGetValue<string>(out var s)) InspectString(s);
                return;
        }
    }

    public static void InspectString(string s)
    {
        if (string.IsNullOrEmpty(s)) return;
        if (DataUri().IsMatch(s)) throw new PrivacyViolationException("Blocked: data URI.");
        if (Base64ImageSignature().IsMatch(s)) throw new PrivacyViolationException("Blocked: base64-encoded image data.");
        foreach (Match m in Base64Run().Matches(s))
            if (LooksLikeBase64(m.Value)) throw new PrivacyViolationException("Blocked: long base64/binary-like run.");
        if (LocalUri().IsMatch(s)) throw new PrivacyViolationException("Blocked: local file/content URI.");
        if (s.Contains("\u0089PNG", StringComparison.Ordinal) || s.Contains("JFIF", StringComparison.Ordinal) || s.Contains("Exif\0", StringComparison.Ordinal)
            || (s.Contains("RIFF", StringComparison.Ordinal) && s.Contains("WEBP", StringComparison.Ordinal)) || s.StartsWith("GIF8", StringComparison.Ordinal) || s.Contains('\0'))
            throw new PrivacyViolationException("Blocked: image file bytes.");
        var path = LocalPath().Match(s);
        if (path.Success) throw new PrivacyViolationException("Blocked: local file path.");
        // A bare image file name is allowed only without directories (export results report "Lumikeep_x.jpg").
        foreach (Match m in ImageExtension().Matches(s))
        {
            int start = Math.Max(0, m.Index - 64);
            var before = s[start..m.Index];
            int lastSpace = before.LastIndexOfAny([' ', '"', '\'', '\n']);
            var token = before[(lastSpace + 1)..];
            if (token.Contains('/') || token.Contains('\\')) throw new PrivacyViolationException("Blocked: image path.");
        }
    }
}
