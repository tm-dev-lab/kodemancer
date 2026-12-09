using System.Text;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Agents.Context;

/// <summary>History size in bytes: message contents plus tool-call arguments (LTP-022, also the usage-log measure).</summary>
public static class HistoryBytes
{
    public static long Of(IEnumerable<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return messages.Sum(Of);
    }

    public static long Of(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        long n = 0;
        foreach (var part in message.Parts)
        {
            n += part switch
            {
                TextPart t => Encoding.UTF8.GetByteCount(t.Text),
                ToolCallPart c => Encoding.UTF8.GetByteCount(c.ArgumentsJson),
                ToolResultPart r => Encoding.UTF8.GetByteCount(r.Content),
                _ => 0,
            };
        }
        return n;
    }

    public static long Of(string text) => Encoding.UTF8.GetByteCount(text);
}

/// <summary>
/// LTP-022: context size in tokens, anchored on the provider's input tokens of the last call plus
/// the bytes added (or minus the bytes removed) since then divided by 4; bytes/4 before any usage.
/// Up to 4 growth samples, taken between consecutive anchors with no reshaping in between, give the
/// per-call growth used by the compaction horizon (LTP-026).
/// </summary>
public sealed class TokenEstimator
{
    public const int MaxSamples = 4;

    private readonly Queue<long> _growth = new();
    private long? _anchorTokens;
    private long _anchorBytes;
    private bool _reshapedSinceAnchor;

    /// <summary>Records the provider's prompt tokens for a request whose history had <paramref name="requestBytes"/>.</summary>
    public void Anchor(uint promptTokens, long requestBytes)
    {
        if (_anchorTokens is { } previous && !_reshapedSinceAnchor)
        {
            _growth.Enqueue(promptTokens - previous);
            while (_growth.Count > MaxSamples)
            {
                _growth.Dequeue();
            }
        }
        _anchorTokens = promptTokens;
        _anchorBytes = requestBytes;
        _reshapedSinceAnchor = false;
    }

    /// <summary>History changed in place (compaction, trim, summary): the next anchor is not a growth sample.</summary>
    public void Reshaped() => _reshapedSinceAnchor = true;

    public long Estimate(long currentBytes) =>
        _anchorTokens is { } tokens ? Math.Max(0, tokens + ((currentBytes - _anchorBytes) / 4)) : currentBytes / 4;

    public long Estimate(IEnumerable<ChatMessage> history) => Estimate(HistoryBytes.Of(history));

    /// <summary>Mean growth per call over the samples; null with none.</summary>
    public double? GrowthPerCall => _growth.Count == 0 ? null : _growth.Average();
}
