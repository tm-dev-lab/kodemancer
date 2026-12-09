using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers;

/// <summary>Connection checks shared by the adapters (PRV-004, PRV-005).</summary>
internal static class ConnectionValidation
{
    /// <summary>
    /// PRV-004: http or https, a host, no userinfo, query or fragment; trailing <c>/</c> trimmed;
    /// empty is a config error.
    /// </summary>
    public static Result<Uri, ProviderError> BaseUrl(string? baseUrl)
    {
        var trimmed = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (trimmed.Length == 0)
        {
            return new ProviderError.InvalidConfig("empty_base_url");
        }
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            return new ProviderError.InvalidConfig("invalid_base_url");
        }
        return uri;
    }

    /// <summary>PRV-005: a key that is not a valid header value fails without echoing the key.</summary>
    public static ProviderError? Key(SecretValue? apiKey, ConnectionKind kind)
    {
        if (apiKey is null)
        {
            return null;
        }
        using var probe = new HttpRequestMessage();
        var auth = AuthHeaders.Apply(probe, kind, apiKey);
        return auth.IsSuccess ? null : auth.Error;
    }

    /// <summary>The endpoint under the base URL, e.g. <c>/chat/completions</c> or <c>/responses</c>.</summary>
    public static Uri Endpoint(Uri baseUrl, string path) => new(baseUrl.AbsoluteUri.TrimEnd('/') + path);
}
