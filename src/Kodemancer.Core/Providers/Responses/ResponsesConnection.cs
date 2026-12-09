using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers.Responses;

/// <summary>
/// An OpenAI-compatible <c>api_key</c> connection on the Responses wire (PRV-004, <c>wire_api=responses</c>):
/// a free base URL and an optional key (a local server may need none). Build it with <see cref="Create"/>.
/// The key never prints itself (PRV-007).
/// </summary>
public sealed record ResponsesConnection
{
    private ResponsesConnection(string connectionId, Uri baseUrl, SecretValue? apiKey)
    {
        ConnectionId = connectionId;
        BaseUrl = baseUrl;
        ApiKey = apiKey;
    }

    /// <summary>Keys the process-wide pacer together with the model (PRV-020).</summary>
    public string ConnectionId { get; }

    /// <summary>The base URL without a trailing <c>/</c> (PRV-004).</summary>
    public Uri BaseUrl { get; }

    /// <summary>Null sends no <c>Authorization</c> header.</summary>
    public SecretValue? ApiKey { get; }

    /// <summary>PRV-004: the Responses wire posts to <c>/responses</c> under the base URL.</summary>
    public Uri Endpoint => ConnectionValidation.Endpoint(BaseUrl, "/responses");

    /// <summary>Validates the base URL (PRV-004) and the key as a header value (PRV-005).</summary>
    public static Result<ResponsesConnection, ProviderError> Create(string connectionId, string baseUrl, SecretValue? apiKey)
    {
        if (string.IsNullOrWhiteSpace(connectionId))
        {
            return new ProviderError.InvalidConfig("empty_connection_id");
        }
        var url = ConnectionValidation.BaseUrl(baseUrl);
        if (!url.TryGetValue(out var uri))
        {
            return url.Error;
        }
        if (ConnectionValidation.Key(apiKey, ConnectionKind.ApiKey) is { } keyError)
        {
            return keyError; // PRV-005: the reason code never echoes the key.
        }
        return new ResponsesConnection(connectionId, uri, apiKey);
    }
}
