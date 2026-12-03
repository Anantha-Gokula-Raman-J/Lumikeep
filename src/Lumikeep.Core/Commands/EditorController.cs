using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Lumikeep.Core.Analysis;
using Lumikeep.Core.Document;
using Lumikeep.Core.Engine;

namespace Lumikeep.Core.Commands;

public enum CommandOrigin { User, Ai }

/// <summary>Result of a command. It is what the AI sees as the tool result: status text only, never pixels or paths.</summary>
public sealed record CommandResult(bool Ok, string Message, JsonObject? Data = null)
{
    public static CommandResult Success(string message, JsonObject? data = null) => new(true, message, data);
    public static CommandResult Failure(string message) => new(false, message);

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["ok"] = Ok, ["message"] = Message };
        if (Data is not null) foreach (var (k, v) in Data) o[k] = v?.DeepClone();
        return o;
    }
}

/// <summary>Services the controller needs from the UI (or from test fakes).</summary>
public interface IEditorHost
{
    Task<bool> ConfirmAsync(string title, string message);
    /// <summary>Saves bytes to the user's gallery/pictures. Returns the bare file name (never a full path).</summary>
    Task<string> SaveExportAsync(byte[] bytes, string fileName, string mimeType);
}

/// <summary>
/// The single entry point for every edit. The manual UI and the AI both call <see cref="ExecuteAsync"/>, which
/// validates through <see cref="CommandRegistry"/>, protects the original layer, runs pixel work off the UI thread,
/// commits one undo step per command and rolls back on failure.
/// </summary>
public sealed class EditorController
{
    private readonly CommandRegistry _registry;
    private readonly IEditorHost _host;
    private DocumentState? _reviewCheckpoint;
    private int _reviewRevision;
    private int _busy;

    public ImageDocument? Document { get; private set; }
    public int MaxWorkingSide { get; set; } = 3072;
    public bool IsBusy => _busy != 0;
    public CommandRegistry Registry => _registry;

    public event EventHandler? DocumentChanged;
    public event EventHandler? BusyChanged;

    public EditorController(CommandRegistry registry, IEditorHost host)
    {
        _registry = registry;
        _host = host;
    }

    // ---------------- Opening ----------------

    public async Task OpenBytesAsync(byte[] bytes, string name)
    {
        var raster = await Task.Run(() => Codec.Decode(bytes, MaxWorkingSide));
        Attach(ImageDocument.FromImage(raster, name));
    }

