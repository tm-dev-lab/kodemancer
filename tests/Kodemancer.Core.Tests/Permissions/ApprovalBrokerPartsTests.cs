using Kodemancer.Core.Permissions;

namespace Kodemancer.Core.Tests.Permissions;

/// <summary>M1-18b: a shell line asks once; "always" is saved per part, never for the whole line.</summary>
public sealed class ApprovalBrokerPartsTests
{
    private static readonly ApprovalContext Ctx = new("p1", "run1", AgentRole.Developer, "T01", "exec1");

    private readonly RecordingEventSink _events = new();
    private readonly InMemoryPolicyStore _store = new(CommandPolicy.Empty);

    private ApprovalBroker NewBroker() => new(_ => _store, _events);

    private static ApprovalPart Part(string command, bool candidate = true, bool onceOnly = false) =>
        new(command, "needs approval") { AlwaysCandidate = candidate, OnceOnly = onceOnly };

    private static ApprovalRequest Line(string text, params ApprovalPart[] parts) => new(Ctx, text, Windows: false) { Parts = parts };

    private static async Task<ApprovalOutcome> ResolveAsync(ApprovalBroker broker, ApprovalRequest request, ApprovalDecision decision)
    {
        var task = broker.RequestAsync(request, CancellationToken.None);
        for (var i = 0; i < 500 && broker.Pending("p1").Count == 0; i++)
        {
            await Task.Delay(10);
        }
        broker.Resolve("p1", broker.Pending("p1")[0].RequestId, decision);
        return await task;
    }

    [Fact]
    public async Task Resolve_Always_SavesEachEligiblePart_NotTheLine()
    {
        var broker = NewBroker();
        var outcome = await ResolveAsync(broker, Line("npm test && dotnet pack", Part("npm test"), Part("dotnet pack")), ApprovalDecision.Always);
        Assert.Equal((true, ApprovalDecision.Always, true), (outcome.Approved, outcome.Applied, outcome.Persisted));
        Assert.Equal(["npm test", "dotnet pack"], _store.Load().Policy.Allowed);
    }

    [Fact]
    public async Task Resolve_Always_WithAnIneligiblePart_SavesTheRestAndFallsBackToRun_LTP078()
    {
        var broker = NewBroker();
        var outcome = await ResolveAsync(broker, Line("npm test; iex x", Part("npm test"), Part("Invoke-Expression x", candidate: false)), ApprovalDecision.Always);
        Assert.Equal((ApprovalDecision.Run, true), (outcome.Applied, outcome.Persisted));
        Assert.Equal(["npm test"], _store.Load().Policy.Allowed);
        Assert.True(broker.HasRunGrant("p1", "run1", AlwaysCriteria.GrantKey("npm test; iex x")));
    }

    [Fact]
    public async Task Resolve_OnceOnlyPart_NoRunGrantButEligiblePartsStillSaved()
    {
        var broker = NewBroker();
        var outcome = await ResolveAsync(broker, Line("npm test; $(x)", Part("npm test"), Part("$(x)", candidate: false, onceOnly: true)), ApprovalDecision.Always);
        Assert.Equal((true, ApprovalDecision.Once, true), (outcome.Approved, outcome.Applied, outcome.Persisted));
        Assert.Equal(["npm test"], _store.Load().Policy.Allowed);
        Assert.False(broker.HasRunGrant("p1", "run1", AlwaysCriteria.GrantKey("npm test; $(x)")));
        var run = await ResolveAsync(broker, Line("npm test; $(x)", Part("$(x)", candidate: false, onceOnly: true)), ApprovalDecision.Run);
        Assert.Equal(ApprovalDecision.Once, run.Applied);
        Assert.False(broker.HasRunGrant("p1", "run1", AlwaysCriteria.GrantKey("npm test; $(x)")));
    }

    [Fact]
    public async Task Resolve_Always_PartFailingLtp072_IsNotSaved()
    {
        // The gate offered it, but the broker re-checks: an interpreter is never saved (LTP-072, LTP-079).
        var broker = NewBroker();
        var outcome = await ResolveAsync(broker, Line("python3 x.py", Part("python3 x.py")), ApprovalDecision.Always);
        Assert.Equal((ApprovalDecision.Run, false), (outcome.Applied, outcome.Persisted));
        Assert.Empty(_store.Load().Policy.Allowed);
    }

    [Fact]
    public async Task Resolve_LineWithASecret_SavesNothingAndGetsNoRunGrant_LTP078()
    {
        var broker = NewBroker();
        var secret = "sk-" + "abcdefghijklmnopqrstuvwxyz0123456789";
        var outcome = await ResolveAsync(broker, Line($"npm test; tool --key={secret}", Part("npm test")), ApprovalDecision.Always);
        Assert.Equal((ApprovalDecision.Once, false), (outcome.Applied, outcome.Persisted));
        Assert.Empty(_store.Load().Policy.Allowed);
    }

    [Fact]
    public async Task Pending_ShowsEachPartRedactedWithItsAlwaysStatus_LTP077()
    {
        var broker = NewBroker();
        var task = broker.RequestAsync(
            Line("npm test; iex x; $(y)", Part("npm test"), Part("Invoke-Expression x", candidate: false) with { NotAlways = AlwaysDeniedReason.Arbitrary },
                Part("$(y)", candidate: false, onceOnly: true) with { IsFragment = true }),
            CancellationToken.None);
        for (var i = 0; i < 500 && broker.Pending("p1").Count == 0; i++)
        {
            await Task.Delay(10);
        }
        var pending = Assert.Single(broker.Pending("p1"));
        Assert.True(pending.AlwaysAllowed);
        Assert.False(pending.OnceOnly);
        Assert.Collection(pending.Parts,
            p => Assert.Equal(("npm test", true, null), (p.Command, p.AlwaysAllowed, p.AlwaysDeniedReason)),
            p => Assert.Equal((false, "arbitrary"), (p.AlwaysAllowed, p.AlwaysDeniedReason)),
            p => Assert.Equal((true, true, "askonly"), (p.IsFragment, p.OnceOnly, p.AlwaysDeniedReason)));
        broker.StopExecution("p1", "exec1");
        await task;
    }
}
