using System.Net.Http.Headers;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>
/// One failed attempt as the retry policy sees it: the user-facing error, a server-requested wait
/// and whether visible output (text or reasoning deltas) already reached the consumer (PRV-015).
/// </summary>
public sealed record AttemptFailure(ProviderError Error, TimeSpan? RetryAfter = null, bool DeliveredOutput = false);

/// <summary>
/// Maps HTTP status, headers and structured error fields to the closed <see cref="ProviderError"/>
/// vocabulary (PRV-011, PRV-012, PRV-019, PRV-023, PRV-024). Classification reads only the status
/// and JSON error fields, plus <c>error.message</c> where a rule says so for that connection kind;
/// never model names or free body text (PRV-073).
/// </summary>
public static class ErrorClassifier
{
    /// <summary>PRV-019: codes that promote provider_error and incomplete to throttled. Not insufficient_quota.</summary>
    public static IReadOnlySet<string> ThrottleCodes { get; } = Set(
        "no_capacity", "rate_limit_exceeded", "rate_limited", "too_many_requests", "overloaded", "server_overloaded",
        "capacity_exceeded", "engine_overloaded", "model_overloaded", "tokens_per_minute_exceeded", "requests_per_minute_exceeded");

    /// <summary>PRV-023: codes of an exhausted account, on any provider.</summary>
    public static IReadOnlySet<string> BillingCodes { get; } = Set(
        "billing_error", "payment_required", "insufficient_quota", "credit_balance_exhausted", "billing_hard_limit_reached");

    private const string SpendLimitCode = "enforced_spend_limit_reached";
    private const string GeminiQuotaCode = "quota_exceeded";

    private static readonly string[] AnthropicSpendPhrases = ["enforced_spend_limit_reached", "spend limit", "spend_limit", "api usage limit"];

    /// <summary>
    /// Classifies a non-success HTTP reply. The wait comes from Retry-After, or for a Gemini 429
    /// without it, from the body's retry delay (PRV-024). Waits are raw; the policy caps them.
    /// </summary>
    public static AttemptFailure ClassifyHttp(
        int status, HttpResponseHeaders headers, ReadOnlySpan<byte> body, ConnectionKind kind, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(headers);
        var fields = ErrorFields.FromBody(body);
        var error = ClassifyHttp(status, fields, kind);
        var wait = WaitParsing.ParseRetryAfter(headers, now);
        if (wait is null && kind == ConnectionKind.GoogleGemini && status == 429)
        {
            wait = WaitParsing.ParseDuration(fields?.RetryDelay);
        }
        return new AttemptFailure(error, error is ProviderError.Limit ? null : wait);
    }

    /// <summary>Classifies an HTTP status with the body's error fields, if any.</summary>
    public static ProviderError ClassifyHttp(int status, ErrorFields? fields, ConnectionKind kind)
    {
        if (HttpLimit(status, fields, kind) is { } limit)
        {
            return new ProviderError.Limit(limit);
        }
        return new ProviderError.HttpStatus(status, SafeCode(fields));
    }

    /// <summary>
    /// An error object inside a 200 body, a stream <c>error</c> event or <c>response.failed</c>
    /// (PRV-012): a billing code is a limit; a throttle code is <c>throttled</c>; anything else is
    /// <c>provider_error</c> with the sanitized code.
    /// </summary>
    public static ProviderError ClassifyBodyError(ErrorFields fields, ConnectionKind kind)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (BodyLimit(fields, kind) is { } limit)
        {
            return new ProviderError.Limit(limit);
        }
        var code = SafeCode(fields);
        return fields.HasCode(ThrottleCodes)
            ? new ProviderError.BadResponse(BadResponseKind.Throttled, code)
            : new ProviderError.BadResponse(BadResponseKind.ProviderError, code);
    }

    /// <summary>An incomplete response for a reason other than max output tokens (PRV-011, PRV-019).</summary>
    public static ProviderError ClassifyIncomplete(string? reason)
    {
        var code = ProviderCode.TryCreate(reason);
        var throttled = reason is not null && ThrottleCodes.Contains(reason);
        return new ProviderError.BadResponse(throttled ? BadResponseKind.Throttled : BadResponseKind.Incomplete, code);
    }

    /// <summary>
    /// The sanitized code to show (PRV-008): the first of code, type and status that passes the
    /// sanitizer. A numeric code yields to a textual status (Gemini sends both).
    /// </summary>
    public static ProviderCode? SafeCode(ErrorFields? fields)
    {
        if (fields is null)
        {
            return null;
        }
        IEnumerable<string?> candidates = fields.Code is not null && fields.Code.All(char.IsAsciiDigit) && fields.Status is not null
            ? [fields.Status, fields.Type, fields.Code]
            : fields.CodeCandidates;
        return candidates.Select(ProviderCode.TryCreate).FirstOrDefault(c => c is not null);
    }

    private static LimitKind? HttpLimit(int status, ErrorFields? fields, ConnectionKind kind)
    {
        if (status == 402)
        {
            return LimitKind.Billing;
        }
        if (fields is null)
        {
            return null;
        }
        if (status is 400 or 403 or 429 && fields.HasCode(BillingCodes))
        {
            return LimitKind.Billing;
        }
        var message = fields.Message ?? string.Empty;
        return kind switch
        {
            ConnectionKind.Anthropic when status is 400 or 429
                && (IsCode(fields, SpendLimitCode) || AnthropicSpendPhrases.Any(p => Contains(message, p))) => LimitKind.SpendLimit,
            ConnectionKind.Anthropic when status == 400 && Contains(message, "credit balance") => LimitKind.Billing,
            ConnectionKind.GoogleGemini when status == 429 && IsGeminiDailyQuota(fields) => LimitKind.DailyQuota,
            _ => null,
        };
    }

    private static LimitKind? BodyLimit(ErrorFields fields, ConnectionKind kind)
    {
        if (fields.HasCode(BillingCodes))
        {
            return LimitKind.Billing;
        }
        return kind switch
        {
            ConnectionKind.Anthropic when IsCode(fields, SpendLimitCode) => LimitKind.SpendLimit,
            ConnectionKind.GoogleGemini when IsGeminiDailyQuota(fields) => LimitKind.DailyQuota,
            _ => null,
        };
    }

    private static bool IsGeminiDailyQuota(ErrorFields fields) =>
        IsCode(fields, GeminiQuotaCode)
        || (string.Equals(fields.Status, "RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase)
            && fields.QuotaIds.Any(q => q.Contains("PerDay", StringComparison.Ordinal)));

    private static bool IsCode(ErrorFields fields, string code) =>
        string.Equals(fields.Code, code, StringComparison.OrdinalIgnoreCase)
        || string.Equals(fields.Type, code, StringComparison.OrdinalIgnoreCase);

    private static bool Contains(string text, string phrase) => text.Contains(phrase, StringComparison.OrdinalIgnoreCase);

    private static HashSet<string> Set(params string[] codes) => new(codes, StringComparer.OrdinalIgnoreCase);
}
