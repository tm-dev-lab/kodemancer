using System.Net;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.ChatCompletions;
using Kodemancer.Core.Tests.Providers.Transport;
using static Kodemancer.Core.Tests.Providers.ChatCompletions.ChatFixtures;

namespace Kodemancer.Core.Tests.Providers.ChatCompletions;

public class ChatCompletionsStreamTests
{
    // Two tool calls whose arguments are split across chunks; usage arrives in a choice-less chunk.
    private static readonly string[] FragmentedToolCalls =
    [
        """{"choices":[{"index":0,"delta":{"role":"assistant","content":"Let me "}}]}""",
        """{"choices":[{"index":0,"delta":{"content":"look."}}]}""",
        """{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"call_a","type":"function","function":{"name":"read_file","arguments":""}}]}}]}""",
        """{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"{\"pa"}}]}}]}""",
        """{"choices":[{"index":0,"delta":{"tool_calls":[{"index":1,"id":"call_b","type":"function","function":{"name":"list_dir","arguments":"{}"}}]}}]}""",
        """{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"th\":\"a\"}"}}]}}]}""",
        """{"choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}""",
        """{"choices":[],"usage":{"prompt_tokens":100,"completion_tokens":20,"prompt_tokens_details":{"cached_tokens":64},"completion_tokens_details":{"reasoning_tokens":8}}}""",
        "[DONE]",
    ];

    private const string EquivalentBlocking = """
        {"choices":[{"message":{"role":"assistant","content":"Let me look.","tool_calls":[
          {"id":"call_a","type":"function","function":{"name":"read_file","arguments":"{\"path\":\"a\"}"}},
          {"id":"call_b","type":"function","function":{"name":"list_dir","arguments":"{}"}}]},"finish_reason":"tool_calls"}],
         "usage":{"prompt_tokens":100,"completion_tokens":20,"prompt_tokens_details":{"cached_tokens":64},"completion_tokens_details":{"reasoning_tokens":8}}}
        """;

    [Fact]
    public async Task StreamAsync_FragmentedToolCalls_EqualsNonStreaming_PRV001_PRV030()
    {
        var streamed = new Harness();
        streamed.Server.ThenSse(FragmentedToolCalls);
        var blocking = new Harness();
        blocking.Server.ThenJson(HttpStatusCode.OK, EquivalentBlocking);

        var events = await streamed.Stream(Simple());
        var expected = (await blocking.Complete(Simple())).Value;

        var completed = Assert.IsType<StreamEvent.Completed>(events[^1]);
        Assert.Equal(expected, completed.Response);
        Assert.Equal([new StreamEvent.TextDelta("Let me "), new StreamEvent.TextDelta("look.")], events.OfType<StreamEvent.TextDelta>());
        Assert.Equal(4, events.OfType<StreamEvent.ToolCallDelta>().Count());
        Assert.Equal(new StreamEvent.ToolCallDelta(1, "call_b", "list_dir", "{}"), events.OfType<StreamEvent.ToolCallDelta>().ElementAt(2));
        Assert.Equal(expected.Usage, Assert.Single(events.OfType<StreamEvent.UsageReported>()).Usage);
    }

    [Fact]
    public async Task StreamAsync_Request_HasStreamOptionsAndAcceptsSse_PRV030()
    {
        var h = new Harness();
        h.Server.ThenSse(Chunk("ok", "stop"), "[DONE]");

        await h.Stream(Simple());

        var seen = Assert.Single(h.Server.Requests);
        Assert.EndsWith("\"stream\":true,\"stream_options\":{\"include_usage\":true}}", seen.Body, StringComparison.Ordinal);
        Assert.Equal("text/event-stream", seen.Headers["Accept"]);
    }

    [Theory]
    [InlineData("reasoning_content")]
    [InlineData("reasoning")]
    public async Task StreamAsync_ReasoningFields_AreReasoningDeltasNotText_PRV030(string field)
    {
        var h = new Harness();
        h.Server.ThenSse(
            $$$"""{"choices":[{"index":0,"delta":{"{{{field}}}":"thinking..."}}]}""",
            """{"choices":[{"index":0,"delta":{"content":""}}]}""",
            Chunk("answer", "stop"),
            "[DONE]");

        var events = await h.Stream(Simple());

        Assert.Equal(
            [new StreamEvent.ReasoningDelta("thinking..."), new StreamEvent.TextDelta("answer")],
            events.Where(e => e is StreamEvent.ReasoningDelta or StreamEvent.TextDelta));
        Assert.Equal([new TextPart("answer")], Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message.Parts);
    }

    [Fact]
    public async Task StreamAsync_FinishWithoutDone_IsComplete_PRV030()
    {
        var h = new Harness();
        h.Server.ThenSse(Chunk("ok", "stop"));

        var events = await h.Stream(Simple());

        Assert.IsType<StreamEvent.Completed>(events[^1]);
    }

