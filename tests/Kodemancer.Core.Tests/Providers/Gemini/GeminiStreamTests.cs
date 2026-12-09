using System.Net;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;
using static Kodemancer.Core.Tests.Providers.Gemini.GeminiFixtures;

namespace Kodemancer.Core.Tests.Providers.Gemini;

public class GeminiStreamTests
{
    private static ProviderCode Code(string code) => ProviderCode.TryCreate(code)!;

    private static ModelRequest ToolRequest() => Simple() with { Tools = [Tool("read_file")], Effort = Effort.Medium };

    private static ModelResponse Final(List<StreamEvent> events) => Assert.IsType<StreamEvent.Completed>(events[^1]).Response;

    [Fact]
    public async Task StreamAsync_RecordedStream_ReproducesTheBlockingResponse_PRV001_PRV052()
    {
        var streamed = new GeminiHarness();
        streamed.ThenStream(ThoughtCallStream());
        var blocking = new GeminiHarness();
        blocking.Server.ThenJson(HttpStatusCode.OK, ThoughtCallBody());

        var events = await streamed.Stream(ToolRequest());
        var expected = (await blocking.Complete(ToolRequest())).Value;

        Assert.Equal(expected, Final(events));
        Assert.Equal([new StreamEvent.ReasoningDelta("Read the "), new StreamEvent.ReasoningDelta("file first.")], events.OfType<StreamEvent.ReasoningDelta>());
        Assert.Equal(new StreamEvent.ToolCallDelta(1, "call_1", "read_file", ""), events.OfType<StreamEvent.ToolCallDelta>().First());
        Assert.Equal("{\"path\": \"a.txt\"}", string.Concat(events.OfType<StreamEvent.ToolCallDelta>().Select(d => d.ArgumentsFragment)));
        Assert.Contains(events, e => e is StreamEvent.UsageReported { Usage.PromptTokens: 105 });
        Assert.Contains("\"stream\":true", streamed.Server.Requests[0].Body, StringComparison.Ordinal);
        Assert.Equal("text/event-stream", streamed.Server.Requests[0].Headers["Accept"]);
        Assert.Equal(streamed.Server.Requests[0].Uri, blocking.Server.Requests[0].Uri); // Same endpoint, no alt=sse query.
    }

    [Fact]
    public async Task StreamAsync_TextDeltas_AreMergedAndEmptyOnesSkipped_PRV052_PRV055()
    {
        var h = new GeminiHarness();
        h.ThenStream(Sse(Started(), StepStart(0, """{"type":"model_output","content":[]}"""), TextDelta(0, "Hel"), TextDelta(0, ""), TextDelta(0, "lo"),
            StepStop(0), Completed()));

        var events = await h.Stream(Simple());

        Assert.Equal([new StreamEvent.TextDelta("Hel"), new StreamEvent.TextDelta("lo")], events.OfType<StreamEvent.TextDelta>());
        Assert.Equal([Output("Hello")], Final(events).Message.ProviderItems.Select(i => i.RawJson));
    }

    [Fact]
    public async Task StreamAsync_EarlyDeltasAndOrphans_AreKeptAndLeaveNoUntypedStep_PRV052()
    {
        var h = new GeminiHarness();
        h.ThenStream(Sse(Started(),
            TextDelta(1, "world"),
            StepStart(0, """{"type":"model_output","content":[]}"""), TextDelta(0, "Hello"), StepStop(0),
            StepStart(1, """{"type":"model_output","content":[]}"""), StepStop(1),
            TextDelta(7, "stray"),
            Completed()));

        var response = Final(await h.Stream(Simple()));

        Assert.Equal("Hello\n\nworld", response.Message.Text);
        Assert.Equal([Output("Hello"), Output("world")], response.Message.ProviderItems.Select(i => i.RawJson));
    }

