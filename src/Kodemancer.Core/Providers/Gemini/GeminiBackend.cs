using System.Net.Http.Headers;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Relax;
using Kodemancer.Core.Providers.Transport;
using Attempt = Kodemancer.Core.Models.Result<
    Kodemancer.Core.Models.Result<Kodemancer.Core.Models.ModelResponse, Kodemancer.Core.Models.ProviderError>,
    Kodemancer.Core.Providers.Transport.AttemptFailure>;

namespace Kodemancer.Core.Providers.Gemini;

/// <summary>Transport collaborators and callbacks of a <see cref="GeminiBackend"/>.</summary>
public sealed record GeminiBackendOptions
{
    public TransportOptions Transport { get; init; } = TransportOptions.Default;

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>PRV-020: the process-wide registry by default.</summary>
    public PacerRegistry Pacers { get; init; } = PacerRegistry.Shared;

    /// <summary>PRV-049: refusals learned per (connection, model); the process-wide registry by default.</summary>
    public RelaxMemory Relax { get; init; } = RelaxMemory.Shared;

    /// <summary>Retry, throttle and pace notices (PRV-016, PRV-018, PRV-020); may be null.</summary>
    public Action<TransportNotice>? OnNotice { get; init; }

    /// <summary>PRV-056: the diagnosis of a cut stream, before its error propagates; may be null.</summary>
    public Action<CutDiagnosis>? OnCut { get; init; }
}

/// <summary>
/// <see cref="IModelBackend"/> over the stateless Gemini Interactions wire (PRV-047..PRV-052, <c>store:false</c>).
/// Returned steps are kept as opaque parts and resent on the next turn, thought signatures included (PRV-048);
/// the loop's synthetic call ids are mirrored into them (PRV-058); a call whose signed thought is gone (a
/// rebuilt or rewritten turn, PRV-059, or one released by the loop) gets the documented bypass thought
/// (PRV-048). <c>max_output_tokens</c> is sent only when known and is lowered by the pair's output ceiling,
/// resolved per attempt so a 429 that cites output tokens lowers the retry (PRV-022). Every attempt goes
/// through the pacer of (connection, model) (PRV-020, PRV-021) and the retry executor (PRV-013..PRV-017:
/// 503 <c>UNAVAILABLE</c> is transient; 429 <c>RESOURCE_EXHAUSTED</c> follows the throttle schedule, its wait
/// from Retry-After or the body's <c>retryDelay</c>, PRV-024; a daily quota pauses, PRV-023), exactly as the
/// other adapters (M1-08..M1-10). Context overflow becomes <c>context_length_exceeded</c> and surfaces at
/// once (PRV-027). A 400 naming an optional field walks the PRV-049 relax ladder (<see cref="GeminiRelax"/>).
/// </summary>
public sealed partial class GeminiBackend : IModelBackend
{
    private readonly GeminiConnection _connection;
    private readonly ProviderHttpSender _sender;
    private readonly RetryExecutor _retry;
    private readonly GeminiBackendOptions _options;
    private readonly SecretRedactor _redactor;

    public GeminiBackend(GeminiConnection connection, HttpClient client, GeminiBackendOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(client);
        _connection = connection;
        _options = options ?? new GeminiBackendOptions();
        _sender = new ProviderHttpSender(client, _options.Transport, _options.Time);
        _retry = new RetryExecutor(_options.Transport, _options.Time);
        _redactor = SecretRedactor.For(connection.ApiKey);
    }

