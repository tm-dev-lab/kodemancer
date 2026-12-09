using Kodemancer.Core.Models;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>Which schedule a failure follows (PRV-013, PRV-016, PRV-017).</summary>
public enum FailureClass
{
    /// <summary>Transport, timeout, HTTP 500/502/503/504/529: waits 2, 8, 30 s.</summary>
    Transient,

    /// <summary>HTTP 429 and bad-response <c>throttled</c>: waits 5, 15, 30, 60, 60, 60 s.</summary>
    Throttle,

    /// <summary>Retryable bad responses: up to 2 retries at 2 and 8 s, even after deltas.</summary>
    BadResponse,

    /// <summary>Never retried: other HTTP statuses, config errors, limits, too_large, unsupported_status.</summary>
    Final,
}

/// <summary>What to do after a failed attempt.</summary>
public abstract record RetryDecision
{
    private protected RetryDecision()
    {
    }

    /// <summary>Wait <paramref name="Delay"/>, then retry. <paramref name="Cause"/> is returned if the wait is cancelled (PRV-068).</summary>
    public sealed record Wait(TimeSpan Delay, FailureClass Class, int Attempt, int Total, ProviderError Cause) : RetryDecision;

    public sealed record GiveUp(ProviderError Error) : RetryDecision;
}

/// <summary>
/// The retry rules of one call as a pure state machine (PRV-013 to PRV-017). Each schedule keeps
/// its own counter. Create one per call; it is not thread-safe.
/// </summary>
public sealed class RetryPolicy
{
    private readonly TransportOptions _options;
    private int _transient;
    private int _badResponse;
    private int _throttle;
    private ProviderError? _firstTransient;
    private ProviderError? _lastThrottle;

    public RetryPolicy(TransportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    /// <summary>PRV-013, PRV-016, PRV-017: the schedule of an error, ignoring delivered output.</summary>
    public static FailureClass Classify(ProviderError error) => error switch
    {
        ProviderError.Timeout or ProviderError.ConnectFailed => FailureClass.Transient,
        ProviderError.HttpStatus { StatusCode: 429 } => FailureClass.Throttle,
        ProviderError.HttpStatus { StatusCode: 500 or 502 or 503 or 504 or 529 } => FailureClass.Transient,
        ProviderError.BadResponse { Kind: BadResponseKind.Throttled } => FailureClass.Throttle,
        ProviderError.BadResponse { Kind: BadResponseKind.ProviderError or BadResponseKind.Incomplete or BadResponseKind.Empty
            or BadResponseKind.NoFinal or BadResponseKind.InvalidJson or BadResponseKind.Transport } => FailureClass.BadResponse,
        _ => FailureClass.Final,
    };

    public RetryDecision Next(AttemptFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        var error = failure.Error;
        var kind = Classify(error);
        if (failure.DeliveredOutput && kind == FailureClass.Transient)
        {
            // PRV-015: after visible output a timeout or 5xx surfaces; only a dropped connection is
            // resent, as bad-response transport on the bad-response schedule.
            if (error is not ProviderError.ConnectFailed)
            {
                return new RetryDecision.GiveUp(error);
            }
            error = new ProviderError.BadResponse(BadResponseKind.Transport);
            kind = FailureClass.BadResponse;
        }
        return kind switch
        {
            FailureClass.Transient => NextTransient(error, failure.RetryAfter),
            FailureClass.Throttle => NextThrottle(error, failure.RetryAfter),
            FailureClass.BadResponse => NextBadResponse(error),
            _ => new RetryDecision.GiveUp(error),
        };
    }

    private RetryDecision NextTransient(ProviderError error, TimeSpan? retryAfter)
    {
        _firstTransient ??= error;
        var schedule = _options.TransientDelays;
        if (_transient >= schedule.Count)
        {
            // PRV-014: the first failure is returned, unless an earlier throttle is more informative.
            return new RetryDecision.GiveUp(_lastThrottle ?? _firstTransient);
        }
        var delay = Wait(schedule[_transient], retryAfter, _options.TransientRetryAfterCap);
        _transient++;
        return new RetryDecision.Wait(delay, FailureClass.Transient, _transient, schedule.Count, error);
    }

    private RetryDecision NextThrottle(ProviderError error, TimeSpan? retryAfter)
    {
        _lastThrottle = error;
        var schedule = _options.ThrottleDelays;
        if (_throttle >= schedule.Count)
        {
            return new RetryDecision.GiveUp(error); // PRV-017: the last failure.
        }
        var delay = Wait(schedule[_throttle], retryAfter, _options.ThrottleRetryAfterCap);
        _throttle++;
        return new RetryDecision.Wait(delay, FailureClass.Throttle, _throttle, schedule.Count, error);
    }

    private RetryDecision NextBadResponse(ProviderError error)
    {
        var total = _options.BadResponseRetries;
        if (_badResponse >= total)
        {
            return new RetryDecision.GiveUp(error); // PRV-016: the last failure.
        }
        var schedule = _options.TransientDelays;
        var delay = schedule.Count == 0 ? TimeSpan.Zero : schedule[Math.Min(_badResponse, schedule.Count - 1)];
        _badResponse++;
        return new RetryDecision.Wait(delay, FailureClass.BadResponse, _badResponse, total, error);
    }

    // PRV-014, PRV-017: a server wait replaces the scheduled one, capped.
    private static TimeSpan Wait(TimeSpan scheduled, TimeSpan? retryAfter, TimeSpan cap) =>
        retryAfter is { } server ? (server > cap ? cap : server) : scheduled;
}
