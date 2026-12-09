namespace Kodemancer.Core.Providers.Transport;

/// <summary>
/// Every number of the transport layer in one place. The defaults are the Nants defaults from
/// the rulebook (docs/rulebook/01-providers.md); the ids on each property say where they come from.
/// </summary>
public sealed record TransportOptions
{
    public static TransportOptions Default { get; } = new();

    /// <summary>PRV-009: total timeout of a non-streaming request; idle timeout of a stream.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>PRV-009: a stream never lives longer than max(this, <see cref="RequestTimeout"/>).</summary>
    public TimeSpan StreamTotalCap { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>PRV-010: cap of every response body.</summary>
    public long MaxBodyBytes { get; init; } = 16L * 1024 * 1024;

    /// <summary>PRV-007: internal error snippet length, after redaction.</summary>
    public int ErrorSnippetChars { get; init; } = 300;

    /// <summary>PRV-014: transient waits; their count is the transient retry limit.</summary>
    public IReadOnlyList<TimeSpan> TransientDelays { get; init; } = Seconds(2, 8, 30);

    /// <summary>PRV-014: cap of a Retry-After on the transient schedule.</summary>
    public TimeSpan TransientRetryAfterCap { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>PRV-016: bad-response retries; they use the first transient waits.</summary>
    public int BadResponseRetries { get; init; } = 2;

    /// <summary>PRV-017: throttle waits; their count is the throttle retry limit.</summary>
    public IReadOnlyList<TimeSpan> ThrottleDelays { get; init; } = Seconds(5, 15, 30, 60, 60, 60);

    /// <summary>PRV-017, PRV-024: cap of a Retry-After or body retry delay on the throttle schedule.</summary>
    public TimeSpan ThrottleRetryAfterCap { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>PRV-018: a throttle wait is split into steps of at most this, one notice per step.</summary>
    public TimeSpan ThrottleNoticeStep { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>PRV-020: cap of a single header-derived pace wait; never applied to queueing behind a ceiling (M1-02 F-01).</summary>
    public TimeSpan PaceWaitCap { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>PRV-020: pace notices only for waits longer than this.</summary>
    public TimeSpan PaceNoticeThreshold { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>PRV-020, PRV-021: the sliding window the pacer counts requests and tokens in.</summary>
    public TimeSpan PaceWindow { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>PRV-021: learned ceilings are this fraction of what the window held at a throttle.</summary>
    public double LearnedCeilingFraction { get; init; } = 0.7;

    /// <summary>PRV-021: learned ceilings grow every interval without a new throttle.</summary>
    public TimeSpan LearnedRelaxInterval { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>PRV-021: growth factor per relax interval (rounded up).</summary>
    public double LearnedRelaxFactor { get; init; } = 1.25;

    /// <summary>PRV-021: once both ceilings exceed this multiple of the observation, they are dropped.</summary>
    public double LearnedDiscardMultiple { get; init; } = 2.0;

    /// <summary>PRV-020: cost estimate overhead per message, in characters.</summary>
    public int EstimateCharsPerMessage { get; init; } = 16;

    /// <summary>PRV-020: characters per token of the cost estimate.</summary>
    public int EstimateCharsPerToken { get; init; } = 4;

    /// <summary>PRV-020: tokens charged per image by the cost estimate.</summary>
    public int EstimateTokensPerImage { get; init; } = 1500;

    /// <summary>PRV-022: the output ceiling is never reduced below this.</summary>
    public int MinOutputTokens { get; init; } = 1024;

    /// <summary>PRV-056: bytes kept for each of the head and tail of a cut stream's text.</summary>
    public int CutSnippetBytes { get; init; } = 2048;

    /// <summary>PRV-056: extra bytes kept so redaction runs before trimming.</summary>
    public int CutRedactionMargin { get; init; } = 512;

    /// <summary>PRV-056: top event kinds listed in a cut diagnosis.</summary>
    public int CutTopEventKinds { get; init; } = 8;

    /// <summary>PRV-056: distinct event names tracked; the rest count as "other".</summary>
    public int CutMaxEventKinds { get; init; } = 64;

    /// <summary>PRV-009: the effective total cap of a stream.</summary>
    public TimeSpan EffectiveStreamTotalCap => StreamTotalCap > RequestTimeout ? StreamTotalCap : RequestTimeout;

    private static TimeSpan[] Seconds(params int[] values) => values.Select(v => TimeSpan.FromSeconds(v)).ToArray();
}
