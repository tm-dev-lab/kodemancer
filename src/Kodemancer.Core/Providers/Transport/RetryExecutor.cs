using Kodemancer.Core.Models;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>
/// Runs attempts under <see cref="RetryPolicy"/>, waiting through the injected <see cref="TimeProvider"/>
/// (PRV-013 to PRV-018). Every wait observes cancellation: a cancelled wait returns the failure that
/// caused it and sends nothing more (PRV-068). Cancellation during an attempt propagates as usual.
/// </summary>
public sealed class RetryExecutor
{
    private readonly TransportOptions _options;
    private readonly TimeProvider _time;

    public RetryExecutor(TransportOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        _options = options;
        _time = time;
    }

    /// <param name="attempt">Runs attempt number n (1-based); returns the value or the classified failure.</param>
    /// <param name="onNotice">Receives retry and throttle notices; may be null.</param>
    public async Task<Result<T, ProviderError>> RunAsync<T>(
        Func<int, CancellationToken, Task<Result<T, AttemptFailure>>> attempt,
        Action<TransportNotice>? onNotice,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        var policy = new RetryPolicy(_options);
        for (var n = 1; ; n++)
        {
            var outcome = await attempt(n, cancellationToken).ConfigureAwait(false);
            if (outcome.TryGetValue(out var value))
            {
                return Result.Ok<T, ProviderError>(value);
            }
            switch (policy.Next(outcome.Error))
            {
                case RetryDecision.GiveUp giveUp:
                    return Result.Fail<T, ProviderError>(giveUp.Error);
                case RetryDecision.Wait wait:
                    if (!await WaitAsync(wait, onNotice, cancellationToken).ConfigureAwait(false))
                    {
                        return Result.Fail<T, ProviderError>(wait.Cause);
                    }
                    break;
            }
        }
    }

    private async Task<bool> WaitAsync(RetryDecision.Wait wait, Action<TransportNotice>? onNotice, CancellationToken cancellationToken)
    {
        switch (wait.Class)
        {
            case FailureClass.BadResponse:
                var reason = wait.Cause is ProviderError.BadResponse bad ? bad.Kind.ToCode() : "bad_response";
                onNotice?.Invoke(new TransportNotice.Retry(reason, wait.Attempt, wait.Total));
                return await DelayAsync(wait.Delay, cancellationToken).ConfigureAwait(false);
            case FailureClass.Throttle:
                return await ThrottleWaitAsync(wait, onNotice, cancellationToken).ConfigureAwait(false);
            default:
                return await DelayAsync(wait.Delay, cancellationToken).ConfigureAwait(false);
        }
    }

    // PRV-018: steps of at most 15 s, each announced with the remaining seconds rounded up.
    private async Task<bool> ThrottleWaitAsync(RetryDecision.Wait wait, Action<TransportNotice>? onNotice, CancellationToken cancellationToken)
    {
        var label = ThrottleLabel(wait.Cause);
        var remaining = wait.Delay;
        do
        {
            onNotice?.Invoke(new TransportNotice.ThrottleWait(label, (int)Math.Ceiling(remaining.TotalSeconds), wait.Attempt, wait.Total));
            var step = remaining < _options.ThrottleNoticeStep ? remaining : _options.ThrottleNoticeStep;
            if (!await DelayAsync(step, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
            remaining -= step;
        }
        while (remaining > TimeSpan.Zero);
        return true;
    }

    /// <summary>PRV-018: the sanitized provider code, or <c>HTTP 429</c>.</summary>
    public static string ThrottleLabel(ProviderError error) => error switch
    {
        ProviderError.BadResponse { Code: { } code } => code.Value,
        ProviderError.HttpStatus { Code: { } code } => code.Value,
        ProviderError.HttpStatus { StatusCode: var status } => $"HTTP {status}",
        _ => BadResponseKind.Throttled.ToCode(),
    };

    private async Task<bool> DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        if (delay <= TimeSpan.Zero)
        {
            return true;
        }
        try
        {
            await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false; // PRV-068: the caller returns the failure that caused the wait.
        }
    }
}
