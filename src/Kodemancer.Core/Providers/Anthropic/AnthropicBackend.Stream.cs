using System.Runtime.CompilerServices;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;
using Attempt = Kodemancer.Core.Models.Result<
    Kodemancer.Core.Models.Result<Kodemancer.Core.Models.ModelResponse, Kodemancer.Core.Models.ProviderError>,
    Kodemancer.Core.Providers.Transport.AttemptFailure>;

namespace Kodemancer.Core.Providers.Anthropic;

/// <summary>Streaming path (PRV-045, PRV-053..PRV-056, PRV-043 continuation).</summary>
public sealed partial class AnthropicBackend
{
    /// <summary>
    /// Streams deltas and ends with one Completed or Failed whose response equals
    /// <see cref="CompleteAsync"/>'s (PRV-001). Retries run under the same executor; when an earlier
    /// attempt already emitted deltas, <see cref="StreamEvent.Retrying"/> comes first (PRV-016). A
    /// <c>pause_turn</c> continues with another streamed request whose deltas extend the shown ones (PRV-043).
    /// A retry inside a later continuation emits Retrying (discard all) and then the earlier continuations'
    /// deltas again, since they are still part of the response.
    /// </summary>
    public async IAsyncEnumerable<StreamEvent> StreamAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Validate(request) is { } invalid)
        {
            yield return new StreamEvent.Failed(invalid);
            yield break;
        }
        var session = new PauseTurnSession(request);
        var earlier = new List<StreamEvent>(); // Deltas of the finished continuations (PRV-043).
        var ladder = NewLadder(request);
        while (true)
        {
            var call = NewCall(session.Request, stream: true, ladder);
            var current = new List<StreamEvent>();
            StreamEvent? terminal = null;
            await foreach (var item in StreamPump.RunAsync(_retry, _options.OnNotice, (emit, ct) => StreamAttemptAsync(call, emit, ct), cancellationToken, ladder)
                .ConfigureAwait(false))
            {
                if (item is StreamEvent.Completed or StreamEvent.Failed)
                {
                    terminal = item;
                    continue;
                }
                yield return item;
                if (item is StreamEvent.Retrying)
                {
                    // PRV-016: Retrying discards everything shown, earlier continuations included; show those again.
                    current.Clear();
                    foreach (var shown in earlier)
                    {
                        yield return shown;
                    }
                }
                else if (item is not StreamEvent.UsageReported)
                {
                    current.Add(item);
                }
            }
            if (terminal is not StreamEvent.Completed || call.Turn is not { } turn)
            {
                yield return terminal ?? new StreamEvent.Failed(new ProviderError.BadResponse(BadResponseKind.NoFinal));
                yield break;
            }
            earlier.AddRange(current);
            if (!session.Continue(turn))
            {
                var final = Mark(call, request, session.Finish(turn));
                yield return final.IsSuccess ? new StreamEvent.Completed(final.Value) : new StreamEvent.Failed(final.Error);
                yield break;
            }
            ladder.Close(); // PRV-043: a 400 on a continuation surfaces as an error, with no loop.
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
                    return await PlainReplyAsync(call, prepared.MaxTokens, ticket, reply, ct).ConfigureAwait(false);
                }
                return await ReadEventsAsync(call, ticket, reply.Body, emit, ct).ConfigureAwait(false);
            }
        }
    }

    // PRV-054: an error status, or a 200 that is not SSE, is read whole and parsed as plain JSON.
    private async Task<Attempt> PlainReplyAsync(CallContext call, int maxTokens, PaceTicket ticket, StreamingReply reply, CancellationToken ct)
    {
        var content = await reply.Body.ReadToEndAsync(ct).ConfigureAwait(false);
        if (!content.TryGetValue(out var bytes))
        {
            return new AttemptFailure(content.Error.ToError(deliveredOutput: false));
        }
        if (!reply.IsSuccess)
        {
            return HttpFailure(call, maxTokens, reply.StatusCode, reply.Headers, bytes);
        }
        return Settle(call, ticket, AnthropicResponseReader.ParseTurn(bytes, call.Request.ResponseJson), deliveredOutput: false);
    }

    private async Task<Attempt> ReadEventsAsync(CallContext call, PaceTicket ticket, GuardedBody body, Action<StreamEvent> emit, CancellationToken ct)
    {
        var tracker = new StreamCutTracker(_options.Transport, _options.Time, _redactor, call.Estimate);
        var accumulator = new AnthropicStreamAccumulator(call.Request.ResponseJson);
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
                        // A stream error event (overloaded_error, ...) is not a cut (PRV-056); throttles still teach the pace.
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
                    accumulator.Finish();
                    return Finish(call, ticket, tracker, accumulator);
                default:
                    break;
            }
        }
        accumulator.Finish();
        return Finish(call, ticket, tracker, accumulator);
    }

    // PRV-045: without message_stop and without a stop_reason the stream is no_final, a cut.
    private Attempt Finish(CallContext call, PaceTicket ticket, StreamCutTracker tracker, AnthropicStreamAccumulator accumulator)
    {
        if (accumulator.Final is not { } turn)
        {
            return Cut(call.Pacer, tracker, new ProviderError.BadResponse(BadResponseKind.NoFinal));
        }
        tracker.OnFinal();
        if (!turn.Result.IsSuccess && tracker.Diagnose(turn.Result.Error) is { } diagnosis)
        {
            _options.OnCut?.Invoke(diagnosis);
        }
        return Settle(call, ticket, turn, tracker.DeliveredOutput);
    }

    private Attempt Cut(RateLimitPacer pacer, StreamCutTracker tracker, ProviderError error) =>
        AdapterAttempts.Cut(pacer, tracker, error, _options.OnCut);
}
