using System.Net;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;
using static Kodemancer.Core.Tests.Providers.Responses.ResponsesFixtures;

namespace Kodemancer.Core.Tests.Providers.Responses;

/// <summary>The Responses relax ladder (PRV-025, PRV-026, PRV-027).</summary>
public class ResponsesRelaxTests
{
    private static string Refusal(string message) => $$$"""{"error":{"message":"{{{message}}}","type":"invalid_request_error"}}""";

    [Fact]
    public async Task CompleteAsync_EffortRefused_ResendsOnceWithoutReasoningAndMarksFallback_PRV025()
    {
        var h = new ResponsesHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("Unsupported parameter: 'reasoning.effort' is not supported with this model."))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var result = await h.Complete(Simple() with { Effort = Effort.Low });

        Assert.True(result.Value.FallbackUsed);
        Assert.Equal(2, h.Server.Requests.Count);
        Assert.False(h.Body(1).TryGetProperty("reasoning", out _));
        Assert.False(h.Body(1).TryGetProperty("include", out _));
    }

    [Fact]
    public async Task CompleteAsync_IncludeRefused_DropsOnlyTheInclude()
    {
        var h = new ResponsesHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("Unknown include value: reasoning.encrypted_content"))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var result = await h.Complete(Simple() with { Effort = Effort.Low });

        Assert.False(result.Value.FallbackUsed);
        Assert.False(h.Body(1).TryGetProperty("include", out _));
        Assert.Equal("low", h.Body(1).GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.Contains(new TransportNotice.Relaxed("reasoning_include"), h.Notices);
    }

    [Fact]
    public async Task CompleteAsync_CacheKeyThenWebSearchRefused_RelaxesBothAndMarksSearchRejected_PRV025()
    {
        var h = new ResponsesHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("Unknown parameter: prompt_cache_key"))
            .ThenJson(HttpStatusCode.BadRequest, Refusal("Tool type web_search is not supported"))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var result = await h.Complete(Simple() with { CacheKey = "k1", WebSearch = true });

        Assert.True(result.Value.WebSearchRejected);
        Assert.Equal(3, h.Server.Requests.Count);
        Assert.False(h.Body(2).TryGetProperty("prompt_cache_key", out _));
        Assert.False(h.Body(2).TryGetProperty("tools", out _));
    }

    [Fact]
    public async Task StreamAsync_SummaryRefused_RetriesOnceWithoutSummaryKeepingStream_PRV026()
    {
        var h = new ResponsesHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("reasoning.summary is not supported for this organization"))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var events = await h.Stream(Simple() with { Effort = Effort.Medium });

        Assert.IsType<StreamEvent.Completed>(events[^1]);
        var second = h.Body(1);
        Assert.True(second.GetProperty("stream").GetBoolean());
        var reasoning = second.GetProperty("reasoning");
        Assert.Equal("medium", reasoning.GetProperty("effort").GetString());
        Assert.False(reasoning.TryGetProperty("summary", out _));
    }

    [Fact]
    public async Task StreamAsync_StreamRefused_FallsBackToPlainRequest_PRV026()
    {
        var h = new ResponsesHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("stream is not supported here"))
            .ThenJson(HttpStatusCode.OK, Text("plain"));

        var events = await h.Stream(Simple());

        Assert.Equal("plain", Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message.Text);
        Assert.False(h.Body(1).TryGetProperty("stream", out _));
    }

    [Fact]
    public async Task CompleteAsync_UnrelatedBadRequest_IsNotRelaxed_PRV025()
    {
        var h = new ResponsesHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("Invalid input item"));

        var result = await h.Complete(Simple() with { Effort = Effort.Low, CacheKey = "k" });

        Assert.IsType<ProviderError.HttpStatus>(result.Error);
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_SameRefusalAgain_DoesNotLoop_PRV025()
    {
        var h = new ResponsesHarness();
        var refusal = Refusal("Unknown parameter: prompt_cache_key");
        h.Server.ThenJson(HttpStatusCode.BadRequest, refusal).ThenJson(HttpStatusCode.BadRequest, refusal);

        var result = await h.Complete(Simple() with { CacheKey = "k" });

        Assert.False(result.IsSuccess);
        Assert.Equal(2, h.Server.Requests.Count);
    }
}
