using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers.ChatCompletions;

/// <summary>Which body field carries <see cref="ModelRequest.MaxOutputTokens"/>.</summary>
public enum MaxTokensField
{
    /// <summary><c>max_tokens</c>: what OpenAI-compatible servers (Ollama, DeepSeek, Qwen, OpenRouter) accept.</summary>
    MaxTokens,

    /// <summary><c>max_completion_tokens</c>: OpenAI's current name; its reasoning models reject <c>max_tokens</c>.</summary>
    MaxCompletionTokens,
}

/// <summary>
/// An OpenAI-compatible <c>api_key</c> connection on the Chat wire (PRV-004): a free base URL, an
/// optional key (Ollama needs none) and the max-tokens field name. Build it with <see cref="Create"/>.
/// The key never prints itself (PRV-007).
/// </summary>
public sealed record ChatCompletionsConnection
{
    private ChatCompletionsConnection(string connectionId, Uri baseUrl, SecretValue? apiKey, MaxTokensField maxTokensField)
    {
        ConnectionId = connectionId;
        BaseUrl = baseUrl;
        ApiKey = apiKey;
        MaxTokensField = maxTokensField;
    }

    /// <summary>Keys the process-wide pacer together with the model (PRV-020).</summary>
    public string ConnectionId { get; }

    /// <summary>The base URL without a trailing <c>/</c> (PRV-004).</summary>
    public Uri BaseUrl { get; }

    /// <summary>Null sends no <c>Authorization</c> header (a local Ollama).</summary>
    public SecretValue? ApiKey { get; }

    public MaxTokensField MaxTokensField { get; }

    /// <summary>PRV-004: the Chat wire posts to <c>/chat/completions</c> under the base URL.</summary>
    public Uri Endpoint => new(BaseUrl.AbsoluteUri.TrimEnd('/') + "/chat/completions");

    /// <summary>
    /// Validates the base URL (PRV-004: http or https, a host, no userinfo, query or fragment;
    /// trailing <c>/</c> trimmed; empty is a config error). Without <paramref name="maxTokensField"/>,
    /// <c>api.openai.com</c> gets <c>max_completion_tokens</c> and every other host <c>max_tokens</c>.
    /// </summary>
    public static Result<ChatCompletionsConnection, ProviderError> Create(
        string connectionId, string baseUrl, SecretValue? apiKey, MaxTokensField? maxTokensField = null)
    {
        if (string.IsNullOrWhiteSpace(connectionId))
        {
            return new ProviderError.InvalidConfig("empty_connection_id");
        }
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
        if (apiKey is not null)
        {
            using var probe = new HttpRequestMessage();
            var auth = AuthHeaders.Apply(probe, ConnectionKind.ApiKey, apiKey);
            if (!auth.IsSuccess)
            {
                return auth.Error; // PRV-005: the reason code never echoes the key.
            }
        }
        var field = maxTokensField
            ?? (string.Equals(uri.Host, "api.openai.com", StringComparison.OrdinalIgnoreCase)
                ? MaxTokensField.MaxCompletionTokens
                : MaxTokensField.MaxTokens);
        return new ChatCompletionsConnection(connectionId, uri, apiKey, field);
    }
}
