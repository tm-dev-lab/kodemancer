using System.Net.Http.Headers;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Relax;
using Kodemancer.Core.Providers.Transport;
using Attempt = Kodemancer.Core.Models.Result<
    Kodemancer.Core.Models.Result<Kodemancer.Core.Models.ModelResponse, Kodemancer.Core.Models.ProviderError>,
    Kodemancer.Core.Providers.Transport.AttemptFailure>;

namespace Kodemancer.Core.Providers.Anthropic;

/// <summary>Transport collaborators and callbacks of an <see cref="AnthropicBackend"/>.</summary>
public sealed record AnthropicBackendOptions
{
    public TransportOptions Transport { get; init; } = TransportOptions.Default;

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>PRV-020: the process-wide registry by default.</summary>
    public PacerRegistry Pacers { get; init; } = PacerRegistry.Shared;

    /// <summary>PRV-025/PRV-038/PRV-042: refusals learned per (connection, model); the process-wide registry by default.</summary>
    public RelaxMemory Relax { get; init; } = RelaxMemory.Shared;

    /// <summary>Retry, throttle and pace notices (PRV-016, PRV-018, PRV-020); may be null.</summary>
    public Action<TransportNotice>? OnNotice { get; init; }

    /// <summary>PRV-056: the diagnosis of a cut stream, before its error propagates; may be null.</summary>
    public Action<CutDiagnosis>? OnCut { get; init; }
}

/// <summary>
/// <see cref="IModelBackend"/> over the Anthropic Messages wire (PRV-036..PRV-046). Content blocks are
/// kept as opaque parts and resent on the next turn, thinking signatures included (PRV-040); the loop's
/// synthetic call ids are mirrored into them (PRV-058) and signed reasoning is dropped only in shapes the
/// API accepts (PRV-059, PRV-060). Prompt-cache breakpoints sit on stable anchors (PRV-063).
/// <c>max_tokens</c> is the model limit lowered by the pair's output ceiling (PRV-022, PRV-038), resolved
/// per attempt, so a 429 citing output tokens lowers the retry. Every attempt goes through the pacer of
/// (connection, model) (PRV-020, PRV-021: <c>anthropic-ratelimit-*</c> headers) and the retry executor
/// (PRV-013..PRV-017: 529 is transient, 429 follows the throttle schedule with Retry-After), exactly as
/// the other adapters (M1-08, M1-09). Context overflow ("prompt is too long", ...) becomes
/// <c>context_length_exceeded</c> and surfaces at once (PRV-027). <c>pause_turn</c> continues (PRV-043).
/// A 400 naming an optional field walks the relax ladder (PRV-025, PRV-038, PRV-039, PRV-042; <see cref="AnthropicRelax"/>).
/// </summary>
public sealed partial class AnthropicBackend : IModelBackend
{
    /// <summary>The beta that budget-style thinking needs for thinking between tool calls (adaptive has it built in).</summary>
    public const string InterleavedThinkingBeta = "interleaved-thinking-2025-05-14";

    private readonly AnthropicConnection _connection;
    private readonly ProviderHttpSender _sender;
    private readonly RetryExecutor _retry;
    private readonly AnthropicBackendOptions _options;
    private readonly SecretRedactor _redactor;

    public AnthropicBackend(AnthropicConnection connection, HttpClient client, AnthropicBackendOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(client);
        _connection = connection;
        _options = options ?? new AnthropicBackendOptions();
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
        var session = new PauseTurnSession(request);
        var ladder = NewLadder(request);
        while (true)
        {
            var call = NewCall(session.Request, stream: false, ladder);
            var result = await AdapterAttempts.RunRelaxingAsync(_retry, _options.OnNotice, ladder, (_, ct) => AttemptAsync(call, ct), cancellationToken)
                .ConfigureAwait(false);
            if (!result.IsSuccess || call.Turn is not { } turn)
            {
                return result;
            }
            if (!session.Continue(turn))
            {
                return Mark(call, request, session.Finish(turn));
            }
            ladder.Close(); // PRV-043: a 400 on a continuation surfaces as an error, with no loop.
        }
    }

    /// <summary>
    /// One ladder per call. Only the first request relaxes; once it is accepted the ladder closes, and the
    /// <c>pause_turn</c> continuations are built with the state already in force but never relax (PRV-043).
    /// </summary>
    private RelaxLadder NewLadder(ModelRequest request) =>
        new(_options.Relax.For(_connection.ConnectionId, request.Model), _options.OnNotice);

    private Result<ModelResponse, ProviderError> Mark(CallContext call, ModelRequest original, Result<ModelResponse, ProviderError> result) =>
        result.IsSuccess ? AnthropicRelax.Mark(call.Ladder, original, _connection.Thinking, MaxTokens(call), result.Value) : result;

    /// <summary>A static config error found before anything is sent (PRV-057, PRV-058).</summary>
    private ProviderError? Validate(ModelRequest request)
    {
        var body = AnthropicRequestWriter.Write(request, Settings(_connection.ModelMaxTokens(request.Model), stream: false));
        return body.IsSuccess ? null : body.Error;
    }

