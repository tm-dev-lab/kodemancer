using System.Net;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;
using Kodemancer.Core.Tests.Providers.Transport;
using static Kodemancer.Core.Tests.Providers.ChatCompletions.ChatFixtures;

namespace Kodemancer.Core.Tests.Providers.ChatCompletions;

/// <summary>The Chat relax ladder (PRV-025, PRV-026, PRV-027).</summary>
public class ChatRelaxTests
{
    private const string EffortRefused = """{"error":{"message":"Unrecognized request argument supplied: reasoning_effort","type":"invalid_request_error"}}""";

    private static ModelRequest WithEffort() => Simple() with { Effort = Effort.High };

    private static JsonElement Body(SeenRequest seen) => JsonDocument.Parse(seen.Body).RootElement;

    [Fact]
    public async Task CompleteAsync_EffortRefused_ResendsOnceWithoutEffortAndMarksFallback_PRV025()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, EffortRefused).ThenJson(HttpStatusCode.OK, Text("ok"));

        var start = h.Time.GetUtcNow();
        var result = await h.Complete(WithEffort());

        Assert.Equal("ok", result.Value.Message.Text);
        Assert.True(result.Value.FallbackUsed);
        Assert.Equal(2, h.Server.Requests.Count);
        Assert.True(Body(h.Server.Requests[0]).TryGetProperty("reasoning_effort", out _));
        Assert.False(Body(h.Server.Requests[1]).TryGetProperty("reasoning_effort", out _));
        Assert.Equal(start, h.Time.GetUtcNow()); // no backoff
        Assert.Contains(new TransportNotice.Relaxed("effort"), h.Notices);
    }

    [Fact]
    public async Task CompleteAsync_EffortRefusedTwice_ReturnsHttpErrorWithoutThirdRequest_PRV025()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, EffortRefused).ThenJson(HttpStatusCode.BadRequest, EffortRefused);

        var result = await h.Complete(WithEffort());

        Assert.Equal(400, Assert.IsType<ProviderError.HttpStatus>(result.Error).StatusCode);
        Assert.Equal(2, h.Server.Requests.Count);
    }

    [Fact]
    public async Task CompleteAsync_UnrelatedBadRequest_IsNotRelaxed_PRV025()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, """{"error":{"message":"messages: invalid role"}}""");

        var result = await h.Complete(WithEffort());

        Assert.IsType<ProviderError.HttpStatus>(result.Error);
        Assert.Single(h.Server.Requests);
        Assert.DoesNotContain(h.Notices, n => n is TransportNotice.Relaxed);
    }

    [Fact]
    public async Task CompleteAsync_EffortMentionWithoutEffortRequested_IsNotRelaxed_PRV025()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, EffortRefused);

        var result = await h.Complete(Simple());

        Assert.IsType<ProviderError.HttpStatus>(result.Error);
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_ContextMention_IsNeverRelaxed_PRV027()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, """{"error":{"message":"reasoning_effort plus input exceed the context window"}}""");

        var result = await h.Complete(WithEffort());

        Assert.False(result.IsSuccess);
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_EffortLearned_NextCallStartsWithoutEffort()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, EffortRefused).ThenJson(HttpStatusCode.OK, Text("a")).ThenJson(HttpStatusCode.OK, Text("b"));

        await h.Complete(WithEffort());
        var second = await h.Complete(WithEffort());

        Assert.Equal(3, h.Server.Requests.Count);
        Assert.False(Body(h.Server.Requests[2]).TryGetProperty("reasoning_effort", out _));
        Assert.True(second.Value.FallbackUsed);
    }

    [Fact]
    public async Task CompleteAsync_RetryKeepsFallbacks_503Then400Then200_PRV025()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.ServiceUnavailable, "{}")
            .ThenJson(HttpStatusCode.BadRequest, EffortRefused)
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var result = await h.Complete(WithEffort());

        Assert.Equal("ok", result.Value.Message.Text);
        Assert.Equal(3, h.Server.Requests.Count);
    }

    [Fact]
    public async Task StreamAsync_StreamOptionsRefused_ResendsWithoutStreamOptions_PRV026()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, """{"error":{"message":"Unknown field: stream_options"}}""")
            .ThenSse("""{"choices":[{"index":0,"delta":{"content":"ok"},"finish_reason":"stop"}]}""", "[DONE]");

        var events = await h.Stream(Simple());

        Assert.Equal("ok", Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message.Text);
        var second = Body(h.Server.Requests[1]);
        Assert.True(second.GetProperty("stream").GetBoolean());
        Assert.False(second.TryGetProperty("stream_options", out _));
        Assert.Contains(new TransportNotice.Relaxed("stream_usage"), h.Notices);
    }

    [Fact]
    public async Task StreamAsync_StreamRefused_FallsBackToPlainRequestOnce_PRV026()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, """{"error":{"message":"stream is not supported"}}""")
            .ThenJson(HttpStatusCode.OK, Text("plain"));

        var events = await h.Stream(Simple());

        Assert.Equal("plain", Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message.Text);
        Assert.Equal(2, h.Server.Requests.Count);
        Assert.False(Body(h.Server.Requests[1]).TryGetProperty("stream", out _));
        Assert.Equal("application/json", h.Server.Requests[1].Headers["Accept"]);
    }

    [Fact]
    public async Task StreamAsync_StreamOptionsThenEffortRefused_RelaxesBothInOrder_PRV026()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, """{"error":{"message":"stream_options and reasoning_effort unsupported"}}""")
            .ThenJson(HttpStatusCode.BadRequest, EffortRefused)
            .ThenSse("""{"choices":[{"index":0,"delta":{"content":"ok"},"finish_reason":"stop"}]}""");

        var events = await h.Stream(WithEffort());

        var done = Assert.IsType<StreamEvent.Completed>(events[^1]);
        Assert.True(done.Response.FallbackUsed);
        Assert.Equal(3, h.Server.Requests.Count);
        Assert.Equal(
            [new TransportNotice.Relaxed("stream_usage"), new TransportNotice.Relaxed("effort")],
            h.Notices.OfType<TransportNotice.Relaxed>());
    }

    [Fact]
    public async Task StreamAsync_UpstreamBadRequest_IsNotAStreamRefusal_PRV025()
    {
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, """{"error":{"message":"upstream provider rejected the request"}}""");

        var events = await h.Stream(Simple());

        Assert.IsType<StreamEvent.Failed>(events[^1]);
        Assert.Single(h.Server.Requests);
        Assert.DoesNotContain(h.Notices, n => n is TransportNotice.Relaxed);
    }

    [Fact]
    public async Task StreamAsync_StreamRelaxStillRefused_NextCallStillStreams_PRV025()
    {
        // The body names stream by accident: the relaxed (plain) resend is refused the same way, so nothing is learned.
        const string Refused = """{"error":{"message":"upstream stream error: model not found"}}""";
        var h = new Harness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refused)
            .ThenJson(HttpStatusCode.BadRequest, Refused)
            .ThenSse("""{"choices":[{"index":0,"delta":{"content":"ok"},"finish_reason":"stop"}]}""", "[DONE]");

        var first = await h.Stream(Simple());
        var second = await h.Stream(Simple());

        Assert.IsType<StreamEvent.Failed>(first[^1]);
        Assert.Equal("ok", Assert.IsType<StreamEvent.Completed>(second[^1]).Response.Message.Text);
        Assert.Equal(3, h.Server.Requests.Count);
        Assert.False(Body(h.Server.Requests[1]).TryGetProperty("stream", out _));
        Assert.True(Body(h.Server.Requests[2]).GetProperty("stream").GetBoolean());
    }
}
