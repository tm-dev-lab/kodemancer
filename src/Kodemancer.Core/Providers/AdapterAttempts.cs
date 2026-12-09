using System.Net.Http.Headers;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;
using Attempt = Kodemancer.Core.Models.Result<
    Kodemancer.Core.Models.Result<Kodemancer.Core.Models.ModelResponse, Kodemancer.Core.Models.ProviderError>,
    Kodemancer.Core.Providers.Transport.AttemptFailure>;

namespace Kodemancer.Core.Providers;

/// <summary>
/// The attempt plumbing every HTTP adapter shares (M1-08, reused by M1-09..M1-11): pacer reservation
/// and observation (PRV-020, PRV-021), failure classification with overflow mapping (PRV-013,
/// PRV-023, PRV-027), terminal values the retry executor never retries, and cut diagnosis (PRV-056).
/// An attempt's value is itself a result: a failure that must not be retried travels as the value.
/// </summary>
internal static class AdapterAttempts
{
    /// <summary>PRV-020: reserve a slot; a cancelled pace wait never sends and throws as a Stop (PRV-068).</summary>
    public static async Task<PaceTicket> ReserveAsync(RateLimitPacer pacer, long estimate, Action<TransportNotice>? onNotice, CancellationToken ct)
    {
        var reservation = await pacer.ReserveAsync(estimate, onNotice, ct).ConfigureAwait(false);
        if (reservation is PaceReservation.Granted granted)
        {
            return granted.Ticket;
        }
        ct.ThrowIfCancellationRequested();
        throw new OperationCanceledException("The pace wait stopped without a cancellation request.");
    }

    /// <summary>PRV-021: quota headers are read from every response.</summary>
    public static void Observe(RateLimitPacer pacer, HttpResponseHeaders headers, TimeProvider time) =>
        pacer.Observe(QuotaHeaders.Parse(headers, time.GetUtcNow()));

    /// <summary>A non-success status: classified (PRV-013, PRV-023), overflow mapped (PRV-027), throttles taught (PRV-021).</summary>
    public static Attempt HttpFailure(
        RateLimitPacer pacer, int status, HttpResponseHeaders headers, ReadOnlySpan<byte> body, ConnectionKind kind, TimeProvider time)
    {
        var failure = ErrorClassifier.ClassifyHttp(status, headers, body, kind, time.GetUtcNow());
        var error = ContextOverflowWording.ForHttp(failure.Error, ErrorFields.FromBody(body));
        if (ContextOverflowWording.IsOverflow(error))
        {
            return Terminal(error);
        }
        if (RetryPolicy.Classify(error) == FailureClass.Throttle)
        {
            pacer.ObserveThrottle();
        }
        return failure with { Error = error };
    }

    /// <summary>The parsed outcome of an attempt: success corrects the pacer's estimate with real usage (PRV-020).</summary>
    public static Attempt Settle(RateLimitPacer pacer, PaceTicket ticket, Result<ModelResponse, ProviderError> parsed, bool deliveredOutput)
    {
        if (parsed.TryGetValue(out var response))
        {
            if (response.Usage is { } usage)
            {
                ticket.Complete((long)usage.PromptTokens + usage.CompletionTokens);
            }
            return Result.Ok<Result<ModelResponse, ProviderError>, AttemptFailure>(parsed);
        }
        return BodyFailure(pacer, parsed.Error, deliveredOutput);
    }

    /// <summary>A bad 200 body or stream error: overflow and limits stop at once; throttles teach the pace.</summary>
    public static Attempt BodyFailure(RateLimitPacer pacer, ProviderError error, bool deliveredOutput)
    {
        if (ContextOverflowWording.IsOverflow(error) || error is ProviderError.Limit)
        {
            return Terminal(error); // PRV-027 overflow and PRV-023 limits are never retried.
        }
        if (RetryPolicy.Classify(error) == FailureClass.Throttle)
        {
            pacer.ObserveThrottle();
        }
        return new AttemptFailure(error, DeliveredOutput: deliveredOutput);
    }

    /// <summary>PRV-056: the diagnosis goes out before the error propagates; reported usage is kept (PRV-066).</summary>
    public static Attempt Cut(RateLimitPacer pacer, StreamCutTracker tracker, ProviderError error, Action<CutDiagnosis>? onCut)
    {
        if (tracker.Diagnose(error) is { } diagnosis)
        {
            onCut?.Invoke(diagnosis);
        }
        return BodyFailure(pacer, error, tracker.DeliveredOutput);
    }

    /// <summary>A failure that must not be retried, carried as the attempt's value so the executor stops.</summary>
    public static Attempt Terminal(ProviderError error) =>
        Result.Ok<Result<ModelResponse, ProviderError>, AttemptFailure>(Result.Fail<ModelResponse, ProviderError>(error));

    /// <summary>
    /// PRV-025: runs the call under the retry executor; when an attempt ended on a 400 the ladder relaxed,
    /// the call resends at once with the relaxed body (no backoff). Bounded: each step applies once per call.
    /// Only a success teaches the pair the steps applied (<see cref="Relax.RelaxLadder.Learn"/>).
    /// </summary>
    public static async Task<Result<ModelResponse, ProviderError>> RunRelaxingAsync(
        RetryExecutor retry, Action<TransportNotice>? onNotice, Relax.RelaxLadder ladder,
        Func<int, CancellationToken, Task<Attempt>> attempt, CancellationToken ct)
    {
        while (true)
        {
            var outcome = await retry.RunAsync(attempt, onNotice, ct).ConfigureAwait(false);
            var result = Unwrap(outcome);
            if (result.IsSuccess)
            {
                ladder.Learn();
                return result;
            }
            if (!ladder.TakePending())
            {
                return result;
            }
        }
    }

    /// <summary>A 400 the ladder relaxed: the attempt ends without retry so the call resends relaxed.</summary>
    public static Attempt Relaxed(Attempt failure) => failure.IsSuccess ? failure : Terminal(failure.Error.Error);

    public static Result<ModelResponse, ProviderError> Unwrap(Result<Result<ModelResponse, ProviderError>, ProviderError> outcome) =>
        outcome.TryGetValue(out var inner) ? inner : outcome.Error;

    /// <summary>Feeds a delta to the cut tracker: text and reasoning are delivered output, call fragments are not (PRV-055).</summary>
    public static void Track(StreamCutTracker tracker, StreamEvent delta)
    {
        switch (delta)
        {
            case StreamEvent.TextDelta text:
                tracker.OnGenerated(text.Text, visible: true);
                break;
            case StreamEvent.ReasoningDelta reasoning:
                tracker.OnGenerated(reasoning.Text, visible: true);
                break;
            case StreamEvent.ToolCallDelta call:
                tracker.OnGenerated(call.ArgumentsFragment, visible: false);
                break;
            case StreamEvent.UsageReported usage:
                tracker.OnUsage(usage.Usage);
                break;
            default:
                break;
        }
    }
}
