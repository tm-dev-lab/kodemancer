using System.Collections.Concurrent;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>The outcome of <see cref="RateLimitPacer.ReserveAsync"/>.</summary>
public abstract record PaceReservation
{
    private protected PaceReservation()
    {
    }

    public sealed record Granted(PaceTicket Ticket) : PaceReservation;

    /// <summary>
    /// PRV-068: cancelled during the pace wait. The request MUST NOT be sent; the slot is already
    /// released. The caller ends the call with a non-retried "pace stopped" outcome.
    /// </summary>
    public sealed record Stopped : PaceReservation;
}

/// <summary>
/// A reserved slot in the pacer window. Call <see cref="MarkSent"/> when the request goes out and
/// <see cref="Complete"/> with the reported usage; disposing an unsent ticket gives the slot back (PRV-020).
/// </summary>
public sealed class PaceTicket : IDisposable
{
    private readonly RateLimitPacer _pacer;
    private readonly PaceEntry _entry;
    private bool _sent;

    internal PaceTicket(RateLimitPacer pacer, PaceEntry entry)
    {
        _pacer = pacer;
        _entry = entry;
    }

    /// <summary>How long the request waited for its slot.</summary>
    public TimeSpan Waited { get; init; }

    public void MarkSent() => _sent = true;

    /// <summary>PRV-020: the actual usage (prompt + completion) replaces the estimate.</summary>
    public void Complete(long actualTokens) => _pacer.Correct(_entry, actualTokens);

    public void Dispose()
    {
        if (!_sent)
        {
            _pacer.Release(_entry);
        }
    }
}

internal sealed class PaceEntry(DateTimeOffset at, long tokens)
{
    public DateTimeOffset At { get; } = at;

    public long Tokens { get; set; } = tokens;
}

/// <summary>
/// Process-wide pacing per (connection id, model) with limits learned only from observation
/// (PRV-020, PRV-021). With no signal there is never a wait. Requests reserve their slot under a
/// lock in arrival order and wait outside it, so concurrent requests never exceed a ceiling.
/// </summary>
public sealed class RateLimitPacer
{
    private readonly TransportOptions _options;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly List<PaceEntry> _entries = [];
    private readonly LearnedCeilings _learned;
    private long? _remainingRequests;
    private long? _remainingTokens;
    private DateTimeOffset? _requestsResetAt;
    private DateTimeOffset? _tokensResetAt;
    private long? _limitRequests;
    private long? _limitTokens;

    public RateLimitPacer(TransportOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        _options = options;
        _time = time;
        _learned = new LearnedCeilings(options);
        OutputCeiling = new OutputTokenCeiling(options);
    }

    /// <summary>PRV-022: the output-token ceiling of this (connection, model) pair.</summary>
    public OutputTokenCeiling OutputCeiling { get; }

    /// <summary>Effective request ceiling now: the smaller of header limit and learned ceiling (PRV-021).</summary>
    public long? RequestCeiling
    {
        get
        {
            lock (_gate)
            {
                return Min(_limitRequests, _learned.Current(_time.GetUtcNow())?.Requests);
            }
        }
    }

    /// <summary>Effective token ceiling now (PRV-021).</summary>
    public long? TokenCeiling
    {
        get
        {
            lock (_gate)
            {
                return Min(_limitTokens, _learned.Current(_time.GetUtcNow())?.Tokens);
            }
        }
    }

