using System.Net;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;
using Kodemancer.Core.Tests.Providers.Transport;
using static Kodemancer.Core.Tests.Providers.Anthropic.AnthropicFixtures;

namespace Kodemancer.Core.Tests.Providers.Anthropic;

public class AnthropicStreamTests
{
    private static ProviderCode Code(string code) => ProviderCode.TryCreate(code)!;

    private static void ThenStream(AnthropicHarness h, string sse, string? contentType = "text/event-stream") =>
        h.Server.Then(() => HttpReplies.Streamed(ChunkStream.Of(sse), contentType));

    private static ModelRequest ToolRequest() => Simple() with { Tools = [Tool("read_file")], Effort = Effort.Medium };

    [Fact]
    public async Task StreamAsync_ThinkingAndFragmentedCall_EqualsTheBlockingResponse_PRV001_PRV045()
    {
        var streamed = new AnthropicHarness();
        ThenStream(streamed, ThinkingCallStream());
        var blocking = new AnthropicHarness();
        blocking.Server.ThenJson(HttpStatusCode.OK, ThinkingCallBody());

        var events = await streamed.Stream(ToolRequest());
        var expected = (await blocking.Complete(ToolRequest())).Value;

        var completed = Assert.IsType<StreamEvent.Completed>(events[^1]);
        Assert.Equal(expected, completed.Response);
        Assert.Equal(
            [new StreamEvent.ReasoningDelta("Read the "), new StreamEvent.ReasoningDelta("file first.")],
            events.OfType<StreamEvent.ReasoningDelta>());
        Assert.Equal(new StreamEvent.ToolCallDelta(1, "toolu_1", "read_file", ""), events.OfType<StreamEvent.ToolCallDelta>().First());
        Assert.Equal("{\"path\": \"a.txt\"}", string.Concat(events.OfType<StreamEvent.ToolCallDelta>().Select(d => d.ArgumentsFragment)));
        Assert.Contains("\"stream\":true", streamed.Server.Requests[0].Body, StringComparison.Ordinal);
        Assert.Equal("text/event-stream", streamed.Server.Requests[0].Headers["Accept"]);
    }

    [Fact]
    public async Task StreamAsync_TextDeltas_AreEmittedAndEmptyOnesSkipped_PRV055()
    {
        var h = new AnthropicHarness();
        ThenStream(h, Sse(MessageStart(), BlockStart(0, """{"type":"text","text":""}"""), TextDelta(0, "Hel"), TextDelta(0, ""), TextDelta(0, "lo"),
            BlockStop(0), MessageDelta("end_turn"), MessageStop()));

        var events = await h.Stream(Simple());

        Assert.Equal([new StreamEvent.TextDelta("Hel"), new StreamEvent.TextDelta("lo")], events.OfType<StreamEvent.TextDelta>());
        Assert.Equal("Hello", Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message.Text);
        Assert.Contains(events, e => e is StreamEvent.UsageReported { Usage.CompletionTokens: 40 });
    }

    [Fact]
    public async Task StreamAsync_OutOfOrderBlocksAndEarlyDeltas_AreKept_PRV045()
    {
        var h = new AnthropicHarness();
        ThenStream(h, Sse(MessageStart(),
            TextDelta(1, "world"),
            BlockStart(0, """{"type":"text","text":""}"""), TextDelta(0, "Hello "), BlockStop(0),
            BlockStart(1, """{"type":"text","text":""}"""), BlockStop(1),
            MessageDelta("end_turn"), MessageStop()));

        var events = await h.Stream(Simple());

        Assert.Equal("Hello world", Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message.Text);
    }

