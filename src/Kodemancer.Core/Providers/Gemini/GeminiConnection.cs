using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers.Gemini;

/// <summary>
/// A <c>google_gemini</c> connection (PRV-004): the fixed endpoint <c>https://generativelanguage.googleapis.com</c>
/// unless an advanced override URL is given (http or https, a host, no userinfo, query or fragment; trailing
/// <c>/</c> trimmed), and a required key sent only as the <c>x-goog-api-key</c> header (PRV-005), never in
/// the URL. The key never prints itself (PRV-007). Build it with <see cref="Create"/>.
/// </summary>
public sealed record GeminiConnection
{
    /// <summary>PRV-004: the native endpoint.</summary>
    public const string DefaultBaseUrl = "https://generativelanguage.googleapis.com";

    /// <summary>
    /// The output limit assumed only to size a 429 reduction (PRV-022) when the model's limit is unknown;
    /// it is never sent unless such a reduction happens (PRV-047: <c>max_output_tokens</c> only when known).
    /// </summary>
    public const int AssumedOutputLimit = 65536;

    private GeminiConnection(string connectionId, Uri baseUrl, SecretValue apiKey)
    {
        ConnectionId = connectionId;
        BaseUrl = baseUrl;
        ApiKey = apiKey;
    }

    /// <summary>Keys the process-wide pacer together with the model (PRV-020).</summary>
    public string ConnectionId { get; }

    /// <summary>The base URL without a trailing <c>/</c> (PRV-004).</summary>
    public Uri BaseUrl { get; }

    public SecretValue ApiKey { get; }

    /// <summary>
    /// PRV-047/PRV-070: the known output limit per model (Models API <c>outputTokenLimit</c> or catalog, M1-12).
    /// A model not listed sends no <c>max_output_tokens</c> unless the request or the output ceiling sets one.
    /// </summary>
    public IReadOnlyDictionary<string, int> KnownMaxTokens { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>PRV-047: the Interactions wire posts to <c>/v1beta/interactions</c> (streaming too, with <c>stream:true</c>).</summary>
    public Uri Endpoint => ConnectionValidation.Endpoint(BaseUrl, "/v1beta/interactions");

    /// <summary>The model's known output limit, or null.</summary>
    public int? ModelMaxTokens(string model) => KnownMaxTokens.TryGetValue(model, out var known) && known > 0 ? known : null;

    /// <summary>Validates the optional override URL (PRV-004) and the key as a header value (PRV-005).</summary>
    public static Result<GeminiConnection, ProviderError> Create(string connectionId, SecretValue? apiKey, string? baseUrlOverride = null)
    {
        if (string.IsNullOrWhiteSpace(connectionId))
        {
            return new ProviderError.InvalidConfig("empty_connection_id");
        }
        if (apiKey is null)
        {
            return new ProviderError.InvalidConfig("missing_api_key");
        }
        var url = ConnectionValidation.BaseUrl(baseUrlOverride ?? DefaultBaseUrl);
        if (!url.TryGetValue(out var uri))
        {
            return url.Error;
        }
        if (ConnectionValidation.Key(apiKey, ConnectionKind.GoogleGemini) is { } keyError)
        {
            return keyError; // PRV-005: the reason code never echoes the key.
        }
        return new GeminiConnection(connectionId, uri, apiKey);
    }
}
