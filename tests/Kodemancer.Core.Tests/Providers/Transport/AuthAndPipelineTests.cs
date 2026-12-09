using System.Net;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Tests.Providers.Transport;

public class AuthAndPipelineTests
{
    private static readonly SecretValue Key = new("sk-" + "test-key-123");

    [Fact]
    public void Apply_ApiKey_SendsOnlyBearer_PRV005()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://example.test/v1/chat/completions");
        Assert.True(AuthHeaders.Apply(request, ConnectionKind.ApiKey, Key).IsSuccess);
        Assert.Equal("Bearer " + Key.Reveal(), request.Headers.Authorization?.ToString());
        Assert.False(request.Headers.Contains("x-api-key"));
        Assert.False(request.Headers.Contains("x-goog-api-key"));
    }

    [Fact]
    public void Apply_Anthropic_SendsXApiKeyAndVersionWithoutAuthorization_PRV005()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
        Assert.True(AuthHeaders.Apply(request, ConnectionKind.Anthropic, Key).IsSuccess);
        Assert.Equal(Key.Reveal(), request.Headers.GetValues("x-api-key").Single());
        Assert.Equal("2023-06-01", request.Headers.GetValues("anthropic-version").Single());
        Assert.Null(request.Headers.Authorization);
    }

    [Fact]
    public void Apply_Gemini_SendsXGoogApiKeyWithoutAuthorization_PRV005()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://generativelanguage.googleapis.com/x");
        Assert.True(AuthHeaders.Apply(request, ConnectionKind.GoogleGemini, Key).IsSuccess);
        Assert.Equal(Key.Reveal(), request.Headers.GetValues("x-goog-api-key").Single());
        Assert.Null(request.Headers.Authorization);
    }

    [Theory]
    [InlineData("bad key")]
    [InlineData("bad\r\nInjected: yes")]
    [InlineData("chave-ç")]
    [InlineData("")]
    public void Apply_InvalidHeaderKey_ConfigErrorWithoutEcho_PRV005(string raw)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://example.test/");
        var result = AuthHeaders.Apply(request, ConnectionKind.ApiKey, new SecretValue(raw));
        var error = Assert.IsType<ProviderError.InvalidConfig>(result.Error);
        Assert.Equal("invalid_api_key", error.ReasonCode);
        Assert.False(request.Headers.Contains("Authorization"));
        if (raw.Length > 0)
        {
            Assert.DoesNotContain(raw, result.ToString(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(ConnectionKind.ApiKey)]
    [InlineData(ConnectionKind.Anthropic)]
    [InlineData(ConnectionKind.GoogleGemini)]
    public void Describe_AuthHeaders_AreMarkedSensitiveAndMasked_PRV005_PRV007(ConnectionKind kind)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://example.test/v1/x?key=secret-query");
        AuthHeaders.Apply(request, kind, Key);
        var text = AuthHeaders.Describe(request);
        Assert.DoesNotContain(Key.Reveal(), text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-query", text, StringComparison.Ordinal);
        Assert.Contains("***", text, StringComparison.Ordinal);
        Assert.All(request.Headers.Where(h => h.Value.Contains(Key.Reveal()) || h.Value.Any(v => v.Contains(Key.Reveal(), StringComparison.Ordinal))),
            h => Assert.True(AuthHeaders.IsSensitive(h.Key)));
    }

    [Fact]
    public void SecretValue_ToString_NeverPrintsTheKey_PRV007() =>
        Assert.Equal("***", $"{Key}");

    [Fact]
    public void CreateHandler_Default_DoesNotFollowRedirects_PRV006()
    {
        using var handler = HttpPipelineFactory.CreateHandler();
        Assert.False(handler.AllowAutoRedirect);
    }

    [Fact]
    public void CreateClient_RedirectingSocketsHandler_IsRejected_PRV006()
    {
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = true };
        Assert.Throws<ArgumentException>(() => HttpPipelineFactory.CreateClient(handler, disposeHandler: false));
    }

    [Fact]
    public void CreateClient_Timeout_IsInfiniteBecauseTheSenderEnforcesIt_PRV009()
    {
        using var client = HttpPipelineFactory.CreateClient(HttpPipelineFactory.CreateHandler(), disposeHandler: true);
        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
    }

    [Fact]
    public async Task SendAsync_RedirectToAnotherHost_IsNotFollowedAndKeyIsNotSent_PRV006()
    {
        var handler = FakeHandler.Always(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found) { Content = new StringContent("") };
            response.Headers.Location = new Uri("https://evil.test/steal");
            return response;
        });
        using var client = HttpPipelineFactory.CreateClient(handler, disposeHandler: true);
        var sender = new ProviderHttpSender(client, TransportOptions.Default, new FakeTime());
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.example.test/v1/chat/completions");
        AuthHeaders.Apply(request, ConnectionKind.ApiKey, Key);

        var reply = await sender.SendAsync(request, CancellationToken.None);

        Assert.Equal(302, reply.Value.StatusCode);
        Assert.Single(handler.Requests);
        Assert.DoesNotContain(handler.Requests, r => r.Uri?.Host == "evil.test");
        var error = ErrorClassifier.ClassifyHttp(reply.Value.StatusCode, reply.Value.Headers, reply.Value.Body, ConnectionKind.ApiKey, DateTimeOffset.UnixEpoch);
        Assert.Equal(new ProviderError.HttpStatus(302), error.Error);
        Assert.Equal(FailureClass.Final, RetryPolicy.Classify(error.Error));
    }
}
