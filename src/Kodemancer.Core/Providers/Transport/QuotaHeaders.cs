using System.Globalization;
using System.Net.Http.Headers;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>
/// Quota signals read from one response (PRV-021). Every field is optional; missing or invalid
/// headers are ignored, and a limit of 0 is ignored. Resets are absolute times.
/// </summary>
public sealed record QuotaSnapshot(
    long? RemainingRequests,
    long? RemainingTokens,
    DateTimeOffset? RequestsResetAt,
    DateTimeOffset? TokensResetAt,
    long? LimitRequests,
    long? LimitTokens,
    long? OutputTokensLimit)
{
    public static QuotaSnapshot Empty { get; } = new(null, null, null, null, null, null, null);
}

/// <summary>Reads quota headers from any response: success, error or stream (PRV-021).</summary>
public static class QuotaHeaders
{
    /// <summary>
    /// OpenAI-compatible <c>x-ratelimit-{remaining,reset,limit}-{requests,tokens}</c> (reset as
    /// seconds or unit durations) first; Anthropic <c>anthropic-ratelimit-*</c> (RFC 3339 reset,
    /// tokens falling back to <c>input-tokens</c>) where those are absent.
    /// </summary>
    public static QuotaSnapshot Parse(HttpHeaders headers, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(headers);
        return new QuotaSnapshot(
            Count(headers, "x-ratelimit-remaining-requests", allowZero: true)
                ?? Count(headers, "anthropic-ratelimit-requests-remaining", allowZero: true),
            Count(headers, "x-ratelimit-remaining-tokens", allowZero: true)
                ?? Count(headers, "anthropic-ratelimit-tokens-remaining", allowZero: true)
                ?? Count(headers, "anthropic-ratelimit-input-tokens-remaining", allowZero: true),
            Reset(headers, "x-ratelimit-reset-requests", now)
                ?? Rfc3339(headers, "anthropic-ratelimit-requests-reset", now),
            Reset(headers, "x-ratelimit-reset-tokens", now)
                ?? Rfc3339(headers, "anthropic-ratelimit-tokens-reset", now)
                ?? Rfc3339(headers, "anthropic-ratelimit-input-tokens-reset", now),
            Count(headers, "x-ratelimit-limit-requests", allowZero: false)
                ?? Count(headers, "anthropic-ratelimit-requests-limit", allowZero: false),
            Count(headers, "x-ratelimit-limit-tokens", allowZero: false)
                ?? Count(headers, "anthropic-ratelimit-tokens-limit", allowZero: false)
                ?? Count(headers, "anthropic-ratelimit-input-tokens-limit", allowZero: false),
            Count(headers, "anthropic-ratelimit-output-tokens-limit", allowZero: false));
    }

    private static string? First(HttpHeaders headers, string name) =>
        headers.TryGetValues(name, out var values) ? values.FirstOrDefault()?.Trim() : null;

    private static long? Count(HttpHeaders headers, string name, bool allowZero)
    {
        var text = First(headers, name);
        if (text is null || !long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }
        return value > 0 || (allowZero && value == 0) ? value : null;
    }

    private static DateTimeOffset? Reset(HttpHeaders headers, string name, DateTimeOffset now) =>
        WaitParsing.ParseDuration(First(headers, name)) is { } wait ? now + wait : null;

    // A past or invalid timestamp is ignored.
    private static DateTimeOffset? Rfc3339(HttpHeaders headers, string name, DateTimeOffset now)
    {
        var text = First(headers, name);
        return text is not null
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            && at > now
            ? at
            : null;
    }
}
