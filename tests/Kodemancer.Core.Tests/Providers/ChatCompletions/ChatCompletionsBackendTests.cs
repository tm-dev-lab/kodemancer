using System.Net;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers;
using Kodemancer.Core.Providers.ChatCompletions;
using Kodemancer.Core.Providers.Transport;
using Kodemancer.Core.Tests.Providers.Transport;
using static Kodemancer.Core.Tests.Providers.ChatCompletions.ChatFixtures;

namespace Kodemancer.Core.Tests.Providers.ChatCompletions;

public class ChatCompletionsBackendTests
{
    private static ProviderCode Code(string code) => ProviderCode.TryCreate(code)!;

    [Fact]
    public async Task CompleteAsync_Success_PostsJsonWithBearerAndParses_PRV005()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.OK, Text("hello"));

        var result = await h.Complete(Simple());

        Assert.Equal("hello", result.Value.Message.Text);
        Assert.Equal(new Usage(10, 2, 0, 0, null), result.Value.Usage);
        var seen = Assert.Single(h.Server.Requests);
        Assert.Equal("https://api.example.test/v1/chat/completions", seen.Uri!.AbsoluteUri);
        Assert.Equal("Bearer sk-" + "test", seen.Headers["Authorization"]);
        Assert.Equal("application/json", seen.ContentType);
        Assert.Equal("""{"model":"gpt-test","messages":[{"role":"user","content":"hi"}]}""", seen.Body);
    }

    [Fact]
    public async Task CompleteAsync_OllamaWithoutKey_SendsNoAuthorization()
    {
        var connection = ChatCompletionsConnection.Create("ollama", "http://localhost:11434/v1", null).Value;
        var server = new ScriptedServer().ThenJson(HttpStatusCode.OK, Text("ok"));
        var time = new FakeTime();
        var backend = new ChatCompletionsBackend(connection, new HttpClient(server), new ChatCompletionsBackendOptions
        {
            Time = time,
            Pacers = new PacerRegistry(TransportOptions.Default, time),
            Relax = new Kodemancer.Core.Providers.Relax.RelaxMemory(),
        });

        var result = await Harness.Drive(time, backend.CompleteAsync(Simple("llama3"), CancellationToken.None));

        Assert.True(result.IsSuccess);
        Assert.False(server.Requests[0].Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public async Task CompleteAsync_503Then200_RetriesOnTransientSchedule_PRV013()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.ServiceUnavailable, "{}").ThenJson(HttpStatusCode.OK, Text("ok"));

        var start = h.Time.GetUtcNow();
        var result = await h.Complete(Simple());

        Assert.True(result.IsSuccess);
        Assert.Equal(2, h.Server.Requests.Count);
        Assert.Equal(TimeSpan.FromSeconds(2), h.Time.GetUtcNow() - start);
    }

    [Fact]
    public async Task CompleteAsync_429_FollowsThrottleScheduleAndTeachesThePacer_PRV017_PRV021()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.OK, Text("first"));
        await h.Complete(Simple());
        h.Server.ThenJson(HttpStatusCode.TooManyRequests, """{"error":{"code":"rate_limit_exceeded"}}""").ThenJson(HttpStatusCode.OK, Text("ok"));

        var result = await h.Complete(Simple());

        Assert.True(result.IsSuccess);
        Assert.Contains(h.Notices, n => n is TransportNotice.ThrottleWait { Label: "rate_limit_exceeded", Attempt: 1 });
        Assert.NotNull(h.Pacers.For("conn-1", "gpt-test").RequestCeiling);
    }

    [Fact]
    public async Task CompleteAsync_QuotaHeaders_AreObservedByThePacerOfConnectionAndModel_PRV021()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.OK, Text("ok"), ("x-ratelimit-limit-requests", "42"), ("x-ratelimit-limit-tokens", "9000"));

        await h.Complete(Simple());

        Assert.Equal(42, h.Pacers.For("conn-1", "gpt-test").RequestCeiling);
        Assert.Equal(9000, h.Pacers.For("conn-1", "gpt-test").TokenCeiling);
        Assert.Null(h.Pacers.For("conn-1", "other-model").RequestCeiling);
    }

    [Theory]
    [InlineData("This model's maximum context length is 128000 tokens. However, your messages resulted in 130000 tokens.", null)]
    [InlineData("Request too large", "context_length_exceeded")]
    [InlineData("prompt is too long", null)]
    [InlineData("input length exceeds the context window", null)]
    public async Task CompleteAsync_400Overflow_MapsToContextLengthCodeWithoutRetry_PRV027(string message, string? code)
    {
        var h = new Harness();
        var codeJson = code is null ? "" : $$$""","code":"{{{code}}}" """;
        h.Server.ThenJson(HttpStatusCode.BadRequest, $$$"""{"error":{"message":"{{{message}}}","type":"invalid_request_error"{{{codeJson}}}}}""");

        var error = (await h.Complete(Simple())).Error;

        Assert.Equal(new ProviderError.HttpStatus(400, Code("context_length_exceeded")), error);
        Assert.True(ContextOverflow.Is(error));
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_400WithoutOverflow_IsNotRetriedNorRelabeled_PRV013()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, """{"error":{"message":"bad tool schema","type":"invalid_request_error"}}""");

        var error = (await h.Complete(Simple())).Error;

        Assert.Equal(new ProviderError.HttpStatus(400, Code("invalid_request_error")), error);
        Assert.False(ContextOverflow.Is(error));
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_OverflowInside200_SurfacesAtOnce_PRV027()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.OK, """{"error":{"message":"maximum context length exceeded"}}""");

        var error = (await h.Complete(Simple())).Error;

        Assert.True(ContextOverflow.Is(error));
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_ErrorInside200_IsRetriedAsBadResponse_PRV016()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.OK, """{"error":{"code":"server_error"}}""").ThenJson(HttpStatusCode.OK, Text("ok"));

        var result = await h.Complete(Simple());

        Assert.True(result.IsSuccess);
        Assert.Contains(new TransportNotice.Retry("provider_error", 1, 2), h.Notices);
    }

    [Fact]
    public async Task CompleteAsync_402_IsBillingLimitWithoutRetry_PRV023()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.PaymentRequired, "{}");

        Assert.Equal(new ProviderError.Limit(LimitKind.Billing), (await h.Complete(Simple())).Error);
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_500EchoingTheKey_ReturnsNoKey_PRV007()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.InternalServerError, """{"error":{"message":"bad key sk-test","code":"sk-test"}}""");
        h.Server.ThenJson(HttpStatusCode.InternalServerError, "{}").ThenJson(HttpStatusCode.InternalServerError, "{}").ThenJson(HttpStatusCode.InternalServerError, "{}");

        var error = (await h.Complete(Simple())).Error;

        Assert.Equal(new ProviderError.HttpStatus(500), error);
        Assert.Equal(4, h.Server.Requests.Count);
    }

    [Fact]
    public async Task CompleteAsync_BadRequestShape_FailsLocallyWithoutSending_PRV057()
    {
        var h = new Harness();

        var error = (await h.Complete(new ModelRequest("m", [ChatMessage.ToolResult("", "x")]))).Error;

        Assert.Equal(new ProviderError.InvalidConfig("tool_result_without_call_id"), error);
        Assert.Empty(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_LoopFilledSyntheticIds_AreSentBackConsistently_PRV058()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.OK, """{"choices":[{"message":{"tool_calls":[{"type":"function","function":{"name":"read_file","arguments":"{}"}}]},"finish_reason":"tool_calls"}]}""");
        var first = (await h.Complete(Simple())).Value;
        Assert.Equal("", first.Message.ToolCalls[0].Id);

        // What the agent loop does (LTP-009): fill the missing id, then answer with that id.
        var filled = first.Message with { Parts = [first.Message.ToolCalls[0] with { Id = "km-synth-1" }] };
        h.Server.ThenJson(HttpStatusCode.OK, Text("done"));
        await h.Complete(new ModelRequest("gpt-test", [ChatMessage.User("hi"), filled, ChatMessage.ToolResult("km-synth-1", "content")]));

        var body = h.Server.Requests[1].Body;
        Assert.Contains("\"tool_calls\":[{\"id\":\"km-synth-1\"", body, StringComparison.Ordinal);
        Assert.Contains("\"tool_call_id\":\"km-synth-1\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsync_Cancelled_Throws()
    {
        var h = new Harness();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Backend.CompleteAsync(Simple(), cts.Token));
    }

    [Fact]
    public void OverflowCode_EqualsTheLoopsCode_LTP038()
    {
        Assert.Equal(ContextOverflow.Code, ContextOverflowWording.Code);
    }
}
