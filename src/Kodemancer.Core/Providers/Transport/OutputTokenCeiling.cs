using System.Globalization;
using System.Text.RegularExpressions;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>
/// The output-token ceiling of one (connection, model) pair (PRV-022): the smallest of the model's
/// known limit, the <c>output-tokens-limit</c> header and a cap learned from one 429 that cites
/// output tokens. The header never raises the model limit. Thread-safe.
/// </summary>
public sealed partial class OutputTokenCeiling(TransportOptions options)
{
    private readonly object _gate = new();
    private long? _headerLimit;
    private long? _learned;
    private bool _reductionSpent;

    /// <summary>The value to send as <c>max_tokens</c> / <c>max_output_tokens</c>.</summary>
    public long Resolve(long modelLimit)
    {
        lock (_gate)
        {
            var value = modelLimit;
            if (_headerLimit is { } header && header < value)
            {
                value = header;
            }
            if (_learned is { } learned && learned < value)
            {
                value = learned;
            }
            return value;
        }
    }

    public void ObserveHeaderLimit(long limit)
    {
        if (limit <= 0)
        {
            return;
        }
        lock (_gate)
        {
            _headerLimit = limit;
        }
    }

    /// <summary>
    /// A 429 (not a pausing limit) whose <c>error.message</c> cites output tokens reduces the ceiling
    /// once per pair: to the cited number when it lies in [1024, current); not at all, keeping the
    /// single reduction, when it is at least current; otherwise to half, floored at 1024.
    /// Returns true when the ceiling was reduced.
    /// </summary>
    public bool TryReduceFrom429(string? errorMessage, long current)
    {
        if (errorMessage is null
            || !(errorMessage.Contains("output tokens", StringComparison.OrdinalIgnoreCase)
                || errorMessage.Contains("output_tokens", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }
        lock (_gate)
        {
            if (_reductionSpent)
            {
                return false;
            }
            var floor = options.MinOutputTokens;
            var cited = CitedNumber(errorMessage);
            if (cited is { } n && n >= current)
            {
                return false; // the single reduction stays available
            }
            var next = cited is { } m && m >= floor ? m : Math.Max(floor, current / 2);
            if (next >= current)
            {
                return false;
            }
            _learned = next;
            _reductionSpent = true;
            return true;
        }
    }

    private static long? CitedNumber(string message)
    {
        var match = CitedOutputTokens().Match(message);
        if (!match.Success)
        {
            return null;
        }
        var digits = match.Groups[1].Value.Replace(",", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal);
        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    [GeneratedRegex(@"(\d{1,3}(?:[,_]\d{3})+|\d{1,15})\s*output[ _]tokens", RegexOptions.IgnoreCase)]
    private static partial Regex CitedOutputTokens();
}