    [Fact]
    public async Task StreamAsync_TruncatedStream_IsNoFinalAfterThreeRequests_PRV016_PRV030()
    {
        var h = new Harness();
        for (var i = 0; i < 3; i++)
        {
            h.Server.ThenSse(Chunk("partial", null));
        }

        var events = await h.Stream(Simple());

        Assert.Equal(new StreamEvent.Failed(new ProviderError.BadResponse(BadResponseKind.NoFinal)), events[^1]);
        Assert.Equal(3, h.Server.Requests.Count);
        Assert.Equal([new StreamEvent.Retrying(2), new StreamEvent.Retrying(3)], events.OfType<StreamEvent.Retrying>());
        Assert.Equal(3, h.Cuts.Count);
        Assert.All(h.Cuts, c => Assert.Equal("no_final", c.Reason));
    }

    [Fact]
    public async Task StreamAsync_DropAfterDelta_IsRetriedWithDiscardAndCutDiagnosis_PRV015_PRV056()
    {
        var h = new Harness();
        h.Server.Then(() =>
        {
            var body = new ChunkStream();
            body.Write(ScriptedServer.Sse(Chunk("half", null)));
            body.Fail();
            return HttpReplies.Streamed(body, "text/event-stream");
        });
        h.Server.ThenSse(Chunk("whole", "stop"), "[DONE]");

        var events = await h.Stream(Simple());

        Assert.Equal(
            [new StreamEvent.TextDelta("half"), new StreamEvent.Retrying(2), new StreamEvent.TextDelta("whole")],
            events.Where(e => e is StreamEvent.TextDelta or StreamEvent.Retrying));
        Assert.Equal("whole", Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message.Text);
        var cut = Assert.Single(h.Cuts);
        Assert.Equal("transport", cut.Reason);
        Assert.Equal("half", cut.Head);
    }

    [Fact]
    public async Task StreamAsync_ErrorEventWithOverflow_FailsAtOnceWithContextCode_PRV027()
    {
        var h = new Harness();
        h.Server.ThenSse(Chunk("a", null), """{"error":{"message":"This model's maximum context length is 8192 tokens","code":null}}""");

        var events = await h.Stream(Simple());

        var failed = Assert.IsType<StreamEvent.Failed>(events[^1]);
        Assert.True(ContextOverflow.Is(failed.Error));
        Assert.Single(h.Server.Requests);
        Assert.Empty(h.Cuts); // A stream error event is not a cut (PRV-056).
    }

    [Fact]
    public async Task StreamAsync_ThrottleErrorEvent_IsRetriedOnThrottleSchedule_PRV019()
    {
        var h = new Harness();
        h.Server.ThenSse("""{"error":{"code":"too_many_requests"}}""");
        h.Server.ThenSse(Chunk("ok", "stop"), "[DONE]");

        var events = await h.Stream(Simple());

        Assert.IsType<StreamEvent.Completed>(events[^1]);
        Assert.Contains(h.Notices, n => n is Kodemancer.Core.Providers.Transport.TransportNotice.ThrottleWait);
    }

    [Fact]
    public async Task StreamAsync_PlainJsonReply_IsAccepted_PRV054()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.OK, Text("plain"));

        var events = await h.Stream(Simple());

        Assert.Equal("plain", Assert.IsType<StreamEvent.Completed>(Assert.Single(events)).Response.Message.Text);
    }

    [Fact]
    public async Task StreamAsync_SseWithoutContentType_IsReadAsSse_PRV054()
    {
        var h = new Harness();
        h.Server.Then(() => HttpReplies.Streamed(ChunkStream.Of(ScriptedServer.Sse(Chunk("x", "stop"), "[DONE]"))));

        var events = await h.Stream(Simple());

        Assert.Equal("x", Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message.Text);
    }

    [Fact]
    public async Task StreamAsync_HttpOverflow_FailsWithContextCode_PRV027()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, """{"error":{"message":"prompt is too long"}}""");

        var events = await h.Stream(Simple());

        Assert.True(ContextOverflow.Is(Assert.IsType<StreamEvent.Failed>(Assert.Single(events)).Error));
    }

    [Fact]
    public async Task StreamAsync_GarbageDataLines_AreIgnored_PRV030()
    {
        var h = new Harness();
        h.Server.ThenSse("{not json", Chunk("ok", "stop"), "[DONE]");

        var events = await h.Stream(Simple());

        Assert.Equal("ok", Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message.Text);
    }

    private static string Chunk(string content, string? finish) =>
        finish is null
            ? $$$"""{"choices":[{"index":0,"delta":{"content":"{{{content}}}"}}]}"""
            : $$$"""{"choices":[{"index":0,"delta":{"content":"{{{content}}}"},"finish_reason":"{{{finish}}}"}]}""";
}