    [Fact]
    public async Task StreamAsync_TruncatedArguments_BecomeAnEmptyObject_PRV052()
    {
        var h = new GeminiHarness();
        h.ThenStream(Sse(Started(), StepStart(0, """{"type":"function_call","id":"c1","name":"read_file","arguments":{}}"""),
            ArgumentsDelta(0, "{\"path\": \"a."), StepStop(0), Completed("requires_action")));

        Assert.Equal("{}", Assert.Single(Final(await h.Stream(ToolRequest())).Message.ToolCalls).ArgumentsJson);
    }

    [Fact]
    public async Task StreamAsync_NoArgumentDeltas_KeepTheStartsArguments_PRV052()
    {
        var h = new GeminiHarness();
        h.ThenStream(Sse(Started(), StepStart(0, ReadCall), StepStop(0), Completed("requires_action")));

        Assert.Equal("""{"path":"a.txt"}""", Assert.Single(Final(await h.Stream(ToolRequest())).Message.ToolCalls).ArgumentsJson);
    }

    [Fact]
    public async Task StreamAsync_InternalToolDeltas_CopyFieldsAndAppendTheSignature_PRV052()
    {
        var h = new GeminiHarness();
        h.ThenStream(Sse(Started(),
            StepStart(0, """{"type":"google_search_call","id":"g1","arguments":{},"signature":""}"""),
            Delta(0, """{"type":"google_search_call","arguments":{"queries":["a","b"]},"signature":"sig"}"""),
            Delta(0, """{"type":"google_search_call","signature":"+2"}"""),
            StepStop(0),
            StepStart(1, """{"type":"model_output","content":[]}"""), TextDelta(1, "Found."), StepStop(1),
            Completed()));

        var response = Final(await h.Stream(Simple() with { WebSearch = true }));

        Assert.Equal(2, response.WebSearchCalls);
        Assert.Equal("""{"type":"google_search_call","id":"g1","arguments":{"queries":["a","b"]},"signature":"sig+2"}""", response.Message.ProviderItems[0].RawJson);
    }

    [Fact]
    public async Task StreamAsync_TextAnnotations_AreAppendedToTheLastTextPart_PRV052()
    {
        var h = new GeminiHarness();
        h.ThenStream(Sse(Started(), StepStart(0, """{"type":"model_output","content":[]}"""), TextDelta(0, "cited"),
            Delta(0, """{"type":"text_annotation_delta","annotations":[{"type":"url_citation","url":"https://a.test"}]}"""), StepStop(0), Completed()));

        var response = Final(await h.Stream(Simple()));

        Assert.Equal(
            """{"type":"model_output","content":[{"type":"text","text":"cited","annotations":[{"type":"url_citation","url":"https://a.test"}]}]}""",
            Assert.Single(response.Message.ProviderItems).RawJson);
    }

    [Fact]
    public async Task StreamAsync_WithoutCompleted_IsANoFinalCutWithDiagnosisEvenAfterDone_PRV052_PRV056()
    {
        var h = new GeminiHarness();
        var cut = Sse(Started(), StepStart(0, """{"type":"model_output","content":[]}"""), TextDelta(0, "partial")) + "data: [DONE]\n\n";
        for (var i = 0; i < 3; i++)
        {
            h.ThenStream(cut);
        }

        var events = await h.Stream(Simple());

        Assert.Equal(new StreamEvent.Failed(new ProviderError.BadResponse(BadResponseKind.NoFinal)), events[^1]);
        Assert.Equal(3, h.Server.Requests.Count);
        Assert.Equal(3, h.Cuts.Count);
        Assert.Equal(2, events.OfType<StreamEvent.Retrying>().Count());
    }

    [Fact]
    public async Task StreamAsync_ErrorEvent_IsAProviderErrorRetriedWithoutCut_PRV052_PRV016()
    {
        var h = new GeminiHarness();
        h.ThenStream(Sse(Started(), Ev("error", """{"event_type":"error","error":{"code":"internal","message":"boom"}}""")));
        h.ThenStream(TextStream("ok"));

        var events = await h.Stream(Simple());

        Assert.Equal("ok", Final(events).Message.Text);
        Assert.Contains(new TransportNotice.Retry("provider_error", 1, 2), h.Notices);
        Assert.Empty(h.Cuts);
    }

