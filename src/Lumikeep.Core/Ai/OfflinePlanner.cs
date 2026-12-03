using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Lumikeep.Core.Ai;

/// <summary>
/// A keyword planner that speaks the same tool-calling protocol as a real model. It powers the on-device mode
/// (no network at all) and is the last-resort fallback when every free online model fails.
/// </summary>
public sealed partial class OfflinePlanner : IChatTransport
{
    public string DisplayName => "Offline planner (on device)";
    public bool IsNetwork => false;

    public Task<ChatReply> CompleteAsync(JsonArray messages, JsonArray tools, string model, CancellationToken ct)
    {
        var last = messages.LastOrDefault() as JsonObject;
        JsonObject reply;
        if (last?["role"]?.ToString() == "tool")
        {
            reply = Summarize(messages);
        }
        else
        {
            var text = last?["content"]?.ToString() ?? "";
            var plan = Plan(text);
            if (plan.Count == 0)
            {
                reply = new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = "The on-device assistant understands simple requests like \"brighten a little\", \"warmer\", \"black and white\", " +
                                  "\"blur the background\", \"remove background\", \"crop square\", \"watercolor\", \"add text 'Hello'\" or \"auto enhance\". " +
                                  "Connect an AI service (OpenAI, Claude, Gemini, OpenRouter or another) in Settings for anything else.",
                };
            }
            else
            {
                var calls = new JsonArray();
                int i = 0;
                foreach (var (tool, args) in plan)
                    calls.Add(new JsonObject
                    {
                        ["id"] = $"offline_{++i}", ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = tool, ["arguments"] = args.ToJsonString() },
                    });
                reply = new JsonObject { ["role"] = "assistant", ["content"] = null, ["tool_calls"] = calls };
            }
        }
        return Task.FromResult(new ChatReply(reply, "offline-planner", false, [new ModelAttempt("offline-planner", "ok", 0)]));
    }

    private static JsonObject Summarize(JsonArray messages)
    {
        var results = new List<(bool ok, string msg)>();
        for (int i = messages.Count - 1; i >= 0; i--)
        {
            var m = messages[i] as JsonObject;
            if (m?["role"]?.ToString() != "tool") break;
            // Tool results are always CommandResult JSON written by AssistantService.
            var r = JsonNode.Parse(m["content"]!.ToString());
            results.Insert(0, (r!["ok"]!.GetValue<bool>(), r["message"]?.ToString() ?? ""));
        }
        int ok = results.Count(r => r.ok);
        string text = ok == results.Count
            ? $"Done: {string.Join("; ", results.Select(r => r.msg))}."
            : $"{ok} of {results.Count} steps worked. Problems: {string.Join("; ", results.Where(r => !r.ok).Select(r => r.msg))}.";
        return new JsonObject { ["role"] = "assistant", ["content"] = text };
    }

    [GeneratedRegex("[\"“”'‘’]([^\"“”'‘’]{1,120})[\"“”'‘’]")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\b(\d{1,2})\s*[:x/]\s*(\d{1,2})\b")]
    private static partial Regex Ratio();

    /// <summary>Maps plain language to (tool, args) pairs. Clauses split on "and", "then", commas.</summary>
    public static List<(string tool, JsonObject args)> Plan(string input)
    {
        var plan = new List<(string, JsonObject)>();
        var quoted = Quoted().Match(input);
        string quotedText = quoted.Success ? quoted.Groups[1].Value : "";
        string all = (quoted.Success ? input.Replace(quoted.Value, " ") : input).ToLowerInvariant()
            .Replace("black and white", "monochrome").Replace("black & white", "monochrome")
            .Replace("teal and orange", "teal orange").Replace("light and shadow", "light shadow");
        var clauses = Regex.Split(all, @"\band then\b|\bthen\b|\band\b|,|;|\.|\bplus\b|\balso\b").Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        if (clauses.Count == 0) clauses.Add(all);

        foreach (var c in clauses)
        {
            double k = Strength(c);
            bool less = Has(c, "less", "reduce", "lower", "decrease", "tone down", "softer", "remove the");
            JsonObject A(params (string key, JsonNode? val)[] kv) { var o = new JsonObject(); foreach (var (key, val) in kv) o[key] = val; return o; }
            string target = Has(c, "background", "behind") && !Has(c, "remove background", "replace", "background to", "background with", "blur the background", "blur background", "blurry background") ? "background"
                          : Has(c, "subject", "person", "face", "foreground") ? "subject" : "active";

            if (Has(c, "undo")) { plan.Add(("undo", A())); continue; }
            if (Has(c, "redo")) { plan.Add(("redo", A())); continue; }
            if (Has(c, "analy", "what do you see", "describe")) { plan.Add(("analyze_image", A())); continue; }
            if (Has(c, "export", "save to gallery", "save it", "save the photo", "download")) { plan.Add(("export_image", A(("format", "jpeg")))); continue; }
            if (Has(c, "add text", "caption", "write", "title", "text") && quotedText.Length > 0) { plan.Add(("add_text", A(("text", quotedText)))); continue; }

            if (Has(c, "remove background", "remove the background", "cut out", "cutout", "transparent background", "delete background"))
            { plan.Add(("remove_background", A())); continue; }
            if (Has(c, "blur the background", "blur background", "blurry background", "bokeh", "portrait mode", "background blur"))
            { plan.Add(("replace_background", A(("mode", "blur"), ("blur_radius", 10 + 20 * k)))); continue; }
            if (Has(c, "background") && Has(c, "replace", "change", "make", "to ", "with", "white", "black") && ColorIn(c) is { } bgc)
            { plan.Add(("replace_background", A(("mode", "color"), ("color", bgc)))); continue; }
            if (Has(c, "select subject", "select the subject", "find the subject", "detect subject")) { plan.Add(("segment_subject", A())); continue; }

            string? style = c switch
            {
                _ when Has(c, "watercolor", "watercolour") => "watercolor",
                _ when Has(c, "sketch", "pencil drawing") => Has(c, "color", "colour") ? "pencil_color" : "sketch",
                _ when Has(c, "ghibli", "miyazaki", "anime", "hand-painted", "hand painted", "animated film", "manga") => "anime_painting",
                _ when Has(c, "cartoon", "comic", "toon") => "cartoon",
                _ when Has(c, "oil", "painting", "painterly") => "oil_painting",
                _ when Has(c, "pop art", "warhol") => "pop_art",
                _ when Has(c, "pixel", "8-bit", "8 bit", "retro game") => "pixel_art",
                _ when Has(c, "duotone") => "duotone",
                _ => null,
            };
            if (style is not null) { plan.Add(("apply_style", A(("style", style)))); continue; }

            string? preset = c switch
            {
                _ when Has(c, "black and white", "black & white", "b&w", "bw ", "grayscale", "greyscale", "monochrome", "mono") => Has(c, "dramatic", "noir", "moody") ? "noir" : "mono",
                _ when Has(c, "noir") => "noir",
                _ when Has(c, "sepia") => "sepia",
                _ when Has(c, "vintage", "retro", "old photo", "film look") => "vintage",
                _ when Has(c, "cinematic", "movie", "film grade") => "cinematic",
                _ when Has(c, "teal and orange", "teal orange") => "teal_orange",
                _ when Has(c, "golden hour", "sunset look") => "golden_hour",
                _ when Has(c, "faded", "fade") => "fade",
                _ when Has(c, "matte") => "matte",
                _ => null,
            };
            if (preset is not null) { plan.Add(("apply_color_grade", A(("preset", preset), ("intensity", Math.Min(1, 0.6 + k)), ("target", target)))); continue; }

            if (Has(c, "auto", "enhance", "improve", "fix the photo", "fix it", "make it better", "make it look better", "look good", "nicer"))
            { plan.Add(("auto_enhance", A(("strength", Math.Min(1, 0.6 + k)), ("target", target)))); continue; }

            if (Has(c, "rotate", "turn"))
            {
                double deg = Has(c, "left", "counter", "anti") ? -90 : Has(c, "180", "upside") ? 180 : 90;
                var num = Regex.Match(c, @"(-?\d+(\.\d+)?)\s*(°|deg)");
                if (num.Success) deg = double.Parse(num.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                plan.Add(("rotate_image", A(("degrees", deg)))); continue;
            }
            if (Has(c, "flip", "mirror")) { plan.Add(("flip_image", A(("direction", Has(c, "vertical", "upside") ? "vertical" : "horizontal")))); continue; }
            if (Has(c, "crop", "square", "instagram", "widescreen", "aspect"))
            {
                string ratio = Ratio().Match(c) is { Success: true } rm ? $"{rm.Groups[1].Value}:{rm.Groups[2].Value}"
                    : Has(c, "square", "instagram post") ? "1:1" : Has(c, "story", "reel", "vertical", "tiktok") ? "9:16"
                    : Has(c, "wide", "16") ? "16:9" : Has(c, "portrait") ? "4:5" : "1:1";
                string[] allowed = ["1:1", "4:5", "5:4", "3:2", "2:3", "4:3", "3:4", "16:9", "9:16"];
                plan.Add(("crop_to_aspect", A(("ratio", allowed.Contains(ratio) ? ratio : "1:1")))); continue;
            }
            if (Has(c, "vignette")) { plan.Add(("apply_vignette", A(("amount", less ? 0.15 : 0.25 + k * 0.5)))); continue; }
            if (Has(c, "noise", "grain", "grainy", "denoise")) { plan.Add(("reduce_noise", A(("amount", 0.4 + k * 0.6)))); continue; }
            if (Has(c, "sharp", "crisp", "clarity", "detail")) { plan.Add(("apply_sharpen", A(("amount", less ? 0.3 : 0.5 + k * 1.5), ("target", target)))); continue; }
            if (Has(c, "blur", "soften", "blurry")) { plan.Add(("apply_blur", A(("radius", 4 + k * 20), ("target", target)))); continue; }

            if (Has(c, "highlight", "blown", "sky too bright", "sky is too bright")) { plan.Add(("adjust_highlights", A(("amount", Has(c, "brighten", "boost") ? 0.2 + k * 0.4 : -(0.25 + k * 0.5)), ("target", target)))); }
            if (Has(c, "shadow")) { plan.Add(("adjust_shadows", A(("amount", Has(c, "deepen", "darker", "crush") ? -(0.2 + k * 0.4) : 0.25 + k * 0.5), ("target", target)))); }
            if (Has(c, "exposure", "overexposed", "underexposed"))
            {
                double stops = (Has(c, "over", "lower", "reduce", "less", "decrease") ? -1 : 1) * (0.3 + k);
                plan.Add(("adjust_exposure", A(("stops", Math.Round(stops, 2)), ("target", target))));
            }
            // "Too X" means less X: "it's too bright" must darken, "too warm" must cool (it used to do the opposite).
            else if (Has(c, "darker", "darken", "dim", "too bright", "moodier", "moody"))
            {
                // "The sky is too bright" is a highlights fix (above), not a darker photo.
                if (!Has(c, "sky too bright", "sky is too bright")) plan.Add(("adjust_brightness", A(("amount", -(0.1 + k * 0.4)), ("target", target))));
            }
            else if (Has(c, "bright", "lighter", "lighten", "too dark", "dark photo", "more light"))
            { plan.Add(("adjust_brightness", A(("amount", (less && !Has(c, "too dark") ? -1 : 1) * (0.1 + k * 0.4)), ("target", target)))); }
            if (Has(c, "contrast", "punch", "pop", "flat"))
            {
                bool down = (less && !Has(c, "flat")) || Has(c, "too much contrast", "too contrasty", "too harsh", "harsh");
                plan.Add(("adjust_contrast", A(("amount", (down ? -1 : 1) * (0.1 + k * 0.4)), ("target", target))));
            }
            if (Has(c, "vibran")) { plan.Add(("adjust_vibrance", A(("amount", (less ? -1 : 1) * (0.2 + k * 0.5)), ("target", target)))); }
            else if (Has(c, "saturat", "colorful", "colourful", "vivid", "more color", "more colour", "dull", "washed out", "desaturate", "muted"))
            {
                bool down = less || Has(c, "desaturate", "muted", "too saturated", "oversaturated", "over saturated", "too colorful", "too colourful", "too vivid");
                plan.Add(("adjust_saturation", A(("amount", (down ? -1 : 1) * (0.15 + k * 0.4)), ("target", target))));
            }
            bool tooWarm = Has(c, "too warm", "too orange", "too yellow");
            bool tooCool = Has(c, "too cool", "too cold", "too blue");
            if (tooCool || (!tooWarm && Has(c, "warm", "golden", "orange", "yellowish")))
            { plan.Add(("adjust_warmth", A(("amount", (less && !tooCool ? -1 : 1) * (0.15 + k * 0.4)), ("target", target)))); }
            else if (tooWarm || Has(c, "cool", "cold", "colder", "blue tone", "bluish"))
            { plan.Add(("adjust_warmth", A(("amount", -(0.15 + k * 0.4)), ("target", target)))); }
            if (Has(c, "green tint", "too green")) { plan.Add(("adjust_tint", A(("amount", 0.2 + k * 0.3)))); }
            else if (Has(c, "magenta", "too pink", "too purple")) { plan.Add(("adjust_tint", A(("amount", -(0.2 + k * 0.3))))); }
        }
        return plan;
    }

    private static bool Has(string text, params string[] words) => words.Any(w => text.Contains(w, StringComparison.Ordinal));

    /// <summary>0.1 for "slightly", 0.25 default, 0.45 for "much/very".</summary>
    private static double Strength(string c) =>
        Has(c, "slight", "a bit", "a little", "little", "subtle", "touch", "gently", "tiny") ? 0.1
        : Has(c, "very", "much", "a lot", "lot", "strong", "really", "way ", "dramatic", "heavily", "max") ? 0.45 : 0.25;

    private static string? ColorIn(string c)
    {
        var hex = Regex.Match(c, @"#[0-9a-f]{6}\b|#[0-9a-f]{3}\b");
        if (hex.Success) return hex.Value;
        foreach (var name in Engine.Rgba.Named.Keys) if (Regex.IsMatch(c, $@"\b{name}\b") && name != "transparent") return name;
        return null;
    }
}