    private CallContext NewCall(ModelRequest request, bool stream, RelaxLadder ladder) =>
        new(request, stream, _options.Pacers.For(_connection.ConnectionId, request.Model), PaceCostEstimator.Estimate(request, _options.Transport), ladder);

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
                return HttpFailure(call, prepared.MaxTokens, reply.StatusCode, reply.Headers, reply.Body);
            }
            return Settle(call, ticket, AnthropicResponseReader.ParseTurn(reply.Body, call.Request.ResponseJson), deliveredOutput: false);
        }
    }

    private Task<PaceTicket> ReserveAsync(CallContext call, CancellationToken ct) =>
        AdapterAttempts.ReserveAsync(call.Pacer, call.Estimate, _options.OnNotice, ct);

    /// <summary>
    /// PRV-022/PRV-038: the model limit (known, else 32000; the request's own cap when lower), lowered by
    /// the pair's output ceiling (the <c>output-tokens-limit</c> header and one learned 429 reduction).
    /// </summary>
    private int MaxTokens(CallContext call)
    {
        var limit = _connection.ModelMaxTokens(call.Request.Model);
        if (call.Request.MaxOutputTokens is > 0 and var cap && cap < limit)
        {
            limit = cap;
        }
        if (call.Ladder.MaxTokens is { } relaxed && relaxed < limit)
        {
            limit = relaxed; // PRV-038: this call's reduction or the pair's learned limit.
        }
        return (int)Math.Max(1, Math.Min(int.MaxValue, call.Pacer.OutputCeiling.Resolve(limit)));
    }

    private AnthropicRequestWriter.Settings Settings(int maxTokens, bool stream) =>
        new(maxTokens, _connection.Thinking, stream);

    private Result<PreparedRequest, ProviderError> NewRequest(CallContext call)
    {
        var maxTokens = MaxTokens(call);
        var style = AnthropicRelax.Style(call.Ladder, _connection.Thinking);
        var settings = new AnthropicRequestWriter.Settings(maxTokens, style, call.Stream)
        {
            Display = !call.Ladder.Has(RelaxSteps.ThinkingDisplay),
            OutputConfig = !call.Ladder.Has(RelaxSteps.Effort),
            SearchType = AnthropicRelax.SearchType(call.Ladder, call.Request),
        };
        var body = AnthropicRequestWriter.Write(call.Request, settings);
        if (!body.TryGetValue(out var bytes))
        {
            return body.Error;
        }
        var http = new HttpRequestMessage(HttpMethod.Post, _connection.Endpoint)
        {
            Content = new ByteArrayContent(bytes),
        };
        http.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        http.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(call.Stream ? "text/event-stream" : "application/json"));
        // PRV-005: x-api-key and anthropic-version, no Authorization.
        var auth = AuthHeaders.Apply(http, ConnectionKind.Anthropic, _connection.ApiKey);
        if (!auth.IsSuccess)
        {
            http.Dispose();
            return auth.Error;
        }
        if (style == AnthropicThinkingStyle.Budget && call.Request.Effort is not null)
        {
            http.Headers.TryAddWithoutValidation("anthropic-beta", InterleavedThinkingBeta);
        }
        return new PreparedRequest(http, maxTokens);
    }

    /// <summary>
    /// A non-success status, classified in the Anthropic dialect (PRV-013, PRV-023 spend and credit limits,
    /// PRV-027 overflow). A 429 that cites output tokens lowers the pair's output ceiling once (PRV-022),
    /// so the throttled retry asks for less.
    /// </summary>
    private Attempt HttpFailure(CallContext call, int maxTokens, int status, HttpResponseHeaders headers, ReadOnlySpan<byte> body)
    {
        var failure = AdapterAttempts.HttpFailure(call.Pacer, status, headers, body, ConnectionKind.Anthropic, _options.Time);
        if (status == 429 && !failure.IsSuccess && failure.Error.Error is ProviderError.HttpStatus)
        {
            call.Pacer.OutputCeiling.TryReduceFrom429(ErrorFields.FromBody(body)?.Message, maxTokens);
        }
        if (status == 400 && !failure.IsSuccess
            && AnthropicRelax.TryRelax(call.Ladder, RelaxText.From(body), call.Request, _connection.Thinking, maxTokens))
        {
            return AdapterAttempts.Relaxed(failure);
        }
        return failure;
    }

    /// <summary>Records the parsed turn (for <c>pause_turn</c>) and settles the attempt (PRV-020 usage correction).</summary>
    private static Attempt Settle(CallContext call, PaceTicket ticket, AnthropicTurn turn, bool deliveredOutput)
    {
        var settled = AdapterAttempts.Settle(call.Pacer, ticket, turn.Result, deliveredOutput);
        call.Turn = turn.Result.IsSuccess ? turn : null;
        return settled;
    }

    private sealed record PreparedRequest(HttpRequestMessage Http, int MaxTokens);

    private sealed class CallContext(ModelRequest request, bool stream, RateLimitPacer pacer, long estimate, RelaxLadder ladder)
    {
        public RelaxLadder Ladder { get; } = ladder;

        public ModelRequest Request { get; } = request;

        public bool Stream { get; } = stream;

        public RateLimitPacer Pacer { get; } = pacer;

        public long Estimate { get; } = estimate;

        /// <summary>The last successfully parsed turn of this call's attempts.</summary>
        public AnthropicTurn? Turn { get; set; }
    }
}
