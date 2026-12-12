using Kodemancer.Core.Delivery.Events;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using static Kodemancer.Presentation.Tests.Finish.FinishReaderTests;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>M3-22h: the Board's final-check panel (gap5/BoardFinalCheck, BoardFinalCheckLight, BoardFinalCheckMet).</summary>
public sealed class FinalPanelDisplayTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void For_CheckDueButNoRunHoldsIt_NoPanel()
    {
        using var repo = AppFixtures.Final();

        Assert.Null(FinalPanelDisplay.For(Facts(repo), RerunProgress.None, Start));
    }

    [Fact]
    public void For_TasksStillRunning_NoPanel()
    {
        using var repo = AppFixtures.Review();

        Assert.Null(FinalPanelDisplay.For(Facts(repo) with { Running = true }, RerunProgress.None, Start));
    }

    [Fact]
    public void For_RunningWithNoEventsSeen_EveryStepWaits_NoClock()
    {
        using var repo = AppFixtures.Final();
        var facts = Facts(repo) with { Running = true };

        var panel = FinalPanelDisplay.For(facts, RerunProgress.None, Start)!;

        Assert.Equal(FinalPanelTone.Running, panel.Tone);
        Assert.Equal("All tasks delivered · Final check running", panel.Title);
        Assert.Equal(BoardText.FinalCheckLede, panel.Lede);
        Assert.False(panel.HasClock);
        Assert.All(panel.Steps, s => Assert.Equal(StepMark.Waiting, s.Mark));
        Assert.Equal(facts.Planned.Count, panel.Steps[1].Proofs.Count);
        Assert.Equal("Final check running", panel.RunningLine);
        Assert.Equal(BoardText.ThenAdded, panel.Footer);
        Assert.All(panel.Goals, g => Assert.Equal((StepMark.Waiting, BoardText.CheckedAfterProofs), (g.Mark, g.Note)));
        Assert.False(panel.RunningLineMet);
    }

    [Fact]
    public void For_Started_CopyRuns_ClockCountsFromTheEvent()
    {
        using var repo = AppFixtures.Final();
        var facts = Facts(repo) with { Running = true };
        var live = RerunProgress.None.Apply(new FinalCheckStarted("012", Start, 1));

        var panel = FinalPanelDisplay.For(facts, live, Start + TimeSpan.FromSeconds(134))!;

        Assert.Equal("Running for 2:14", panel.Clock);
        Assert.Equal((StepMark.Running, BoardText.MakingCopy), (panel.Steps[0].Mark, panel.Steps[0].Line));
        Assert.Equal("Final check running: a clean copy", panel.RunningLine);
        Assert.Equal("Preparing a clean copy, in progress", panel.Steps[0].AutomationName);
    }

    [Fact]
    public void For_ProofsTicking_CopyDone_ProofsCountPassed()
    {
        using var repo = AppFixtures.Final();
        var facts = Facts(repo) with { Running = true };
        var live = RerunProgress.None;
        foreach (var e in new DeliveryEvent[]
        {
            new FinalCheckStarted("012", Start, 1),
            new FinalCopyReady("012"),
            new ProofEntryStarted("012", null, 0, false),
            new ProofEntryFinished("012", null, 0, false, "passed", 0),
            new ProofEntryStarted("012", null, 1, false),
        })
            live = live.Apply(e);

        var panel = FinalPanelDisplay.For(facts, live, Start)!;

        Assert.Equal((StepMark.Done, BoardText.CopyReadyLine), (panel.Steps[0].Mark, panel.Steps[0].Line));
        Assert.Equal(StepMark.Running, panel.Steps[1].Mark);
        Assert.Equal($"1 of {facts.Planned.Count} · the tests of every task, together", panel.Steps[1].Line);
        Assert.Equal(StepMark.Done, panel.Steps[1].Proofs[0].Mark);
        Assert.Equal(StepMark.Running, panel.Steps[1].Proofs[1].Mark);
        Assert.EndsWith(", done", panel.Steps[1].Proofs[0].AutomationName, StringComparison.Ordinal);
        Assert.Equal(StepMark.Waiting, panel.Steps[2].Mark);
        Assert.Equal("Final check running: the full proofs", panel.RunningLine);
    }

    [Fact]
    public void For_ReviewerJudging_GoalsStepRuns()
    {
        using var repo = AppFixtures.Final();
        var facts = Facts(repo) with { Running = true };
        var live = RerunProgress.None.Apply(new FinalCheckStarted("012", Start, 1)).Apply(new ReviewStarted("012", null, 0, Kodemancer.Core.Binding.Tier.Deep));

        var panel = FinalPanelDisplay.For(facts, live, Start)!;

        Assert.Equal((StepMark.Done, StepMark.Done, StepMark.Running), (panel.Steps[0].Mark, panel.Steps[1].Mark, panel.Steps[2].Mark));
        Assert.Equal(FinishText.ReviewerChecks, panel.Steps[2].Line);
        Assert.Equal("Final check running: each goal", panel.RunningLine);
    }

    [Fact]
    public void For_SecondTry_SaysTryingOnceMore()
    {
        using var repo = AppFixtures.Final();
        var facts = Facts(repo) with { Running = true };
        var live = RerunProgress.None.Apply(new FinalCheckStarted("012", Start, 2));

        var panel = FinalPanelDisplay.For(facts, live, Start)!;

        Assert.Equal(BoardText.TryingOnceMore, panel.Steps[0].Line);
    }

    [Fact]
    public void For_PassedNotHandedOff_Met_EveryStepDone()
    {
        using var repo = AppFixtures.FinalPassed();
        var facts = Facts(repo) with { Running = true };

        var panel = FinalPanelDisplay.For(facts, RerunProgress.None, Start)!;

        Assert.Equal(FinalPanelTone.Met, panel.Tone);
        Assert.Equal("Every goal is met · Adding it to your project", panel.Title);
        Assert.Equal(BoardText.GoalsMetLine, panel.RunningLine);
        Assert.True(panel.RunningLineMet);
        Assert.Equal(BoardText.ReportOpensSoon, panel.Footer);
        Assert.All(panel.Steps, s => Assert.Equal(StepMark.Done, s.Mark));
        Assert.Equal($"{facts.Goals.Count} of {facts.Goals.Count} met", panel.Steps[2].Line);
        Assert.All(panel.Goals, g => Assert.Equal((StepMark.Done, BoardText.SecondAiChecked), (g.Mark, g.Note)));
        // A verdict saved before M3-22h has no start time: no "Took".
        Assert.Equal(facts.Final!.StartedAt is null, !panel.HasClock);
    }

    [Fact]
    public void For_PassedWithStartSaved_SaysHowLongItTook()
    {
        using var repo = AppFixtures.FinalPassed();
        var facts = Facts(repo) with { Running = true };
        facts = facts with { Final = facts.Final! with { StartedAt = facts.Final.At - TimeSpan.FromSeconds(221) } };

        Assert.Equal("Took 3:41", FinalPanelDisplay.For(facts, RerunProgress.None, Start)!.Clock);
    }

    /// <summary>Advisor review: a project reopened between the verdict and the hand-off has no one adding it: no "Adding it" panel.</summary>
    [Fact]
    public void For_PassedNoRun_NoPanel()
    {
        using var repo = AppFixtures.FinalPassed();

        Assert.Null(FinalPanelDisplay.For(Facts(repo) with { Running = false }, RerunProgress.None, Start));
    }

    [Fact]
    public void For_Delivered_NoPanel()
    {
        using var repo = AppFixtures.FinalMet();

        Assert.Null(FinalPanelDisplay.For(Facts(repo), RerunProgress.None, Start));
    }

    [Fact]
    public void For_GapBeingFixed_GapTone_NoRunningLine()
    {
        using var repo = AppFixtures.FinalFix();

        var panel = FinalPanelDisplay.For(Facts(repo), RerunProgress.None, Start)!;

        Assert.Equal(FinalPanelTone.Gap, panel.Tone);
        Assert.Equal(BoardText.GapTitle, panel.Title);
        Assert.Equal(BoardText.GapFooter, panel.Footer);
        Assert.Null(panel.RunningLine);
        Assert.Equal(StepMark.Failed, panel.Steps[2].Mark);
        Assert.Equal(StepMark.Failed, panel.Goals[2].Mark);
        Assert.Equal(StepMark.Done, panel.Goals[0].Mark);
    }

    [Fact]
    public void For_Held_HeldTone_SaysWhy()
    {
        using var repo = AppFixtures.FinalFailed();

        var panel = FinalPanelDisplay.For(Facts(repo), RerunProgress.None, Start)!;

        Assert.Equal(FinalPanelTone.Held, panel.Tone);
        Assert.Equal("Feature on hold · one goal is still not met", panel.Title);
    }

    [Fact]
    public void For_CheckCouldNotRun_HeldTone_CopyStepFailed()
    {
        using var repo = AppFixtures.FinalNotRun();

        var panel = FinalPanelDisplay.For(Facts(repo), RerunProgress.None, Start)!;

        Assert.Equal((FinalPanelTone.Held, FinishText.CheckNotRun), (panel.Tone, panel.Title));
        Assert.Equal(StepMark.Failed, panel.Steps[0].Mark);
        Assert.Equal(StepMark.Waiting, panel.Steps[1].Mark);
    }

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(59, "0:59")]
    [InlineData(134, "2:14")]
    [InlineData(3725, "62:05")]
    [InlineData(-5, "0:00")]
    public void Clock_Seconds_ReadsMinutesAndSeconds(int seconds, string expected) =>
        Assert.Equal(expected, BoardText.Clock(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void BoardText_FinalCheckWords_AsApproved()
    {
        Assert.Equal("Final check running", BoardText.FinalRunning(null));
        Assert.Equal("Final check running: the full proofs", BoardText.FinalRunning(BoardText.StepProofs));
        Assert.Equal("4 of 6 · the tests of every task, together", BoardText.ProofsProgress(4, 6));
        Assert.Equal("6 of 6 passed", BoardText.ProofsPassed(6, 6));
        Assert.Equal("After the proofs · a second AI checks the 3 goals", BoardText.GoalsWaiting(3));
        Assert.Equal("After the proofs · a second AI checks the goal", BoardText.GoalsWaiting(1));
        Assert.Equal("3 of 3 met", BoardText.GoalsMet(3, 3));
        Assert.Equal("The cart test", BoardText.ProofRowName("the cart test", "dotnet test", "Cart"));
        Assert.Equal("Cart", BoardText.ProofRowName(null, null, "Cart"));
        Assert.Equal("Task 1, delivered", BoardText.TaskNumberName("1", delivered: true));
        Assert.Equal("Task 3", BoardText.TaskNumberName("3", delivered: false));
    }

    [Fact]
    public void Apply_FinalCheckEvents_TrackStartCopyAndVerdict()
    {
        var live = RerunProgress.None.Apply(new FinalCheckStarted("012", Start, 2));
        Assert.Equal((Start, 2, false), (live.StartedAt, live.Attempt, live.CopyReady));

        live = live.Apply(new FinalCopyReady("012"));
        Assert.True(live.CopyReady);

        live = live.Apply(new ReviewStarted("012", null, 0, Kodemancer.Core.Binding.Tier.Deep));
        Assert.True(live.Reviewing);

        live = live.Apply(new ReviewVerdictGiven("012", null, "APPROVED", []));
        Assert.Equal((false, true), (live.Reviewing, live.Judged));
    }
}
