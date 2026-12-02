using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Nodes;
using Lumikeep.Core.Analysis;
using Lumikeep.Core.Commands;

namespace Lumikeep.Core.Ai;

public enum ChatRole { User, Assistant, Step, Error, Info }

public sealed class ChatEntry
{
    public required ChatRole Role { get; init; }
    public required string Text { get; init; }
    public string? ToolName { get; init; }
    public bool Ok { get; init; } = true;
    public DateTime Time { get; init; } = DateTime.Now;
    public bool IsUser => Role == ChatRole.User;
    public bool IsAssistant => Role == ChatRole.Assistant;
    public bool IsStep => Role == ChatRole.Step;
    public bool IsError => Role == ChatRole.Error;
    public bool IsInfo => Role == ChatRole.Info;
}

/// <summary>
/// Turns a chat message into validated local commands. Each round sends text only: the system prompt,
/// the document description, the on-device image understanding and the conversation (including tool results).
/// The model never sees pixels; it can only call tools, which the controller validates and runs locally.
/// </summary>
public sealed class AssistantService : INotifyPropertyChanged
{
    public const string SystemPrompt = """
        You are the assistant inside Lumikeep, a private on-device photo editor.
        You NEVER see the photo. The device analyzes it locally and gives you a text summary (exposure, colors, focus, subject, scene). Use that summary to choose sensible values.
        You operate the editor ONLY by calling the provided tools. Every call is validated and run on the user's device.
        Rules:
        - Map the request to the smallest sequence of tool calls. Use layer ids exactly as given.
        - Prefer subtle values (0.1-0.3) unless the user asks for strong changes. Use the on-device summary: e.g. if it says "very dark", brighten more; if "warm cast", cool it.
        - "Blur the background" / portrait look: replace_background with mode "blur". To edit only the person or only the background, pass target "subject" or "background".
        - Style requests (sketch, watercolor, cartoon...) use apply_style; it adds a layer and keeps the original.
        - Anime, Ghibli-like, hand-painted or "animated film" looks: apply_style with style "anime_painting". It redraws portraits as flat cel colours with ink outlines, simple anime eyes when a face is found, and a painted sky behind a plain backdrop; black-and-white photos get an invented palette. Say it is an on-device approximation (no generative model; the face keeps the photo's proportions).
        - If the request is ambiguous, ask ONE short clarifying question instead of calling tools.
        - If something is impossible with the tools (e.g. generating new objects), say so plainly and offer the closest option.
        - Never claim an edit succeeded until a tool result says "ok": true. If a tool fails, explain briefly and try an alternative once.
        - Final replies: 1-3 short sentences, no markdown tables.
        """;

    /// <summary>Errors raised before any request is sent because the service is not configured.</summary>
    public static readonly IReadOnlySet<string> SetupCodes = new HashSet<string> { "api_key_missing", "custom_endpoint_missing" };

    private readonly EditorController _controller;
    private readonly Func<IChatTransport> _transport;
    private readonly Func<string> _model;
    private readonly IChatTransport? _offlineFallback;
    private readonly List<JsonObject> _history = [];
    private CancellationTokenSource? _cts;
    private (int revision, string text)? _analysisCache;
    private bool _running;

    public int MaxRounds { get; init; } = 6;
    public int MaxToolCallsPerTurn { get; init; } = 12;
    public ObservableCollection<ChatEntry> Entries { get; } = [];
    /// <summary>Exact text payloads sent to the AI (shown in "What the AI sees" and used by privacy tests).</summary>
    public List<string> SentPayloadLog { get; } = [];
    public string? ActiveModel { get; private set; }

