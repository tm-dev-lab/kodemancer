using System.Net.Http.Headers;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers.ChatCompletions;

/// <summary>Transport collaborators and callbacks of a <see cref="ChatCompletionsBackend"/>.</summary>
public sealed record ChatCompletionsBackendOptions
{
    public TransportOptions Transport { get; init; } = TransportOptions.Default;

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>PRV-020: the process-wide registry by default.</summary>
    public PacerRegistry Pacers { get; init; } = PacerRegistry.Shared;

    /// <summary>Retry, throttle and pace notices (PRV-016, PRV-018, PRV-020); may be null.</summary>
    public Action<TransportNotice>? OnNotice { get; init; }

    /// <summary>PRV-056: the diagnosis of a cut stream, before its error propagates; may be null.</summary>
    public Action<CutDiagnosis>? OnCut { get; init; }
}

/// <summary>
/// <see cref="IModelBackend"/> over the OpenAI Chat Completions wire (PRV-028..PRV-030) for OpenAI and
/// compatible endpoints (OpenRouter, Ollama, DeepSeek, Qwen, any base URL). Every attempt goes
/// through the pacer of (connection, model) (PRV-020, M1-02 Decision Log) and the retry executor
/// (PRV-013..PRV-017). Context overflow is mapped to <c>context_length_exceeded</c> and surfaces at
/// once (PRV-027). The optional-field relax ladder (PRV-025/026) belongs to M1-12.
/// </summary>
public sealed partial class ChatCompletionsBackend : IModelBackend
{
    private readonly ChatCompletionsConnection _connection;
    private readonly ProviderHttpSender _sender;
    private readonly RetryExecutor _retry;
    private readonly ChatCompletionsBackendOptions _options;
    private readonly SecretRedactor _redactor;

    public ChatCompletionsBackend(ChatCompletionsConnection connection, HttpClient client, ChatCompletionsBackendOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(client);
        _connection = connection;
        _options = options ?? new ChatCompletionsBackendOptions();
        _sender = new ProviderHttpSender(client, _options.Transport, _options.Time);
        _retry = new RetryExecutor(_options.Transport, _options.Time);
        _redactor = connection.ApiKey is { } key ? SecretRedactor.For(key) : SecretRedactor.None;
    }

    public async Task<Result<ModelResponse, ProviderError>> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var body = ChatRequestWriter.Write(request, _connection.MaxTokensField, stream: false);
        if (!body.TryGetValue(out var bytes))
        {
            return body.Error;
        }
        var call = new CallContext(request, bytes, _options.Pacers.For(_connection.ConnectionId, request.Model),
            PaceCostEstimator.Estimate(request, _options.Transport));
        var outcome = await _retry.RunAsync((_, ct) => AttemptAsync(call, ct), _options.OnNotice, cancellationToken).ConfigureAwait(false);
        return AdapterAttempts.Unwrap(outcome);
    }

    private async Task<Result<Result<ModelResponse, ProviderError>, AttemptFailure>> AttemptAsync(CallContext call, CancellationToken ct)
    {
        using var ticket = await ReserveAsync(call, ct).ConfigureAwait(false);
        var message = NewRequest(call.Body, stream: false);
        if (!message.TryGetValue(out var http))
        {
            return AdapterAttempts.Terminal(message.Error);
        }
        using (http)
        {
            ticket.MarkSent();
            var sent = await _sender.SendAsync(http, ct).ConfigureAwait(false);
            if (!sent.TryGetValue(out var reply))
            {
                return new AttemptFailure(sent.Error);
            }
            AdapterAttempts.Observe(call.Pacer, reply.Headers, _options.Time);
            if (!reply.IsSuccess)
            {
                return HttpFailure(call.Pacer, reply.StatusCode, reply.Headers, reply.Body);
            }
            return AdapterAttempts.Settle(call.Pacer, ticket, ChatResponseReader.Parse(reply.Body), deliveredOutput: false);
        }
    }

    private Result<HttpRequestMessage, ProviderError> NewRequest(byte[] body, bool stream)
    {
        var http = new HttpRequestMessage(HttpMethod.Post, _connection.Endpoint)
        {
            Content = new ByteArrayContent(body),
        };
        http.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        http.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(stream ? "text/event-stream" : "application/json"));
        if (_connection.ApiKey is { } key)
        {
            var auth = AuthHeaders.Apply(http, ConnectionKind.ApiKey, key); // PRV-005: only Bearer.
            if (!auth.IsSuccess)
            {
                http.Dispose();
                return auth.Error;
            }
        }
        return http;
    }

    private Task<PaceTicket> ReserveAsync(CallContext call, CancellationToken ct) =>
        AdapterAttempts.ReserveAsync(call.Pacer, call.Estimate, _options.OnNotice, ct);

    private Result<Result<ModelResponse, ProviderError>, AttemptFailure> HttpFailure(
        RateLimitPacer pacer, int status, HttpResponseHeaders headers, ReadOnlySpan<byte> body) =>
        AdapterAttempts.HttpFailure(pacer, status, headers, body, ConnectionKind.ApiKey, _options.Time);

    private sealed record CallContext(ModelRequest Request, byte[] Body, RateLimitPacer Pacer, long Estimate);
}
