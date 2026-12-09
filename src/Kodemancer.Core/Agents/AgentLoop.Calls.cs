using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;

namespace Kodemancer.Core.Agents;

/// <summary>Model calls: budget gate, image refusal (LTP-011), reactive summary (LTP-038), exhausted endings (LTP-004/005).</summary>
public sealed partial class AgentLoop
{
    /// <summary>LTP-005: the exhausted Reviewer's reply is capped before JSON extraction.</summary>
    public const int VerdictCapBytes = 256 * 1024;

    private bool _imagesRefused;

    private sealed record CallResult(ModelResponse? Response, LoopOutcome? Stop, ProviderError? Error);

    private ModelRequest BaseRequest(IEnumerable<ChatMessage> messages) =>
        new(_options.Model, new EquatableList<ChatMessage>(messages))
        {
            Tools = _definitions,
            Effort = _options.Effort,
            MaxOutputTokens = _options.MaxOutputTokens,
            CacheKey = _cacheKey,
        };

    /// <summary>The step's request, retried once after an image refusal and once after a context overflow.</summary>
    private async Task<CallResult> CallMainAsync(CancellationToken ct)
    {
        var imageRetry = true;
        var overflowRetry = true;
        while (true)
        {
            var call = await CallOnceAsync(BaseRequest(_history), ct).ConfigureAwait(false);
            if (call.Error is not { } error)
            {
                return call;
            }
            if (imageRetry && IsImageRefusal(error))
            {
                imageRetry = false;
                StripImages();
                continue;
            }
            // LTP-006: cancellation is checked after a context-overflow failure, before the summary.
            if (overflowRetry && ContextOverflow.Is(error) && !ct.IsCancellationRequested)
            {
                overflowRetry = false;
                var (ok, stop) = await SummarizeAsync(reactive: true, ct).ConfigureAwait(false);
                if (stop is not null)
                {
                    return new CallResult(null, stop, null);
                }
                if (ok)
                {
                    continue;
                }
            }
            return new CallResult(null, ct.IsCancellationRequested ? new LoopOutcome.Cancelled() : new LoopOutcome.ProviderFailed(error), error);
        }
    }

    /// <summary>
    /// One request: Stop and budget are checked first (LTP-006, BLUEPRINT 4.1); usage is recorded and
    /// anchors the token estimate (LTP-022). A failure after a Stop is a cancellation.
    /// </summary>
    private async Task<CallResult> CallOnceAsync(ModelRequest request, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return new CallResult(null, new LoopOutcome.Cancelled(), null);
        }
        var requestBytes = HistoryBytes.Of(request.Messages);
        if (_budget.Check(_estimator.Estimate(requestBytes)) is { } limit)
        {
            return new CallResult(null, new LoopOutcome.BudgetExceeded(limit), null);
        }
        Result<ModelResponse, ProviderError> result;
        try
        {
            result = await _backend.CompleteAsync(request, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new CallResult(null, new LoopOutcome.Cancelled(), null);
        }
        if (!result.IsSuccess)
        {
            return ct.IsCancellationRequested
                ? new CallResult(null, new LoopOutcome.Cancelled(), result.Error)
                : new CallResult(null, null, result.Error);
        }
        var response = result.Value;
        _budget.Add(response.Usage);
        if (response.Usage is { } usage)
        {
            _lastUsage = usage;
            _estimator.Anchor(usage.PromptTokens, requestBytes);
        }
        return new CallResult(response, null, null);
    }

    /// <summary>LTP-011: a client error (4xx except 429) while history holds images.</summary>
    private bool IsImageRefusal(ProviderError error) =>
        error is ProviderError.HttpStatus { StatusCode: >= 400 and < 500 and not 429 }
        && _history.Any(m => m.Parts.Any(p => p is ImagePart));

    /// <summary>LTP-011: images leave the history for the rest of the session; the note is emitted once.</summary>
    private void StripImages()
    {
        var first = _history.FindIndex(m => m.Parts.Any(p => p is ImagePart));
        var stripped = _history.Select(m => m.Parts.Any(p => p is ImagePart)
            ? m with { Parts = m.Parts.Where(p => p is not ImagePart).Append(new TextPart(LoopMessages.ImagesUnavailable)).ToList() }
            : m).ToList();
        Reshape(stripped, first, "images_refused");
        if (!_imagesRefused)
        {
            _imagesRefused = true;
            Emit(new LoopEvent.ImagesRefused());
        }
    }

