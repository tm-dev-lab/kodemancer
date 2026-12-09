using System.Net;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;
using Kodemancer.Core.Tests.Providers.Transport;
using static Kodemancer.Core.Tests.Providers.Responses.ResponsesFixtures;

namespace Kodemancer.Core.Tests.Providers.Responses;

public class ResponsesStreamTests
{
    private const string EmptyMessage = """{"id":"msg_1","type":"message","status":"in_progress","role":"assistant","content":[]}""";
    private const string OpenReadCall = """{"id":"fc_1","type":"function_call","status":"in_progress","arguments":"","call_id":"call_1","name":"read_file"}""";
    private const string OpenListCall = """{"id":"fc_2","type":"function_call","status":"in_progress","arguments":"","call_id":"call_2","name":"list_dir"}""";

    /// <summary>
    /// Reasoning, a message and two calls whose text and argument deltas interleave; the final
    /// <c>response.completed</c> has an empty output, so the response comes from the item events (PRV-062).
    /// </summary>
    private static readonly string[] Interleaved =
    [
        Event("response.created", """{"type":"response.created","response":{"id":"resp_1","status":"in_progress","output":[]}}"""),
        Added(0, """{"id":"rs_1","type":"reasoning","summary":[]}"""),
        Event("response.reasoning_summary_text.delta", """{"type":"response.reasoning_summary_text.delta","output_index":0,"summary_index":0,"delta":"Thinking"}"""),
        Done(0, Reasoning),
        Added(1, EmptyMessage),
        TextDelta(1, "Let me "),
        Added(2, OpenReadCall),
        ArgsDelta(2, "{\\\"path\\\""),
        TextDelta(1, "look."),
        Added(3, OpenListCall),
        ArgsDelta(2, ":\\\"a.txt\\\"}"),
        ArgsDelta(3, "{}"),
        Event("response.function_call_arguments.done", """{"type":"response.function_call_arguments.done","output_index":2,"arguments":"{\"path\":\"a.txt\"}"}"""),
        Done(2, ReadCall),
        Done(1, Message("Let me look.")),
        Done(3, ListCall),
        Final("response.completed", Response("completed", null, UsageJson)),
    ];

    [Fact]
    public async Task StreamAsync_InterleavedItemsWithEmptyFinalOutput_EqualsNonStreaming_PRV001_PRV035_PRV062()
    {
        var streamed = new ResponsesHarness();
        streamed.Server.Then(() => Sse(Interleaved));
        var blocking = new ResponsesHarness();
        blocking.Server.ThenJson(HttpStatusCode.OK, Completed(Reasoning, Message("Let me look."), ReadCall, ListCall));

        var events = await streamed.Stream(Simple());
        var expected = (await blocking.Complete(Simple())).Value;

        Assert.Equal(expected, Assert.IsType<StreamEvent.Completed>(events[^1]).Response);
        Assert.Equal(
            [new StreamEvent.ReasoningDelta("Thinking"), new StreamEvent.TextDelta("Let me "), new StreamEvent.TextDelta("look.")],
            events.Where(e => e is StreamEvent.TextDelta or StreamEvent.ReasoningDelta));
        Assert.Equal(
            [
                new StreamEvent.ToolCallDelta(2, "call_1", "read_file", ""),
                new StreamEvent.ToolCallDelta(2, null, null, "{\"path\""),
                new StreamEvent.ToolCallDelta(3, "call_2", "list_dir", ""),
                new StreamEvent.ToolCallDelta(2, null, null, ":\"a.txt\"}"),
                new StreamEvent.ToolCallDelta(3, null, null, "{}"),
            ],
            events.OfType<StreamEvent.ToolCallDelta>());
        Assert.Equal(expected.Usage, Assert.Single(events.OfType<StreamEvent.UsageReported>()).Usage);
    }

    [Fact]
    public async Task StreamAsync_Request_HasStreamTrueAndAcceptsSse_PRV035()
    {
        var h = new ResponsesHarness();
        h.Server.Then(() => Sse(Final("response.completed", Text("ok"))));

        await h.Stream(Simple());

        var seen = Assert.Single(h.Server.Requests);
        Assert.EndsWith("\"store\":false,\"stream\":true}", seen.Body, StringComparison.Ordinal);
        Assert.Equal("text/event-stream", seen.Headers["Accept"]);
    }