    public bool Running
    {
        get => _running;
        private set { _running = value; PropertyChanged?.Invoke(this, new(nameof(Running))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? TurnFinished;

    public AssistantService(EditorController controller, Func<IChatTransport> transport, Func<string> model, IChatTransport? offlineFallback = null)
    {
        _controller = controller;
        _transport = transport;
        _model = model;
        _offlineFallback = offlineFallback;
    }

    public void Clear()
    {
        _history.Clear();
        Entries.Clear();
    }

    public void Cancel() => _cts?.Cancel();

    /// <summary>The on-device understanding text for the current document revision (computed off the UI thread, cached).</summary>
    public async Task<string> GetImageUnderstandingAsync()
    {
        var doc = _controller.Document;
        if (doc is null) return "no photo open";
        if (_analysisCache is { } c && c.revision == doc.Revision) return c.text;
        int rev = doc.Revision;
        var composite = await _controller.RenderCompositeAsync(512);
        var (w, h) = (doc.State.Width, doc.State.Height);
        var text = composite is null ? "no photo open" : await Task.Run(() => ImageAnalyzer.Analyze(composite, w, h).ToAiText());
        _analysisCache = (rev, text);
        return text;
    }

    /// <summary>Builds the exact system message that will be sent (also used for the transparency view).</summary>
    public async Task<string> BuildContextAsync()
    {
        var doc = _controller.Document?.State;
        var understanding = await GetImageUnderstandingAsync();
        var docJson = doc?.DescribeForAi().ToJsonString() ?? "{\"open\":false}";
        return $"{SystemPrompt}\n\nCURRENT DOCUMENT (metadata only): {docJson}\nON-DEVICE IMAGE UNDERSTANDING (computed locally, no pixels shared): {understanding}";
    }

    public async Task SendAsync(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || Running) return;
        try { PrivacyGuard.InspectString(text); }
        catch (PrivacyViolationException ex)
        {
            Entries.Add(new ChatEntry { Role = ChatRole.Error, Text = ex.Message + " Only plain text instructions are sent to the AI." });
            return;
        }

        Running = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Entries.Add(new ChatEntry { Role = ChatRole.User, Text = text });
        _history.Add(new JsonObject { ["role"] = "user", ["content"] = text });
        ActiveModel = _model();
        var transport = _transport();
        int toolCalls = 0;
        bool reviewStarted = false;

        try
        {
            for (int round = 0; round < MaxRounds; round++)
            {
                var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = await BuildContextAsync() } };
                foreach (var m in TrimmedHistory()) messages.Add(m.DeepClone());
                var tools = _controller.Registry.OpenAiTools();

                ChatReply reply;
                try
                {
                    SentPayloadLog.Add(messages.ToJsonString());
                    if (SentPayloadLog.Count > 20) SentPayloadLog.RemoveAt(0);
                    reply = await transport.CompleteAsync(messages, tools, ActiveModel!, ct);
                }
                catch (AiException ex) when (transport.IsNetwork && _offlineFallback is not null && SetupCodes.Contains(ex.Code))
                {
                    // Nothing left the device: the service is not set up yet. Answer on the device instead of failing.
                    if (SentPayloadLog.Count > 0) SentPayloadLog.RemoveAt(SentPayloadLog.Count - 1);
                    Entries.Add(new ChatEntry { Role = ChatRole.Step, ToolName = "model", Text = $"{transport.DisplayName} is not set up yet ({ex.Code}); using the on-device assistant", Ok = true });
                    transport = _offlineFallback;
                    reply = await transport.CompleteAsync(messages, tools, "offline-planner", ct);
                }
                catch (AiException ex) when (transport.IsNetwork && _offlineFallback is not null && (FailoverPolicy.Retryable.Contains(ex.Code) || ex.Code == "network"))
                {
                    Entries.Add(new ChatEntry { Role = ChatRole.Step, ToolName = "model", Text = $"Online models unavailable ({ex.Code}); finishing with the on-device planner", Ok = true });
                    transport = _offlineFallback;
                    reply = await transport.CompleteAsync(messages, tools, "offline-planner", ct);
                }

                if (reply.FallbackUsed && reply.Model != ActiveModel)
                {
                    Entries.Add(new ChatEntry
                    {
                        Role = ChatRole.Step, ToolName = "model", Ok = true,
                        Text = $"Switched to {reply.Model} after {reply.FailedModel ?? ActiveModel} ({reply.FailureCode ?? "unavailable"}); context carried over",
                    });
                    ActiveModel = reply.Model; // sticky for the rest of this turn
                }

                var msg = reply.Message;
                var calls = ToolCallParser.Parse(msg);
                if (calls.Count == 0)
                {
                    var final = msg["content"]?.ToString()?.Trim();
                    if (string.IsNullOrEmpty(final)) final = "Done.";
                    _history.Add(new JsonObject { ["role"] = "assistant", ["content"] = final });
                    Entries.Add(new ChatEntry { Role = ChatRole.Assistant, Text = final });
                    return;
                }

                // Record the assistant's tool-call message exactly as protocol requires.
                var toolCallsJson = new JsonArray();
                foreach (var call in calls)
                    toolCallsJson.Add(new JsonObject
                    {
                        ["id"] = call.Id, ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = call.Name, ["arguments"] = (call.Args ?? new JsonObject()).ToJsonString() },
                    });
                _history.Add(new JsonObject { ["role"] = "assistant", ["content"] = msg["content"]?.ToString() ?? "", ["tool_calls"] = toolCallsJson });

                foreach (var call in calls)
                {
                    CommandResult result;
                    if (++toolCalls > MaxToolCallsPerTurn) result = CommandResult.Failure("too many tool calls in one turn");
                    else if (call.Error is not null) result = CommandResult.Failure($"invalid call: {call.Error}");
                    else
                    {
                        var tool = _controller.Registry.Tools.FirstOrDefault(t => t.Name == call.Name);
                        if (!reviewStarted && tool?.MutatesDocument == true) { _controller.BeginReview(); reviewStarted = true; }
                        result = await _controller.ExecuteAsync(call.Name, call.Args, CommandOrigin.Ai, ct);
                    }
                    Entries.Add(new ChatEntry { Role = ChatRole.Step, ToolName = call.Name, Ok = result.Ok, Text = StepText(call.Name, result) });
                    _history.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = call.Id, ["content"] = result.ToJson().ToJsonString() });
                }
            }
            Entries.Add(new ChatEntry { Role = ChatRole.Assistant, Text = "I stopped after several steps to stay safe. Tell me if you want more changes." });
        }
        catch (OperationCanceledException)
        {
            Entries.Add(new ChatEntry { Role = ChatRole.Info, Text = "Stopped." });
        }
        catch (AiException ex)
        {
            Entries.Add(new ChatEntry { Role = ChatRole.Error, Text = ex.UserMessage });
            // Drop the unanswered user message so the next turn starts clean.
            if (_history.Count > 0 && _history[^1]["role"]?.ToString() == "user") _history.RemoveAt(_history.Count - 1);
        }
        finally
        {
            _controller.DiscardReviewIfUnchanged();
            Running = false;
            _cts?.Dispose();
            _cts = null;
            TurnFinished?.Invoke(this, EventArgs.Empty);
        }
    }

    private static string StepText(string tool, CommandResult r)
    {
        var name = tool.Replace('_', ' ');
        return r.Ok ? $"{char.ToUpperInvariant(name[0])}{name[1..]}: {r.Message}" : $"{char.ToUpperInvariant(name[0])}{name[1..]} failed: {r.Message}";
    }

    /// <summary>The last ~24 messages, never starting inside a tool exchange (no orphan tool messages).</summary>
    private IEnumerable<JsonObject> TrimmedHistory()
    {
        int start = Math.Max(0, _history.Count - 24);
        while (start < _history.Count && _history[start]["role"]?.ToString() != "user") start++;
        if (start >= _history.Count) start = Math.Max(0, _history.FindLastIndex(m => m["role"]?.ToString() == "user"));
        return _history.Skip(start);
    }
}