    [Fact]
    public async Task StreamAsync_QuotaErrorEvent_PausesWithoutRetry_PRV023()
    {
        var h = new GeminiHarness();
        h.ThenStream(Sse(Started(), Ev("error", """{"event_type":"error","error":{"code":"quota_exceeded","message":"daily quota"}}""")));

        Assert.Equal(new StreamEvent.Failed(new ProviderError.Limit(LimitKind.DailyQuota)), (await h.Stream(Simple()))[^1]);
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task StreamAsync_OverflowErrorEvent_SurfacesAtOnce_PRV027()
    {
        var h = new GeminiHarness();
        h.ThenStream(Sse(Ev("error", """{"event_type":"error","error":{"code":"invalid_request","message":"input token count exceeds the maximum number of tokens allowed"}}""")));

        var failed = Assert.IsType<StreamEvent.Failed>((await h.Stream(Simple()))[^1]);

        Assert.True(ContextOverflow.Is(failed.Error));
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task StreamAsync_PlainJsonReplyOnTheStreamPath_IsParsedAsBlocking_PRV054()
    {
        var h = new GeminiHarness();
        h.Server.ThenJson(HttpStatusCode.OK, Text("plain"));

        Assert.Equal("plain", Final(await h.Stream(Simple())).Message.Text);
    }

    [Fact]
    public async Task StreamAsync_SseWithoutContentTypeAndEventNamesOnly_IsReadAsSse_PRV061_PRV052()
    {
        var h = new GeminiHarness();
        // No event_type in the JSON: the SSE event name is the type.
        h.ThenStream(
            "event: step.start\ndata: {\"index\":0,\"step\":{\"type\":\"model_output\",\"content\":[]}}\n\n"
            + "event: step.delta\ndata: {\"index\":0,\"delta\":{\"type\":\"text\",\"text\":\"sse\"}}\n\n"
            + "event: interaction.completed\ndata: {\"interaction\":{\"status\":\"completed\"}}\n\n",
            contentType: null);

        Assert.Equal("sse", Final(await h.Stream(Simple())).Message.Text);
    }

    [Fact]
    public async Task StreamAsync_EventWithDuplicateKeys_IsIgnoredWithoutThrowing()
    {
        var h = new GeminiHarness();
        h.ThenStream(Sse(Started(),
            StepStart(0, """{"type":"model_output","type":"thought","content":[]}"""),
            StepStart(1, """{"type":"function_call","id":"c1","name":"read_file","arguments":{}}"""),
            ArgumentsDelta(1, "{\"p\":1,\"p\":2}"), StepStop(1),
            StepStart(2, """{"type":"model_output","content":[]}"""), TextDelta(2, "ok"), StepStop(2),
            Completed("requires_action")));

        var response = Final(await h.Stream(ToolRequest()));

        // The broken start is dropped; arguments with duplicate keys stay data, as on the blocking path.
        Assert.Equal("ok", response.Message.Text);
        Assert.Equal("""{"p":1,"p":2}""", Assert.Single(response.Message.ToolCalls).ArgumentsJson);
    }

    [Fact]
    public async Task StreamAsync_ThrottleAfterDelta_IsRetriedWithRetrying_PRV016_PRV017()
    {
        var h = new GeminiHarness();
        h.ThenStream(Sse(Started(), StepStart(0, """{"type":"model_output","content":[]}"""), TextDelta(0, "Hal"),
            Ev("error", """{"event_type":"error","error":{"code":"rate_limit_exceeded","message":"slow down"}}""")));
        h.ThenStream(TextStream("Done."));

        var events = await h.Stream(Simple());

        Assert.Equal("Done.", Final(events).Message.Text);
        var retry = events.FindIndex(e => e is StreamEvent.Retrying);
        Assert.True(retry > events.FindIndex(e => e is StreamEvent.TextDelta { Text: "Hal" }));
        Assert.Contains(h.Notices, n => n is TransportNotice.ThrottleWait { Label: "rate_limit_exceeded" });
    }
}
