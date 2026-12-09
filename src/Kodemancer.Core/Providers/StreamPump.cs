using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;
using Attempt = Kodemancer.Core.Models.Result<
    Kodemancer.Core.Models.Result<Kodemancer.Core.Models.ModelResponse, Kodemancer.Core.Models.ProviderError>,
    Kodemancer.Core.Providers.Transport.AttemptFailure>;

namespace Kodemancer.Core.Providers;

/// <summary>
/// Runs streamed attempts under the retry executor and turns them into one event sequence that ends
/// with exactly one Completed or Failed (PRV-001). When an earlier attempt already emitted deltas,
/// <see cref="StreamEvent.Retrying"/> comes before the next attempt's deltas (PRV-016, PRV-055).
/// Shared by every streaming adapter.
/// </summary>
internal static class StreamPump
{
    /// <param name="attempt">One streamed attempt; it calls its emit action for every delta.</param>
    public static async IAsyncEnumerable<StreamEvent> RunAsync(
        RetryExecutor retry,
        Action<TransportNotice>? onNotice,
        Func<Action<StreamEvent>, CancellationToken, Task<Attempt>> attempt,
        [EnumeratorCancellation] CancellationToken cancellationToken,
        Relax.RelaxLadder? ladder = null)
    {
        var channel = Channel.CreateUnbounded<StreamEvent>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var run = ProduceAsync(retry, onNotice, attempt, ladder, channel.Writer, stop.Token);
        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return item;
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            try
            {
                await run.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                // The consumer stopped reading or cancelled; the producer ended because of that.
            }
        }
    }

    private static async Task ProduceAsync(
        RetryExecutor retry,
        Action<TransportNotice>? onNotice,
        Func<Action<StreamEvent>, CancellationToken, Task<Attempt>> attempt,
        Relax.RelaxLadder? ladder,
        ChannelWriter<StreamEvent> writer,
        CancellationToken ct)
    {
        try
        {
            var emitted = false;
            Result<ModelResponse, ProviderError> result;
            while (true)
            {
                var outcome = await retry.RunAsync(
                    async (n, token) =>
                    {
                        if (emitted)
                        {
                            writer.TryWrite(new StreamEvent.Retrying(n));
                            emitted = false;
                        }
                        return await attempt(e => emitted |= Emit(writer, e), token).ConfigureAwait(false);
                    },
                    onNotice,
                    ct).ConfigureAwait(false);
                result = AdapterAttempts.Unwrap(outcome);
                // PRV-025/PRV-026: a relaxed 400 resends at once with the relaxed body; only a success is learned.
                if (result.IsSuccess)
                {
                    ladder?.Learn();
                    break;
                }
                if (ladder is null || !ladder.TakePending())
                {
                    break;
                }
            }
            writer.TryWrite(result.IsSuccess ? new StreamEvent.Completed(result.Value) : new StreamEvent.Failed(result.Error));
            writer.TryComplete();
        }
        catch (Exception e)
        {
            writer.TryComplete(e); // Surfaces to the reader (cancellation included); never swallowed.
            throw;
        }
    }

    private static bool Emit(ChannelWriter<StreamEvent> writer, StreamEvent e)
    {
        writer.TryWrite(e);
        return e is not StreamEvent.UsageReported;
    }
}
