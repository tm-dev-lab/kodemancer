using System.Net;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Tests.Providers.Transport;

public class ProviderHttpSenderTests
{
    private static readonly TransportOptions Options = TransportOptions.Default with
    {
        RequestTimeout = TimeSpan.FromMilliseconds(300),
        MaxBodyBytes = 64,
    };

    private static (ProviderHttpSender Sender, FakeHandler Handler, FakeTime Time) Create(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond, TransportOptions? options = null)
    {
        var time = new FakeTime();
        var handler = new FakeHandler(respond);
        var client = HttpPipelineFactory.CreateClient(handler, disposeHandler: true);
        return (new ProviderHttpSender(client, options ?? Options, time), handler, time);
    }

    private static HttpRequestMessage Post() => new(HttpMethod.Post, "https://api.example.test/v1/x");

    private static async Task<HttpResponseMessage> Silence(CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new InvalidOperationException("unreachable");
    }

    [Fact]
    public async Task SendAsync_SuccessBody_IsReadWhole_PRV010()
    {
        var (sender, _, _) = Create((_, _) => Task.FromResult(HttpReplies.Json(HttpStatusCode.OK, "{\"ok\":true}")));
        using var request = Post();
        var reply = (await sender.SendAsync(request, CancellationToken.None)).Value;
        Assert.Equal(200, reply.StatusCode);
        Assert.Equal("{\"ok\":true}", System.Text.Encoding.UTF8.GetString(reply.Body));
        Assert.Equal("application/json", reply.ContentType);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task SendAsync_BodyOverCapWithContentLength_IsTooLarge_PRV010(HttpStatusCode status)
    {
        var (sender, _, _) = Create((_, _) => Task.FromResult(HttpReplies.Json(status, new string('a', 65))));
        using var request = Post();
        var result = await sender.SendAsync(request, CancellationToken.None);
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.TooLarge), result.Error);
        Assert.Equal(FailureClass.Final, RetryPolicy.Classify(result.Error)); // not retried
    }

    [Fact]
    public async Task SendAsync_ChunkedBodyWithoutContentLengthOverCap_IsTooLarge_PRV010()
    {
        var (sender, _, _) = Create((_, _) => Task.FromResult(HttpReplies.Streamed(ChunkStream.Of(new string('a', 40), new string('b', 40)))));
        using var request = Post();
        var result = await sender.SendAsync(request, CancellationToken.None);
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.TooLarge), result.Error);
    }

    [Fact]
    public async Task SendAsync_SilenceBeforeHeaders_IsTimeoutWhichIsTransient_PRV009()
    {
        var (sender, _, time) = Create((_, ct) => Silence(ct));
        using var request = Post();
        var result = await time.Drive(sender.SendAsync(request, CancellationToken.None));
        Assert.IsType<ProviderError.Timeout>(result.Error);
        Assert.Equal(FailureClass.Transient, RetryPolicy.Classify(result.Error));
    }

    [Fact]
    public async Task SendAsync_NonStreamingBodySlowerThanTimeout_IsTotalTimeout_PRV009()
    {
        var body = new ChunkStream();
        var (sender, _, time) = Create((_, _) => Task.FromResult(HttpReplies.Streamed(body)));
        using var request = Post();
        var pending = sender.SendAsync(request, CancellationToken.None);
        body.Write("{");
        time.Advance(TimeSpan.FromMilliseconds(200));
        body.Write("\"a\"");
        time.Advance(TimeSpan.FromMilliseconds(200)); // 400 ms total > 300 ms, though no gap exceeded it
        var result = await pending;
        Assert.IsType<ProviderError.Timeout>(result.Error);
    }

    [Fact]
    public async Task SendAsync_ConnectionRefused_IsConnectFailedWithoutRemoteText_PRV007_PRV013()
    {
        var (sender, _, _) = Create((_, _) => throw new HttpRequestException("refused by 10.0.0.1 for " + "sk-" + "leaky"));
        using var request = Post();
        var result = await sender.SendAsync(request, CancellationToken.None);
        Assert.IsType<ProviderError.ConnectFailed>(result.Error);
        Assert.DoesNotContain("leaky", result.Error.ToString(), StringComparison.Ordinal);
        Assert.Equal(FailureClass.Transient, RetryPolicy.Classify(result.Error));
    }

    [Fact]
    public async Task SendAsync_CallerCancels_Throws()
    {
        var (sender, _, _) = Create((_, ct) => Silence(ct));
        using var request = Post();
        using var cts = new CancellationTokenSource();
        var pending = sender.SendAsync(request, cts.Token);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task SendStreamingAsync_LiveStreamLongerThanTimeout_IsNotCut_PRV009()
    {
        var body = new ChunkStream();
        var (sender, _, time) = Create((_, _) => Task.FromResult(HttpReplies.Streamed(body, "text/event-stream")),
            Options with { MaxBodyBytes = 1 << 20 });
        using var request = Post();
        using var reply = (await sender.SendStreamingAsync(request, CancellationToken.None)).Value;
        var items = new System.Collections.Concurrent.ConcurrentQueue<SseItem>();
        var reading = Task.Run(async () =>
        {
            await foreach (var item in SseReader.ReadAsync(reply.Body, CancellationToken.None))
            {
                items.Enqueue(item);
            }
        });
        for (var i = 0; i < 7; i++) // a delta every 100 ms for 700 ms, with a 300 ms timeout
        {
            body.Write($"data: {i}\n\n");
            await WaitUntil(() => items.OfType<SseItem.Received>().Count() == i + 1);
            time.Advance(TimeSpan.FromMilliseconds(100));
        }
        body.End();
        await reading;
        Assert.Equal(7, items.OfType<SseItem.Message>().Count());
        Assert.Equal(BodyEnd.Completed, Assert.IsType<SseItem.Ended>(items.Last()).End);
    }

    [Fact]
    public async Task SendStreamingAsync_SilenceBeforeHeaders_IsTimeout_PRV009()
    {
        var (sender, _, time) = Create((_, ct) => Silence(ct));
        using var request = Post();
        var result = await time.Drive(sender.SendStreamingAsync(request, CancellationToken.None));
        Assert.IsType<ProviderError.Timeout>(result.Error);
    }

    [Fact]
    public async Task SendStreamingAsync_IdleBodyBeforeAnyDelta_EndsIdleAndMapsToRetriedTimeout_PRV009()
    {
        var body = new ChunkStream();
        var (sender, _, time) = Create((_, _) => Task.FromResult(HttpReplies.Streamed(body, "text/event-stream")));
        using var request = Post();
        using var reply = (await sender.SendStreamingAsync(request, CancellationToken.None)).Value;
        var buffer = new byte[16];
        var read = reply.Body.ReadAsync(buffer, CancellationToken.None).AsTask();
        time.Advance(TimeSpan.FromMilliseconds(301));
        var chunk = await read;
        Assert.Equal(BodyEnd.IdleTimeout, chunk.End);
        var error = new BodyEndBox(chunk.End!.Value).ToError(deliveredOutput: false);
        Assert.IsType<ProviderError.Timeout>(error);
        Assert.IsType<RetryDecision.Wait>(new RetryPolicy(TransportOptions.Default).Next(new AttemptFailure(error)));
    }

    [Fact]
    public async Task SendStreamingAsync_StreamOverByteCap_EndsTooLarge_PRV010()
    {
        var (sender, _, _) = Create((_, _) => Task.FromResult(HttpReplies.Streamed(ChunkStream.Of("data: " + new string('x', 100) + "\n\n"), "text/event-stream")));
        using var request = Post();
        using var reply = (await sender.SendStreamingAsync(request, CancellationToken.None)).Value;
        var items = await Collect(reply.Body);
        Assert.Equal(BodyEnd.TooLarge, Assert.IsType<SseItem.Ended>(items[^1]).End);
        Assert.Empty(items.OfType<SseItem.Message>());
    }

    [Fact]
    public async Task SendStreamingAsync_ConnectionDropAfterData_EndsTransportDropped_PRV015()
    {
        var body = new ChunkStream();
        body.Write("data: a\n\n");
        body.Fail();
        var (sender, _, _) = Create((_, _) => Task.FromResult(HttpReplies.Streamed(body, "text/event-stream")));
        using var request = Post();
        using var reply = (await sender.SendStreamingAsync(request, CancellationToken.None)).Value;
        var items = await Collect(reply.Body);
        Assert.Equal(BodyEnd.TransportDropped, Assert.IsType<SseItem.Ended>(items[^1]).End);
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.Transport), new BodyEndBox(BodyEnd.TransportDropped).ToError(deliveredOutput: true));
        Assert.IsType<ProviderError.ConnectFailed>(new BodyEndBox(BodyEnd.TransportDropped).ToError(deliveredOutput: false));
    }

    internal static async Task<List<SseItem>> Collect(GuardedBody body)
    {
        var items = new List<SseItem>();
        await foreach (var item in SseReader.ReadAsync(body, CancellationToken.None))
        {
            items.Add(item);
        }
        return items;
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 100_000 && !condition(); i++)
        {
            await Task.Yield();
        }
        Assert.True(condition());
    }
}
