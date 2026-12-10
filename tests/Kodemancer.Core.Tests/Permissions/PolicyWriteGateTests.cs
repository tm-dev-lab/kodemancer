using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Tests.Permissions;

/// <summary>M1-20: protected file writes go through the approval broker as once-only asks (market audit Q7, LTP-084).</summary>
public sealed class PolicyWriteGateTests
{
    private readonly RecordingEventSink _events = new();
    private readonly ApprovalContext _ctx = new("p1", "run1", AgentRole.Developer, "T01", "exec1");

    private sealed class SafeJudge : ICommandJudge
    {
        public int Calls { get; private set; }

        public Task<JudgeVerdict?> JudgeAsync(string redactedCommand, string doubt, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<JudgeVerdict?>(new JudgeVerdict(true, "ok"));
        }
    }

    private (PolicyCommandGate Gate, ApprovalBroker Broker) Build(PermissionMode mode, ICommandJudge? judge = null)
    {
        // Allowlist that would match anything: a protected write must still ask.
        var store = new InMemoryPolicyStore(new CommandPolicy(allowed: ["*"], denied: []) { Mode = mode });
        var broker = new ApprovalBroker(_ => store, _events);
        return (new PolicyCommandGate(store, broker, _events, () => _ctx, judge) { Windows = false }, broker);
    }

    private static readonly WriteGateRequest Workflow = new("write_file", ".github/workflows/ci.yml", "protected path: .github/workflows");

    private static async Task<PendingApproval> WaitPending(ApprovalBroker broker)
    {
        while (broker.Pending("p1").Count == 0)
        {
            await Task.Delay(5);
        }
        return broker.Pending("p1")[0];
    }

    [Theory]
    [InlineData(PermissionMode.Ask)]
    [InlineData(PermissionMode.Allowlist)]
    [InlineData(PermissionMode.FullAuto)]
    public async Task CheckWriteAsync_EveryMode_AsksTheHumanOnceOnly_M1_20(PermissionMode mode)
    {
        var judge = new SafeJudge();
        var (gate, broker) = Build(mode, judge);
        var pending = gate.CheckWriteAsync(Workflow, CancellationToken.None).AsTask();
        var asked = await WaitPending(broker);
        Assert.True(asked.OnceOnly);
        Assert.True(asked.IsFileWrite);
        Assert.False(asked.AlwaysAllowed);
        Assert.Equal("write_file .github/workflows/ci.yml", asked.Command);
        Assert.Equal("protected path: .github/workflows", asked.Reason);
        broker.Resolve("p1", asked.RequestId, ApprovalDecision.Once);
        Assert.True((await pending).Allowed);
        Assert.Equal(0, judge.Calls);
        Assert.Empty(_events.Events.OfType<CommandAutoApproved>());
    }

    [Fact]
    public async Task CheckWriteAsync_RunOrAlwaysAnswer_AppliesOnceAndNeverGrants_M1_20()
    {
        var (gate, broker) = Build(PermissionMode.Allowlist);
        var first = gate.CheckWriteAsync(Workflow, CancellationToken.None).AsTask();
        var result = broker.Resolve("p1", (await WaitPending(broker)).RequestId, ApprovalDecision.Always);
        Assert.Equal(ApprovalDecision.Once, result.Applied);
        Assert.False(result.Persisted);
        Assert.True((await first).Allowed);
        // The next write asks again.
        var second = gate.CheckWriteAsync(Workflow, CancellationToken.None).AsTask();
        broker.Resolve("p1", (await WaitPending(broker)).RequestId, ApprovalDecision.Deny);
        Assert.False((await second).Allowed);
    }

    [Fact]
    public async Task CheckWriteAsync_Deny_ReturnsTheDenialTextWithTheReason_LTP018()
    {
        var (gate, broker) = Build(PermissionMode.FullAuto);
        var pending = gate.CheckWriteAsync(Workflow, CancellationToken.None).AsTask();
        broker.Resolve("p1", (await WaitPending(broker)).RequestId, ApprovalDecision.Deny);
        var decision = await pending;
        Assert.False(decision.Allowed);
        Assert.StartsWith(ApprovalOutcome.WriteDeniedMessage, decision.Reason, StringComparison.Ordinal);
        Assert.Contains("protected path: .github/workflows", decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckWriteAsync_StopOrCancel_IsDeny_LTP076()
    {
        var (gate, broker) = Build(PermissionMode.Allowlist);
        using var cts = new CancellationTokenSource();
        var pending = gate.CheckWriteAsync(Workflow, cts.Token).AsTask();
        await WaitPending(broker);
        await cts.CancelAsync();
        Assert.False((await pending).Allowed);
        Assert.Empty(broker.Pending("p1"));
    }
}
