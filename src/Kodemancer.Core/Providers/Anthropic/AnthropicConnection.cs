using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers.Anthropic;

/// <summary>How an effort is turned into the request's <c>thinking</c> field (PRV-003, PRV-039).</summary>
public enum AnthropicThinkingStyle
{
    /// <summary><c>thinking:{type:"adaptive", display:"summarized"}</c> plus <c>output_config.effort</c>: current models.</summary>
    Adaptive,

    /// <summary>
    /// <c>thinking:{type:"enabled", budget_tokens}</c> with the budget derived from the effort (PRV-039 step 6),
    /// plus <c>output_config.effort</c>: older models that reject adaptive thinking. Also the step the
    /// M1-12 relax ladder moves to after a 400 that refuses <c>adaptive</c>.
    /// </summary>
    Budget,

    /// <summary>No <c>thinking</c> field (the effort still goes to <c>output_config</c>): where the PRV-039 ladder ends.</summary>
    Off,
}

/// <summary>
/// An <c>anthropic</c> connection (PRV-004): the fixed endpoint <c>https://api.anthropic.com</c> unless an
/// advanced override URL is given (http or https, a host, no userinfo, query or fragment; trailing
/// <c>/</c> trimmed), and a required key sent as <c>x-api-key</c> (PRV-005). The key never prints itself
/// (PRV-007). Build it with <see cref="Create"/>.
/// </summary>
public sealed record AnthropicConnection
{
    /// <summary>PRV-004: the native endpoint.</summary>
    public const string DefaultBaseUrl = "https://api.anthropic.com";

    /// <summary>PRV-038: <c>max_tokens</c> when the model's limit is unknown.</summary>
    public const int DefaultMaxTokens = 32000;

    private AnthropicConnection(string connectionId, Uri baseUrl, SecretValue apiKey, AnthropicThinkingStyle thinking)
    {
        ConnectionId = connectionId;
        BaseUrl = baseUrl;
        ApiKey = apiKey;
        Thinking = thinking;
    }

    /// <summary>Keys the process-wide pacer together with the model (PRV-020).</summary>
    public string ConnectionId { get; }

    /// <summary>The base URL without a trailing <c>/</c> (PRV-004).</summary>
    public Uri BaseUrl { get; }

    public SecretValue ApiKey { get; }

    public AnthropicThinkingStyle Thinking { get; }

    /// <summary>
    /// PRV-038: the known output limit per model (Models API or catalog, M1-12). A model not listed uses
    /// <see cref="DefaultMaxTokens"/>. The output ceiling (PRV-022) can only lower it.
    /// </summary>
    public IReadOnlyDictionary<string, int> KnownMaxTokens { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>PRV-036: the Messages wire posts to <c>/v1/messages</c>.</summary>
    public Uri Endpoint => ConnectionValidation.Endpoint(BaseUrl, "/v1/messages");

    /// <summary>The model's output limit: the known one, else <see cref="DefaultMaxTokens"/> (PRV-038).</summary>
    public int ModelMaxTokens(string model) =>
        KnownMaxTokens.TryGetValue(model, out var known) && known > 0 ? known : DefaultMaxTokens;

    /// <summary>Validates the optional override URL (PRV-004) and the key as a header value (PRV-005).</summary>
    public static Result<AnthropicConnection, ProviderError> Create(
        string connectionId, SecretValue? apiKey, string? baseUrlOverride = null, AnthropicThinkingStyle thinking = AnthropicThinkingStyle.Adaptive)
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
        if (ConnectionValidation.Key(apiKey, ConnectionKind.Anthropic) is { } keyError)
        {
            return keyError; // PRV-005: the reason code never echoes the key.
        }
        return new AnthropicConnection(connectionId, uri, apiKey, thinking);
    }
}