    [Fact]
    public async Task StreamAsync_DeltaWithoutStart_LeavesNoUntypedBlock_PRV045()
    {
        var h = new AnthropicHarness();
        ThenStream(h, Sse(MessageStart(), BlockStart(0, """{"type":"text","text":"ok"}"""), BlockStop(0), TextDelta(5, "stray"),
            MessageDelta("end_turn"), MessageStop()));

        var response = Assert.IsType<StreamEvent.Completed>((await h.Stream(Simple()))[^1]).Response;

        Assert.Equal([TextBlock("ok")], response.Message.ProviderItems.Select(i => i.RawJson));
    }

    [Fact]
    public async Task StreamAsync_TruncatedToolJson_BecomesAnEmptyObject_PRV045()
    {
        var h = new AnthropicHarness();
        ThenStream(h, Sse(MessageStart(), BlockStart(0, """{"type":"tool_use","id":"t1","name":"read_file","input":{}}"""),
            Delta(0, """{"type":"input_json_delta","partial_json":"{\"path\": \"a."}"""), BlockStop(0), MessageDelta("max_tokens"), MessageStop()));

        var response = Assert.IsType<StreamEvent.Completed>((await h.Stream(ToolRequest()))[^1]).Response;

        Assert.Equal("{}", Assert.Single(response.Message.ToolCalls).ArgumentsJson);
    }

    [Fact]
    public async Task StreamAsync_StopReasonWithoutMessageStop_IsComplete_PRV045()
    {
        var h = new AnthropicHarness();
        ThenStream(h, Sse(MessageStart(), BlockStart(0, """{"type":"text","text":"done"}"""), BlockStop(0), MessageDelta("end_turn")));

        Assert.IsType<StreamEvent.Completed>((await h.Stream(Simple()))[^1]);
    }

    [Fact]
    public async Task StreamAsync_WithoutStopReasonOrMessageStop_IsANoFinalCutWithDiagnosis_PRV045_PRV056()
    {
        var h = new AnthropicHarness();
        var cut = Sse(MessageStart(), BlockStart(0, """{"type":"text","text":""}"""), TextDelta(0, "partial"));
        for (var i = 0; i < 3; i++)
        {
            ThenStream(h, cut);
        }

        var events = await h.Stream(Simple());

        Assert.Equal(new StreamEvent.Failed(new ProviderError.BadResponse(BadResponseKind.NoFinal)), events[^1]);
        Assert.Equal(3, h.Server.Requests.Count);
        Assert.Equal(3, h.Cuts.Count);
        Assert.Equal(2, events.OfType<StreamEvent.Retrying>().Count());
    }

    [Fact]
    public async Task StreamAsync_OverloadedErrorEvent_IsAProviderErrorRetriedWithoutCut_PRV012_PRV016()
    {
        var h = new AnthropicHarness();
        ThenStream(h, Sse(MessageStart(), Ev("error", """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""")));
        ThenStream(h, Sse(MessageStart(), BlockStart(0, """{"type":"text","text":"ok"}"""), BlockStop(0), MessageDelta("end_turn"), MessageStop()));

        var events = await h.Stream(Simple());

        Assert.Equal("ok", Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message.Text);
        Assert.Contains(new TransportNotice.Retry("provider_error", 1, 2), h.Notices);
        Assert.Empty(h.Cuts);
    }

    [Fact]
    public async Task StreamAsync_EventWithDuplicateKeys_IsIgnoredWithoutThrowing_PRV045()
    {
        var h = new AnthropicHarness();
        ThenStream(h, Sse(MessageStart(),
            BlockStart(0, """{"type":"text","text":"a","text":"b"}"""), BlockStop(0),
            BlockStart(1, """{"type":"tool_use","id":"toolu_1","name":"read_file","input":{}}"""),
            Delta(1, """{"type":"input_json_delta","partial_json":"{\"p\":1,\"p\":2}"}"""), BlockStop(1),
            BlockStart(2, """{"type":"text","text":"ok"}"""), BlockStop(2),
            MessageDelta("tool_use"), MessageStop()));

        var response = Assert.IsType<StreamEvent.Completed>((await h.Stream(Simple()))[^1]).Response;

        // The broken start event is dropped; an input with duplicate keys stays data, as on the blocking path.
        Assert.Equal("ok", response.Message.Text);
        Assert.Equal("""{"p":1,"p":2}""", Assert.Single(response.Message.ToolCalls).ArgumentsJson);
    }