    public async Task<Result<ModelResponse, ProviderError>> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Validate(request) is { } invalid)
        {
            return invalid;
        }
        var call = NewCall(request, stream: false);
        var result = await AdapterAttempts.RunRelaxingAsync(_retry, _options.OnNotice, call.Ladder, (_, ct) => AttemptAsync(call, ct), cancellationToken)
            .ConfigureAwait(false);
        return result.IsSuccess ? GeminiRelax.Mark(call.Ladder, request, result.Value) : result;
    }

    /// <summary>A static config error found before anything is sent (PRV-057, PRV-058).</summary>
    private static ProviderError? Validate(ModelRequest request)
    {
        var body = GeminiRequestWriter.Write(request, new GeminiRequestWriter.Settings(null, Stream: false));
        return body.IsSuccess ? null : body.Error;
    }

    private CallContext NewCall(ModelRequest request, bool stream) =>
        new(request, stream, _options.Pacers.For(_connection.ConnectionId, request.Model), PaceCostEstimator.Estimate(request, _options.Transport),
            new RelaxLadder(_options.Relax.For(_connection.ConnectionId, request.Model), _options.OnNotice));

    private async Task<Attempt> AttemptAsync(CallContext call, CancellationToken ct)
    {
        using var ticket = await ReserveAsync(call, ct).ConfigureAwait(false);
        var message = NewRequest(call);
        if (!message.TryGetValue(out var prepared))
        {
            return AdapterAttempts.Terminal(message.Error);
        }
        using (prepared.Http)
        {
            ticket.MarkSent();
            var sent = await _sender.SendAsync(prepared.Http, ct).ConfigureAwait(false);
            if (!sent.TryGetValue(out var reply))
            {
                return new AttemptFailure(sent.Error);
            }
            AdapterAttempts.Observe(call.Pacer, reply.Headers, _options.Time);
            if (!reply.IsSuccess)
            {
                return HttpFailure(call, prepared.MaxOutputTokens, reply.StatusCode, reply.Headers, reply.Body);
            }
            return AdapterAttempts.Settle(call.Pacer, ticket, GeminiResponseReader.Parse(reply.Body), deliveredOutput: false);
        }
    }

    private Task<PaceTicket> ReserveAsync(CallContext call, CancellationToken ct) =>
        AdapterAttempts.ReserveAsync(call.Pacer, call.Estimate, _options.OnNotice, ct);

    /// <summary>
    /// PRV-022/PRV-047: the smallest of the model's known limit, the request's own cap and the pair's output
    /// ceiling (a learned 429 reduction); null when none of them is known (the field is then omitted).
    /// </summary>
    private int? MaxOutputTokens(CallContext call)
    {
        long limit = _connection.ModelMaxTokens(call.Request.Model) ?? long.MaxValue;
        if (call.Request.MaxOutputTokens is > 0 and var cap && cap < limit)
        {
            limit = cap;
        }
        if (call.Ladder.MaxTokens is { } relaxed && relaxed < limit)
        {
            limit = relaxed; // PRV-049 step 4 / PRV-038: this call's reduction or the pair's learned limit.
        }
        var resolved = call.Pacer.OutputCeiling.Resolve(limit);
        return resolved == long.MaxValue ? null : (int)Math.Max(1, Math.Min(int.MaxValue, resolved));
    }

    private Result<PreparedRequest, ProviderError> NewRequest(CallContext call)
    {
        var maxOutputTokens = MaxOutputTokens(call);
        var settings = new GeminiRequestWriter.Settings(maxOutputTokens, call.Stream)
        {
            ThinkingLevel = !call.Ladder.Has(RelaxSteps.Thinking),
            ThinkingSummaries = !call.Ladder.Has(RelaxSteps.Thinking) && !call.Ladder.Has(RelaxSteps.ThinkingSummary),
        };
        var body = GeminiRequestWriter.Write(GeminiRelax.Apply(call.Ladder, call.Request), settings);
        if (!body.TryGetValue(out var bytes))
        {
            return body.Error;
        }
        // PRV-005/PRV-007: the endpoint carries no key and no query; the key goes only in x-goog-api-key.
        var http = new HttpRequestMessage(HttpMethod.Post, _connection.Endpoint)
        {
            Content = new ByteArrayContent(bytes),
        };
        http.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        http.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(call.Stream ? "text/event-stream" : "application/json"));
        var auth = AuthHeaders.Apply(http, ConnectionKind.GoogleGemini, _connection.ApiKey);
        if (!auth.IsSuccess)
        {
            http.Dispose();
            return auth.Error;
        }
        return new PreparedRequest(http, maxOutputTokens);
    }

    /// <summary>
    /// A non-success status, classified in the Gemini dialect (PRV-013, PRV-023 daily quota, PRV-024 body
    /// retry delay, PRV-027 overflow). A 429 that cites output tokens lowers the pair's output ceiling once
    /// (PRV-022), so the throttled retry asks for less.
    /// </summary>
    private Attempt HttpFailure(CallContext call, int? maxOutputTokens, int status, HttpResponseHeaders headers, ReadOnlySpan<byte> body)
    {
        var failure = AdapterAttempts.HttpFailure(call.Pacer, status, headers, body, ConnectionKind.GoogleGemini, _options.Time);
        if (status == 429 && !failure.IsSuccess && failure.Error.Error is ProviderError.HttpStatus)
        {
            call.Pacer.OutputCeiling.TryReduceFrom429(ErrorFields.FromBody(body)?.Message, maxOutputTokens ?? GeminiConnection.AssumedOutputLimit);
        }
        if (status == 400 && !failure.IsSuccess && GeminiRelax.TryRelax(call.Ladder, RelaxText.From(body), call.Request, maxOutputTokens))
        {
            return AdapterAttempts.Relaxed(failure);
        }
        return failure;
    }

    private sealed record PreparedRequest(HttpRequestMessage Http, int? MaxOutputTokens);

    private sealed record CallContext(ModelRequest Request, bool Stream, RateLimitPacer Pacer, long Estimate, RelaxLadder Ladder);
}
