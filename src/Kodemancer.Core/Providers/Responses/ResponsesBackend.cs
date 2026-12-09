using System.Net.Http.Headers;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers.Responses;

/// <summary>Transport collaborators and callbacks of a <see cref="ResponsesBackend"/>.</summary>
public sealed record ResponsesBackendOptions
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
/// <see cref="IModelBackend"/> over the stateless OpenAI Responses wire (PRV-031..PRV-035,
/// <c>store:false</c>). Output items are kept as opaque parts and resent on the next turn, encrypted
/// reasoning included (PRV-033); the loop's synthetic call ids are mirrored into them (PRV-058).
/// Every attempt goes through the pacer of (connection, model) (PRV-020) and the retry executor
/// (PRV-013..PRV-017), exactly as on Chat (M1-08). Context overflow is mapped to
/// <c>context_length_exceeded</c> and surfaces at once (PRV-027). The relax ladder (PRV-025/026) is M1-12's.
/// </summary>
public sealed partial class ResponsesBackend : IModelBackend
{
    private readonly ResponsesConnection _connection;
    private readonly ProviderHttpSender _sender;
    private readonly RetryExecutor _retry;
    private readonly ResponsesBackendOptions _options;
    private readonly SecretRedactor _redactor;

    public ResponsesBackend(ResponsesConnection connection, HttpClient client, ResponsesBackendOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(client);
        _connection = connection;
        _options = options ?? new ResponsesBackendOptions();
        _sender = new ProviderHttpSender(client, _options.Transport, _options.Time);
        _retry = new RetryExecutor(_options.Transport, _options.Time);
        _redactor = connection.ApiKey is { } key ? SecretRedactor.For(key) : SecretRedactor.None;
    }

    public async Task<Result<ModelResponse, ProviderError>> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var body = ResponsesRequestWriter.Write(request, stream: false);
        if (!body.TryGetValue(out var bytes))
        {
            return body.Error;
        }
        var call = NewCall(request, bytes);
        var outcome = await _retry.RunAsync((_, ct) => AttemptAsync(call, ct), _options.OnNotice, cancellationToken).ConfigureAwait(false);
        return AdapterAttempts.Unwrap(outcome);
    }

    private CallContext NewCall(ModelRequest request, byte[] body) =>
        new(body, _options.Pacers.For(_connection.ConnectionId, request.Model), PaceCostEstimator.Estimate(request, _options.Transport));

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
            return AdapterAttempts.Settle(call.Pacer, ticket, ResponsesResponseReader.Parse(reply.Body), deliveredOutput: false);
        }
    }

    private Task<PaceTicket> ReserveAsync(CallContext call, CancellationToken ct) =>
        AdapterAttempts.ReserveAsync(call.Pacer, call.Estimate, _options.OnNotice, ct);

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

    private Result<Result<ModelResponse, ProviderError>, AttemptFailure> HttpFailure(
        RateLimitPacer pacer, int status, HttpResponseHeaders headers, ReadOnlySpan<byte> body) =>
        AdapterAttempts.HttpFailure(pacer, status, headers, body, ConnectionKind.ApiKey, _options.Time);

    private sealed record CallContext(byte[] Body, RateLimitPacer Pacer, long Estimate);
}
