using System.Net;
using System.Text.Json;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Gemini;
using Kodemancer.Core.Providers.Transport;
using static Kodemancer.Core.Tests.Providers.Gemini.GeminiFixtures;

namespace Kodemancer.Core.Tests.Providers.Gemini;

public class GeminiBackendTests
{
    private static ProviderCode Code(string code) => ProviderCode.TryCreate(code)!;

    private static int? MaxOutputTokens(GeminiHarness h, int index) =>
        h.Body(index).TryGetProperty("generation_config", out var config) && config.TryGetProperty("max_output_tokens", out var max) ? max.GetInt32() : null;

    private static string Error(int code, string status, string message, string details = "[]") =>
        $$$"""{"error":{"code":{{{code}}},"message":"{{{message}}}","status":"{{{status}}}","details":{{{details}}}}}""";

    [Fact]
    public async Task CompleteAsync_Success_PostsToInteractionsWithTheGeminiHeaderOnly_PRV004_PRV005_PRV047()
    {
        var h = new GeminiHarness();
        h.Server.ThenJson(HttpStatusCode.OK, Text("hello"));

        var result = await h.Complete(Simple());

        Assert.Equal("hello", result.Value.Message.Text);
        var seen = Assert.Single(h.Server.Requests);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/interactions", seen.Uri!.AbsoluteUri);
        Assert.Equal(Key, seen.Headers["x-goog-api-key"]);
        Assert.False(seen.Headers.ContainsKey("Authorization"));
        Assert.DoesNotContain(Key, seen.Uri.AbsoluteUri, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, seen.Body, StringComparison.Ordinal);
        Assert.Equal(string.Empty, seen.Uri.Query);
        Assert.Equal("application/json", seen.ContentType);
    }

    [Fact]
    public void Create_ValidatesOverrideAndKey_PRV004_PRV005()
    {
        Assert.Equal(new ProviderError.InvalidConfig("missing_api_key"), GeminiConnection.Create("c", null).Error);
        Assert.Equal(new ProviderError.InvalidConfig("empty_connection_id"), GeminiConnection.Create(" ", new SecretValue(Key)).Error);
        Assert.Equal(new ProviderError.InvalidConfig("invalid_base_url"), GeminiConnection.Create("c", new SecretValue(Key), "https://x.test/?key=1").Error);
        Assert.Equal(new ProviderError.InvalidConfig("invalid_api_key"), GeminiConnection.Create("c", new SecretValue("bad key")).Error);
        Assert.Equal("https://proxy.example.test/v1beta/interactions", GeminiConnection.Create("c", new SecretValue(Key), "https://proxy.example.test/").Value.Endpoint.AbsoluteUri);
    }

