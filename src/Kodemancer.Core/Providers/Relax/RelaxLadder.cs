using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers.Relax;

/// <summary>
/// The relax state of one call (PRV-025): which optional fields were dropped or downgraded. A step key
/// applies at most once per call, so the ladder never loops; steps learned earlier for the pair apply
/// from the start. An adapter's classifier calls <see cref="TryApply"/> on a 400 that names a field;
/// the attempt then ends and <see cref="TakePending"/> tells the call to resend at once, with no backoff.
/// Step keys are a stable step name (PRV-025's list, e.g. <c>effort</c>) optionally followed by
/// <c>:</c> and a stage (<c>thinking:off</c>); the notice carries the name.
/// A step is only learned for the pair (<see cref="RelaxLearned"/>) once the relaxed request is no longer refused:
/// <see cref="Learn"/> runs on the call's success, so a 400 that merely mentions a field name poisons nothing.
/// <see cref="Close"/> ends relaxing for the rest of the call (PRV-043: a 400 on a continuation is an error).
/// </summary>
public sealed class RelaxLadder
{
    private readonly HashSet<string> _applied = new(StringComparer.Ordinal);
    private readonly HashSet<string> _toLearn = new(StringComparer.Ordinal);
    private readonly RelaxLearned _learned;
    private readonly Action<TransportNotice>? _onNotice;
    private bool _pending;
    private bool _closed;
    private int? _maxTokensToLearn;

    public RelaxLadder(RelaxLearned learned, Action<TransportNotice>? onNotice)
    {
        ArgumentNullException.ThrowIfNull(learned);
        _learned = learned;
        _onNotice = onNotice;
        foreach (var step in learned.Steps)
        {
            _applied.Add(step);
        }
        MaxTokens = learned.MaxTokens;
    }

    /// <summary>The step keys in force for this call, learned ones included.</summary>
    public IReadOnlySet<string> Applied => _applied;

    /// <summary>PRV-038: the output limit lowered by this call's reduction or a learned one; null when none.</summary>
    public int? MaxTokens { get; private set; }

    public bool Has(string stepKey) => _applied.Contains(stepKey);

    /// <summary>True once <see cref="Close"/> ran: nothing relaxes any more in this call.</summary>
    public bool IsClosed => _closed;

    /// <summary>
    /// Applies <paramref name="stepKey"/> once; false when it already applied (no loop) or the ladder is closed.
    /// A remembered step is only pending: <see cref="Learn"/> stores it once the call succeeds.
    /// </summary>
    public bool TryApply(string stepKey, bool remember = true)
    {
        if (_closed || !_applied.Add(stepKey))
        {
            return false;
        }
        if (remember)
        {
            _toLearn.Add(stepKey);
        }
        _pending = true;
        _onNotice?.Invoke(new TransportNotice.Relaxed(StepName(stepKey)));
        return true;
    }

    /// <summary>PRV-038: one reduction per call; a cited value is remembered, the 8192 fallback is not.</summary>
    public bool TryReduceMaxTokens(int value, bool remember)
    {
        if (!TryApply(RelaxSteps.MaxTokens, remember: false))
        {
            return false;
        }
        MaxTokens = value;
        if (remember)
        {
            _maxTokensToLearn = value;
        }
        return true;
    }

    /// <summary>
    /// The relaxed request was accepted: the steps applied in this call (and a cited PRV-038 limit) become
    /// the pair's learned state. Steps that never led to an accepted request are never learned.
    /// </summary>
    public void Learn()
    {
        foreach (var step in _toLearn)
        {
            _learned.Remember(step);
        }
        _toLearn.Clear();
        if (_maxTokensToLearn is { } value)
        {
            _learned.RememberMaxTokens(value);
            _maxTokensToLearn = null;
        }
    }

    /// <summary>PRV-043: stops relaxing; the state already in force keeps shaping later requests of the call.</summary>
    public void Close()
    {
        _closed = true;
        _pending = false;
    }

    /// <summary>True once after a step applied: the call resends immediately with the relaxed body.</summary>
    public bool TakePending()
    {
        var pending = _pending;
        _pending = false;
        return pending;
    }

    public static string StepName(string stepKey)
    {
        var colon = stepKey.IndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? stepKey : stepKey[..colon];
    }
}

/// <summary>PRV-025: the stable step names (plus the stage suffixes this code uses).</summary>
public static class RelaxSteps
{
    public const string CacheKey = "cache_key";
    public const string WebSearch = "web_search";
    public const string WebSearchOff = "web_search:off";
    public const string ReasoningSummary = "reasoning_summary";
    public const string ReasoningInclude = "reasoning_include";
    public const string StreamUsage = "stream_usage";
    public const string Stream = "stream";
    public const string Effort = "effort";
    public const string Thinking = "thinking";
    public const string ThinkingOff = "thinking:off";
    public const string ThinkingDisplay = "thinking_display";
    public const string ThinkingSummary = "thinking_summary";
    public const string MaxTokens = "max_tokens";
}
