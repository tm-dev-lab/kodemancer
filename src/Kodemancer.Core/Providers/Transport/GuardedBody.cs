using Kodemancer.Core.Models;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>How reading a response body ended.</summary>
public enum BodyEnd
{
    /// <summary>The server closed the body normally.</summary>
    Completed,

    /// <summary>PRV-010: more than the cap arrived.</summary>
    TooLarge,

    /// <summary>PRV-009: no bytes for the idle timeout.</summary>
    IdleTimeout,

    /// <summary>PRV-009: the request's total timeout (or a stream's total cap) passed.</summary>
    TotalTimeout,

    /// <summary>The connection dropped mid-body.</summary>
    TransportDropped,
}

/// <summary>One read: <see cref="Count"/> bytes, or the end of the body.</summary>
public readonly record struct BodyChunk(int Count, BodyEnd? End);

/// <summary>
/// A response body read under the transport guards: byte cap (PRV-010), idle timeout between
/// chunks (PRV-009) and a total deadline. Stream failures become a <see cref="BodyEnd"/>, never an
/// exception; only the caller's own cancellation throws. Once ended, every read returns the same end.
/// </summary>
public sealed class GuardedBody : IDisposable
{
    private readonly Stream _stream;
    private readonly long _maxBytes;
    private readonly TimeSpan? _idleTimeout;
    private readonly CancellationToken _deadline;
    private readonly CancellationTokenSource _idle;
    private ReadOnlyMemory<byte> _pushedBack;
    private BodyEnd? _end;

    /// <param name="deadline">Cancelled when the total timeout passes; reads then end with <see cref="BodyEnd.TotalTimeout"/>.</param>
    /// <param name="idleTimeout">Null for no idle timeout (non-streaming bodies rely on the deadline).</param>
    public GuardedBody(Stream stream, long maxBytes, TimeSpan? idleTimeout, TimeProvider time, CancellationToken deadline)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(time);
        _stream = stream;
        _maxBytes = maxBytes;
        _idleTimeout = idleTimeout;
        _deadline = deadline;
        _idle = new CancellationTokenSource(Timeout.InfiniteTimeSpan, time);
    }

    /// <summary>Bytes received so far (PRV-055 progress).</summary>
    public long BytesRead { get; private set; }

    public async ValueTask<BodyChunk> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (!_pushedBack.IsEmpty)
        {
            var count = Math.Min(buffer.Length, _pushedBack.Length);
            _pushedBack[..count].CopyTo(buffer);
            _pushedBack = _pushedBack[count..];
            return new BodyChunk(count, null);
        }
        if (_end is { } ended)
        {
            return new BodyChunk(0, ended);
        }
        var read = await ReadGuardedAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (read.End is { } end)
        {
            _end = end;
            return read;
        }
        BytesRead += read.Count;
        if (BytesRead > _maxBytes)
        {
            _end = BodyEnd.TooLarge;
            return new BodyChunk(0, BodyEnd.TooLarge);
        }
        return read;
    }

    /// <summary>Reads the whole body, or returns how it ended early.</summary>
    public async Task<Result<byte[], BodyEndBox>> ReadToEndAsync(CancellationToken cancellationToken)
    {
        using var content = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var chunk = await ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (chunk.End is BodyEnd.Completed)
            {
                return content.ToArray();
            }
            if (chunk.End is { } end)
            {
                return new BodyEndBox(end);
            }
            content.Write(buffer, 0, chunk.Count);
        }
    }

    /// <summary>Puts bytes back in front of the body, for format sniffing (PRV-054). They are not counted twice.</summary>
    internal void PushBack(ReadOnlyMemory<byte> bytes)
    {
        var merged = new byte[bytes.Length + _pushedBack.Length];
        bytes.CopyTo(merged);
        _pushedBack.CopyTo(merged.AsMemory(bytes.Length));
        _pushedBack = merged;
    }

    public void Dispose()
    {
        _idle.Dispose();
        _stream.Dispose();
    }

    private async ValueTask<BodyChunk> ReadGuardedAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _deadline, _idle.Token);
        if (_idleTimeout is { } idle)
        {
            _idle.CancelAfter(idle); // PRV-009: restarted before every chunk.
        }
        try
        {
            var count = await _stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            return new BodyChunk(count, count == 0 ? BodyEnd.Completed : null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new BodyChunk(0, _deadline.IsCancellationRequested ? BodyEnd.TotalTimeout : BodyEnd.IdleTimeout);
        }
        catch (Exception e) when (e is IOException or HttpRequestException or ObjectDisposedException)
        {
            return new BodyChunk(0, BodyEnd.TransportDropped);
        }
        finally
        {
            if (_idleTimeout is not null && !_idle.IsCancellationRequested)
            {
                _idle.CancelAfter(Timeout.InfiniteTimeSpan);
            }
        }
    }
}

/// <summary>A <see cref="BodyEnd"/> as a reference type, so it can be the error of a <see cref="Result{T, TError}"/>.</summary>
public sealed record BodyEndBox(BodyEnd End)
{
    /// <summary>
    /// The user-facing error of a body that ended early (PRV-009, PRV-010, PRV-015). A drop after
    /// visible output is bad-response <c>transport</c>; before it, a plain connect failure.
    /// <see cref="BodyEnd.Completed"/> maps to <c>no_final</c>: the caller only asks when the
    /// terminal event is missing.
    /// </summary>
    public ProviderError ToError(bool deliveredOutput) => End switch
    {
        BodyEnd.TooLarge => new ProviderError.BadResponse(BadResponseKind.TooLarge),
        BodyEnd.IdleTimeout or BodyEnd.TotalTimeout => new ProviderError.Timeout(),
        BodyEnd.TransportDropped => deliveredOutput
            ? new ProviderError.BadResponse(BadResponseKind.Transport)
            : new ProviderError.ConnectFailed(),
        _ => new ProviderError.BadResponse(BadResponseKind.NoFinal),
    };
}
