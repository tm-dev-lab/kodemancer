using System.Net;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>
/// Builds the HTTP pipeline every provider call uses. Redirects are never followed (PRV-006).
/// <see cref="HttpClient.Timeout"/> is infinite: timeouts are enforced by <see cref="ProviderHttpSender"/>
/// through the injected <see cref="TimeProvider"/>, so a total timeout and a stream idle timeout can
/// differ (PRV-009).
/// </summary>
public static class HttpPipelineFactory
{
    private static readonly Lazy<HttpClient> SharedClient = new(() => CreateClient(CreateHandler(), disposeHandler: true));

    /// <summary>One process-wide client over one connection pool, for production use.</summary>
    public static HttpClient Shared => SharedClient.Value;

    /// <summary>The socket handler: no redirects (PRV-006), decompression, recycled connections for DNS changes.</summary>
    public static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        UseCookies = false,
    };

    /// <summary>A client over <paramref name="handler"/> (tests pass a fake handler here).</summary>
    public static HttpClient CreateClient(HttpMessageHandler handler, bool disposeHandler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (handler is SocketsHttpHandler sockets && sockets.AllowAutoRedirect)
        {
            throw new ArgumentException("Provider handlers must not follow redirects (PRV-006).", nameof(handler));
        }
        return new HttpClient(handler, disposeHandler) { Timeout = Timeout.InfiniteTimeSpan };
    }
}
