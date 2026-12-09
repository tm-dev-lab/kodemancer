using System.Globalization;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>
/// Parsers for server-provided waits: Retry-After (PRV-014), unit durations of quota resets
/// (PRV-021) and Gemini retry delays (PRV-024). They never throw or overflow on hostile values.
/// </summary>
public static partial class WaitParsing
{
    // Anything above a day is clamped here; the callers cap far lower anyway.
    private static readonly TimeSpan Ceiling = TimeSpan.FromDays(1);

    /// <summary>
    /// Retry-After as integer seconds or an IMF-fixdate (PRV-014). A huge integer clamps (the
    /// caller caps it); a past, invalid or out-of-range date gives null, meaning "use the schedule".
    /// </summary>
    public static TimeSpan? ParseRetryAfter(string? value, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var text = value.Trim();
        if (text.All(char.IsAsciiDigit))
        {
            return ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
                && seconds < (ulong)Ceiling.TotalSeconds
                ? TimeSpan.FromSeconds(seconds)
                : Ceiling;
        }
        if (DateTimeOffset.TryParseExact(text, "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
        {
            var wait = date - now;
            return wait > TimeSpan.Zero ? (wait < Ceiling ? wait : Ceiling) : null;
        }
        return null;
    }

    /// <summary>Reads Retry-After from response headers (delta or date form).</summary>
    public static TimeSpan? ParseRetryAfter(HttpResponseHeaders headers, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(headers);
        return headers.TryGetValues("Retry-After", out var values) ? ParseRetryAfter(values.FirstOrDefault(), now) : null;
    }

    /// <summary>
    /// A duration as integer seconds or unit components: <c>6m0s</c>, <c>1s</c>, <c>20ms</c>,
    /// <c>1.5s</c>, <c>1h2m</c>, <c>30s</c> (PRV-021, PRV-024). Invalid text gives null.
    /// </summary>
    public static TimeSpan? ParseDuration(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var text = value.Trim();
        if (text.All(char.IsAsciiDigit))
        {
            return ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
                && seconds < (ulong)Ceiling.TotalSeconds
                ? TimeSpan.FromSeconds(seconds)
                : Ceiling;
        }
        if (!DurationShape().IsMatch(text))
        {
            return null;
        }
        double total = 0;
        foreach (Match part in DurationPart().Matches(text))
        {
            if (!double.TryParse(part.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
            {
                return null;
            }
            total += part.Groups[2].Value switch
            {
                "h" => amount * 3600,
                "m" => amount * 60,
                "s" => amount,
                _ => amount / 1000,
            };
        }
        return double.IsFinite(total) && total < Ceiling.TotalSeconds ? TimeSpan.FromSeconds(total) : Ceiling;
    }

    [GeneratedRegex(@"^(?:\d{1,12}(?:\.\d{1,9})?(?:ms|h|m|s))+$")]
    private static partial Regex DurationShape();

    [GeneratedRegex(@"(\d{1,12}(?:\.\d{1,9})?)(ms|h|m|s)")]
    private static partial Regex DurationPart();
}
