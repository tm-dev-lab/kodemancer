using System.Net.Http.Headers;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>A fully read, non-streaming reply of any status. The body is within the cap (PRV-010).</summary>
public sealed record HttpReply(int StatusCode, HttpResponseHeaders Headers, string? ContentType, byte[] Body)
{
    public bool IsSuccess => StatusCode is >= 200 and < 300;
}

/// <summary>
/// A streaming reply whose headers arrived. The body is read under the idle timeout and the
/// stream's total cap (PRV-009) and the byte cap (PRV-010). Dispose it when done.
/// </summary>
public sealed class StreamingReply : IDisposable
{
    private readonly HttpResponseMessage _response;
    private readonly CancellationTokenSource _totalCap;

    internal StreamingReply(HttpResponseMessage response, GuardedBody body, CancellationTokenSource totalCap)
    {
        _response = response;
        Body = body;
        _totalCap = totalCap;
    }

    public int StatusCode => (int)_response.StatusCode;

    public HttpResponseHeaders Headers => _response.Headers;

    /// <summary>The media type, or null when the server sent no Content-Type (PRV-054).</summary>
    public string? ContentType => _response.Content.Headers.ContentType?.MediaType;

    public bool IsSuccess => StatusCode is >= 200 and < 300;

    public GuardedBody Body { get; }

    public void Dispose()
    {
        Body.Dispose();
        _response.Dispose();
        _totalCap.Dispose();
    }
}

/// <summary>
/// Sends provider requests with the transport timeouts and caps. Returns the closed error
/// vocabulary for transport failures (timeout, connect failure, too large); any HTTP status is a
/// reply for <see cref="ErrorClassifier"/>. Cancelling the caller's token throws as usual.
/// </summary>
public sealed class ProviderHttpSender
{
    private readonly HttpClient _client;
    private readonly TransportOptions _options;
    private readonly TimeProvider _time;

    public ProviderHttpSender(HttpClient client, TransportOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        _client = client;
        _options = options;
        _time = time;
    }

    /// <summary>Non-streaming: one total timeout covers headers and body (PRV-009).</summary>
    public async Task<Result<HttpReply, ProviderError>> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var total = new CancellationTokenSource(_options.RequestTimeout, _time);
        var sent = await SendHeadersAsync(request, total, cancellationToken).ConfigureAwait(false);
        if (!sent.TryGetValue(out var response))
        {
            return sent.Error;
        }
        using (response)
        {
            if (TooLarge(response))
            {
                return new ProviderError.BadResponse(BadResponseKind.TooLarge);
            }
            var stream = await ReadStreamAsync(response, total, cancellationToken).ConfigureAwait(false);
            if (!stream.TryGetValue(out var raw))
            {
                return stream.Error;
            }
            using var body = new GuardedBody(raw, _options.MaxBodyBytes, idleTimeout: null, _time, total.Token);
            var content = await body.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            if (!content.TryGetValue(out var bytes))
            {
                return content.Error.ToError(deliveredOutput: false);
            }
            return new HttpReply((int)response.StatusCode, response.Headers, response.Content.Headers.ContentType?.MediaType, bytes);
        }
    }

    /// <summary>
    /// Streaming: the request timeout is an idle timeout until headers and between chunks, and the
    /// stream lives at most max(30 min, timeout) (PRV-009). A live stream is never cut by the idle value.
    /// </summary>
    public async Task<Result<StreamingReply, ProviderError>> SendStreamingAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var totalCap = new CancellationTokenSource(_options.EffectiveStreamTotalCap, _time);
        var handedOver = false;
        try
        {
            using var headersIdle = new CancellationTokenSource(_options.RequestTimeout, _time);
            using var untilHeaders = CancellationTokenSource.CreateLinkedTokenSource(totalCap.Token, headersIdle.Token);
            var sent = await SendHeadersAsync(request, untilHeaders, cancellationToken).ConfigureAwait(false);
            if (!sent.TryGetValue(out var response))
            {
                return sent.Error;
            }
            if (TooLarge(response))
            {
                response.Dispose();
                return new ProviderError.BadResponse(BadResponseKind.TooLarge);
            }
            var stream = await ReadStreamAsync(response, untilHeaders, cancellationToken).ConfigureAwait(false);
            if (!stream.TryGetValue(out var raw))
            {
                response.Dispose();
                return stream.Error;
            }
            var body = new GuardedBody(raw, _options.MaxBodyBytes, _options.RequestTimeout, _time, totalCap.Token);
            handedOver = true;
            return new StreamingReply(response, body, totalCap);
        }
        finally
        {
            if (!handedOver)
            {
                totalCap.Dispose();
            }
        }
    }

    private async Task<Result<HttpResponseMessage, ProviderError>> SendHeadersAsync(
        HttpRequestMessage request, CancellationTokenSource timeout, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProviderError.Timeout();
        }
        catch (HttpRequestException)
        {
            return new ProviderError.ConnectFailed(); // DNS, refused, TLS, reset: no remote text (PRV-007).
        }
    }

    private static async Task<Result<Stream, ProviderError>> ReadStreamAsync(
        HttpResponseMessage response, CancellationTokenSource timeout, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProviderError.Timeout();
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            return new ProviderError.ConnectFailed();
        }
    }

    // PRV-010: reject up front when Content-Length is over the cap.
    private bool TooLarge(HttpResponseMessage response) =>
        response.Content.Headers.ContentLength is { } length && length > _options.MaxBodyBytes;
}
