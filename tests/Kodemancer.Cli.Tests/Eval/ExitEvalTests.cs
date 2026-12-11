using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git.Worktrees;

namespace Kodemancer.Cli.Tests.Eval;

/// <summary>
/// M2-14 exit eval (BLUEPRINT §8): the 5-task fixture delivered unattended through the real CLI pipeline (approve, then
/// deliver) with the keyed fake (T2's proof fails once, T4 is rejected once), and resumed to the same end state after an
/// in-process crash at every named checkpoint.
/// </summary>
[Collection(ExitEvalGroup.Name)]
public sealed class ExitEvalTests(ExitEvalReference reference)
{
    [Fact]
    public void Deliver_Uninterrupted_DeliversFiveTasksWithReceiptsAndSpend()
    {
        var eval = reference.Eval;
        ExitEvalChecks.Delivered(eval);
        ExitEvalChecks.EveryCallSpent(eval);
        var state = eval.State();
        Assert.Equal(2, state.Tasks.Single(t => t.TaskId == "T2").TestCycles); // the proof failed once, inside one attempt
        Assert.Equal(2, state.Tasks.Single(t => t.TaskId == "T4").Attempts + 1); // rejected once, then approved
    }

    public static TheoryData<string> Points => [.. RunnerCrashPoints.All, .. IntegrationCrashPoints.All, .. ReconcileCrashPoints.All, .. WorktreeCrashPoints.All];

    [Theory]
    [MemberData(nameof(Points))]
    public async Task Deliver_CrashAtNamedPoint_ResumesToTheSameEndState(string point)
    {
        using var eval = new ExitEval();
        await eval.Approve();
        // Reconcile points need work to reconcile: a crash right after an integration commit (MarkDone, Cleanup) and the
        // lock of a dead run (the takeover clears its Git locks).
        var reconcile = ReconcileCrashPoints.All.Contains(point);
        if (reconcile)
            eval.LeaveDeadRunLock();
        // Every odd hit crashes and the resumed run passes the point once more, so each task that reaches it is killed there
        // (T2's failed proof and T4's rejection included).
        var planned = reconcile ? new[] { point, IntegrationCrashPoints.AfterRefAdvanced } : [point];
        var hits = planned.ToDictionary(p => p, _ => 0);
        void Crash(string at)
        {
            if (hits.TryGetValue(at, out var n) && (hits[at] = n + 1) % 2 == 1)
                throw new InvalidOperationException("simulated kill at " + at);
        }

        var code = -1;
        var runs = 0;
        for (; runs < 25 && code != 0; runs++)
            code = await eval.DeliverInProcess(Crash);

        Assert.True(code == 0, $"exit {code} after {runs} runs: {eval.Output}");
        Assert.All(planned, p => Assert.True(hits[p] >= 1, p + " was never hit")); // the takeover point is reached once per dead lock
        ExitEvalChecks.Delivered(eval);
        Assert.Equal(reference.Snapshot, eval.Snapshot());
    }
}

/// <summary>One uninterrupted in-process delivery, shared by the eval tests as the reference end state.</summary>
public sealed class ExitEvalReference : IAsyncLifetime
{
    internal ExitEval Eval { get; } = new();

    internal SortedDictionary<string, string> Snapshot { get; private set; } = [];

    public async Task InitializeAsync()
    {
        await Eval.Approve();
        var code = await Eval.DeliverInProcess();
        Assert.True(code == 0, $"exit {code}: {Eval.Output}");
        Snapshot = Eval.Snapshot();
    }

    public Task DisposeAsync()
    {
        Eval.Dispose();
        return Task.CompletedTask;
    }
}

[CollectionDefinition(Name)]
public sealed class ExitEvalGroup : ICollectionFixture<ExitEvalReference>
{
    public const string Name = "exit-eval";
}
