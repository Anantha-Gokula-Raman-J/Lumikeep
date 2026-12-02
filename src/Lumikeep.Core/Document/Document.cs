using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Lumikeep.Core.Engine;

namespace Lumikeep.Core.Document;

public enum LayerKind { Original, Raster, Fill, Text, Cutout, Styled }

/// <summary>Immutable layer. The <see cref="LayerKind.Original"/> layer is protected and never modified.</summary>
public sealed record Layer
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required LayerKind Kind { get; init; }
    public required Raster Raster { get; init; }
    public double Opacity { get; init; } = 1;
    public bool Visible { get; init; } = true;
    public Mask? Mask { get; init; }
    /// <summary>Provenance such as style, text or <c>workingCopyOf</c>. Text only, never pixels or paths.</summary>
    public ImmutableDictionary<string, string> Params { get; init; } = ImmutableDictionary<string, string>.Empty;

    public bool IsOriginal => Kind == LayerKind.Original;
    public string? WorkingCopyOf => Params.TryGetValue("workingCopyOf", out var v) ? v : null;
}

/// <summary>Immutable snapshot of a document. Layers are ordered bottom → top.</summary>
public sealed record DocumentState
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required ImmutableList<Layer> Layers { get; init; }
    public string? ActiveLayerId { get; init; }
    public Mask? SubjectMask { get; init; }
    public string Name { get; init; } = "Untitled";

    public Layer? ActiveLayer => Layers.FirstOrDefault(l => l.Id == ActiveLayerId) ?? Layers.LastOrDefault();
    public Layer? Find(string id) => Layers.FirstOrDefault(l => l.Id == id);
    public Layer? Original => Layers.FirstOrDefault(l => l.IsOriginal);

    public DocumentState ReplaceLayer(Layer layer) =>
        this with { Layers = Layers.SetItem(Layers.FindIndex(l => l.Id == layer.Id), layer) };

    /// <summary>
    /// The only view of the document the AI receives: sizes, ids, names, kinds, visibility, opacity.
    /// No pixels, no file names or paths.
    /// </summary>
    public JsonObject DescribeForAi()
    {
        var layers = new JsonArray();
        // Top first: models reason about "the top layer" more naturally.
        for (int i = Layers.Count - 1; i >= 0; i--)
        {
            var l = Layers[i];
            var o = new JsonObject
            {
                ["id"] = l.Id,
                ["name"] = l.Name,
                ["kind"] = l.Kind.ToString().ToLowerInvariant(),
                ["visible"] = l.Visible,
                ["opacity"] = Math.Round(l.Opacity, 2),
            };
            if (l.IsOriginal) o["protected"] = true;
            if (l.WorkingCopyOf is not null) o["edits_of_original"] = true;
            if (l.Params.TryGetValue("style", out var style)) o["style"] = style;
            if (l.Params.TryGetValue("text", out var text)) o["text"] = text.Length > 40 ? text[..40] : text;
            layers.Add(o);
        }
        return new JsonObject
        {
            ["canvas"] = new JsonObject { ["width"] = Width, ["height"] = Height },
            ["active_layer"] = ActiveLayer?.Id,
            ["subject_selected"] = SubjectMask is not null,
            ["layers_top_to_bottom"] = layers,
        };
    }
}

/// <summary>An open document with linear snapshot history. Snapshots share raster buffers.</summary>
public sealed class ImageDocument
{
    public const int MaxHistory = 40;
    private readonly LinkedList<(string label, DocumentState state)> _undo = new();
    private readonly Stack<(string label, DocumentState state)> _redo = new();

    public string Id { get; }
    public DocumentState State { get; private set; }
    public int Revision { get; private set; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoLabel => _undo.Last?.Value.label;
    public string? RedoLabel => _redo.Count > 0 ? _redo.Peek().label : null;

    public event EventHandler? Changed;

    public ImageDocument(DocumentState state, string? id = null)
    {
        State = state;
        Id = id ?? Ids.New("doc");
    }

    public static ImageDocument FromImage(Raster raster, string name = "Untitled")
    {
        var original = new Layer { Id = Ids.New("layer"), Name = "Original", Kind = LayerKind.Original, Raster = raster };
        return new ImageDocument(new DocumentState
        {
            Width = raster.Width,
            Height = raster.Height,
            Layers = [original],
            ActiveLayerId = original.Id,
            Name = name,
        });
    }

    public void Commit(string label, DocumentState next)
    {
        _undo.AddLast((label, State));
        while (_undo.Count > MaxHistory) _undo.RemoveFirst();
        _redo.Clear();
        State = next;
        Bump();
    }

    /// <summary>Changes state without a history entry (selection, active layer).</summary>
    public void SetTransient(DocumentState next)
    {
        State = next;
        Bump();
    }

    public bool Undo()
    {
        if (_undo.Last is null) return false;
        var (label, prev) = _undo.Last.Value;
        _undo.RemoveLast();
        _redo.Push((label, State));
        State = prev;
        Bump();
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        var (label, next) = _redo.Pop();
        _undo.AddLast((label, State));
        State = next;
        Bump();
        return true;
    }

    /// <summary>Restores a checkpoint as a new, undoable step (used to reject an AI turn).</summary>
    public void Restore(string label, DocumentState checkpoint) => Commit(label, checkpoint);

    private void Bump()
    {
        Revision++;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

public static class Ids
{
    private static int _counter;
    public static string New(string prefix) =>
        $"{prefix}_{Interlocked.Increment(ref _counter):x}{Random.Shared.Next(0x1000, 0xffff):x}";
}