    [Fact]
    public async Task StreamAsync_FilledFinalOutput_IsTheTruthAndItemsAreNotMerged_PRV035()
    {
        var h = new ResponsesHarness();
        h.Server.Then(() => Sse(Done(0, Message("stale item")), Final("response.completed", Text("final text"))));

        var events = await h.Stream(Simple());

        var message = Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message;
        Assert.Equal("final text", message.Text);
        Assert.Single(message.ProviderItems);
    }

    [Fact]
    public async Task StreamAsync_IncompleteWithEmptyOutput_UsesTheItemsAndIsTruncated_PRV035_PRV062()
    {
        var h = new ResponsesHarness();
        h.Server.Then(() => Sse(TextDelta(0, "part"), Done(0, Message("part")), Final("response.incomplete", Response("incomplete", "max_output_tokens", null))));

        var events = await h.Stream(Simple());

        var response = Assert.IsType<StreamEvent.Completed>(events[^1]).Response;
        Assert.Equal(StopReason.MaxTokens, response.StopReason);
        Assert.Equal("part", response.Message.Text);
    }

    [Fact]
    public async Task StreamAsync_EventTypeFromSseNameWhenJsonHasNone_PRV035()
    {
        var h = new ResponsesHarness();
        h.Server.Then(() => Sse("event: response.output_text.delta\ndata: {\"delta\":\"hi\"}\n\n", Final("response.completed", Text("hi"))));

        var events = await h.Stream(Simple());

        Assert.Contains(new StreamEvent.TextDelta("hi"), events);
    }

    [Fact]
    public async Task StreamAsync_ResponseFailedWithThrottleCode_IsRetriedWithDiscardNotice_PRV017_PRV019()
    {
        var h = new ResponsesHarness();
        h.Server.Then(() => Sse(TextDelta(0, "half"), Final("response.failed", """{"status":"failed","error":{"code":"no_capacity","message":"busy"},"output":[]}""")));
        h.Server.Then(() => Sse(Final("response.completed", Text("whole"))));

        var events = await h.Stream(Simple());

        Assert.Equal(
            [new StreamEvent.TextDelta("half"), new StreamEvent.Retrying(2)],
            events.Where(e => e is StreamEvent.TextDelta or StreamEvent.Retrying));
        Assert.Equal("whole", Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message.Text);
        Assert.Contains(h.Notices, n => n is TransportNotice.ThrottleWait { Label: "no_capacity" });
        Assert.NotNull(h.Pacers.For("conn-r", "gpt-test").RequestCeiling);
        Assert.Empty(h.Cuts); // response.failed is not a cut (PRV-056).
    }

    [Theory]
    [InlineData("""{"type":"error","code":"context_length_exceeded","message":"Input too long","param":null}""")]
    [InlineData("""{"type":"error","error":{"type":"invalid_request_error","code":null,"message":"Your input exceeds the context window of this model."}}""")]
    public async Task StreamAsync_ErrorEventWithOverflow_FailsAtOnceWithContextCode_PRV027_PRV035(string errorEvent)
    {
        var h = new ResponsesHarness();
        h.Server.Then(() => Sse(TextDelta(0, "a"), Event("error", errorEvent)));

        var events = await h.Stream(Simple());

        Assert.True(ContextOverflow.Is(Assert.IsType<StreamEvent.Failed>(events[^1]).Error));
        Assert.Single(h.Server.Requests);
        Assert.Empty(h.Cuts);
    }

    [Fact]
    public async Task StreamAsync_ErrorEventCode_IsSanitizedNotTheEventType_PRV008()
    {
        var h = new ResponsesHarness();
        for (var i = 0; i < 3; i++)
        {
            h.Server.Then(() => Sse(Event("error", """{"type":"error","code":"server_error","message":"boom"}""")));
        }

        var events = await h.Stream(Simple());

        Assert.Equal(new StreamEvent.Failed(new ProviderError.BadResponse(BadResponseKind.ProviderError, ProviderCode.TryCreate("server_error"))), events[^1]);
        Assert.Equal(3, h.Server.Requests.Count);
    }

