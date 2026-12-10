using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Hosting;

/// <summary>M3-25: how one connection answered <c>config check --test-keys</c>.</summary>
public enum KeyTestStatus
{
    Ok,

    /// <summary>The provider refused the key (HTTP 401 or 403).</summary>
    Refused,

    /// <summary>Timeout or no connection.</summary>
    Unreachable,

    /// <summary>Any other answer or binding problem; <see cref="KeyTestResult.Code"/> says which.</summary>
    Failed,

    /// <summary>No tier uses the connection, so there is no model to ask.</summary>
    NotTested,
}

/// <summary>One connection's result: a code and the model asked, never a key.</summary>
public sealed record KeyTestResult(string ConnectionId, string? Model, KeyTestStatus Status, string Code);

/// <summary>
/// M3-25: key checks shared by the CLI and the app. <see cref="TestAsync"/> makes one minimal request per configured
/// connection through the same backend services as a run (so the transport may retry a 429, 5xx or failed connection
/// within the caller's timeout; a 401/403 is final and never retried); <see cref="ShapeWarning"/> spots a key of an unexpected shape.
/// </summary>
public static class KeyChecks
{
    public const string KeyShapeUnexpected = "key_shape_unexpected";

    /// <summary>
    /// A warning code when the key does not look like the lab's keys (Anthropic: <c>sk-ant-</c>; OpenAI: <c>sk-</c>), else
    /// null. Unknown labs and custom endpoints are not judged. Never returns or quotes the key.
    /// </summary>
    public static string? ShapeWarning(ConnectionConfig connection, string key)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(key);
        var expected = ExpectedPrefix(connection);
        return expected is null || key.StartsWith(expected, StringComparison.Ordinal) ? null : KeyShapeUnexpected;
    }

    /// <summary>The prefix the connection's keys start with, or null when not known.</summary>
    public static string? ExpectedPrefix(ConnectionConfig connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var lab = connection.Lab;
        if (lab == "anthropic" || (lab is null && connection.Protocol == ProtocolFamily.AnthropicMessages && connection.BaseUrl is null))
            return "sk-ant-";
        if (lab == "openai" || (lab is null && connection.Protocol == ProtocolFamily.OpenAIResponses
            && (connection.BaseUrl is null || connection.BaseUrl.Contains("api.openai.com", StringComparison.OrdinalIgnoreCase))))
            return "sk-";
        return null;
    }

    public static async Task<IReadOnlyList<KeyTestResult>> TestAsync(HostContext host, ModelConfig config, ModelBinder binder, TimeSpan timeout,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(binder);
        var results = new List<KeyTestResult>();
        foreach (var c in config.Connections)
        {
            var tier = Enum.GetValues<Tier>().Cast<Tier?>().FirstOrDefault(t => config.Tiers.TryGetValue(t!.Value, out var b) && b.Connection == c.Id);
            if (tier is not { } bound)
            {
                results.Add(new(c.Id, null, KeyTestStatus.NotTested, "no_tier"));
                continue;
            }
            var resolved = DeliveryComposer.Bound(host, binder.Resolve(bound));
            if (!resolved.TryGetValue(out var model))
            {
                results.Add(new(c.Id, config.Tiers[bound].Model, KeyTestStatus.Failed, resolved.Error.Code));
                continue;
            }
            results.Add(await AskAsync(c.Id, model, timeout, ct).ConfigureAwait(false));
        }
        return results;
    }

    private static async Task<KeyTestResult> AskAsync(string connection, ResolvedModel model, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var request = new ModelRequest(model.Model, new EquatableList<ChatMessage>([ChatMessage.User("Reply with OK.")])) { MaxOutputTokens = 16 };
        Result<ModelResponse, ProviderError> answer;
        try
        {
            answer = await model.Backend.CompleteAsync(request, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(connection, model.Model, KeyTestStatus.Unreachable, "timeout");
        }
        if (answer.IsSuccess)
            return new(connection, model.Model, KeyTestStatus.Ok, "ok");
        return answer.Error switch
        {
            ProviderError.HttpStatus { StatusCode: 401 or 403 } h => new(connection, model.Model, KeyTestStatus.Refused, "http_" + h.StatusCode),
            ProviderError.Timeout => new(connection, model.Model, KeyTestStatus.Unreachable, "timeout"),
            ProviderError.ConnectFailed => new(connection, model.Model, KeyTestStatus.Unreachable, "connect_failed"),
            ProviderError.HttpStatus h => new(connection, model.Model, KeyTestStatus.Failed, "http_" + h.StatusCode),
            ProviderError.InvalidConfig i => new(connection, model.Model, KeyTestStatus.Failed, i.ReasonCode),
            ProviderError.Limit l => new(connection, model.Model, KeyTestStatus.Failed, "limit_" + l.Kind.ToString().ToLowerInvariant()),
            ProviderError.BadResponse b => new(connection, model.Model, KeyTestStatus.Failed, "bad_response_" + b.Kind.ToString().ToLowerInvariant()),
            _ => new(connection, model.Model, KeyTestStatus.Failed, "provider_error"),
        };
    }
}
