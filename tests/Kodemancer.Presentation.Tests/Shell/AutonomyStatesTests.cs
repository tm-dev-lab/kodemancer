using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-24 UI part B (gap3): Autonomous running, the 80% notice, paused and a feature that stopped on its own, from the fixture
/// layers read through the real reader, as the chip, the header, the lane, the notice and the stopped rows draw them.
/// </summary>
public sealed class AutonomyStatesTests
{
    private static ProjectView View(FixtureRepoLike repo, ProjectSnapshot snapshot) => new("invoicer", repo.Root, ProjectPhase.Ready, snapshot, null);

    private sealed record FixtureRepoLike(string Root);

    private static (ProjectView View, ProjectSnapshot Snapshot) Read(Kodemancer.Testing.Repos.FixtureRepo repo, bool lockAlive = true, decimal? cap = null)
    {
        var snapshot = AppFixtures.Read(repo, AppFixtures.Options(cap, lockAlive));
        return (View(new FixtureRepoLike(repo.Root), snapshot), snapshot);
    }

    private static BoardHostViewModel Board(ProjectView view)
    {
        var board = new BoardHostViewModel(new FakeLauncher(), () => { });
        board.Apply(view, skeleton: false, ShellHarness.Now);
        return board;
    }

    private static void Pause(Kodemancer.Testing.Repos.FixtureRepo repo) =>
        Assert.Null(ProjectPause.Pause(new DeliveryPaths(repo.Root), ShellHarness.Now));

    [Fact]
    public void AutonomousRunning_ChipHasTheBadgeAndTheRunLineSaysItOnce_Recommendation8()
    {
        using var repo = AppFixtures.Autonomous();
        var (view, snapshot) = Read(repo);

        var chip = TitleChip.For(view);
        var lane = BoardDisplay.Lane(snapshot.Active!);

        Assert.Equal((ChipKind.Live, "Building", "$4.68 / $15.00", true, false), (chip.Kind, chip.Text, chip.Spend, chip.Autonomous, chip.Warn));
        Assert.Equal("Autonomous, Building, $4.68 / $15.00", chip.AutomationName);
        Assert.Equal(("Working on: Stream large exports in pages of 1,000", "Runs on its own; you are asked only if it cannot go on"),
            (lane.Running, lane.RunNote));
        Assert.Equal("How this feature runs: Autonomous", AutonomyText.ModeName(lane.Autonomous));
        Assert.Equal(PauseState.Pause, PauseControl.For(view).State);
        Assert.Null(Board(view).Notice); // 31% of the limit
        Assert.Equal("invoicer · 1 being built · 2 in line", BoardHeader.Subtitle(view));
    }

    [Fact]
    public void GuidedRunning_HasNoBadgeNoRunNote_ButPauseStillShows_Recommendation4()
    {
        using var repo = AppFixtures.Live();
        var (view, snapshot) = Read(repo, cap: 15.00m);

        Assert.False(TitleChip.For(view).Autonomous);
        Assert.Null(BoardDisplay.Lane(snapshot.Active!).RunNote);
        Assert.Equal(("Pause", "Pause all work", "Pause all work (Ctrl+Shift+P)", true), (PauseControl.For(view).Text, PauseControl.For(view).Name,
            PauseControl.For(view).ToolTip, PauseControl.For(view).IsEnabled));
    }

    [Fact]
    public void NothingRunsNothingPaused_PauseIsHidden()
    {
        using var repo = AppFixtures.DecidedAlone();
        var (view, _) = Read(repo, lockAlive: false);

        Assert.False(PauseControl.For(view).IsVisible);
        Assert.False(PauseControl.For(null).IsVisible);
    }

    [Fact]
    public void Spend80_NoticeOnTheBoardAndBothBarsAmber_Recommendation3()
    {
        using var repo = AppFixtures.Spend80();
        var (view, snapshot) = Read(repo);

        var board = Board(view);

        Assert.Equal("Export invoices as CSV has used 80% of its $15.00 spending limit", board.Notice!.Title);
        Assert.Equal("It keeps going. If it reaches $15.00, it stops at a safe point, keeps its work and waits for you, and the next feature in line starts.",
            board.Notice.Body);
        Assert.True(TitleChip.For(view).Warn);
        Assert.True(BoardDisplay.Lane(snapshot.Active!).Warn);
        Assert.Equal("Nothing waits for you", NeedsYouSummary.For(view).Text); // a notice, never a Needs-you item

        board.DismissNoticeCommand.Execute(null);
        Assert.Null(board.Notice);
        board.Apply(view, skeleton: false, ShellHarness.Now); // the next reload of the same limit
        Assert.Null(board.Notice);
    }

