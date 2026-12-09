using System.Text;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Tests.Providers.Transport;

public class SseReaderTests
{
    private static GuardedBody Body(Stream stream, long cap = 1 << 20) =>
        new(stream, cap, TimeSpan.FromSeconds(120), new FakeTime(), CancellationToken.None);

    [Fact]
    public void Feed_SplitChunksAndCrlf_ParseLikeOneBuffer_PRV053()
    {
        var raw = Encoding.UTF8.GetBytes("event: delta\r\ndata: {\"t\":\"olá\"}\r\n\r\ndata: two\n\n");
        var parser = new SseParser();
        var events = new List<SseEvent>();
        foreach (var b in raw) // every chunk boundary, including inside "á"
        {
            events.AddRange(parser.Feed([b]));
        }
        events.AddRange(parser.Finish());
        Assert.Equal([new SseEvent("delta", "{\"t\":\"olá\"}", null), new SseEvent(null, "two", null)], events);
    }

    [Fact]
    public void Feed_MultiLineDataCommentsAndFields_FollowTheSpec_PRV053()
    {
        var parser = new SseParser();
        var events = parser.Feed(Encoding.UTF8.GetBytes(
            ": keep-alive\nid: 7\ndata: line one\ndata:line two\ndata:  spaced\nretry: 10\n\nevent: ping\n\n"));
        // The event-only block has no data and is not dispatched.
        Assert.Equal([new SseEvent(null, "line one\nline two\n spaced", "7")], events);
    }

    [Fact]
    public void Finish_PendingUnterminatedDataLine_IsFlushed_PRV053()
    {
        var parser = new SseParser();
        Assert.Empty(parser.Feed(Encoding.UTF8.GetBytes("data: tail")));
        Assert.Equal([new SseEvent(null, "tail", null)], parser.Finish());
    }

    [Fact]
    public void Feed_LeadingBom_IsStripped_PRV054()
    {
        var parser = new SseParser();
        var events = parser.Feed([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("data: x\n\n")]);
        Assert.Equal([new SseEvent(null, "x", null)], events);
    }

    [Theory]
    [InlineData("text/event-stream", false, "{}", true)]
    [InlineData("text/event-stream; charset=utf-8", false, "", true)]
    [InlineData("application/json", true, "data: x", false)]
    [InlineData(null, true, "  \r\ndata: x", true)]
    [InlineData(null, true, "event: x", true)]
    [InlineData(null, true, "id: 1", true)]
    [InlineData(null, true, "retry: 5", true)]
    [InlineData(null, true, ": comment", true)]
    [InlineData(null, true, "{\"id\":1}", false)]
    [InlineData(null, false, "data: x", false)]
    public void IsSse_ContentTypeOrBodyStart_DecidesTheFormat_PRV054_PRV061(string? contentType, bool requested, string start, bool expected) =>
        Assert.Equal(expected, SseReader.IsSse(contentType, requested, Encoding.UTF8.GetBytes(start)));

    [Fact]
    public async Task DetectAsync_StreamWithoutContentType_IsReadAsSseFromTheStart_PRV061()
    {
        using var body = Body(ChunkStream.Of("da", "ta: {\"a\":1}\n\n", "data: [DONE]\n\n"));
        Assert.True(await SseReader.DetectAsync(body, contentType: null, requestedStream: true, CancellationToken.None));
        var items = await ProviderHttpSenderTests.Collect(body);
        Assert.Equal(["{\"a\":1}", "[DONE]"], items.OfType<SseItem.Message>().Select(m => m.Event.Data));
        Assert.Equal(BodyEnd.Completed, Assert.IsType<SseItem.Ended>(items[^1]).End);
    }

    [Fact]
    public async Task DetectAsync_PlainJsonOnTheStreamPath_IsNotSseAndBodyIsIntact_PRV054()
    {
        using var body = Body(ChunkStream.Of("{\"choices\":", "[]}"));
        Assert.False(await SseReader.DetectAsync(body, contentType: null, requestedStream: true, CancellationToken.None));
        var whole = await body.ReadToEndAsync(CancellationToken.None);
        Assert.Equal("{\"choices\":[]}", Encoding.UTF8.GetString(whole.Value));
    }

    [Fact]
    public async Task ReadAsync_CleanCloseMidEvent_FlushesAndReportsBytes_PRV053_PRV055()
    {
        using var body = Body(ChunkStream.Of("data: a\n\n", "data: b"));
        var items = await ProviderHttpSenderTests.Collect(body);
        Assert.Equal(["a", "b"], items.OfType<SseItem.Message>().Select(m => m.Event.Data));
        Assert.Equal([9L, 16L], items.OfType<SseItem.Received>().Select(r => r.TotalBytes));
        Assert.Equal(new SseItem.Ended(BodyEnd.Completed, 16), items[^1]);
    }

    [Fact]
    public async Task ReadAsync_CutMidEvent_DropsThePartialEvent_PRV056()
    {
        var stream = new ChunkStream();
        stream.Write("data: a\n\ndata: half");
        stream.Fail();
        using var body = Body(stream);
        var items = await ProviderHttpSenderTests.Collect(body);
        Assert.Equal(["a"], items.OfType<SseItem.Message>().Select(m => m.Event.Data));
        Assert.Equal(BodyEnd.TransportDropped, Assert.IsType<SseItem.Ended>(items[^1]).End);
    }
}
