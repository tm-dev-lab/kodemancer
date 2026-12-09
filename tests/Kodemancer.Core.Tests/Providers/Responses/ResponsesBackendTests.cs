using System.Net;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Responses;
using Kodemancer.Core.Providers.Transport;
using Kodemancer.Core.Tests.Providers.Transport;
using static Kodemancer.Core.Tests.Providers.Responses.ResponsesFixtures;

namespace Kodemancer.Core.Tests.Providers.Responses;

public class ResponsesBackendTests
{
    private static ProviderCode Code(string code) => ProviderCode.TryCreate(code)!;

    [Fact]
    public async Task CompleteAsync_Success_PostsToResponsesWithBearerAndParses_PRV004_PRV005()
    {
        var h = new ResponsesHarness();
        h.Server.ThenJson(HttpStatusCode.OK, Text("hello"));

        var result = await h.Complete(Simple());

        Assert.Equal("hello", result.Value.Message.Text);
        var seen = Assert.Single(h.Server.Requests);
        Assert.Equal("https://api.example.test/v1/responses", seen.Uri!.AbsoluteUri);
        Assert.Equal("Bearer sk-" + "test", seen.Headers["Authorization"]);
        Assert.Equal("application/json", seen.ContentType);
        Assert.Equal("""{"model":"gpt-test","input":[{"role":"user","content":"hi"}],"store":false}""", seen.Body);
    }

    [Theory]
    [InlineData("", "empty_base_url")]
    [InlineData("ftp://x.test", "invalid_base_url")]
    [InlineData("https://u:p@x.test", "invalid_base_url")]
    public void Create_InvalidBaseUrl_IsConfigError_PRV004(string url, string code)
    {
        Assert.Equal(new ProviderError.InvalidConfig(code), ResponsesConnection.Create("c", url, null).Error);
    }

