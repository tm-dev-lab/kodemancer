using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Tests.Eval;

/// <summary>
/// M3-18, the app's exit eval (BLUEPRINT §8) on Linux and Windows CI: with the keyed fake (M2-14), the shell is driven end to end
/// as the window drives it. A feature is planned (two questions answered, one with a note), approved and delivered in five
/// tasks: a command answered "Allow once" in its panel, T4 rejected once then approved, a host-setup stop resumed with Setup
/// done. A second feature approved while the first builds starts by itself when the first is delivered. The live spend drawn
/// equals <c>spend.jsonl</c>. A run killed at a crash point and opened again in a new window ends with the same Board as the
/// uninterrupted run.
/// </summary>
[Collection(AppExitEvalGroup.Name)]
public sealed class AppExitEvalTests(AppExitEvalReference reference)
{
    [Fact]
    public void Uninterrupted_PlansApprovesAndDeliversBothFeatures_AsThePersonDrivesIt()
    {
        var journal = reference.Journal;
        Assert.Equal(2, journal.QuestionsShown);
        Assert.True(reference.AnswersReachedThePlanner, "the answer's note never reached the planner");
        Assert.True(journal.StartedOnApprove, "Approve plan did not start the build at once");

        Assert.Equal([NeedsYouText.AllowedOnce], journal.CommandOutcomes); // one command, allowed once, by the broker
        Assert.Equal(NeedsYouText.Allow, journal.AllowButton); // "Allow runs it this time only." (the panel); the wider grants sit under More choices
        Assert.Equal($"Approved while {reference.First} builds", journal.SecondQueued);
        Assert.Equal("host-setup:done", journal.SetupScene);
        Assert.True(journal.SecondStartedByItself, "the second feature needed a click to start");
        Assert.Equal((0, 0), (journal.ContinueClicks, journal.Kills));

        // Live spend: the lane (and the chip) drew what spend.jsonl held, at the command and at the host-setup stop.
        Assert.Equal(journal.SpendWhileAsking!.Value.InFile, journal.SpendWhileAsking.Value.Shown);
        Assert.Equal(journal.SpendAtSetup!.Value.InFile, journal.SpendAtSetup.Value.Shown);
        Assert.Equal(reference.SecondSpendInFile, reference.LastDeliveredUsd); // the Board's "Last delivered" spend

        var first = reference.FirstState;
        Assert.Equal(SpecStatus.Completed, first.Status);
        Assert.Equal(["T1", "T2", "T3", "T4", "T5"], first.Tasks.Select(t => t.TaskId));
        Assert.All(first.Tasks, t => Assert.Equal(DeliveryTaskStatus.Done, t.Status));
        Assert.Single(first.Tasks.Single(t => t.TaskId == AppEvalScript.RejectedTask).Findings); // rejected once, then approved
        Assert.All(first.Tasks.Where(t => t.TaskId != AppEvalScript.RejectedTask), t => Assert.Empty(t.Findings));
        Assert.Equal([NeedsYouKind.HostSetup], first.Tasks.Single(t => t.TaskId == AppEvalScript.SetupTask).NeedsYou.Select(n => n.Kind));
        Assert.Equal("none", reference.Board["board/active"]);
        Assert.Equal($"{AppExitEval.Second}:One more note:1", reference.Board["board/last-delivered"]);
        Assert.Equal("T4 done, findings fixed\n", reference.Board[$"git/{reference.First}/t4.txt"]); // the rework is what was integrated
        Assert.Equal("T1 done\n", reference.Board[$"git/{AppExitEval.Second}/t1.txt"]);
        Assert.Equal(5, reference.Board.Keys.Count(k => k.StartsWith($"state/{reference.First}/", StringComparison.Ordinal)));
    }

    /// <summary>Where the app is killed: inside the first feature (the reopened run reconciles T4's integration commit) and in the second.</summary>
    public static TheoryData<string> Kills => [Points.AfterFourthIntegration, Points.InTheSecondFeature];

    [Theory]
    [MemberData(nameof(Kills))]
    public async Task Killed_ReopenedInANewWindow_ContinueResumes_BoardEqualsTheUninterruptedRun(string kill)
    {
        await using var eval = new AppExitEval();
        var driver = new AppEvalDriver(eval);
        await driver.OpenAsync();
        await driver.PlanAndApproveAsync();
        var crashed = 0;
        eval.CrashPoint = Points.Crash(kill, eval, () => Interlocked.Increment(ref crashed));

        await driver.DeliverAsync(kills: 1);

        Assert.Equal((1, 1), (crashed, driver.Journal.Kills));
        Assert.Equal(1, driver.Journal.ContinueClicks); // the reopened window waited for Continue (owner, M3-28)
        Assert.Equal(reference.Board, eval.BoardSnapshot());
    }

    private static class Points
    {
        public const string AfterFourthIntegration = "after-fourth-integration";
        public const string InTheSecondFeature = "in-the-second-feature";

        /// <summary>Throws once, at the chosen point; the throw is the kill (the exit eval's crash points, M2-14).</summary>
        public static Action<string> Crash(string kill, AppExitEval eval, Func<int> crashed)
        {
            var integrations = 0;
            var done = 0;
            return point =>
            {
                var hit = kill switch
                {
                    AfterFourthIntegration => point == IntegrationCrashPoints.AfterRefAdvanced && Interlocked.Increment(ref integrations) == 4,
                    _ => point == RunnerCrashPoints.AfterAttemptStarted && eval.Completed(eval.First),
                };
                if (hit && Interlocked.Exchange(ref done, 1) == 0)
                {
                    crashed();
                    throw new InvalidOperationException("simulated kill at " + point);
                }
            };
        }
    }
}

/// <summary>One uninterrupted run of the scenario, shared by the eval's tests as the reference end state.</summary>
public sealed class AppExitEvalReference : IAsyncLifetime, IAsyncDisposable
{
    private readonly AppExitEval _eval = new();

    internal AppEvalJournal Journal { get; private set; } = new();

    internal string First => _eval.First;

    internal bool AnswersReachedThePlanner { get; private set; }

    internal SpecState FirstState { get; private set; } = null!;

    internal decimal SecondSpendInFile { get; private set; }

    internal decimal? LastDeliveredUsd { get; private set; }

    internal SortedDictionary<string, string> Board { get; private set; } = [];

    public async Task InitializeAsync()
    {
        var driver = new AppEvalDriver(_eval);
        await driver.OpenAsync();
        await driver.PlanAndApproveAsync();
        await driver.DeliverAsync();
        Journal = driver.Journal;
        AnswersReachedThePlanner = _eval.Script.AnswersReachedThePlanner;
        FirstState = _eval.State(_eval.First)!;
        SecondSpendInFile = _eval.SpendInFile(AppExitEval.Second);
        LastDeliveredUsd = _eval.Shell.Project!.Snapshot!.LastDelivered?.Usd;
        Board = _eval.BoardSnapshot();
    }

    public async Task DisposeAsync() => await _eval.DisposeAsync();

    ValueTask IAsyncDisposable.DisposeAsync() => _eval.DisposeAsync();
}

[CollectionDefinition(Name)]
public sealed class AppExitEvalGroup : ICollectionFixture<AppExitEvalReference>
{
    public const string Name = "app-exit-eval";
}
