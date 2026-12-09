using System.Runtime.CompilerServices;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;
using Attempt = Kodemancer.Core.Models.Result<
    Kodemancer.Core.Models.Result<Kodemancer.Core.Models.ModelResponse, Kodemancer.Core.Models.ProviderError>,
    Kodemancer.Core.Providers.Transport.AttemptFailure>;

namespace Kodemancer.Core.Providers.Gemini;

/// <summary>Streaming path (PRV-052..PRV-056).</summary>
public sealed partial class GeminiBackend
{
    /// <summary>
    /// Streams deltas and ends with one Completed or Failed whose response equals
    /// <see cref="CompleteAsync"/>'s (PRV-001). Retries run under the same executor; when an earlier
    /// attempt already emitted deltas, <see cref="StreamEvent.Retrying"/> comes first (PRV-016).
    /// </summary>
    public async IAsyncEnumerable<StreamEvent> StreamAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Validate(request) is { } invalid)
        {
            yield return new StreamEvent.Failed(invalid);
            yield break;
        }
        var call = NewCall(request, stream: true);
        await foreach (var item in StreamPump.RunAsync(_retry, _options.OnNotice, (emit, ct) => StreamAttemptAsync(call, emit, ct), cancellationToken, call.Ladder)
            .ConfigureAwait(false))
        {
            yield return item is StreamEvent.Completed done ? new StreamEvent.Completed(GeminiRelax.Mark(call.Ladder, request, done.Response)) : item;
        }
    }

    private async Task<Attempt> StreamAttemptAsync(CallContext call, Action<StreamEvent> emit, CancellationToken ct)
    {
        using var ticket = await ReserveAsync(call, ct).ConfigureAwait(false);
        var message = NewRequest(call);
        if (!message.TryGetValue(out var prepared))
        {
            return AdapterAttempts.Terminal(message.Error);
        }
        using (prepared.Http)
        {
            ticket.MarkSent();
            var sent = await _sender.SendStreamingAsync(prepared.Http, ct).ConfigureAwait(false);
            if (!sent.TryGetValue(out var reply))
            {
                return new AttemptFailure(sent.Error);
            }
            using (reply)
            {
                AdapterAttempts.Observe(call.Pacer, reply.Headers, _options.Time);
                if (!reply.IsSuccess || !await SseReader.DetectAsync(reply.Body, reply.ContentType, requestedStream: true, ct).ConfigureAwait(false))
                {
                    return await PlainReplyAsync(call, prepared.MaxOutputTokens, ticket, reply, ct).ConfigureAwait(false);
                }
                return await ReadEventsAsync(call, ticket, reply.Body, emit, ct).ConfigureAwait(false);
            }
        }
    }

    // PRV-054: an error status, or a 200 that is not SSE, is read whole and parsed as plain JSON.
    private async Task<Attempt> PlainReplyAsync(CallContext call, int? maxOutputTokens, PaceTicket ticket, StreamingReply reply, CancellationToken ct)
    {
        var content = await reply.Body.ReadToEndAsync(ct).ConfigureAwait(false);
        if (!content.TryGetValue(out var bytes))
        {
            return new AttemptFailure(content.Error.ToError(deliveredOutput: false));
        }
        if (!reply.IsSuccess)
        {
            return HttpFailure(call, maxOutputTokens, reply.StatusCode, reply.Headers, bytes);
        }
        return AdapterAttempts.Settle(call.Pacer, ticket, GeminiResponseReader.Parse(bytes), deliveredOutput: false);
    }

    private async Task<Attempt> ReadEventsAsync(CallContext call, PaceTicket ticket, GuardedBody body, Action<StreamEvent> emit, CancellationToken ct)
    {
        var tracker = new StreamCutTracker(_options.Transport, _options.Time, _redactor, call.Estimate);
        var accumulator = new GeminiStreamAccumulator();
        var deltas = new List<StreamEvent>();
        await foreach (var item in SseReader.ReadAsync(body, ct).ConfigureAwait(false))
        {
            switch (item)
            {
                case SseItem.Received received:
                    tracker.OnBytes(received.TotalBytes);
                    break;
                case SseItem.Message { Event: var sse }:
                    deltas.Clear();
                    var fed = accumulator.Feed(sse, deltas);
                    tracker.OnEvent(fed.Kind);
                    foreach (var delta in deltas)
                    {
                        AdapterAttempts.Track(tracker, delta);
                        emit(delta);
                    }
                    if (fed.Error is { } error)
                    {
                        // PRV-052: a stream error event is a provider error (or a limit), not a cut (PRV-056).
                        return AdapterAttempts.BodyFailure(call.Pacer, error, tracker.DeliveredOutput);
                    }
                    if (accumulator.Final is not null)
                    {
                        return Finish(call, ticket, tracker, accumulator);
                    }
                    break;
                case SseItem.Ended ended:
                    tracker.OnBytes(ended.TotalBytes);
                    if (ended.End != BodyEnd.Completed)
                    {
                        return Cut(call.Pacer, tracker, new BodyEndBox(ended.End).ToError(tracker.DeliveredOutput));
                    }
                    return Finish(call, ticket, tracker, accumulator);
                default:
                    break;
            }
        }
        return Finish(call, ticket, tracker, accumulator);
    }

    // PRV-052: complete only with interaction.completed; otherwise no_final, a cut, even after [DONE].
    private Attempt Finish(CallContext call, PaceTicket ticket, StreamCutTracker tracker, GeminiStreamAccumulator accumulator)
    {
        if (accumulator.Final is not { } built)
        {
            return Cut(call.Pacer, tracker, new ProviderError.BadResponse(BadResponseKind.NoFinal));
        }
        tracker.OnFinal();
        if (!built.IsSuccess && tracker.Diagnose(built.Error) is { } diagnosis)
        {
            _options.OnCut?.Invoke(diagnosis);
        }
        return AdapterAttempts.Settle(call.Pacer, ticket, built, tracker.DeliveredOutput);
    }

    private Attempt Cut(RateLimitPacer pacer, StreamCutTracker tracker, ProviderError error) =>
        AdapterAttempts.Cut(pacer, tracker, error, _options.OnCut);
}
