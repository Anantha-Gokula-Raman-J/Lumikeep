using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;

namespace AiImageStudio.Gateway;

/// <summary>Remembers recent model failures so dead/overloaded models are tried last.</summary>
public sealed class ModelHealth
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _failedAt = new();
    private readonly TimeProvider _clock;

    public ModelHealth() : this(TimeProvider.System) { }
    public ModelHealth(TimeProvider clock) => _clock = clock;

    public void Failed(string model) => _failedAt[model] = _clock.GetUtcNow();
    public void Succeeded(string model) => _failedAt.TryRemove(model, out _);

    public bool CoolingDown(string model, TimeSpan cooldown) =>
        _failedAt.TryGetValue(model, out var t) && _clock.GetUtcNow() - t < cooldown;
}

public sealed record Attempt(string Model, string Outcome, long ElapsedMs);

public sealed record FailoverResult(ModelEntry Model, JsonObject Response, List<Attempt> Attempts);

/// <summary>
/// Calls models in priority order until one gives a usable answer. Every attempt
/// receives the identical, complete message history (system prompt, document
/// context, prior turns, tool calls and tool results), so a fallback model
/// continues the editing session exactly where the previous one stopped.
/// </summary>
public static class Failover
{
    /// <summary>Primary, its explicit fallbacks, then (optionally) all other eligible models; healthy ones first.</summary>
    public static List<ModelEntry> Candidates(ModelEntry primary, GatewayOptions o, bool allowPaid, ModelHealth health)
    {
        var catalog = o.Models.ToDictionary(m => m.Id);
        bool Eligible(ModelEntry m) => m.Free || (!o.FreeOnly && !primary.Free && allowPaid);

        var ordered = new List<ModelEntry> { primary };
        foreach (var f in primary.Fallbacks)
            if (catalog.TryGetValue(f, out var fm) && Eligible(fm) && !ordered.Contains(fm)) ordered.Add(fm);
        if (o.FallbackToAllFree)
            foreach (var m in o.Models)
                if (Eligible(m) && m.SupportsTools && !ordered.Contains(m)) ordered.Add(m);

        var cooldown = TimeSpan.FromSeconds(o.ModelCooldownSeconds);
        // Stable partition: healthy models keep their order, cooling-down ones go last.
        var healthy = ordered.Where(m => !health.CoolingDown(m.Id, cooldown));
        var cooling = ordered.Where(m => health.CoolingDown(m.Id, cooldown));
        return healthy.Concat(cooling).Take(Math.Max(1, o.MaxAttempts)).ToList();
    }

    /// <summary>A reply with neither text nor tool calls is treated as "the AI did not respond".</summary>
    public static bool IsEmpty(JsonObject? message)
    {
        if (message is null) return true;
        var hasCalls = message["tool_calls"] is JsonArray { Count: > 0 };
        var content = (message["content"] as JsonValue)?.TryGetValue<string>(out var s) == true ? s : null;
        return !hasCalls && string.IsNullOrWhiteSpace(content);
    }

    public static async Task<FailoverResult> RunAsync(
        IChatUpstream upstream, List<ModelEntry> candidates, JsonArray messages, JsonArray? tools,
        GatewayOptions o, ModelHealth health, CancellationToken requestCt)
    {
        var attempts = new List<Attempt>();
        using var total = CancellationTokenSource.CreateLinkedTokenSource(requestCt);
        total.CancelAfter(TimeSpan.FromSeconds(o.TotalTimeoutSeconds));
        UpstreamException? last = null;

        foreach (var model in candidates)
        {
            if (total.IsCancellationRequested) break;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
            attemptCts.CancelAfter(TimeSpan.FromSeconds(o.ModelTimeoutSeconds));
            try
            {
                var resp = await upstream.CompleteAsync(model.Id, messages, model.SupportsTools ? tools : null, attemptCts.Token);
                var message = resp["choices"]?[0]?["message"] as JsonObject;
                if (IsEmpty(message))
                    throw new UpstreamException(HttpStatusCode.BadGateway, "empty_response", $"{model.Id} returned an empty reply.");
                health.Succeeded(model.Id);
                attempts.Add(new Attempt(model.Id, "ok", sw.ElapsedMilliseconds));
                return new FailoverResult(model, resp, attempts);
            }
            catch (OperationCanceledException) when (!requestCt.IsCancellationRequested)
            {
                last = new UpstreamException(HttpStatusCode.GatewayTimeout, "model_timeout", $"{model.Id} did not respond within {o.ModelTimeoutSeconds}s.");
                health.Failed(model.Id);
                attempts.Add(new Attempt(model.Id, "model_timeout", sw.ElapsedMilliseconds));
            }
            catch (UpstreamException ex) when (ex.Retryable)
            {
                last = ex;
                health.Failed(model.Id);
                attempts.Add(new Attempt(model.Id, ex.Code, sw.ElapsedMilliseconds));
            }
        }

        throw new FailoverExhaustedException(
            last ?? new UpstreamException(HttpStatusCode.GatewayTimeout, "model_timeout", "No model answered in time."), attempts);
    }
}

public sealed class FailoverExhaustedException(UpstreamException last, List<Attempt> attempts) : Exception(last.Message)
{
    public UpstreamException Last { get; } = last;
    public List<Attempt> Attempts { get; } = attempts;
}