    [Fact]
    public void Spend80_NoLimit_NoNoticeAndNoBar_OwnerNoLimitByDefault()
    {
        using var repo = AppFixtures.Spend80();
        Assert.True(AutonomyConsents.Record(new DeliveryPaths(repo.Root),
            new AutonomyConsent(ConsentScope.Feature, "012", "Kodemancer Test", ShellHarness.Now, null)).IsSuccess);
        var (view, snapshot) = Read(repo);

        Assert.Null(Board(view).Notice);
        var chip = TitleChip.For(view);
        Assert.Equal(("$12.04", (double?)null, false), (chip.Spend, chip.Fraction, chip.Warn));
        Assert.Equal(((string?)null, (double?)null), (BoardDisplay.Lane(snapshot.Active!).Cap, BoardDisplay.Lane(snapshot.Active!).SpendFraction));
    }

    [Fact]
    public void Spend80_EngineEvent_ShowsTheNoticeOnTheSamePath()
    {
        using var repo = AppFixtures.Autonomous(); // 31% on disk: the reload alone shows nothing
        var (view, _) = Read(repo);
        var board = Board(view);
        Assert.Null(board.Notice);

        board.OnDelivery(new SpendLimitWarning("012", "T03", 12.04m, 15.00m));

        Assert.Equal("spend-80", board.NoticeWord);
        board.OnDelivery(new SpendLimitWarning("999", null, 1m, 1m)); // another feature's warning changes nothing here
        Assert.NotNull(board.Notice);
    }

    [Fact]
    public void Paused_NothingRuns_ChipBannerLaneAndInLineSayIt()
    {
        using var repo = AppFixtures.Autonomous();
        Pause(repo);
        var (view, snapshot) = Read(repo, lockAlive: false);

        var chip = TitleChip.For(view);
        var lane = BoardDisplay.Lane(snapshot.Active!, paused: true);
        var board = Board(view);

        Assert.True(snapshot.Paused);
        Assert.Equal((ChipKind.Paused, "Paused", true), (chip.Kind, chip.Text, chip.Autonomous));
        Assert.Equal((PauseState.Resume, "Resume", "Resume all work"), (PauseControl.For(view).State, PauseControl.For(view).Text, PauseControl.For(view).Name));
        Assert.Equal("invoicer · paused · 2 in line", BoardHeader.Subtitle(view));
        Assert.Equal(("Paused at a safe point · nothing is lost", RunningTone.Paused, (string?)null), (lane.Running, lane.RunningTone, lane.RunNote));
        Assert.Equal("Second try · work kept", lane.Cards.Single(c => c.Key == "T03").Footer);
        Assert.Equal("Nothing starts while everything is paused. The order is kept.", board.QueueCaption);
        Assert.True(board.ShowPaused);
        Assert.True(lane.Autonomous); // pausing does not change the mode
        Assert.Equal(NeedsYouSummary.Nothing, NeedsYouSummary.For(view)); // recommendation 5: a pause is not a Needs-you item
    }

    [Fact]
    public void Paused_RunStillLive_IsPausingAndDisabled()
    {
        using var repo = AppFixtures.Autonomous();
        Pause(repo);
        var (view, _) = Read(repo, lockAlive: true);

        var pause = PauseControl.For(view);

        Assert.Equal((PauseState.Pausing, "Pausing…", false, "pausing"), (pause.State, pause.Text, pause.IsEnabled, pause.Word));
        Assert.Equal((ChipKind.Pausing, "Pausing…"), (TitleChip.For(view).Kind, TitleChip.For(view).Text));
        Assert.False(Board(view).ShowPaused); // the banner says "stopped at a safe point" only once it has
    }