    [Fact]
    public void Connection_DebugText_HidesTheKey_PRV007()
    {
        Assert.DoesNotContain(Key, GeminiConnection.Create("c", new SecretValue(Key)).Value.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsync_ThoughtAcrossTwoTurnsWithTools_ResendsTheSignedStepsAndSumsUsage_PRV048_PRV050()
    {
        var h = new GeminiHarness();
        h.Server.ThenJson(HttpStatusCode.OK, ThoughtCallBody());
        var opening = new ChatMessage[] { ChatMessage.System("sys"), ChatMessage.User("read a.txt") };
        var request = new ModelRequest("gemini-test", opening) { Effort = Effort.Medium, Tools = [Tool("read_file")] };

        var first = (await h.Complete(request)).Value;
        h.Server.ThenJson(HttpStatusCode.OK, Interaction("completed", null, Thought.Replace("first", "done", StringComparison.Ordinal), Output("It says hi.")));
        var second = (await h.Complete(request with { Messages = [.. opening, first.Message, ChatMessage.ToolResult("call_1", "hi")] })).Value;

        Assert.Equal("It says hi.", second.Message.Text);
        Assert.Equal(
            [
                """{"type":"user_input","content":[{"type":"text","text":"read a.txt"}]}""",
                Thought,
                ReadCall,
                """{"type":"function_result","name":"read_file","call_id":"call_1","result":{"content":[{"type":"text","text":"hi"}]}}""",
            ],
            h.Input(1));
        Assert.Equal(new Usage(210, 60, 80, 20, null), first.Usage! + second.Usage!);
    }

    [Fact]
    public async Task CompleteAsync_503Unavailable_IsTransientAndRetried_PRV013()
    {
        var h = new GeminiHarness();
        h.Server.ThenJson(HttpStatusCode.ServiceUnavailable, Error(503, "UNAVAILABLE", "The model is overloaded."))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var start = h.Time.GetUtcNow();
        var result = await h.Complete(Simple());

        Assert.True(result.IsSuccess);
        Assert.Equal(2, h.Server.Requests.Count);
        Assert.Equal(TimeSpan.FromSeconds(2), h.Time.GetUtcNow() - start);
    }

    [Fact]
    public async Task CompleteAsync_429ResourceExhausted_WaitsTheBodysRetryDelayAndTeachesThePacer_PRV017_PRV021_PRV024()
    {
        var h = new GeminiHarness();
        h.Server.ThenJson(HttpStatusCode.OK, Text("first"));
        await h.Complete(Simple());
        var details = """[{"@type":"type.googleapis.com/google.rpc.QuotaFailure","violations":[{"quotaId":"GenerateRequestsPerMinutePerProjectPerModel"}]},{"@type":"type.googleapis.com/google.rpc.RetryInfo","retryDelay":"30s"}]""";
        h.Server.ThenJson(HttpStatusCode.TooManyRequests, Error(429, "RESOURCE_EXHAUSTED", "Resource has been exhausted.", details))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var start = h.Time.GetUtcNow();
        var result = await h.Complete(Simple());

        Assert.True(result.IsSuccess);
        Assert.Contains(h.Notices, n => n is TransportNotice.ThrottleWait { Label: "resource_exhausted", RemainingSeconds: 30, Attempt: 1 });
        Assert.True(h.Time.GetUtcNow() - start >= TimeSpan.FromSeconds(30));
        Assert.NotNull(h.Pacers.For("conn-g", "gemini-test").RequestCeiling);
    }

    [Fact]
    public async Task CompleteAsync_DailyQuota_PausesWithoutRepeating_PRV023()
    {
        var h = new GeminiHarness();
        var details = """[{"@type":"type.googleapis.com/google.rpc.QuotaFailure","violations":[{"quotaId":"GenerateRequestsPerDayPerProjectPerModel-FreeTier"}]}]""";
        h.Server.ThenJson(HttpStatusCode.TooManyRequests, Error(429, "RESOURCE_EXHAUSTED", "Quota exceeded.", details));

        Assert.Equal(new ProviderError.Limit(LimitKind.DailyQuota), (await h.Complete(Simple())).Error);
        Assert.Single(h.Server.Requests);
    }

    [Theory]
    [InlineData("The input token count (1048577) exceeds the maximum number of tokens allowed (1048576).")]
    [InlineData("Request contains an input that exceeds the context window.")]
    public async Task CompleteAsync_400Overflow_IsNotRelaxedAndMapsToTheContextCode_PRV027(string message)
    {
        var h = new GeminiHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Error(400, "INVALID_ARGUMENT", message));

        var error = (await h.Complete(Simple())).Error;

        Assert.Equal(new ProviderError.HttpStatus(400, Code("context_length_exceeded")), error);
        Assert.True(ContextOverflow.Is(error));
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_Plain400_IsNotRetried_PRV013()
    {
        var h = new GeminiHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Error(400, "INVALID_ARGUMENT", "Invalid value at tools[0]."));

        Assert.Equal(new ProviderError.HttpStatus(400, Code("invalid_argument")), (await h.Complete(Simple())).Error);
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_MaxOutputTokens_IsSentOnlyWhenKnownAndFollowsTheOutputCeiling_PRV022_PRV047()
    {
        var h = new GeminiHarness(known: new Dictionary<string, int> { ["gemini-known"] = 65536 });
        h.Server.ThenJson(HttpStatusCode.OK, Text("a")).ThenJson(HttpStatusCode.OK, Text("b")).ThenJson(HttpStatusCode.OK, Text("c"));

        await h.Complete(Simple());
        await h.Complete(Simple("gemini-known"));
        await h.Complete(Simple("gemini-known") with { MaxOutputTokens = 4096 });

        Assert.Equal([null, 65536, 4096], [MaxOutputTokens(h, 0), MaxOutputTokens(h, 1), MaxOutputTokens(h, 2)]);
        Assert.False(h.Body(0).TryGetProperty("generation_config", out _));
    }

    [Fact]
    public async Task CompleteAsync_429CitingOutputTokens_LowersMaxOutputTokensForTheRetry_PRV022()
    {
        var h = new GeminiHarness(known: new Dictionary<string, int> { ["gemini-test"] = 65536 });
        h.Server.ThenJson(HttpStatusCode.TooManyRequests, Error(429, "RESOURCE_EXHAUSTED", "Rate limit of 8,000 output tokens per minute exceeded."))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        await h.Complete(Simple());

        Assert.Equal([65536, 8000], [MaxOutputTokens(h, 0), MaxOutputTokens(h, 1)]);
    }

    [Fact]
    public async Task CompleteAsync_ServerEchoingTheKey_ReturnsNoKey_PRV007()
    {
        var h = new GeminiHarness();
        for (var i = 0; i < 4; i++)
        {
            h.Server.ThenJson(HttpStatusCode.InternalServerError, $$$"""{"error":{"code":500,"message":"API key {{{Key}}} broke","status":"{{{Key}}}"}}""");
        }

        var error = (await h.Complete(Simple())).Error;

        // The status holding the key fails the sanitizer (PRV-008); the numeric code stays.
        Assert.Equal(new ProviderError.HttpStatus(500, Code("500")), error);
        Assert.DoesNotContain(Key, error.ToString(), StringComparison.Ordinal);
        Assert.Equal(4, h.Server.Requests.Count);
    }

    [Fact]
    public async Task CompleteAsync_InvalidHistory_FailsLocallyWithoutSending_PRV057()
    {
        var h = new GeminiHarness();

        var error = (await h.Complete(new ModelRequest("m", [ChatMessage.User("go"), ChatMessage.ToolResult("", "x")]))).Error;

        Assert.Equal(new ProviderError.InvalidConfig("tool_result_without_call_id"), error);
        Assert.Empty(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_Cancelled_Throws()
    {
        var h = new GeminiHarness();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Backend.CompleteAsync(Simple(), cts.Token));
    }

    [Fact]
    public async Task CompleteAsync_EffortAndJson_GoInGenerationConfigAndResponseFormat_PRV003()
    {
        var h = new GeminiHarness();
        h.Server.ThenJson(HttpStatusCode.OK, Text("{}"));

        await h.Complete(Simple() with { Effort = Effort.Low, ResponseJson = true });

        var body = h.Body(0);
        Assert.Equal("""{"thinking_level":"low","thinking_summaries":"auto"}""", body.GetProperty("generation_config").GetRawText());
        Assert.Equal("application/json", body.GetProperty("response_format").GetProperty("mime_type").GetString());
        Assert.False(body.GetProperty("store").GetBoolean());
        Assert.Equal(JsonValueKind.Array, body.GetProperty("input").ValueKind);
    }
}
