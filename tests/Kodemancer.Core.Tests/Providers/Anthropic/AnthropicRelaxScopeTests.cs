using System.Net;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Anthropic;
using Kodemancer.Core.Providers.Transport;
using static Kodemancer.Core.Tests.Providers.Anthropic.AnthropicFixtures;

namespace Kodemancer.Core.Tests.Providers.Anthropic;

/// <summary>
/// Where the Anthropic ladder may relax and what it may learn: only the first request of a call relaxes
/// (PRV-043), and only a relaxed request that was accepted teaches the pair (PRV-025, PRV-040).
/// </summary>
public class AnthropicRelaxScopeTests
{
    private const string Search = """{"type":"server_tool_use","id":"srvtoolu_1","name":"web_search","input":{"query":"x"}}""";

    private static string Refusal(string message) => $$$"""{"type":"error","error":{"type":"invalid_request_error","message":"{{{message}}}"}}""";

    private static ModelRequest Searching() => Simple() with { Effort = Effort.High, WebSearch = true };

    private static void ScriptContinuationRefusal(AnthropicHarness h) =>
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("thinking.display: Extra inputs are not permitted"))
            .ThenJson(HttpStatusCode.OK, Message("pause_turn", null, Search))
            .ThenJson(HttpStatusCode.BadRequest, Refusal("thinking: adaptive thinking is not supported here"));

    [Fact]
    public async Task CompleteAsync_400OnPauseTurnContinuation_IsAnError_PRV043()
    {
        var h = new AnthropicHarness();
        ScriptContinuationRefusal(h);

        var result = await h.Complete(Searching());

        Assert.Equal(400, Assert.IsType<ProviderError.HttpStatus>(result.Error).StatusCode);
        Assert.Equal(3, h.Server.Requests.Count); // no relaxed resend of the continuation
        var continuation = h.Body(2).GetProperty("thinking");
        Assert.Equal("adaptive", continuation.GetProperty("type").GetString());
        Assert.False(continuation.TryGetProperty("display", out _)); // the first request's relax stays in force
        Assert.Equal([new TransportNotice.Relaxed("thinking_display")], h.Notices.OfType<TransportNotice.Relaxed>());
    }

    [Fact]
    public async Task StreamAsync_400OnPauseTurnContinuation_IsAnError_PRV043()
    {
        var h = new AnthropicHarness();
        ScriptContinuationRefusal(h);

        var events = await h.Stream(Searching());

        Assert.Equal(400, Assert.IsType<ProviderError.HttpStatus>(Assert.IsType<StreamEvent.Failed>(events[^1]).Error).StatusCode);
        Assert.Equal(3, h.Server.Requests.Count);
        var continuation = h.Body(2).GetProperty("thinking");
        Assert.Equal("adaptive", continuation.GetProperty("type").GetString());
        Assert.False(continuation.TryGetProperty("display", out _));
    }

    [Fact]
    public async Task CompleteAsync_SignatureRefusal_DoesNotTurnThinkingOffForTheNextCall_PRV040()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("messages.1.content.0: Invalid `signature` in `thinking` block"))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var first = await h.Complete(Simple() with { Effort = Effort.High });
        var second = await h.Complete(Simple() with { Effort = Effort.High });

        Assert.IsType<ProviderError.HttpStatus>(first.Error);
        Assert.False(second.Value.FallbackUsed);
        Assert.Equal(2, h.Server.Requests.Count);
        Assert.Equal("adaptive", h.Body(1).GetProperty("thinking").GetProperty("type").GetString());
        Assert.DoesNotContain(h.Notices, n => n is TransportNotice.Relaxed);
    }

    [Fact]
    public async Task CompleteAsync_RelaxedRequestStillRefused_IsNotLearned_PRV025()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("thinking: something about thinking went wrong"))
            .ThenJson(HttpStatusCode.BadRequest, Refusal("messages.0.content: field required"))
            .ThenJson(HttpStatusCode.OK, Text("ok"));

        var first = await h.Complete(Simple() with { Effort = Effort.High });
        var second = await h.Complete(Simple() with { Effort = Effort.High });

        Assert.IsType<ProviderError.HttpStatus>(first.Error);
        Assert.Equal("enabled", h.Body(1).GetProperty("thinking").GetProperty("type").GetString());
        Assert.Equal("adaptive", h.Body(2).GetProperty("thinking").GetProperty("type").GetString());
        Assert.False(second.Value.FallbackUsed);
    }

    [Fact]
    public async Task CompleteAsync_RelaxedRequestAccepted_IsLearned_PRV025()
    {
        var h = new AnthropicHarness();
        h.Server.ThenJson(HttpStatusCode.BadRequest, Refusal("thinking: adaptive is not supported"))
            .ThenJson(HttpStatusCode.OK, Text("a"))
            .ThenJson(HttpStatusCode.OK, Text("b"));

        await h.Complete(Simple() with { Effort = Effort.High });
        await h.Complete(Simple() with { Effort = Effort.High });

        Assert.Equal(3, h.Server.Requests.Count);
        Assert.Equal("enabled", h.Body(2).GetProperty("thinking").GetProperty("type").GetString());
    }
}