    /// <summary>
    /// Reserves a slot for a request costing <paramref name="estimatedTokens"/> and waits for it.
    /// A header-derived wait is capped at 60 s; queueing behind the ceiling is not, because the
    /// ceiling is never exceeded. Waits over 1 s send notices, refreshed every 15 s. Cancelling the
    /// wait releases the slot.
    /// </summary>
    public async Task<PaceReservation> ReserveAsync(long estimatedTokens, Action<TransportNotice>? onNotice, CancellationToken cancellationToken)
    {
        PaceEntry entry;
        TimeSpan wait;
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            var at = SlotTime(now, estimatedTokens);
            entry = new PaceEntry(at, estimatedTokens);
            _entries.Add(entry);
            wait = at - now;
        }
        if (wait > TimeSpan.Zero && !await WaitWithNoticesAsync(wait, onNotice, cancellationToken).ConfigureAwait(false))
        {
            Release(entry);
            return new PaceReservation.Stopped();
        }
        return new PaceReservation.Granted(new PaceTicket(this, entry) { Waited = wait > TimeSpan.Zero ? wait : TimeSpan.Zero });
    }

    // PRV-018/PRV-020: waits over the threshold are announced, and long ones (a queue can exceed the
    // 60 s cap) are refreshed every notice step with the remaining seconds, like throttle waits.
    private async Task<bool> WaitWithNoticesAsync(TimeSpan wait, Action<TransportNotice>? onNotice, CancellationToken cancellationToken)
    {
        var announce = wait > _options.PaceNoticeThreshold;
        var remaining = wait;
        while (remaining > TimeSpan.Zero)
        {
            if (announce)
            {
                onNotice?.Invoke(new TransportNotice.PaceWait((int)Math.Ceiling(remaining.TotalSeconds)));
            }
            var step = announce && remaining > _options.ThrottleNoticeStep ? _options.ThrottleNoticeStep : remaining;
            try
            {
                await Task.Delay(step, _time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return false; // PRV-068: the request is never sent.
            }
            remaining -= step;
        }
        return true;
    }

    /// <summary>Takes in the quota headers of any response (PRV-021).</summary>
    public void Observe(QuotaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            if (snapshot.RemainingRequests is not null)
            {
                (_remainingRequests, _requestsResetAt) = (snapshot.RemainingRequests, snapshot.RequestsResetAt);
            }
            if (snapshot.RemainingTokens is not null)
            {
                (_remainingTokens, _tokensResetAt) = (snapshot.RemainingTokens, snapshot.TokensResetAt);
            }
            _limitRequests = snapshot.LimitRequests ?? _limitRequests;
            _limitTokens = snapshot.LimitTokens ?? _limitTokens;
        }
        if (snapshot.OutputTokensLimit is { } output)
        {
            OutputCeiling.ObserveHeaderLimit(output);
        }
    }

    /// <summary>
    /// PRV-021: an HTTP 429 or a <c>throttled</c> bad response teaches ceilings of 70% of the last
    /// window. Account limits (PRV-023) must never be reported here.
    /// </summary>
    public void ObserveThrottle()
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            var sent = _entries.Where(e => e.At > now - _options.PaceWindow && e.At <= now).ToList();
            _learned.Learn(now, sent.Count, sent.Sum(e => e.Tokens));
        }
    }

    /// <summary>PRV-020: an internal resend (400 relax ladder) counts as one more request with 0 tokens and no wait.</summary>
    public void RecordResend()
    {
        lock (_gate)
        {
            _entries.Add(new PaceEntry(_time.GetUtcNow(), 0));
        }
    }

    internal void Release(PaceEntry entry)
    {
        lock (_gate)
        {
            _entries.Remove(entry);
        }
    }

    internal void Correct(PaceEntry entry, long actualTokens)
    {
        lock (_gate)
        {
            entry.Tokens = Math.Max(0, actualTokens);
        }
    }

    // Under the lock. The earliest time, not before any earlier reservation, at which the request fits.
    private DateTimeOffset SlotTime(DateTimeOffset now, long estimate)
    {
        _entries.RemoveAll(e => e.At <= now - _options.PaceWindow);
        var at = _entries.Count == 0 ? now : Max(now, _entries.Max(e => e.At));
        at = HeaderGate(now, at, estimate);
        var learned = _learned.Current(now);
        var requestCeiling = Min(_limitRequests, learned?.Requests);
        var tokenCeiling = Min(_limitTokens, learned?.Tokens);
        if (requestCeiling is not null || tokenCeiling is not null)
        {
            var candidates = _entries.Select(e => e.At + _options.PaceWindow).Where(c => c > at).Order().Prepend(at);
            foreach (var candidate in candidates)
            {
                at = candidate;
                var window = _entries.Where(e => e.At > candidate - _options.PaceWindow).ToList();
                var fits = window.Count == 0 // an empty window always admits (PRV-021)
                    || ((requestCeiling is null || window.Count + 1 <= requestCeiling)
                        && (tokenCeiling is null || window.Sum(e => e.Tokens) + estimate <= tokenCeiling));
                if (fits)
                {
                    break;
                }
            }
        }
        // No cap here: the ceiling wins over the wait cap, so a long queue waits as long as it must
        // (orchestrator decision, M1-02 F-01). The cap bounds single header-derived waits only.
        return at;
    }

    // PRV-021: remaining requests <= 1 or remaining tokens below the estimate waits for the reset,
    // at most PaceWaitCap from now (sanity cap against hostile or stale reset values).
    private DateTimeOffset HeaderGate(DateTimeOffset now, DateTimeOffset at, long estimate)
    {
        var cap = now + _options.PaceWaitCap;
        if (_requestsResetAt is { } requestsReset && requestsReset <= at)
        {
            (_remainingRequests, _requestsResetAt) = (null, null);
        }
        if (_tokensResetAt is { } tokensReset && tokensReset <= at)
        {
            (_remainingTokens, _tokensResetAt) = (null, null);
        }
        if (_remainingRequests <= 1 && _requestsResetAt is { } r)
        {
            at = Max(at, r < cap ? r : cap);
            (_remainingRequests, _requestsResetAt) = (null, null);
        }
        else if (_remainingRequests is not null)
        {
            _remainingRequests--;
        }
        if (_remainingTokens < estimate && _tokensResetAt is { } t)
        {
            at = Max(at, t < cap ? t : cap);
            (_remainingTokens, _tokensResetAt) = (null, null);
        }
        else if (_remainingTokens is not null)
        {
            _remainingTokens -= estimate;
        }
        return at;
    }

    private static long? Min(long? a, long? b) => a is null ? b : b is null ? a : Math.Min(a.Value, b.Value);

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}

/// <summary>The process-wide pacers, one per (connection id, model) (PRV-020).</summary>
public sealed class PacerRegistry
{
    private readonly ConcurrentDictionary<(string ConnectionId, string Model), RateLimitPacer> _pacers = new();
    private readonly TransportOptions _options;
    private readonly TimeProvider _time;

    public PacerRegistry(TransportOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        _options = options;
        _time = time;
    }

    /// <summary>The one registry of the process, shared by every client of every connection.</summary>
    public static PacerRegistry Shared { get; } = new(TransportOptions.Default, TimeProvider.System);

    public RateLimitPacer For(string connectionId, string model) =>
        _pacers.GetOrAdd((connectionId, model), _ => new RateLimitPacer(_options, _time));
}
