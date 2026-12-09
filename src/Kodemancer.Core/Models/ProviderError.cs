using System.Text.RegularExpressions;

namespace Kodemancer.Core.Models;

/// <summary>Closed bad-response vocabulary for malformed or unsuccessful 200 responses (PRV-011).</summary>
public enum BadResponseKind
{
    InvalidJson,
    ProviderError,
    Incomplete,
    UnsupportedStatus,
    Empty,
    NoFinal,
    TooLarge,
    Throttled,
    Transport,
}

/// <summary>Account limits that pause the run and are never retried (PRV-023).</summary>
public enum LimitKind
{
    Billing,
    SpendLimit,
    DailyQuota,
}

public static class BadResponseKindExtensions
{
    /// <summary>Stable snake_case code of the kind (PRV-011).</summary>
    public static string ToCode(this BadResponseKind kind) => kind switch
    {
        BadResponseKind.InvalidJson => "invalid_json",
        BadResponseKind.ProviderError => "provider_error",
        BadResponseKind.Incomplete => "incomplete",
        BadResponseKind.UnsupportedStatus => "unsupported_status",
        BadResponseKind.Empty => "empty",
        BadResponseKind.NoFinal => "no_final",
        BadResponseKind.TooLarge => "too_large",
        BadResponseKind.Throttled => "throttled",
        BadResponseKind.Transport => "transport",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}

/// <summary>
/// A provider code that is safe to show (PRV-008): lower-cased, matches <c>^[a-z0-9_.-]{1,40}$</c>,
/// and does not look like a secret. Build it only through <see cref="TryCreate"/>.
/// </summary>
public sealed partial record ProviderCode
{
    private static readonly string[] SecretPrefixes = ["sk-", "sk_", "key-", "ghp_", "xai-"];

    private ProviderCode(string value) => Value = value;

    public string Value { get; }

    /// <summary>Returns null when the code must be omitted.</summary>
    public static ProviderCode? TryCreate(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }
        var lower = raw.ToLowerInvariant();
        if (!AllowedShape().IsMatch(lower) || SecretPrefixes.Any(p => lower.StartsWith(p, StringComparison.Ordinal)))
        {
            return null;
        }
        foreach (var run in lower.Split(['_', '.', '-']))
        {
            if (run.Length >= 20 && run.Any(char.IsAsciiLetter) && run.Any(char.IsAsciiDigit))
            {
                return null;
            }
        }
        return new ProviderCode(lower);
    }

    public override string ToString() => Value;

    [GeneratedRegex("^[a-z0-9_.-]{1,40}$")]
    private static partial Regex AllowedShape();
}

/// <summary>
/// Closed vocabulary of provider failures shown to the user (PRV-007, PRV-011, PRV-012, PRV-023).
/// No variant carries response bodies, URLs, keys or free provider text.
/// </summary>
public abstract record ProviderError
{
    private protected ProviderError()
    {
    }

    public sealed record HttpStatus(int StatusCode, ProviderCode? Code = null) : ProviderError;

    public sealed record Timeout : ProviderError;

    public sealed record ConnectFailed : ProviderError;

    public sealed record BadResponse(BadResponseKind Kind, ProviderCode? Code = null) : ProviderError;

    /// <summary>A static configuration error; <paramref name="ReasonCode"/> is a fixed code, never free text.</summary>
    public sealed record InvalidConfig(string ReasonCode) : ProviderError;

    public sealed record Limit(LimitKind Kind) : ProviderError;
}
