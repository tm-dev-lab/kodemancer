using System.Net;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;
using static Kodemancer.Core.Tests.Providers.Gemini.GeminiFixtures;

namespace Kodemancer.Core.Tests.Providers.Gemini;

/// <summary>The Gemini relax ladder (PRV-049, PRV-038 number logic, PRV-027).</summary>
public class GeminiRelaxTests
{
    private static string Refusal(string message) => $$$"""{"error":{"code":400,"message":"{{{message}}}","status":"INVALID_ARGUMENT"}}""";

    private static ModelRequest WithEffort() => Simple() with { Effort = Effort.Low };

    [Fact]
    public async Task CompleteAsync_ThinkingLadder_DropsTheSummariesThenTheLevel_PRV049()
    {
        var h = new GeminiHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("thinking_summaries is not supported"))
            .ThenJson(HttpStatusCode.BadRequest, Refusal("Thinking level THINKING_LEVEL_LOW is not supported for this model"))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var result = await h.Complete(WithEffort());

        Assert.True(result.Value.FallbackUsed);
        var first = h.Body(0).GetProperty("generation_config");
        Assert.True(first.TryGetProperty("thinking_summaries", out _));
        var second = h.Body(1).GetProperty("generation_config");
        Assert.False(second.TryGetProperty("thinking_summaries", out _));
        Assert.Equal("low", second.GetProperty("thinking_level").GetString());
        Assert.False(h.Body(2).TryGetProperty("generation_config", out _));
    }

    [Fact]
    public async Task CompleteAsync_SearchRefused_RelaxesOnceToNoSearch_PRV049()
    {
        var h = new GeminiHarness();
        var refusal = Refusal("Search Grounding is not supported for this model");
        h.Server.ThenJson(HttpStatusCode.BadRequest, refusal).ThenJson(HttpStatusCode.OK, Text("ok"));

        var result = await h.Complete(Simple() with { WebSearch = true });

        Assert.True(result.Value.WebSearchRejected);
        Assert.Equal("google_search", h.Body(0).GetProperty("tools")[0].GetProperty("type").GetString());
        Assert.False(h.Body(1).TryGetProperty("tools", out _));
        Assert.Contains(new TransportNotice.Relaxed("web_search"), h.Notices);
    }

    [Fact]
    public async Task CompleteAsync_MaxOutputTokensRefused_ReducesOnceAndRemembers_PRV049()
    {
        var h = new GeminiHarness(known: new Dictionary<string, int> { ["gemini-test"] = 65536 });
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("max_output_tokens must be at most 32768"))
            .ThenJson(HttpStatusCode.OK, Text("a"))
            .ThenJson(HttpStatusCode.OK, Text("b"));

        await h.Complete(Simple());
        await h.Complete(Simple());

        Assert.Equal(65536, h.Body(0).GetProperty("generation_config").GetProperty("max_output_tokens").GetInt32());
        Assert.Equal(32768, h.Body(1).GetProperty("generation_config").GetProperty("max_output_tokens").GetInt32());
        Assert.Equal(32768, h.Body(2).GetProperty("generation_config").GetProperty("max_output_tokens").GetInt32());
    }

    [Fact]
    public async Task CompleteAsync_EachStepOnce_SecondSameRefusalSurfaces_PRV049()
    {
        var h = new GeminiHarness();
        var refusal = Refusal("google_search tool unavailable");
        h.Server.ThenJson(HttpStatusCode.BadRequest, refusal).ThenJson(HttpStatusCode.BadRequest, refusal);

        var result = await h.Complete(Simple() with { WebSearch = true });

        Assert.IsType<ProviderError.HttpStatus>(result.Error);
        Assert.Equal(2, h.Server.Requests.Count);
    }

    [Fact]
    public async Task CompleteAsync_UnrelatedBadRequest_IsNotRelaxed_PRV049()
    {
        var h = new GeminiHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("Invalid value at 'input[0]'"));

        var result = await h.Complete(WithEffort());

        Assert.IsType<ProviderError.HttpStatus>(result.Error);
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task StreamAsync_SummariesRefused_RelaxesOnStream_PRV049()
    {
        var h = new GeminiHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("thinking summaries unsupported"))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var events = await h.Stream(WithEffort());

        Assert.IsType<StreamEvent.Completed>(events[^1]);
        Assert.False(h.Body(1).GetProperty("generation_config").TryGetProperty("thinking_summaries", out _));
    }
}