    [Fact]
    public async Task StreamAsync_NoFinalEvent_IsNoFinalAfterThreeRequestsWithCuts_PRV016_PRV035()
    {
        var h = new ResponsesHarness();
        for (var i = 0; i < 3; i++)
        {
            h.Server.Then(() => Sse(TextDelta(0, "partial")));
        }

        var events = await h.Stream(Simple());

        Assert.Equal(new StreamEvent.Failed(new ProviderError.BadResponse(BadResponseKind.NoFinal)), events[^1]);
        Assert.Equal(3, h.Server.Requests.Count);
        Assert.Equal([new StreamEvent.Retrying(2), new StreamEvent.Retrying(3)], events.OfType<StreamEvent.Retrying>());
        Assert.Equal(3, h.Cuts.Count);
        Assert.All(h.Cuts, c => Assert.Equal("no_final", c.Reason));
    }

    [Fact]
    public async Task StreamAsync_DropAfterDelta_IsRetriedAndTheCutNeverEchoesTheKey_PRV015_PRV056_PRV007()
    {
        var key = "sk-" + "test";
        var h = new ResponsesHarness();
        h.Server.Then(() =>
        {
            var body = new ChunkStream();
            body.Write(TextDelta(0, "my key is " + key));
            body.Fail();
            return HttpReplies.Streamed(body, "text/event-stream");
        });
        h.Server.Then(() => Sse(Final("response.completed", Text("whole"))));

        var events = await h.Stream(Simple());

        Assert.Equal("whole", Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message.Text);
        Assert.Contains(new StreamEvent.Retrying(2), events);
        var cut = Assert.Single(h.Cuts);
        Assert.Equal("transport", cut.Reason);
        Assert.DoesNotContain(key, cut.Head, StringComparison.Ordinal);
        Assert.DoesNotContain(key, cut.Tail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StreamAsync_PlainJsonReply_IsAccepted_PRV054()
    {
        var h = new ResponsesHarness();
        h.Server.ThenJson(HttpStatusCode.OK, Text("plain"));

        var events = await h.Stream(Simple());

        Assert.Equal("plain", Assert.IsType<StreamEvent.Completed>(Assert.Single(events)).Response.Message.Text);
    }

    [Fact]
    public async Task StreamAsync_SseWithoutContentType_IsReadAsSse_PRV061()
    {
        var h = new ResponsesHarness();
        h.Server.Then(() => HttpReplies.Streamed(ChunkStream.Of(Final("response.completed", Text("x")))));

        var events = await h.Stream(Simple());

        Assert.Equal("x", Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message.Text);
    }

    [Fact]
    public async Task StreamAsync_HttpOverflow_FailsWithContextCode_PRV027()
    {
        var h = new ResponsesHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, """{"error":{"message":"maximum context length exceeded","code":null}}""");

        var events = await h.Stream(Simple());

        Assert.True(ContextOverflow.Is(Assert.IsType<StreamEvent.Failed>(Assert.Single(events)).Error));
    }

    private static HttpResponseMessage Sse(params string[] events) =>
        HttpReplies.Streamed(ChunkStream.Of(string.Concat(events)), "text/event-stream");

    private static string Event(string name, string data) => "event: " + name + "\ndata: " + data + "\n\n";

    private static string Added(int index, string item) =>
        Event("response.output_item.added", $$$"""{"type":"response.output_item.added","output_index":{{{index}}},"item":{{{item}}}}""");

    private static string Done(int index, string item) =>
        Event("response.output_item.done", $$$"""{"type":"response.output_item.done","output_index":{{{index}}},"item":{{{item}}}}""");

    private static string TextDelta(int index, string text) =>
        Event("response.output_text.delta", $$$"""{"type":"response.output_text.delta","output_index":{{{index}}},"content_index":0,"delta":"{{{text}}}"}""");

    private static string ArgsDelta(int index, string fragment) =>
        Event("response.function_call_arguments.delta", $$$"""{"type":"response.function_call_arguments.delta","output_index":{{{index}}},"delta":"{{{fragment}}}"}""");

    private static string Final(string type, string response) =>
        Event(type, $$$"""{"type":"{{{type}}}","response":{{{response}}}}""");
}