    [Fact]
    public void Parked_ReadsTheStoppedFeatureApartFromTheLaneAndTheQueue()
    {
        using var repo = AppFixtures.Parked();
        var (view, snapshot) = Read(repo);

        Assert.Equal("011", snapshot.Active!.SpecId);
        var parked = Assert.Single(snapshot.Parked);
        Assert.Equal(("012", RunnerCodesSpecBudget, NeedsYouKind.Budget, false), (parked.Lane.SpecId, parked.Park.Code, parked.Wait, parked.Answered));
        Assert.DoesNotContain(snapshot.Queue, q => q.SpecId is "012" or "011");
        Assert.Empty(snapshot.Problems);
        Assert.Equal("invoicer · 1 being built · 1 stopped · 1 in line · 1 needs you", BoardHeader.Subtitle(view));
        Assert.Equal("Stopped by its spending limit · Export invoices as CSV", NeedsYouSummary.For(view).Text);
    }

    private const string RunnerCodesSpecBudget = "spec_budget";

    [Fact]
    public void Parked_RowSaysWhyAndOffersTheOneAction_Recommendation5()
    {
        using var repo = AppFixtures.Parked();
        var (view, snapshot) = Read(repo);
        var board = Board(view);

        var row = Assert.Single(board.Parked);
        Assert.Equal(("Export invoices as CSV", "Stopped by its $15.00 spending limit · 2 of 5 delivered · the work so far is kept", ParkedTone.Budget),
            (row.Title, row.Reason, row.Tone));
        Assert.Equal(("Raise the limit", true, "T03", 15.02m, 15.00m), (row.Action, row.ActionEnabled, row.WaitingTask, row.SpentUsd, row.LimitUsd));
        Assert.Equal("Raise the limit for Export invoices as CSV", row.ActionName);
        Assert.Equal("A feature that stops on its own waits above; the others go on in this order.", board.QueueCaption);
        var active = BoardDisplay.Lane(snapshot.Active!);
        Assert.Equal(("Working on: Failure counter", "Runs on its own; you are asked only if it cannot go on"), (active.Running, active.RunNote));
        Assert.Equal("$0.42 / $10.00", TitleChip.For(view).Spend);
    }

    [Theory]
    [InlineData(null, "A task is still stuck after the AI rewrote it · 2 of 5 delivered", "See what's stuck", true, ParkedTone.Stuck)]
    [InlineData(NeedsYouKind.HostSetup, "A step on your computer needs you · 2 of 5 delivered", "Set up your computer", true, ParkedTone.Waiting)]
    [InlineData(NeedsYouKind.Question, "Waiting for you: a question · 2 of 5 delivered", "See what's stuck", true, ParkedTone.Waiting)]
    public void Parked_OtherWays_SeeWhatsStuckActs_SetupOpensItsPage_M3_10_M3_11(NeedsYouKind? wait, string reason, string action, bool enabled, ParkedTone tone)
    {
        using var repo = AppFixtures.Parked();
        var parked = Read(repo).Snapshot.Parked[0];

        var row = AutonomyDisplay.Row(parked with { Wait = wait, Park = parked.Park with { Code = "rejections" } });

        Assert.Equal((reason, action, enabled, tone), (row.Reason, row.Action, row.ActionEnabled, row.Tone));
        Assert.Equal(wait == NeedsYouKind.HostSetup, row.OpensSetup);
    }

    [Fact]
    public void Parked_Answered_GoesOnNextWithoutAnAction_Recommendation7()
    {
        using var repo = AppFixtures.Parked();
        var parked = Read(repo).Snapshot.Parked[0];

        var row = AutonomyDisplay.Row(parked with { Answered = true });

        Assert.Equal(("Limit raised · goes on next", false), (row.Reason, row.HasAction));
    }

    [Fact]
    public void FeatureOnlyConsent_NextFeatureStartsGuided_Recommendation6()
    {
        using var repo = AppFixtures.Autonomous(); // only 012 has a consent
        var paths = new DeliveryPaths(repo.Root);

        var next = AutonomyConsents.FollowConsent(paths, new DeliverySettings("011"));

        Assert.NotEqual(Core.Delivery.Plan.AutonomyMode.Autonomous, next.Autonomy);
        Assert.Equal(Core.Delivery.Plan.AutonomyMode.Autonomous, AutonomyConsents.FollowConsent(paths, new DeliverySettings("012")).Autonomy);
    }
}
