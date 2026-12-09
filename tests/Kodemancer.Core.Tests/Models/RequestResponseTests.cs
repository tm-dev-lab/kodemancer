using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Models;

public class RequestResponseTests
{
    [Fact]
    public void Effort_Levels_AreExactlyThree() =>
        Assert.Equal([Effort.Low, Effort.Medium, Effort.High], Enum.GetValues<Effort>()); // PRV-003

    [Fact]
    public void ProtocolFamily_Values_AreTheFourProtocols() =>
        Assert.Equal(4, Enum.GetValues<ProtocolFamily>().Length); // PRV-004, BLUEPRINT 3

    [Fact]
    public void ModelRequest_SameValues_AreEqual()
    {
        // PRV-002: canonical request with structural equality over lists.
        var a = new ModelRequest("m", [ChatMessage.User("x")]) { Effort = Effort.High };
        var b = new ModelRequest("m", [ChatMessage.User("x")]) { Effort = Effort.High };
        Assert.Equal(a, b);
        Assert.NotEqual(a, b with { Effort = null });
    }

    [Fact]
    public void Usage_Add_SumsAndKeepsNullCacheWrite()
    {
        // PRV-066 / PRV-040 scenario: usage is summed across turns.
        var u = new Usage(10, 5, 2, 1, null) + new Usage(1, 1, 0, 0, null);
        Assert.Equal(new Usage(11, 6, 2, 1, null), u);
    }

    [Fact]
    public void Usage_Add_SaturatesAtMax()
    {
        // PRV-066: values saturate.
        var u = new Usage(uint.MaxValue, 0, 0, 0, 3) + new Usage(5, 0, 0, 0, null);
        Assert.Equal(uint.MaxValue, u.PromptTokens);
        Assert.Equal(3u, u.CacheWriteTokens);
    }

    [Fact]
    public void UsdCost_Add_IsDecimalExact()
    {
        Assert.Equal(new UsdCost(0.3m), new UsdCost(0.1m) + new UsdCost(0.2m));
    }

    [Fact]
    public void LoopOutcome_ExhaustedReasons_HaveDistinctStopCodes()
    {
        // LTP-002: each reason maps to a distinct stop code.
        LoopOutcome[] outcomes =
        [
            new LoopOutcome.Final("done"),
            new LoopOutcome.Exhausted(new ExhaustionReason.Steps(40)),
            new LoopOutcome.Exhausted(new ExhaustionReason.Repeated()),
            new LoopOutcome.Exhausted(new ExhaustionReason.Stalled()),
            new LoopOutcome.Exhausted(new ExhaustionReason.Denials()),
        ];
        Assert.Equal(outcomes.Length, outcomes.Select(o => o.StopCode).Distinct().Count());
    }

    [Fact]
    public async Task StreamAsync_DefaultImplementation_EmitsOnlyCompletedWithSameResponse()
    {
        // PRV-001: default streaming delegates to the non-streaming call and emits no deltas.
        IModelBackend backend = new FixedBackend();
        var events = new List<StreamEvent>();
        await foreach (var e in backend.StreamAsync(new ModelRequest("m", []), CancellationToken.None))
        {
            events.Add(e);
        }
        var completed = Assert.IsType<StreamEvent.Completed>(Assert.Single(events));
        Assert.Equal(FixedBackend.Response, completed.Response);
    }

    [Fact]
    public async Task StreamAsync_DefaultImplementationFailure_EmitsFailed()
    {
        IModelBackend backend = new FailingBackend();
        var events = new List<StreamEvent>();
        await foreach (var e in backend.StreamAsync(new ModelRequest("m", []), CancellationToken.None))
        {
            events.Add(e);
        }
        var failed = Assert.IsType<StreamEvent.Failed>(Assert.Single(events));
        Assert.IsType<ProviderError.Timeout>(failed.Error);
    }

    private sealed class FixedBackend : IModelBackend
    {
        public static readonly ModelResponse Response = new(ChatMessage.Assistant("ok"), StopReason.EndTurn, null);

        public Task<Result<ModelResponse, ProviderError>> CompleteAsync(ModelRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<Result<ModelResponse, ProviderError>>(Response);
    }

    private sealed class FailingBackend : IModelBackend
    {
        public Task<Result<ModelResponse, ProviderError>> CompleteAsync(ModelRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<Result<ModelResponse, ProviderError>>(new ProviderError.Timeout());
    }
}