    [Fact]
    public async Task StreamAsync_RetryInALaterPauseContinuation_ShowsTheEarlierContinuationsAgain_PRV016_PRV043()
    {
        var h = new AnthropicHarness();
        ThenStream(h, Sse(MessageStart(),
            BlockStart(0, """{"type":"server_tool_use","id":"srvtoolu_1","name":"web_search","input":{"query":"x"}}"""), BlockStop(0),
            BlockStart(1, """{"type":"text","text":""}"""), TextDelta(1, "Searching. "), BlockStop(1),
            MessageDelta("pause_turn"), MessageStop()));
        ThenStream(h, Sse(MessageStart(), BlockStart(0, """{"type":"text","text":""}"""), TextDelta(0, "Hal"),
            Ev("error", """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""")));
        ThenStream(h, Sse(MessageStart(), BlockStart(0, """{"type":"text","text":""}"""), TextDelta(0, "Found."), BlockStop(0),
            MessageDelta("end_turn"), MessageStop()));

        var events = await h.Stream(Simple() with { WebSearch = true });

        var afterRetry = events.Skip(events.FindLastIndex(e => e is StreamEvent.Retrying) + 1);
        Assert.Equal("Searching. Found.", string.Concat(afterRetry.OfType<StreamEvent.TextDelta>().Select(d => d.Text)));
        Assert.Equal("Searching. Found.", Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message.Text);
    }

    [Fact]
    public async Task StreamAsync_OverflowErrorEvent_SurfacesAtOnce_PRV027()
    {
        var h = new AnthropicHarness();
        ThenStream(h, Sse(MessageStart(), Ev("error", """{"type":"error","error":{"type":"invalid_request_error","message":"prompt is too long: 9 tokens > 8 maximum"}}""")));

        var failed = Assert.IsType<StreamEvent.Failed>((await h.Stream(Simple()))[^1]);

        Assert.True(ContextOverflow.Is(failed.Error));
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task StreamAsync_PlainJsonReplyOnTheStreamPath_IsParsedAsBlocking_PRV054()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.OK, Text("plain"));

        Assert.Equal("plain", Assert.IsType<StreamEvent.Completed>((await h.Stream(Simple()))[^1]).Response.Message.Text);
    }

    [Fact]
    public async Task StreamAsync_SseWithoutContentType_IsReadAsSse_PRV061()
    {
        var h = new AnthropicHarness();
        ThenStream(h, Sse(MessageStart(), BlockStart(0, """{"type":"text","text":"sse"}"""), BlockStop(0), MessageDelta("end_turn"), MessageStop()), contentType: null);

        Assert.Equal("sse", Assert.IsType<StreamEvent.Completed>((await h.Stream(Simple()))[^1]).Response.Message.Text);
    }

    [Fact]
    public async Task StreamAsync_CitationsDelta_IsKeptOnTheTextBlock_PRV045()
    {
        var h = new AnthropicHarness();
        var citation = """{"type":"web_search_result_location","url":"https://a.test","title":"A","cited_text":"x","encrypted_index":"e1"}""";
        ThenStream(h, Sse(MessageStart(), BlockStart(0, """{"type":"text","text":""}"""), Delta(0, $$$"""{"type":"citations_delta","citation":{{{citation}}}}"""),
            TextDelta(0, "cited"), BlockStop(0), MessageDelta("end_turn"), MessageStop()));

        var response = Assert.IsType<StreamEvent.Completed>((await h.Stream(Simple()))[^1]).Response;

        Assert.Equal($$$"""{"type":"text","text":"cited","citations":[{{{citation}}}]}""", Assert.Single(response.Message.ProviderItems).RawJson);
    }
}
