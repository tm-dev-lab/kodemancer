using System.Runtime.CompilerServices;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>What <see cref="SseReader.ReadAsync"/> yields. The last item is always <see cref="Ended"/>.</summary>
public abstract record SseItem
{
    private protected SseItem()
    {
    }

    public sealed record Message(SseEvent Event) : SseItem;

    /// <summary>PRV-055: progress after every chunk; never counts as delivered output.</summary>
    public sealed record Received(long TotalBytes) : SseItem;

    /// <summary>
    /// The body ended. <see cref="BodyEnd.Completed"/> is a clean close, which is still a cut if the
    /// protocol's terminal event never arrived (<c>no_final</c>); anything else is a cut (PRV-056).
    /// </summary>
    public sealed record Ended(BodyEnd End, long TotalBytes) : SseItem;
}

/// <summary>Reads server-sent events from a guarded body (PRV-053, PRV-054, PRV-061).</summary>
public static class SseReader
{
    private const int ChunkSize = 16 * 1024;
    private const int SniffLimit = 1024;

    private static readonly byte[][] SsePrefixes = ["event:"u8.ToArray(), "data:"u8.ToArray(), "id:"u8.ToArray(), "retry:"u8.ToArray(), ":"u8.ToArray()];

    /// <summary>
    /// Yields events as they complete, a progress item after each chunk and exactly one final
    /// <see cref="SseItem.Ended"/>. On a clean close a pending unterminated event is flushed; on a cut
    /// it is dropped. Cancelling <paramref name="cancellationToken"/> throws as usual.
    /// </summary>
    public static async IAsyncEnumerable<SseItem> ReadAsync(GuardedBody body, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        var parser = new SseParser();
        var buffer = new byte[ChunkSize];
        while (true)
        {
            var chunk = await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (chunk.End is { } end)
            {
                if (end == BodyEnd.Completed)
                {
                    foreach (var flushed in parser.Finish())
                    {
                        yield return new SseItem.Message(flushed);
                    }
                }
                yield return new SseItem.Ended(end, body.BytesRead);
                yield break;
            }
            foreach (var parsed in parser.Feed(buffer.AsSpan(0, chunk.Count)))
            {
                yield return new SseItem.Message(parsed);
            }
            yield return new SseItem.Received(body.BytesRead);
        }
    }

    /// <summary>
    /// PRV-054, PRV-061: a 200 is SSE if its Content-Type says <c>text/event-stream</c>, or if it has no
    /// Content-Type, the request asked to stream and the body starts (after a BOM and whitespace)
    /// with <c>event:</c>, <c>data:</c>, <c>id:</c>, <c>retry:</c> or <c>:</c>.
    /// </summary>
    public static bool IsSse(string? contentType, bool requestedStream, ReadOnlySpan<byte> bodyStart)
    {
        if (contentType is not null)
        {
            return contentType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase);
        }
        if (!requestedStream)
        {
            return false;
        }
        var start = SseParser.StripBom(bodyStart).TrimStart(" \t\r\n"u8);
        foreach (var prefix in SsePrefixes)
        {
            if (start.StartsWith(prefix))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Sniffs the start of <paramref name="body"/> to decide <see cref="IsSse"/>, then puts the bytes
    /// back, so the body reads from the beginning either way. A body that ends early is decided on
    /// what arrived; its end is kept for the next read.
    /// </summary>
    public static async Task<bool> DetectAsync(GuardedBody body, string? contentType, bool requestedStream, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (contentType is not null || !requestedStream)
        {
            return IsSse(contentType, requestedStream, []);
        }
        var sniffed = new List<byte>();
        var buffer = new byte[SniffLimit];
        while (sniffed.Count < SniffLimit)
        {
            var chunk = await body.ReadAsync(buffer.AsMemory(0, SniffLimit - sniffed.Count), cancellationToken).ConfigureAwait(false);
            if (chunk.End is not null)
            {
                break;
            }
            sniffed.AddRange(buffer.AsSpan(0, chunk.Count));
            var start = SseParser.StripBom(sniffed.ToArray()).TrimStart(" \t\r\n"u8);
            // Decide once enough non-whitespace bytes arrived to tell the longest prefix apart.
            if (start.Length >= 6 || (start.Length > 0 && !IsPrefixOfAny(start)))
            {
                break;
            }
        }
        var bytes = sniffed.ToArray();
        body.PushBack(bytes);
        return IsSse(contentType, requestedStream, bytes);
    }

    private static bool IsPrefixOfAny(ReadOnlySpan<byte> start)
    {
        foreach (var prefix in SsePrefixes)
        {
            if (prefix.AsSpan().StartsWith(start) || start.StartsWith(prefix))
            {
                return true;
            }
        }
        return false;
    }
}
