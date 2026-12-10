using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Core.Agents;

/// <summary>Context management before each request (LTP-022..LTP-028, LTP-035..LTP-037).</summary>
public sealed partial class AgentLoop
{
    /// <summary>LTP-035: consecutive summary failures that open the breaker.</summary>
    public const int SummaryBreakerAt = 3;

    private readonly long _summaryThreshold;
    private long _nextCompactAt;
    private long _nextSummaryAt;
    private int _summaryFailures;
    private int? _heldReasoning;
    private Usage? _lastUsage;

    /// <summary>Trim, then micro-compaction, then the summary when compaction was not enough. Returns an outcome only to interrupt.</summary>
    private async Task<LoopOutcome?> PrepareContextAsync(CancellationToken ct)
    {
        if (HistoryTrimmer.Trim(_history, _options.Context) is { } trimmed)
        {
            var head = PromptCacheKey.HeadCount(_history);
            Reshape(trimmed.History, head, "trim");
            Emit(new LoopEvent.Trimmed(trimmed.Dropped));
        }
        var estimate = _estimator.Estimate(_history);
        if (estimate > Math.Max(_nextCompactAt, _options.Context.CompactAtTokens))
        {
            CompactStep(estimate);
        }
        estimate = _estimator.Estimate(_history);
        if (SummaryAllowed && estimate > Math.Max(_summaryThreshold, _nextSummaryAt))
        {
            var (_, stop) = await SummarizeAsync(reactive: false, ct).ConfigureAwait(false);
            return stop;
        }
        return null;
    }

    /// <summary>LTP-035: the Architect conversation has no summary policy; three failures open the breaker.</summary>
    private bool SummaryAllowed => _options.Role != AgentRole.Architect && _summaryFailures < SummaryBreakerAt;

    /// <summary>LTP-023 with the LTP-026 price check (skipped when the estimate passed the summary threshold).</summary>
    private void CompactStep(long estimate)
    {
        var policy = _options.Context;
        var plan = MicroCompactor.Compact(_history, policy, _estimator.Estimate, policy.CompactLowWatermarkTokens);
        var forced = estimate > _summaryThreshold;
        if (plan is not null && !forced && Refusal(plan, estimate) is { } refused)
        {
            Emit(refused); // LTP-026: the step does not advance, so the next step tries again
            return;
        }
        if (plan is not null)
        {
            var reminderWasLast = LastIsReminder();
            Reshape(plan.History.ToList(), plan.FirstChanged, "compaction");
            Emit(new LoopEvent.Compacted(plan.Items, plan.RemovedBytes / 4, _estimator.Estimate(_history)));
            if (!reminderWasLast)
            {
                AddReminder(); // LTP-021 (b): right after a compaction
            }
        }
        _nextCompactAt = _estimator.Estimate(_history) + policy.CompactLowWatermarkTokens;
    }

    /// <summary>LTP-026: refuse when the session is ending or, with known cache prices, when it does not pay.</summary>
    private LoopEvent.CompactionRefused? Refusal(CompactionPlan plan, long estimate)
    {
        var removed = plan.RemovedBytes / 4;
        var invalidated = HistoryBytes.Of(_history.Skip(plan.FirstChanged)) / 4;
        var lastAssistant = _history.FindLast(m => m.Role == MessageRole.Assistant);
        if (lastAssistant is not null && lastAssistant.ToolCalls.Count == 0)
        {
            return new LoopEvent.CompactionRefused(removed, invalidated, 0, "session_ending");
        }
        if (_options.CachePrices is not { } prices)
        {
            return null;
        }
        var horizon = CompactionCost.Horizon(_max - _steps, _steps, estimate, _summaryThreshold, _estimator.GrowthPerCall);
        var cold = _lastUsage is null || (_lastUsage.CachedTokens == 0 && (_lastUsage.CacheWriteTokens ?? 0) == 0);
        return CompactionCost.Pays(removed, invalidated, horizon, prices, cold)
            ? null
            : new LoopEvent.CompactionRefused(removed, invalidated, horizon, "cost");
    }

    /// <summary>
    /// LTP-035..LTP-038: asks the role's own model for a state snapshot (no tools) and rebuilds the
    /// history from it. Any failure keeps the history unchanged. Returns whether it worked, and an
    /// outcome when the session must stop (Stop, budget).
    /// </summary>
    private async Task<(bool Ok, LoopOutcome? Stop)> SummarizeAsync(bool reactive, CancellationToken ct)
    {
        if (!SummaryAllowed)
        {
            return (false, null);
        }
        var input = _history;
        if (reactive)
        {
            // LTP-038: the summary input is pre-compacted (every old output becomes a note) so it fits.
            var all = MicroCompactor.Compact(_history, _options.Context, _ => long.MaxValue, 0, keepRecent: 0);
            input = all?.History.ToList() ?? _history;
        }
        var messages = input.Append(ChatMessage.User(StateSnapshot.Request)).ToList();
        var request = BaseRequest(messages) with { Tools = new([]) };
        var call = await CallOnceAsync(request, ct).ConfigureAwait(false);
        if (call.Stop is LoopOutcome.Cancelled or LoopOutcome.BudgetExceeded)
        {
            return (false, call.Stop);
        }
        string? reason = null;
        List<ChatMessage>? rebuilt = null;
        if (call.Response is null)
        {
            reason = "provider";
        }
        else if (StateSnapshot.Parse(call.Response) is { IsSuccess: false } bad)
        {
            reason = bad.Error.Reason;
        }
        else
        {
            var snapshot = StateSnapshot.Parse(call.Response).Value;
            var files = StateSnapshot.TouchedFiles(_touched, _context.Sandbox);
            rebuilt = StateSnapshot.Rebuild(_history, snapshot, files, ReminderText());
            if (HistoryBytes.Of(rebuilt) >= HistoryBytes.Of(_history))
            {
                reason = "larger";
            }
        }
        if (reason is not null || rebuilt is null)
        {
            _summaryFailures++;
            Emit(new LoopEvent.SummaryFailed(reason ?? "provider", _summaryFailures >= SummaryBreakerAt));
            return (false, null);
        }
        _summaryFailures = 0;
        Reshape(rebuilt, PromptCacheKey.HeadCount(_history), "summary");
        _reread?.Reset(); // LTP-029: the cache resets after a summary
        var after = _estimator.Estimate(_history);
        _nextSummaryAt = after + (_summaryThreshold / 2);
        _nextCompactAt = after + _options.Context.CompactLowWatermarkTokens;
        Emit(new LoopEvent.Summarized(reactive, after));
        return (true, null);
    }

    /// <summary>Replaces the history from <paramref name="first"/> on: releases signed reasoning (LTP-027) and declares the prefix change (LTP-030).</summary>
    private void Reshape(List<ChatMessage> history, int first, string reason)
    {
        _history = history;
        _heldReasoning = ReasoningRelease.Apply(_history, first);
        _estimator.Reshaped();
        Emit(new LoopEvent.PrefixChanged(first, reason));
    }

    /// <summary>LTP-027: the held turn loses its reasoning once a newer assistant turn exists.</summary>
    private void ReleaseHeldReasoning()
    {
        if (_heldReasoning is not { } index)
        {
            return;
        }
        _heldReasoning = null;
        if (index < _history.Count && _history[index] is { Role: MessageRole.Assistant } held && held.ProviderItems.Count > 0)
        {
            _history[index] = ReasoningRelease.Strip(held);
            _estimator.Reshaped();
            Emit(new LoopEvent.PrefixChanged(index, "reasoning_release"));
        }
    }
}
