using System.Net;

namespace Kodemancer.Testing.Fakes;

/// <summary>
/// M3-27: the catalog fetch's HTTP handler in tests (never the network). It answers every request with <see cref="Respond"/>
/// (default: offline, a connection failure) and records each request, so a test can count fetches and read the headers sent.
/// </summary>
public sealed class FakeCatalogHandler : HttpMessageHandler
{
    private readonly List<HttpRequestMessage> _requests = [];

    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond { get; set; } =
        (_, _) => throw new HttpRequestException("offline (test)");

    public IReadOnlyList<HttpRequestMessage> Requests => _requests;

    public int Calls => _requests.Count;

    /// <summary>A handler that serves <paramref name="json"/> with 200.</summary>
    public static FakeCatalogHandler Serving(string json) => new() { Respond = (_, _) => Task.FromResult(Ok(json)) };

    public static HttpResponseMessage Ok(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

    /// <summary>A factory for a host's <c>CatalogHandler</c>: the same handler each time, never disposed by the client.</summary>
    public Func<HttpMessageHandler> Factory => () => new Shared(this);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Handle(request, cancellationToken);

    private Task<HttpResponseMessage> Handle(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _requests.Add(request);
        return Respond(request, cancellationToken);
    }

    // Each client disposes its own handler; this one forwards, so the fake stays alive for the next client and the assertions.
    private sealed class Shared(FakeCatalogHandler inner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            inner.Handle(request, cancellationToken);
    }
}
