using System.Net;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Anthropic;
using Kodemancer.Core.Providers.Transport;
using static Kodemancer.Core.Tests.Providers.Anthropic.AnthropicFixtures;

namespace Kodemancer.Core.Tests.Providers.Anthropic;

public class AnthropicBackendTests
{
    private static ProviderCode Code(string code) => ProviderCode.TryCreate(code)!;

    private static int MaxTokens(AnthropicHarness h, int index) => h.Body(index).GetProperty("max_tokens").GetInt32();

    [Fact]
    public async Task CompleteAsync_Success_PostsToMessagesWithApiKeyAndVersion_PRV004_PRV005()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.OK, Text("hello"));

        var result = await h.Complete(Simple());

        Assert.Equal("hello", result.Value.Message.Text);
        var seen = Assert.Single(h.Server.Requests);
        Assert.Equal("https://api.anthropic.com/v1/messages", seen.Uri!.AbsoluteUri);
        Assert.Equal(Key, seen.Headers["x-api-key"]);
        Assert.Equal("2023-06-01", seen.Headers["anthropic-version"]);
        Assert.False(seen.Headers.ContainsKey("Authorization"));
        Assert.False(seen.Headers.ContainsKey("anthropic-beta"));
        Assert.Equal("application/json", seen.ContentType);
    }

    [Fact]
    public void Create_ValidatesOverrideAndKey_PRV004_PRV005()
    {
        Assert.Equal(new ProviderError.InvalidConfig("missing_api_key"), AnthropicConnection.Create("c", null).Error);
        Assert.Equal(new ProviderError.InvalidConfig("invalid_base_url"), AnthropicConnection.Create("c", new SecretValue(Key), "https://x.test/?q=1").Error);
        Assert.Equal(new ProviderError.InvalidConfig("invalid_api_key"), AnthropicConnection.Create("c", new SecretValue("bad key")).Error);
        Assert.Equal("https://proxy.example.test/v1/messages", AnthropicConnection.Create("c", new SecretValue(Key), "https://proxy.example.test/").Value.Endpoint.AbsoluteUri);
    }

    [Fact]
    public void Connection_DebugText_HidesTheKey_PRV007()
    {
        var connection = AnthropicConnection.Create("c", new SecretValue(Key)).Value;

        Assert.DoesNotContain(Key, connection.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsync_BudgetStyleWithEffort_SendsTheInterleavedBeta_PRV039()
    {
        var h = new AnthropicHarness(thinking: AnthropicThinkingStyle.Budget);
        h.Server.ThenJson(HttpStatusCode.OK, Text("ok"));

        await h.Complete(Simple() with { Effort = Effort.Low });

        Assert.Equal(AnthropicBackend.InterleavedThinkingBeta, h.Server.Requests[0].Headers["anthropic-beta"]);
    }

    [Fact]
    public async Task CompleteAsync_ThinkingAcrossTwoTurnsWithTools_ResendsTheSignedBlocksAndSumsUsage_PRV040_PRV046()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.OK, ThinkingCallBody());
        var opening = new ChatMessage[] { ChatMessage.System("sys"), ChatMessage.User("read a.txt") };
        var request = new ModelRequest("claude-test", opening) { Effort = Effort.Medium, Tools = [Tool("read_file")] };

        var first = (await h.Complete(request)).Value;
        h.Server.ThenJson(HttpStatusCode.OK, Message("end_turn", null, Thinking.Replace("first", "done", StringComparison.Ordinal), TextBlock("It says hi.")));
        var second = (await h.Complete(request with { Messages = [.. opening, first.Message, ChatMessage.ToolResult("toolu_1", "hi")] })).Value;

        Assert.Equal("It says hi.", second.Message.Text);
        Assert.Contains(
            $$$"""{"role":"assistant","content":[{{{Thinking}}},{{{ReadUse}}}]},{"role":"user","content":[{"type":"tool_result","tool_use_id":"toolu_1","content":"hi","cache_control":{"type":"ephemeral"}}]}]""",
            h.Server.Requests[1].Body,
            StringComparison.Ordinal);
        Assert.Equal(new Usage(840, 80, 600, 0, 40), first.Usage! + second.Usage!);
    }

    [Fact]
    public async Task CompleteAsync_529_IsTransientAndRetried_PRV013()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson((HttpStatusCode)529, """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""")
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var start = h.Time.GetUtcNow();
        var result = await h.Complete(Simple());

        Assert.True(result.IsSuccess);
        Assert.Equal(2, h.Server.Requests.Count);
        Assert.Equal(TimeSpan.FromSeconds(2), h.Time.GetUtcNow() - start);
    }

    [Fact]
    public async Task CompleteAsync_429WithRetryAfterAndRateHeaders_ThrottlesAndTeachesThePacer_PRV017_PRV021()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.OK, Text("first"));
        await h.Complete(Simple());
        h.Server.ThenJson(HttpStatusCode.TooManyRequests, """{"type":"error","error":{"type":"rate_limit_error","message":"Number of requests has exceeded your per-minute rate limit"}}""",
                ("retry-after", "7"), ("anthropic-ratelimit-requests-limit", "50"), ("anthropic-ratelimit-tokens-limit", "80000"))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var start = h.Time.GetUtcNow();
        var result = await h.Complete(Simple());

        Assert.True(result.IsSuccess);
        Assert.Contains(h.Notices, n => n is TransportNotice.ThrottleWait { Label: "rate_limit_error", RemainingSeconds: 7, Attempt: 1 });
        Assert.True(h.Time.GetUtcNow() - start >= TimeSpan.FromSeconds(7));
        var pacer = h.Pacers.For("conn-a", "claude-test");
        Assert.NotNull(pacer.RequestCeiling);
        Assert.True(pacer.RequestCeiling <= 50);
        Assert.True(pacer.TokenCeiling is > 0 and <= 80000);
    }

    [Fact]
    public async Task CompleteAsync_429CitingOutputTokens_LowersMaxTokensForTheRetry_PRV022()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.TooManyRequests, """{"type":"error","error":{"type":"rate_limit_error","message":"This request would exceed the rate limit of 8,000 output tokens per minute"}}""")
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        await h.Complete(Simple());

        Assert.Equal([32000, 8000], [MaxTokens(h, 0), MaxTokens(h, 1)]);
    }

    [Fact]
    public async Task CompleteAsync_OutputTokensLimitHeader_LowersButNeverRaisesMaxTokens_PRV022_PRV038()
    {
        var h = new AnthropicHarness(known: new Dictionary<string, int> { ["claude-test"] = 64000 });
        h.Server.ThenJson(HttpStatusCode.OK, Text("a"), ("anthropic-ratelimit-output-tokens-limit", "16000"))
            .ThenJson(HttpStatusCode.OK, Text("b"))
            .ThenJson(HttpStatusCode.OK, Text("c"));

        await h.Complete(Simple());
        await h.Complete(Simple());
        await h.Complete(Simple() with { MaxOutputTokens = 4096 });

        Assert.Equal([64000, 16000, 4096], [MaxTokens(h, 0), MaxTokens(h, 1), MaxTokens(h, 2)]);
    }

    [Theory]
    [InlineData("prompt is too long: 210000 tokens > 200000 maximum")]
    [InlineData("input length and `max_tokens` exceed context limit: 190000 + 32000 > 200000")]
    public async Task CompleteAsync_400Overflow_MapsToContextLengthCodeWithoutRetry_PRV027(string message)
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, $$$"""{"type":"error","error":{"type":"invalid_request_error","message":"{{{message}}}"}}""");

        var error = (await h.Complete(Simple())).Error;

        Assert.Equal(new ProviderError.HttpStatus(400, Code("context_length_exceeded")), error);
        Assert.True(ContextOverflow.Is(error));
        Assert.Single(h.Server.Requests);
    }

    [Theory]
    [InlineData(400, "You have reached your specified API usage limits.", LimitKind.SpendLimit)]
    [InlineData(400, "Your credit balance is too low to access the Anthropic API.", LimitKind.Billing)]
    public async Task CompleteAsync_AccountLimits_PauseWithoutRetry_PRV023(int status, string message, LimitKind kind)
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson((HttpStatusCode)status, $$$"""{"type":"error","error":{"type":"invalid_request_error","message":"{{{message}}}"}}""");

        Assert.Equal(new ProviderError.Limit(kind), (await h.Complete(Simple())).Error);
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_ServerEchoingTheKey_ReturnsNoKey_PRV007()
    {
        var h = new AnthropicHarness();
        for (var i = 0; i < 4; i++)
        {
            h.Server.ThenJson(HttpStatusCode.InternalServerError, $$$"""{"type":"error","error":{"type":"{{{Key}}}","message":"bad key {{{Key}}}"}}""");
        }

        var error = (await h.Complete(Simple())).Error;

        Assert.Equal(new ProviderError.HttpStatus(500), error);
        Assert.DoesNotContain(Key, error.ToString(), StringComparison.Ordinal);
        Assert.Equal(4, h.Server.Requests.Count);
    }

    [Fact]
    public async Task CompleteAsync_InvalidHistory_FailsLocallyWithoutSending_PRV057()
    {
        var h = new AnthropicHarness();

        var error = (await h.Complete(new ModelRequest("m", [ChatMessage.User("go"), ChatMessage.ToolResult("toolu_x", "x")]))).Error;

        Assert.Equal(new ProviderError.InvalidConfig("tool_result_without_call"), error);
        Assert.Empty(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_PauseTurn_ContinuesWithTheAssistantContentAndSumsUsage_PRV043_PRV044()
    {
        var h = new AnthropicHarness();
        var search = """{"type":"server_tool_use","id":"srvtoolu_1","name":"web_search","input":{"query":"kodemancer"}}""";
        var results = """{"type":"web_search_tool_result","tool_use_id":"srvtoolu_1","content":[{"type":"web_search_result","url":"https://a.test","title":"A","encrypted_content":"enc","page_age":null}]}""";
        var usage = """{"input_tokens":10,"output_tokens":5,"server_tool_use":{"web_search_requests":1}}""";
        h.Server.ThenJson(HttpStatusCode.OK, Message("pause_turn", usage, search, results))
            .ThenJson(HttpStatusCode.OK, Message("end_turn", usage, TextBlock("Found it.")));

        var response = (await h.Complete(Simple() with { WebSearch = true, WebSearchMaxUses = 3 })).Value;

        Assert.Equal("Found it.", response.Message.Text);
        Assert.Equal(StopReason.EndTurn, response.StopReason);
        Assert.Equal([search, results, TextBlock("Found it.")], response.Message.ProviderItems.Select(i => i.RawJson));
        Assert.Equal(new Usage(20, 10, 0, 0, 0), response.Usage);
        Assert.Equal(2, response.WebSearchCalls);
        var continuation = h.Body(1);
        var messages = continuation.GetProperty("messages").EnumerateArray().ToArray();
        Assert.Equal("assistant", messages[^1].GetProperty("role").GetString());
        Assert.Equal($"[{search},{results}]", messages[^1].GetProperty("content").GetRawText());
        Assert.Equal(2, continuation.GetProperty("tools")[0].GetProperty("max_uses").GetInt32());
    }

    [Fact]
    public async Task CompleteAsync_PauseTurnPastTheCapWithoutOutput_IsIncompletePauseTurn_PRV043()
    {
        var h = new AnthropicHarness();
        var search = """{"type":"server_tool_use","id":"srvtoolu_1","name":"web_search","input":{"query":"x"}}""";
        for (var i = 0; i <= PauseTurnLimit; i++)
        {
            h.Server.ThenJson(HttpStatusCode.OK, Message("pause_turn", null, search.Replace("srvtoolu_1", $"srvtoolu_{i}", StringComparison.Ordinal)));
        }

        var error = (await h.Complete(Simple() with { WebSearch = true })).Error;

        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.Incomplete, Code("pause_turn")), error);
        Assert.Equal(PauseTurnLimit + 1, h.Server.Requests.Count);
    }

    [Fact]
    public async Task StreamAsync_PauseTurn_ContinuesAndEqualsTheBlockingResult_PRV043_PRV001()
    {
        var search = """{"type":"server_tool_use","id":"srvtoolu_1","name":"web_search","input":{"query":"x"}}""";
        var streamed = new AnthropicHarness();
        streamed.Server.ThenJson(HttpStatusCode.OK, Message("pause_turn", null, search)).ThenJson(HttpStatusCode.OK, Text("done"));
        var blocking = new AnthropicHarness();
        blocking.Server.ThenJson(HttpStatusCode.OK, Message("pause_turn", null, search)).ThenJson(HttpStatusCode.OK, Text("done"));

        var events = await streamed.Stream(Simple() with { WebSearch = true });
        var expected = (await blocking.Complete(Simple() with { WebSearch = true })).Value;

        Assert.Equal(expected, Assert.IsType<StreamEvent.Completed>(events[^1]).Response);
        Assert.Equal(2, streamed.Server.Requests.Count);
    }

    [Fact]
    public async Task CompleteAsync_Cancelled_Throws()
    {
        var h = new AnthropicHarness();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Backend.CompleteAsync(Simple(), cts.Token));
    }

    private const int PauseTurnLimit = 5;
}
