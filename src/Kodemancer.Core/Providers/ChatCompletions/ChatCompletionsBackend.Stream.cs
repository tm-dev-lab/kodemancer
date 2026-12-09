using System.Runtime.CompilerServices;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers.ChatCompletions;

/// <summary>Streaming path (PRV-030, PRV-053..PRV-056).</summary>
public sealed partial class ChatCompletionsBackend
{
    /// <summary>
    /// Streams deltas and ends with one Completed or Failed whose response equals
    /// <see cref="CompleteAsync"/>'s (PRV-001). Retries run under the same executor; when an
    /// earlier attempt already emitted deltas, <see cref="StreamEvent.Retrying"/> comes first (PRV-016).
    /// </summary>
    public async IAsyncEnumerable<StreamEvent> StreamAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var call = NewCall(request, stream: true);
        if (Body(call) is { IsSuccess: false } invalid)
        {
            yield return new StreamEvent.Failed(invalid.Error);
            yield break;
        }
        await foreach (var item in StreamPump.RunAsync(_retry, _options.OnNotice, (emit, ct) => StreamAttemptAsync(call, emit, ct), cancellationToken, call.Ladder)
            .ConfigureAwait(false))
        {
            yield return item is StreamEvent.Completed done ? new StreamEvent.Completed(ChatRelax.Mark(call.Ladder, request, done.Response)) : item;
        }
    }

    private async Task<Result<Result<ModelResponse, ProviderError>, AttemptFailure>> StreamAttemptAsync(
        CallContext call, Action<StreamEvent> emit, CancellationToken ct)
    {
        using var ticket = await ReserveAsync(call, ct).ConfigureAwait(false);
        var message = NewRequest(Body(call), stream: call.Streaming);
        if (!message.TryGetValue(out var http))
        {
            return AdapterAttempts.Terminal(message.Error);
        }
        using (http)
        {
            ticket.MarkSent();
            var sent = await _sender.SendStreamingAsync(http, ct).ConfigureAwait(false);
            if (!sent.TryGetValue(out var reply))
            {
                return new AttemptFailure(sent.Error);
            }
            using (reply)
            {
                AdapterAttempts.Observe(call.Pacer, reply.Headers, _options.Time);
                if (!reply.IsSuccess || !await SseReader.DetectAsync(reply.Body, reply.ContentType, requestedStream: call.Streaming, ct).ConfigureAwait(false))
                {
                    return await PlainReplyAsync(call, ticket, reply, ct).ConfigureAwait(false);
                }
                return await ReadEventsAsync(call, ticket, reply.Body, emit, ct).ConfigureAwait(false);
            }
        }
    }

    // PRV-054, PRV-026: an error status, or a 200 that is not SSE, is read whole and parsed as plain JSON.
    private async Task<Result<Result<ModelResponse, ProviderError>, AttemptFailure>> PlainReplyAsync(
        CallContext call, PaceTicket ticket, StreamingReply reply, CancellationToken ct)
    {
        var content = await reply.Body.ReadToEndAsync(ct).ConfigureAwait(false);
        if (!content.TryGetValue(out var bytes))
        {
            return new AttemptFailure(content.Error.ToError(deliveredOutput: false));
        }
        if (!reply.IsSuccess)
        {
            return HttpFailure(call, reply.StatusCode, reply.Headers, bytes);
        }
        return AdapterAttempts.Settle(call.Pacer, ticket, ChatResponseReader.Parse(bytes), deliveredOutput: false);
    }

    private async Task<Result<Result<ModelResponse, ProviderError>, AttemptFailure>> ReadEventsAsync(
        CallContext call, PaceTicket ticket, GuardedBody body, Action<StreamEvent> emit, CancellationToken ct)
    {
        var tracker = new StreamCutTracker(_options.Transport, _options.Time, _redactor, call.Estimate);
        var accumulator = new ChatStreamAccumulator();
        var deltas = new List<StreamEvent>();
        await foreach (var item in SseReader.ReadAsync(body, ct).ConfigureAwait(false))
        {
            switch (item)
            {
                case SseItem.Received received:
                    tracker.OnBytes(received.TotalBytes);
                    break;
                case SseItem.Message { Event: var sse }:
                    tracker.OnEvent(sse.Name);
                    deltas.Clear();
                    var error = accumulator.Feed(sse.Data, deltas);
                    foreach (var delta in deltas)
                    {
                        AdapterAttempts.Track(tracker, delta);
                        emit(delta);
                    }
                    if (error is not null)
                    {
                        // A stream error event is not a cut (PRV-056); throttles still teach the pace.
                        return AdapterAttempts.BodyFailure(call.Pacer, error, tracker.DeliveredOutput);
                    }
                    if (accumulator.Done)
                    {
                        return Finish(call, ticket, tracker, accumulator);
                    }
                    break;
                case SseItem.Ended ended:
                    tracker.OnBytes(ended.TotalBytes);
                    // PRV-030: a finish_reason already arrived, so an idle timeout or a drop before [DONE]
                    // (servers that never send it, or close late) ends a complete response, not a cut.
                    if (ended.End != BodyEnd.Completed && !(accumulator.Finished && ended.End is BodyEnd.IdleTimeout or BodyEnd.TransportDropped))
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

    // PRV-030: complete only with [DONE] or a finish_reason; otherwise no_final, a cut.
    private Result<Result<ModelResponse, ProviderError>, AttemptFailure> Finish(
        CallContext call, PaceTicket ticket, StreamCutTracker tracker, ChatStreamAccumulator accumulator)
    {
        if (!accumulator.Complete)
        {
            return Cut(call.Pacer, tracker, new ProviderError.BadResponse(BadResponseKind.NoFinal));
        }
        tracker.OnFinal();
        var built = accumulator.Build();
        if (!built.IsSuccess && tracker.Diagnose(built.Error) is { } diagnosis)
        {
            _options.OnCut?.Invoke(diagnosis);
        }
        return AdapterAttempts.Settle(call.Pacer, ticket, built, tracker.DeliveredOutput);
    }

    private Result<Result<ModelResponse, ProviderError>, AttemptFailure> Cut(RateLimitPacer pacer, StreamCutTracker tracker, ProviderError error) =>
        AdapterAttempts.Cut(pacer, tracker, error, _options.OnCut);
}
