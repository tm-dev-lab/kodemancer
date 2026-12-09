using System.Net;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Anthropic;
using Kodemancer.Core.Providers.Transport;
using static Kodemancer.Core.Tests.Providers.Anthropic.AnthropicFixtures;

namespace Kodemancer.Core.Tests.Providers.Anthropic;

/// <summary>The Anthropic relax ladder (PRV-038, PRV-039, PRV-042, PRV-025, PRV-027).</summary>
public class AnthropicRelaxTests
{
    private static string Refusal(string message) => $$$"""{"type":"error","error":{"type":"invalid_request_error","message":"{{{message}}}"}}""";

    private static ModelRequest WithEffort() => Simple() with { Effort = Effort.High };

    [Fact]
    public async Task CompleteAsync_ThinkingLadder_GoesAdaptiveEnabledThenOff_PRV039()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("thinking.type: adaptive is not supported for this model"))
            .ThenJson(HttpStatusCode.BadRequest, Refusal("thinking: this model does not support extended thinking"))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var result = await h.Complete(WithEffort());

        Assert.True(result.Value.FallbackUsed);
        Assert.Equal("adaptive", h.Body(0).GetProperty("thinking").GetProperty("type").GetString());
        var enabled = h.Body(1).GetProperty("thinking");
        Assert.Equal("enabled", enabled.GetProperty("type").GetString());
        var budget = enabled.GetProperty("budget_tokens").GetInt32();
        Assert.InRange(budget, 1024, h.Body(1).GetProperty("max_tokens").GetInt32() - 1);
        Assert.True(h.Body(1).TryGetProperty("output_config", out _));
        Assert.False(h.Body(2).TryGetProperty("thinking", out _));
        Assert.True(h.Body(2).TryGetProperty("output_config", out _));
    }

    [Fact]
    public async Task CompleteAsync_DisplayRefused_DropsDisplayFirst_PRV039()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("thinking.display: Extra inputs are not permitted"))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var result = await h.Complete(WithEffort());

        Assert.False(result.Value.FallbackUsed);
        var thinking = h.Body(1).GetProperty("thinking");
        Assert.Equal("adaptive", thinking.GetProperty("type").GetString());
        Assert.False(thinking.TryGetProperty("display", out _));
        Assert.Contains(new TransportNotice.Relaxed("thinking_display"), h.Notices);
    }

    [Fact]
    public async Task CompleteAsync_OutputConfigRefused_DropsEffortAndStops_PRV039()
    {
        var h = new AnthropicHarness(thinking: AnthropicThinkingStyle.Off);
        var refusal = Refusal("output_config: Extra inputs are not permitted");
        h.Server.ThenJson(HttpStatusCode.BadRequest, refusal).ThenJson(HttpStatusCode.BadRequest, refusal);

        var result = await h.Complete(WithEffort());

        Assert.IsType<ProviderError.HttpStatus>(result.Error);
        Assert.Equal(2, h.Server.Requests.Count);
        Assert.False(h.Body(1).TryGetProperty("output_config", out _));
    }

    [Fact]
    public async Task CompleteAsync_BudgetTokensRefusedOnEnabled_TurnsThinkingOff_PRV039()
    {
        var h = new AnthropicHarness(thinking: AnthropicThinkingStyle.Budget);
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("thinking.budget_tokens: must be less than max_tokens"))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var result = await h.Complete(WithEffort());

        Assert.True(result.Value.FallbackUsed);
        Assert.False(h.Body(1).TryGetProperty("thinking", out _));
        Assert.False(h.Server.Requests[1].Headers.ContainsKey("anthropic-beta"));
    }

    [Fact]
    public async Task CompleteAsync_MaxTokensReducedOnceAndRemembered_PRV038()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("max_tokens: 32000 > 16384, which is the maximum allowed number of output tokens for claude-test"))
            .ThenJson(HttpStatusCode.OK, Text("a"))
            .ThenJson(HttpStatusCode.OK, Text("b"));

        await h.Complete(Simple());
        await h.Complete(Simple());

        Assert.Equal(32000, h.Body(0).GetProperty("max_tokens").GetInt32());
        Assert.Equal(16384, h.Body(1).GetProperty("max_tokens").GetInt32());
        Assert.Equal(16384, h.Body(2).GetProperty("max_tokens").GetInt32());
    }

    [Fact]
    public async Task CompleteAsync_FallbackReduction_IsNotRemembered_PRV038()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("max_tokens is too large"))
            .ThenJson(HttpStatusCode.OK, Text("a"))
            .ThenJson(HttpStatusCode.OK, Text("b"));

        await h.Complete(Simple());
        await h.Complete(Simple());

        Assert.Equal(8192, h.Body(1).GetProperty("max_tokens").GetInt32());
        Assert.Equal(32000, h.Body(2).GetProperty("max_tokens").GetInt32());
    }

    [Fact]
    public async Task CompleteAsync_MaxTokensRefusedTwice_IsAnError_PRV038()
    {
        var h = new AnthropicHarness();
        var refusal = Refusal("max_tokens: 32000 > 16384");
        h.Server.ThenJson(HttpStatusCode.BadRequest, refusal).ThenJson(HttpStatusCode.BadRequest, refusal);

        var result = await h.Complete(Simple());

        Assert.IsType<ProviderError.HttpStatus>(result.Error);
        Assert.Equal(2, h.Server.Requests.Count);
    }

    [Fact]
    public async Task CompleteAsync_WebSearchLadder_GoesDynamicBasicThenOff_PRV042()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("tools.0: web_search_20260318 is not available"))
            .ThenJson(HttpStatusCode.BadRequest, Refusal("tools.0: web search is not enabled for this organization"))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var result = await h.Complete(Simple() with { WebSearch = true });

        Assert.True(result.Value.WebSearchRejected);
        Assert.Equal(AnthropicRequestWriter.WebSearchType, h.Body(0).GetProperty("tools")[0].GetProperty("type").GetString());
        Assert.Equal("web_search_20250305", h.Body(1).GetProperty("tools")[0].GetProperty("type").GetString());
        Assert.False(h.Body(2).TryGetProperty("tools", out _));
    }

    [Fact]
    public async Task CompleteAsync_BasicSearchLearned_NextCallStartsAtBasic_PRV042()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("web_search_20260318 unsupported"))
            .ThenJson(HttpStatusCode.OK, Text("a"))
            .ThenJson(HttpStatusCode.OK, Text("b"));

        var first = await h.Complete(Simple() with { WebSearch = true });
        await h.Complete(Simple() with { WebSearch = true });

        Assert.False(first.Value.WebSearchRejected);
        Assert.Equal("web_search_20250305", h.Body(2).GetProperty("tools")[0].GetProperty("type").GetString());
    }

    [Fact]
    public async Task CompleteAsync_UnrelatedBadRequest_IsNotRelaxed_PRV039()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("messages.0.content: field required"));

        var result = await h.Complete(WithEffort());

        Assert.IsType<ProviderError.HttpStatus>(result.Error);
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task CompleteAsync_ContextAndMaxTokens_IsNotReduced_PRV027()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("input length and max_tokens exceed context limit: 190000 + 32000 > 200000"));

        var result = await h.Complete(Simple());

        Assert.False(result.IsSuccess);
        Assert.Single(h.Server.Requests);
    }

    [Fact]
    public async Task StreamAsync_ThinkingRefused_RelaxesOnStream_PRV039()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("adaptive thinking is not supported"))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var events = await h.Stream(WithEffort());

        Assert.IsType<StreamEvent.Completed>(events[^1]);
        Assert.Equal("enabled", h.Body(1).GetProperty("thinking").GetProperty("type").GetString());
        Assert.True(h.Server.Requests[1].Headers.ContainsKey("anthropic-beta"));
    }
}