    public void Attach(ImageDocument doc)
    {
        if (Document is not null) Document.Changed -= OnDocChanged;
        Document = doc;
        doc.Changed += OnDocChanged;
        _reviewCheckpoint = null;
        DocumentChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Close()
    {
        if (Document is not null) Document.Changed -= OnDocChanged;
        Document = null;
        _reviewCheckpoint = null;
        DocumentChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnDocChanged(object? s, EventArgs e) => DocumentChanged?.Invoke(this, EventArgs.Empty);

    // ---------------- AI review ----------------

    public void BeginReview()
    {
        if (Document is null || _reviewCheckpoint is not null) return;
        _reviewCheckpoint = Document.State;
        _reviewRevision = Document.Revision;
    }

    public bool HasPendingReview => _reviewCheckpoint is not null && Document is not null && Document.Revision != _reviewRevision
                                    && !ReferenceEquals(Document.State, _reviewCheckpoint);

    public void AcceptReview() => _reviewCheckpoint = null;

    public void RejectReview()
    {
        if (Document is null || _reviewCheckpoint is null) return;
        var cp = _reviewCheckpoint;
        _reviewCheckpoint = null;
        Document.Restore("Reject AI changes", cp);
    }

    public void DiscardReviewIfUnchanged()
    {
        if (_reviewCheckpoint is not null && !HasPendingReview) _reviewCheckpoint = null;
    }

    // ---------------- Execution ----------------

    public async Task<CommandResult> ExecuteAsync(string name, JsonObject? args = null, CommandOrigin origin = CommandOrigin.User, CancellationToken ct = default)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return CommandResult.Failure("busy: another edit is still running");
        BusyChanged?.Invoke(this, EventArgs.Empty);
        var before = Document?.State;
        try
        {
            ValidatedCommand cmd;
            try { cmd = _registry.Validate(name, args, Document?.State); }
            catch (ValidationException ex) { return CommandResult.Failure(ex.Message); }

            if (origin == CommandOrigin.Ai && cmd.Tool.Destructive)
            {
                var ok = await _host.ConfirmAsync("Allow AI edit?", $"The assistant wants to run \"{cmd.Tool.Name}\". This removes content (you can still undo).");
                if (!ok) return CommandResult.Failure("cancelled: the user declined this destructive edit");
            }
            ct.ThrowIfCancellationRequested();
            return await DispatchAsync(cmd, ct);
        }
        catch (OperationCanceledException)
        {
            Rollback(before);
            return CommandResult.Failure("cancelled");
        }
        catch (Exception ex)
        {
            // Never throw to callers: the AI and the UI both get a failed result and the document is restored.
            Rollback(before);
            return CommandResult.Failure(ex is EngineException or ValidationException or InvalidOperationException ? ex.Message : $"edit failed: {ex.GetType().Name}");
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
            BusyChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Rollback(DocumentState? before)
    {
        if (Document is not null && before is not null && !ReferenceEquals(Document.State, before)) Document.SetTransient(before);
    }

    private ImageDocument Doc => Document ?? throw new InvalidOperationException("Open a photo first.");

    private async Task<CommandResult> DispatchAsync(ValidatedCommand c, CancellationToken ct)
    {
        string? target = c.StrOrNull("target");
        switch (c.Tool.Name)
        {
            case "analyze_image":
            {
                var composite = await RenderCompositeAsync(512);
                var (dw, dh) = (Doc.State.Width, Doc.State.Height);
                var a = await Task.Run(() => ImageAnalyzer.Analyze(composite!, dw, dh), ct);
                return CommandResult.Success("analysis complete", new JsonObject { ["analysis"] = a.ToAiText() });
            }
            case "undo": return Doc.Undo() ? CommandResult.Success("undone") : CommandResult.Failure("nothing to undo");
            case "redo": return Doc.Redo() ? CommandResult.Success("redone") : CommandResult.Failure("nothing to redo");

            case "adjust_brightness": return await PixelEditAsync("Brightness", target, r => Ops.Brightness(r, c.Num("amount")), ct);
            case "adjust_exposure": return await PixelEditAsync("Exposure", target, r => Ops.Exposure(r, c.Num("stops")), ct);
            case "adjust_contrast": return await PixelEditAsync("Contrast", target, r => Ops.Contrast(r, c.Num("amount")), ct);
            case "adjust_highlights": return await PixelEditAsync("Highlights", target, r => Ops.Highlights(r, c.Num("amount")), ct);
            case "adjust_shadows": return await PixelEditAsync("Shadows", target, r => Ops.Shadows(r, c.Num("amount")), ct);
            case "adjust_saturation": return await PixelEditAsync("Saturation", target, r => Ops.Saturation(r, c.Num("amount")), ct);
            case "adjust_vibrance": return await PixelEditAsync("Vibrance", target, r => Ops.Vibrance(r, c.Num("amount")), ct);
            case "adjust_warmth": return await PixelEditAsync("Warmth", target, r => Ops.Warmth(r, c.Num("amount")), ct);
            case "adjust_tint": return await PixelEditAsync("Tint", target, r => Ops.Tint(r, c.Num("amount")), ct);
            case "adjust_color_balance":
                return await PixelEditAsync("Color balance", target, r => Ops.ColorBalance(r, c.Num("red"), c.Num("green"), c.Num("blue")), ct);
            case "apply_color_grade":
                return await PixelEditAsync($"Grade: {c.Str("preset")}", target, r => Ops.ColorGrade(r, c.Str("preset"), c.Num("intensity")), ct);
            case "auto_enhance": return await PixelEditAsync("Auto enhance", target, r => Ops.AutoEnhance(r, c.Num("strength")), ct);
            case "apply_blur": return await PixelEditAsync("Blur", target, r => Ops.Blur(r, c.Num("radius") * ScaleFactor()), ct);
            case "apply_sharpen": return await PixelEditAsync("Sharpen", target, r => Ops.Sharpen(r, c.Num("amount")), ct);
            case "reduce_noise": return await PixelEditAsync("Reduce noise", target, r => Ops.Denoise(r, c.Num("amount")), ct);
            case "apply_vignette": return await PixelEditAsync("Vignette", "active", r => Ops.Vignette(r, c.Num("amount"), c.Num("softness")), ct);

            case "crop_image":
                return await GeometryAsync("Crop", ct,
                    r => Ops.CropNormalized(r, c.Num("x"), c.Num("y"), c.Num("width"), c.Num("height")),
                    m => CropMask(m, c.Num("x"), c.Num("y"), c.Num("width"), c.Num("height")));
            case "crop_to_aspect":
            {
                var parts = c.Str("ratio").Split(':');
                double aspect = double.Parse(parts[0]) / double.Parse(parts[1]);
                var (x, y, w, h) = Ops.AspectRect(Doc.State.Width, Doc.State.Height, aspect);
                return await GeometryAsync($"Crop {c.Str("ratio")}", ct, r => Ops.CropNormalized(r, x, y, w, h), m => CropMask(m, x, y, w, h));
            }
            case "resize_image":
            {
                int w = (int)c.Num("width");
                int h = (int?)c.NumOrNull("height") ?? Math.Max(1, (int)Math.Round((double)w * Doc.State.Height / Doc.State.Width));
                return await GeometryAsync("Resize", ct, r => Ops.Resize(r, w, h), m => m.Resized(w, h));
            }
            case "rotate_image":
            {
                double deg = c.Num("degrees");
                return await GeometryAsync("Rotate", ct, r => Ops.Rotate(r, deg), m => Ops.Rotate(m, deg));
            }
            case "flip_image":
            {
                bool hz = c.Str("direction") == "horizontal";
                return await GeometryAsync("Flip", ct, r => Ops.Flip(r, hz), m => Ops.Flip(m, hz));
            }

            case "segment_subject":
            {
                var src = PixelSource(Doc.State).Raster;
                var mask = await Task.Run(() => Ops.SegmentSubject(src), ct);
                Doc.Commit("Select subject", Doc.State with { SubjectMask = mask });
                return CommandResult.Success($"subject selected ({mask.Coverage:P0} of the image)");
            }
            case "remove_background": return await CutoutAsync(null, ct);
            case "replace_background": return await CutoutAsync(c, ct);
            case "inpaint_region":
            {
                var rect = (c.Num("x"), c.Num("y"), c.Num("width"), c.Num("height"));
                return await PixelEditAsync("Erase object", "active", r => Ops.Inpaint(r, Ops.RectMask(r.Width, r.Height, rect.Item1, rect.Item2, rect.Item3, rect.Item4)), ct);
            }
            case "apply_style":
            {
                var src = PixelSource(Doc.State);
                string style = c.Str("style");
                var styled = await Task.Run(() => Ops.Stylize(src.Raster, style, c.Num("strength")), ct);
                var layer = new Layer
                {
                    Id = Ids.New("layer"), Name = $"Style: {style.Replace('_', ' ')}", Kind = LayerKind.Styled, Raster = styled,
                    Params = ImmutableDictionary<string, string>.Empty.Add("style", style).Add("source", src.Id),
                };
                Doc.Commit($"Style {style}", InsertAbove(Doc.State, src.Id, layer));
                return CommandResult.Success($"added a '{style}' layer above the photo; the original is unchanged", new JsonObject { ["layer_id"] = layer.Id });
            }

            case "add_text":
            {
                var s = Doc.State;
                Rgba.TryParse(c.Str("color"), out var color);
                string text = c.Str("text");
                var raster = await Task.Run(() => Codec.RenderText(s.Width, s.Height, text, c.Num("x"), c.Num("y"), c.Num("size"), color, c.Bool("bold"), c.Bool("shadow")), ct);
                var layer = new Layer
                {
                    Id = Ids.New("layer"), Name = $"Text: {(text.Length > 18 ? text[..18] + "…" : text)}", Kind = LayerKind.Text, Raster = raster,
                    Params = ImmutableDictionary<string, string>.Empty.Add("text", text),
                };
                Doc.Commit("Add text", s with { Layers = s.Layers.Add(layer), ActiveLayerId = layer.Id });
                return CommandResult.Success("text layer added", new JsonObject { ["layer_id"] = layer.Id });
            }

            case "add_layer":
            {
                var s = Doc.State;
                Raster raster;
                LayerKind kind;
                if (c.Str("kind") == "color")
                {
                    Rgba.TryParse(c.Str("color"), out var col);
                    raster = Raster.Filled(s.Width, s.Height, col);
                    kind = LayerKind.Fill;
                }
                else { raster = Raster.Blank(s.Width, s.Height); kind = LayerKind.Raster; }
                var layer = new Layer { Id = Ids.New("layer"), Name = c.StrOrNull("name") ?? (kind == LayerKind.Fill ? "Color fill" : "Layer"), Kind = kind, Raster = raster };
                var active = s.ActiveLayer?.Id;
                Doc.Commit("Add layer", active is null ? s with { Layers = s.Layers.Add(layer), ActiveLayerId = layer.Id } : InsertAbove(s, active, layer));
                return CommandResult.Success("layer added", new JsonObject { ["layer_id"] = layer.Id });
            }
            case "remove_layer":
            {
                var s = Doc.State;
                var id = CommandRegistry.ResolveLayerId(c, s)!;
                var layers = s.Layers.RemoveAll(l => l.Id == id);
                Doc.Commit("Delete layer", s with { Layers = layers, ActiveLayerId = s.ActiveLayerId == id ? layers.Last().Id : s.ActiveLayerId });
                return CommandResult.Success("layer deleted");
            }
            case "duplicate_layer":
            {
                var s = Doc.State;
                var src = s.Find(CommandRegistry.ResolveLayerId(c, s)!)!;
                var copy = src with { Id = Ids.New("layer"), Name = src.Name + " copy", Kind = src.IsOriginal ? LayerKind.Raster : src.Kind, Params = src.Params.Remove("workingCopyOf") };
                Doc.Commit("Duplicate layer", InsertAbove(s, src.Id, copy));
                return CommandResult.Success("layer duplicated", new JsonObject { ["layer_id"] = copy.Id });
            }
            case "rename_layer": return UpdateLayer(c, "Rename layer", l => l with { Name = c.Str("name") }, "renamed");
            case "set_layer_visibility": return UpdateLayer(c, c.Bool("visible") ? "Show layer" : "Hide layer", l => l with { Visible = c.Bool("visible") }, c.Bool("visible") ? "shown" : "hidden");
            case "set_layer_opacity": return UpdateLayer(c, "Layer opacity", l => l with { Opacity = c.Num("opacity") }, $"opacity set to {c.Num("opacity"):0.##}");
            case "reorder_layer":
            {
                var s = Doc.State;
                var id = CommandRegistry.ResolveLayerId(c, s)!;
                int idx = s.Layers.FindIndex(l => l.Id == id);
                int dest = c.Str("direction") switch { "up" => idx + 1, "down" => idx - 1, "top" => s.Layers.Count - 1, _ => 0 };
                // Nothing goes beneath the original photo, where it would be hidden by it.
                int floor = s.Layers[0].IsOriginal ? 1 : 0;
                dest = Math.Clamp(dest, floor, s.Layers.Count - 1);
                if (dest == idx) return CommandResult.Success("layer already there");
                var layer = s.Layers[idx];
                Doc.Commit("Move layer", s with { Layers = s.Layers.RemoveAt(idx).Insert(dest, layer) });
                return CommandResult.Success("layer moved");
            }
            case "select_layer":
            {
                var id = c.Str("layer_id");
                Doc.SetTransient(Doc.State with { ActiveLayerId = id });
                return CommandResult.Success("layer selected");
            }
            case "export_image":
            {
                var format = c.Str("format") switch { "png" => ImageFormat.Png, "webp" => ImageFormat.Webp, _ => ImageFormat.Jpeg };
                var s = Doc.State;
                int quality = (int)c.Num("quality");
                var bytes = await Task.Run(() => Codec.Encode(Ops.Composite(s.Width, s.Height, Inputs(s)), format, quality), ct);
                string ext = Codec.Extension(format);
                string mime = format switch { ImageFormat.Png => "image/png", ImageFormat.Webp => "image/webp", _ => "image/jpeg" };
                var file = await _host.SaveExportAsync(bytes, $"Lumikeep_{DateTime.Now:yyyyMMdd_HHmmss}.{ext}", mime);
                return CommandResult.Success($"exported {s.Width}x{s.Height} {ext.ToUpperInvariant()}", new JsonObject { ["file"] = Path.GetFileName(file) });
            }
        }
        return CommandResult.Failure($"'{c.Tool.Name}' is not implemented");
    }

    /// <summary>Blur radii are given for a ~1500 px image; scale them so results look alike at any size.</summary>
    private double ScaleFactor() => Math.Max(0.35, Math.Max(Doc.State.Width, Doc.State.Height) / 1500.0);

    private static Mask CropMask(Mask m, double x, double y, double w, double h) =>
        Ops.Crop(m, (int)Math.Round(x * m.Width), (int)Math.Round(y * m.Height), (int)Math.Round(w * m.Width), (int)Math.Round(h * m.Height));

    private CommandResult UpdateLayer(ValidatedCommand c, string label, Func<Layer, Layer> f, string verb)
    {
        var s = Doc.State;
        var layer = s.Find(CommandRegistry.ResolveLayerId(c, s)!)!;
        Doc.Commit(label, s.ReplaceLayer(f(layer)));
        return CommandResult.Success($"layer '{layer.Name}' {verb}");
    }

    private static DocumentState InsertAbove(DocumentState s, string belowId, Layer layer)
    {
        int idx = s.Layers.FindIndex(l => l.Id == belowId);
        return s with { Layers = s.Layers.Insert(idx + 1, layer), ActiveLayerId = layer.Id };
    }

    /// <summary>The layer whose pixels a "photo" edit reads: the working copy of the original if any, else the active pixel layer.</summary>
    private static Layer PixelSource(DocumentState s)
    {
        var active = s.ActiveLayer!;
        if (active.IsOriginal)
        {
            var copy = s.Layers.FirstOrDefault(l => l.WorkingCopyOf == active.Id);
            if (copy is not null) return copy;
        }
        return active;
    }

    /// <summary>
    /// Applies a pixel op. Edits aimed at the protected original go to a single working copy above it ("Edits"),
    /// created on first use and reused afterwards so edits chain. Copy + edit (+ auto-selection) commit as one undo step.
    /// </summary>
    private async Task<CommandResult> PixelEditAsync(string label, string? target, Func<Raster, Raster> op, CancellationToken ct)
    {
        var s = Doc.State;
        Layer layer;
        string region = "active";
        if (target is null or "active" or "subject" or "background")
        {
            region = target ?? "active";
            layer = PixelSource(s);
        }
        else
        {
            layer = s.Find(target) ?? throw new ValidationException($"No layer with id '{target}'.");
            if (layer.IsOriginal) layer = s.Layers.FirstOrDefault(l => l.WorkingCopyOf == layer.Id) ?? layer;
        }

        Mask? mask = null;
        var next = s;
        if (region is "subject" or "background")
        {
            mask = s.SubjectMask ?? await Task.Run(() => Ops.SegmentSubject(PixelSource(s).Raster), ct);
            next = next with { SubjectMask = mask };
            if (region == "background") mask = mask.Inverted();
        }

        var src = layer.Raster;
        var edited = await Task.Run(() =>
        {
            var e = op(src);
            if (mask is not null) e = Ops.BlendMasked(src, e, mask.Resized(src.Width, src.Height));
            return e;
        }, ct);
        ct.ThrowIfCancellationRequested();

        // A whole-photo edit on a cut-out subject also edits the visible replacement background below it
        // (users and the AI expect "make it cinematic" to change the whole picture, not only the subject).
        var editedLayers = new List<string> { layer.Name };
        if (region == "active" && target is null or "active" && layer.Kind == LayerKind.Cutout)
        {
            foreach (var bg in s.Layers.Where(l => l.Visible && l.Params.ContainsKey("background")))
            {
                var bgSrc = bg.Raster;
                var bgEdited = await Task.Run(() => op(bgSrc), ct);
                next = next.ReplaceLayer(bg with { Raster = bgEdited });
                editedLayers.Add(bg.Name);
            }
        }

        if (layer.IsOriginal)
        {
            var copy = new Layer
            {
                Id = Ids.New("layer"), Name = "Edits", Kind = LayerKind.Raster, Raster = edited,
                Params = ImmutableDictionary<string, string>.Empty.Add("workingCopyOf", layer.Id),
            };
            next = InsertAbove(next, layer.Id, copy) with { ActiveLayerId = layer.Id };
        }
        else
        {
            next = next.ReplaceLayer(layer with { Raster = edited });
        }
        Doc.Commit(label, next);
        string where = region switch { "subject" => " on the subject", "background" => " on the background", _ => "" };
        // Name exactly which layers changed so the model cannot over-claim in its reply.
        string layers = layer.IsOriginal ? "the photo (edits layer above the protected original)" : string.Join(" and ", editedLayers.Select(n => $"layer '{n}'"));
        return CommandResult.Success($"{label.ToLowerInvariant()} applied{where} to {layers}");
    }

    /// <summary>Applies a geometric transform to every layer, mask and the subject selection as one step.</summary>
    private async Task<CommandResult> GeometryAsync(string label, CancellationToken ct, Func<Raster, Raster> op, Func<Mask, Mask> maskOp)
    {
        var s = Doc.State;
        var next = await Task.Run(() =>
        {
            var layers = s.Layers.Select(l => l with { Raster = op(l.Raster), Mask = l.Mask is null ? null : maskOp(l.Mask) }).ToImmutableList();
            var first = layers[0].Raster;
            return s with
            {
                Layers = layers, Width = first.Width, Height = first.Height,
                SubjectMask = s.SubjectMask is null ? null : maskOp(s.SubjectMask),
            };
        }, ct);
        Doc.Commit(label, next);
        return CommandResult.Success($"{label.ToLowerInvariant()} done, canvas is now {next.Width}x{next.Height}");
    }

    /// <summary>Cut-out (remove_background) or cut-out + new background (replace_background). The source is hidden, never deleted.</summary>
    private async Task<CommandResult> CutoutAsync(ValidatedCommand? replace, CancellationToken ct)
    {
        var s = Doc.State;
        var src = PixelSource(s);
        var mask = s.SubjectMask ?? await Task.Run(() => Ops.SegmentSubject(src.Raster), ct);
        var cutRaster = await Task.Run(() => Ops.ApplyAlphaMask(src.Raster, mask), ct);
        var cut = new Layer
        {
            Id = Ids.New("layer"), Name = "Subject", Kind = LayerKind.Cutout, Raster = cutRaster,
            Params = ImmutableDictionary<string, string>.Empty.Add("source", src.Id),
        };

        // Hide every pixel layer at or below the source so only the new stack shows.
        int srcIdx = s.Layers.FindIndex(l => l.Id == src.Id);
        var layers = s.Layers.Select((l, i) => i <= srcIdx ? l with { Visible = false } : l).ToImmutableList();
        layers = layers.Insert(srcIdx + 1, cut);
        string message = "background removed; the subject is on a transparent layer and the original is hidden";

        if (replace is not null)
        {
            Raster bg;
            string mode = replace.Str("mode");
            if (mode == "blur")
            {
                double radius = replace.Num("blur_radius") * ScaleFactor();
                // Fill the subject area first so the subject's colours do not halo into the blurred background.
                bg = await Task.Run(() => Ops.Blur(Ops.Inpaint(Ops.FitWithin(src.Raster, 768), mask), radius * 768 / Math.Max(s.Width, s.Height)), ct);
                bg = Ops.Resize(bg, s.Width, s.Height);
                message = "background blurred behind the subject";
            }
            else
            {
                Rgba.TryParse(replace.Str("color"), out var c1);
                if (mode == "gradient")
                {
                    Rgba.TryParse(replace.Str("color2"), out var c2);
                    bg = Ops.LinearGradient(s.Width, s.Height, c1, c2);
                }
                else bg = Raster.Filled(s.Width, s.Height, c1);
                message = $"background replaced with a {mode}";
            }
            var bgLayer = new Layer
            {
                Id = Ids.New("layer"), Name = mode == "blur" ? "Blurred background" : "Background", Kind = LayerKind.Fill, Raster = bg,
                Params = ImmutableDictionary<string, string>.Empty.Add("background", mode),
            };
            layers = layers.Insert(srcIdx + 1, bgLayer);
        }
        Doc.Commit(replace is null ? "Remove background" : "Replace background", s with { Layers = layers, ActiveLayerId = cut.Id, SubjectMask = mask });
        return CommandResult.Success(message, new JsonObject { ["layer_id"] = cut.Id });
    }

    // ---------------- Rendering ----------------

    public static IEnumerable<CompositeInput> Inputs(DocumentState s) =>
        s.Layers.Select(l => new CompositeInput(l.Raster, l.Opacity, l.Mask, l.Visible));

    /// <summary>Composite of all visible layers, scaled so the long side is at most maxSide.</summary>
    public async Task<Raster?> RenderCompositeAsync(int maxSide = 1600)
    {
        var s = Document?.State;
        if (s is null) return null;
        return await Task.Run(() =>
        {
            double k = Math.Min(1, (double)maxSide / Math.Max(s.Width, s.Height));
            int w = Math.Max(1, (int)Math.Round(s.Width * k)), h = Math.Max(1, (int)Math.Round(s.Height * k));
            var inputs = s.Layers.Select(l => new CompositeInput(k < 1 ? Ops.Resize(l.Raster, w, h) : l.Raster, l.Opacity, l.Mask, l.Visible));
            return Ops.Composite(w, h, inputs);
        });
    }

    /// <summary>The untouched original, for hold-to-compare.</summary>
    public Raster? OriginalRaster => Document?.State.Original?.Raster;
}
