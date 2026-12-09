using System.Net.Http.Headers;
using System.Text;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>Connection kinds decide auth headers and error dialects (PRV-004, PRV-005).</summary>
public enum ConnectionKind
{
    /// <summary>OpenAI-compatible endpoint with a free base URL (Chat Completions or Responses).</summary>
    ApiKey,
    Anthropic,
    GoogleGemini,
}

/// <summary>
/// A secret that never prints itself (PRV-007): <see cref="ToString"/> is <c>***</c>, so debug
/// output, interpolation and logs cannot leak it. Only <see cref="Reveal"/> gives the value.
/// </summary>
public sealed class SecretValue
{
    private readonly string _value;

    public SecretValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    public string Reveal() => _value;

    public override string ToString() => SecretRedactor.Mask;
}

/// <summary>Auth headers per connection kind, flagged sensitive (PRV-005).</summary>
public static class AuthHeaders
{
    public const string AnthropicVersion = "2023-06-01";

    /// <summary>Headers whose values are secrets; <see cref="Describe"/> never prints them.</summary>
    public static IReadOnlySet<string> SensitiveHeaderNames { get; } =
        new HashSet<string>(["Authorization", "x-api-key", "x-goog-api-key", "Proxy-Authorization"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Adds the auth headers of <paramref name="kind"/>. A key that is not a valid header value is
    /// a config error whose reason code never echoes the key.
    /// </summary>
    public static Result<bool, ProviderError> Apply(HttpRequestMessage request, ConnectionKind kind, SecretValue key)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(key);
        var value = key.Reveal();
        if (!IsValidHeaderValue(value))
        {
            return new ProviderError.InvalidConfig("invalid_api_key");
        }
        switch (kind)
        {
            case ConnectionKind.ApiKey:
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", value);
                break;
            case ConnectionKind.Anthropic:
                request.Headers.TryAddWithoutValidation("x-api-key", value);
                request.Headers.TryAddWithoutValidation("anthropic-version", AnthropicVersion);
                break;
            case ConnectionKind.GoogleGemini:
                request.Headers.TryAddWithoutValidation("x-goog-api-key", value);
                break;
            default:
                return new ProviderError.InvalidConfig("unknown_connection_kind");
        }
        return true;
    }

    public static bool IsSensitive(string headerName) => SensitiveHeaderNames.Contains(headerName);

    /// <summary>Debug text of a request: method, path and header names; sensitive values are masked, no query.</summary>
    public static string Describe(HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var text = new StringBuilder();
        text.Append(request.Method).Append(' ').Append(request.RequestUri?.AbsolutePath ?? "/");
        foreach (var header in request.Headers.OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase))
        {
            text.Append("; ").Append(header.Key).Append(": ")
                .Append(IsSensitive(header.Key) ? SecretRedactor.Mask : string.Join(",", header.Value));
        }
        return text.ToString();
    }

    // Visible ASCII only: no spaces, control characters (CR/LF injection) or non-ASCII.
    private static bool IsValidHeaderValue(string value) =>
        value.Length > 0 && value.All(c => c is > ' ' and < (char)0x7F);
}