    /// <summary>
    /// The session exhausted its steps or a detector stopped it. The Developer gets one extra no-tools
    /// call for a summary, with a fixed fallback (LTP-004); the Reviewer gets a forced-JSON verdict call,
    /// retried once on the base messages (LTP-005); the Architect ends as it is.
    /// </summary>
    private async Task<(LoopOutcome Outcome, string? Text)> ExhaustedAsync(ExhaustionReason reason, CancellationToken ct)
    {
        var exhausted = new LoopOutcome.Exhausted(reason);
        if (ct.IsCancellationRequested)
        {
            return (new LoopOutcome.Cancelled(), null);
        }
        switch (_options.Role)
        {
            case AgentRole.Developer:
                return await ExhaustedSummaryAsync(reason, ct).ConfigureAwait(false);
            case AgentRole.Reviewer:
                return await ExhaustedVerdictAsync(reason, ct).ConfigureAwait(false);
            default:
                return (exhausted, null);
        }
    }

    /// <summary>
    /// LTP-004: history compacted and trimmed first. A provider failure or an empty reply becomes the
    /// fixed summary, never an error. A Stop during the call ends as Cancelled (LTP-006) and a budget
    /// stop as BudgetExceeded (BLUEPRINT 4.1), the same as for the Reviewer.
    /// </summary>
    private async Task<(LoopOutcome Outcome, string? Text)> ExhaustedSummaryAsync(ExhaustionReason reason, CancellationToken ct)
    {
        if (HistoryTrimmer.Trim(_history, _options.Context) is { } trimmed)
        {
            Reshape(trimmed.History, PromptCacheKey.HeadCount(_history), "trim");
        }
        if (MicroCompactor.Compact(_history, _options.Context, _estimator.Estimate, _options.Context.CompactLowWatermarkTokens) is { } plan)
        {
            Reshape(plan.History.ToList(), plan.FirstChanged, "compaction");
        }
        var prompt = ChatMessage.User(LoopMessages.ExhaustedSummaryRequest(reason, _options.CriteriaTitle));
        var request = BaseRequest(_history.Append(prompt)) with { Tools = new([]) };
        var call = await CallOnceAsync(request, ct).ConfigureAwait(false);
        if (call.Stop is LoopOutcome.Cancelled or LoopOutcome.BudgetExceeded)
        {
            return (call.Stop, null);
        }
        _history.Add(prompt);
        var text = call.Response?.Message.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            text = LoopMessages.FallbackSummary;
            _history.Add(ChatMessage.Assistant(text));
        }
        else
        {
            _history.Add(call.Response!.Message);
        }
        return (new LoopOutcome.Exhausted(reason), text);
    }

    /// <summary>
    /// LTP-005: forced JSON, no tools. On failure, Stop is checked first; otherwise one retry with only
    /// the base messages (system + briefing), since some providers reject tool-call history without tools.
    /// </summary>
    private async Task<(LoopOutcome Outcome, string? Text)> ExhaustedVerdictAsync(ExhaustionReason reason, CancellationToken ct)
    {
        var prompt = ChatMessage.User(LoopMessages.ExhaustedVerdictRequest(reason));
        var first = await CallOnceAsync(VerdictRequest(_history, prompt), ct).ConfigureAwait(false);
        if (first.Response is null)
        {
            if (first.Stop is not null)
            {
                return (first.Stop, null);
            }
            var head = _history.Take(PromptCacheKey.HeadCount(_history));
            first = await CallOnceAsync(VerdictRequest(head, prompt), ct).ConfigureAwait(false);
            if (first.Response is null)
            {
                return (first.Stop ?? new LoopOutcome.ProviderFailed(first.Error!), null);
            }
        }
        _history.Add(prompt);
        _history.Add(first.Response.Message);
        return (new LoopOutcome.Exhausted(reason), OutputCap.Prefix(first.Response.Message.Text, VerdictCapBytes));
    }

    private ModelRequest VerdictRequest(IEnumerable<ChatMessage> messages, ChatMessage prompt) =>
        BaseRequest(messages.Append(prompt)) with { Tools = new([]), ResponseJson = true };
}