    [Fact]
    public void Connection_DebugText_HidesTheKey_PRV007()
    {
        var key = "sk-" + "test-secret";

        var connection = ResponsesConnection.Create("c", "https://api.example.test/v1", new SecretValue(key)).Value;

        Assert.DoesNotContain(key, connection.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsync_EncryptedReasoningAcrossTwoTurns_IsResentByteForByte_PRV033()
    {
        var h = new ResponsesHarness();
        h.Server.ThenJson(HttpStatusCode.OK, Completed(Reasoning, ReadCall));
        var opening = new ChatMessage[] { ChatMessage.System("sys"), ChatMessage.User("read a.txt") };
        var request = new ModelRequest("gpt-test", opening) { Effort = Effort.Medium, Tools = [Tool("read_file")] };

        var first = (await h.Complete(request)).Value;
        h.Server.ThenJson(HttpStatusCode.OK, Completed(Reasoning.Replace("rs_1", "rs_2", StringComparison.Ordinal), Message("It says hi.")));
        var second = await h.Complete(request with { Messages = [.. opening, first.Message, ChatMessage.ToolResult("call_1", "hi")] });

        Assert.Equal("It says hi.", second.Value.Message.Text);
        Assert.Contains("\"include\":[\"reasoning.encrypted_content\"]", h.Server.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains(
            "{\"role\":\"user\",\"content\":\"read a.txt\"}," + Reasoning + "," + ReadCall
            + ",{\"type\":\"function_call_output\",\"call_id\":\"call_1\",\"output\":\"hi\"}]",
            h.Server.Requests[1].Body,
            StringComparison.Ordinal);
        // The second answer's items are kept for a third turn the same way.
        Assert.Contains(second.Value.Message.ProviderItems, i => i.RawJson.Contains("rs_2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CompleteAsync_503Then200_RetriesOnTransientSchedule_PRV013()
    {
        var h = new ResponsesHarness();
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
        var h = new ResponsesHarness();
        h.Server.ThenJson(HttpStatusCode.OK, Text("first"));
        await h.Complete(Simple());
        h.Server.ThenJson(HttpStatusCode.TooManyRequests, """{"error":{"code":"rate_limit_exceeded"}}""").ThenJson(HttpStatusCode.OK, Text("ok"));

        var result = await h.Complete(Simple());

        Assert.True(result.IsSuccess);
        Assert.Contains(h.Notices, n => n is TransportNotice.ThrottleWait { Label: "rate_limit_exceeded", Attempt: 1 });
        Assert.NotNull(h.Pacers.For("conn-r", "gpt-test").RequestCeiling);
    }

    [Fact]
    public async Task CompleteAsync_QuotaHeaders_AreObservedByThePacerOfConnectionAndModel_PRV020_PRV021()
    {
        var h = new ResponsesHarness();
        h.Server.ThenJson(HttpStatusCode.OK, Text("ok"), ("x-ratelimit-limit-requests", "42"), ("x-ratelimit-limit-tokens", "9000"));

        await h.Complete(Simple());

        Assert.Equal(42, h.Pacers.For("conn-r", "gpt-test").RequestCeiling);
        Assert.Equal(9000, h.Pacers.For("conn-r", "gpt-test").TokenCeiling);
        Assert.Null(h.Pacers.For("conn-r", "other").RequestCeiling);
    }

    [Theory]
    [InlineData("Your input exceeds the context window of this model. Please adjust your input and try again.", null)]
    [InlineData("Request too large", "context_length_exceeded")]
    public async Task CompleteAsync_400Overflow_MapsToContextLengthCodeWithoutRetry_PRV027(string message, string? code)
    {
        var h = new ResponsesHarness();
        var codeJson = code is null ? "null" : $"\"{code}\"";
        h.Server.ThenJson(HttpStatusCode.BadRequest, $$$"""{"error":{"message":"{{{message}}}","type":"invalid_request_error","param":"input","code":{{{codeJson}}}}}""");

        var error = (await h.Complete(Simple())).Error;

        Assert.Equal(new ProviderError.HttpStatus(400, Code("context_length_exceeded")), error);
        Assert.True(ContextOverflow.Is(error));
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_FailedStatusWithOverflow_SurfacesAtOnce_PRV027()
    {
        var h = new ResponsesHarness();
        h.Server.ThenJson(HttpStatusCode.OK, """{"status":"failed","error":{"code":"context_length_exceeded","message":"too long"},"output":[]}""");

        var error = (await h.Complete(Simple())).Error;

        Assert.True(ContextOverflow.Is(error));
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_IncompleteContentFilter_IsRetriedTwiceThenFails_PRV016()
    {
        var h = new ResponsesHarness();
        for (var i = 0; i < 3; i++)
        {
            h.Server.ThenJson(HttpStatusCode.OK, Response("incomplete", "content_filter", null, Message("x")));
        }

        var error = (await h.Complete(Simple())).Error;

        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.Incomplete, Code("content_filter")), error);
        Assert.Equal(3, h.Server.Requests.Count);
        Assert.Contains(new TransportNotice.Retry("incomplete", 1, 2), h.Notices);
    }

    [Fact]
    public async Task CompleteAsync_InsufficientQuota_IsBillingLimitWithoutRetry_PRV023()
    {
        var h = new ResponsesHarness();
        h.Server.ThenJson(HttpStatusCode.TooManyRequests, """{"error":{"type":"insufficient_quota","code":"insufficient_quota"}}""");

        Assert.Equal(new ProviderError.Limit(LimitKind.Billing), (await h.Complete(Simple())).Error);
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_ServerEchoingTheKey_ReturnsNoKey_PRV007()
    {
        var h = new ResponsesHarness();
        var key = "sk-" + "test";
        for (var i = 0; i < 4; i++)
        {
            h.Server.ThenJson(HttpStatusCode.InternalServerError, $$$"""{"error":{"message":"bad key {{{key}}}","code":"{{{key}}}"}}""");
        }

        var error = (await h.Complete(Simple())).Error;

        Assert.Equal(new ProviderError.HttpStatus(500), error);
        Assert.DoesNotContain(key, error.ToString(), StringComparison.Ordinal);
        Assert.Equal(4, h.Server.Requests.Count);
    }

    [Fact]
    public async Task CompleteAsync_OrphanToolResult_FailsLocallyWithoutSending_PRV057()
    {
        var h = new ResponsesHarness();

        var error = (await h.Complete(new ModelRequest("m", [ChatMessage.User("go"), ChatMessage.ToolResult("call_x", "x")]))).Error;

        Assert.Equal(new ProviderError.InvalidConfig("tool_result_without_call"), error);
        Assert.Empty(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_Cancelled_Throws()
    {
        var h = new ResponsesHarness();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Backend.CompleteAsync(Simple(), cts.Token));
    }
}
