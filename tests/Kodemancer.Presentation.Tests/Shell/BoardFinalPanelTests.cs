using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using static Kodemancer.Presentation.Tests.Finish.FinishReaderTests;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>M3-22h: the Board's lane while the final check runs and once it passed (gap5/BoardFinalCheck, BoardFinalCheckMet).</summary>
public sealed class BoardFinalPanelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 14, 5, 0, TimeSpan.Zero);
    private static readonly RunningLine Run = new(RunningKind.Running, null, 1, null, null, null);

    [Fact]
    public void Lane_FinalCheckRunning_SaysSo_NothingNeedsYou()
    {
        using var repo = AppFixtures.Final();
        var lane = AppFixtures.Read(repo).Active! with { Running = Run };

        var display = BoardDisplay.Lane(lane);

        Assert.True(lane.FinalCheckRunning);
        Assert.Equal(("Final check running", RunningTone.Working, FinalLine.Running), (display.Running, display.RunningTone, display.FinalLine));
        Assert.Equal(BoardText.NothingNeedsYou, display.RunNote);
    }

    [Fact]
    public void Lane_FinalPassed_EveryGoalMetLine()
    {
        using var repo = AppFixtures.FinalPassed();
        var lane = AppFixtures.Read(repo).Active! with { Running = Run };

        var display = BoardDisplay.Lane(lane);

        Assert.True(lane.FinalPassed);
        Assert.False(lane.FinalCheckRunning);
        Assert.Equal((BoardText.GoalsMetLine, FinalLine.Met), (display.Running, display.FinalLine));
    }

    [Fact]
    public void Lane_FinalCheckDueButNoRun_NoFinalLine()
    {
        using var repo = AppFixtures.Final();

        var display = BoardDisplay.Lane(AppFixtures.Read(repo).Active! with { Running = null });

        Assert.Equal(FinalLine.None, display.FinalLine);
    }

    [Fact]
    public void Chip_FinalCheckRunning_AndAdding()
    {
        using var repo = AppFixtures.Final();
        var snapshot = AppFixtures.Read(repo);
        var running = snapshot with { Active = snapshot.Active! with { Running = Run } };

        var chip = TitleChip.For(new ProjectView("invoicer", repo.Root, ProjectPhase.Ready, running, null));

        Assert.Equal((ChipKind.Spinner, ShellText.FinalCheckRunning), (chip.Kind, chip.Text));
        Assert.Contains(" · final check running", BoardHeader.Subtitle(new ProjectView("invoicer", repo.Root, ProjectPhase.Ready, running, null), 0),
            StringComparison.Ordinal);

        using var passed = AppFixtures.FinalPassed();
        var met = AppFixtures.Read(passed);
        met = met with { Active = met.Active! with { Running = Run } };
        var adding = TitleChip.For(new ProjectView("invoicer", passed.Root, ProjectPhase.Ready, met, null));
        Assert.Equal((ChipKind.Live, ShellText.AddingToProject), (adding.Kind, adding.Text));
    }

    [Fact]
    public void UseFinalPanel_OnItsLane_ShowsIt_ReplacesTheRunningLine_HidesTheCaptionLink()
    {
        using var repo = AppFixtures.Final();
        var board = Board(repo, out var snapshot);
        Assert.True(board.ShowFinalCheckLink);

        board.UseFinalPanel(Panel(repo, snapshot, live: RerunProgress.None.Apply(new Core.Delivery.Events.FinalCheckStarted("012", Now, 1))));

        Assert.True(board.HasFinalPanel);
        Assert.False(board.ShowFinalCheckLink);
        Assert.Equal("Final check running: a clean copy", board.Lane.Display.Running);
        Assert.Equal("Running for 0:00", board.FinalClock);
    }

    [Fact]
    public void UseFinalPanel_ClockTicksOnly_KeepsThePanel()
    {
        using var repo = AppFixtures.Final();
        var board = Board(repo, out var snapshot);
        var live = RerunProgress.None.Apply(new Core.Delivery.Events.FinalCheckStarted("012", Now, 1));
        board.UseFinalPanel(Panel(repo, snapshot, live));
        var first = board.FinalPanel;

        board.UseFinalPanel(Panel(repo, snapshot, live, Now + TimeSpan.FromSeconds(5)));

        Assert.Same(first, board.FinalPanel);
        Assert.Equal("Running for 0:05", board.FinalClock);
    }

    [Fact]
    public void UseFinalPanel_AnotherFeature_NoPanel()
    {
        using var repo = AppFixtures.Final();
        var board = Board(repo, out var snapshot);

        board.UseFinalPanel(Panel(repo, snapshot, RerunProgress.None)! with { SpecId = "099" });

        Assert.False(board.HasFinalPanel);
        Assert.True(board.ShowFinalCheckLink);
    }

    [Fact]
    public void MarkDelivered_PanelSaysFeatureDelivered()
    {
        using var repo = AppFixtures.Final();
        var board = Board(repo, out var snapshot);
        board.UseFinalPanel(Panel(repo, snapshot, RerunProgress.None));

        board.MarkDelivered("012");

        Assert.Equal((BoardText.FeatureDelivered, FinalPanelTone.Met), (board.FinalPanel!.Title, board.FinalPanel.Tone));
    }

    private static BoardHostViewModel Board(Testing.Repos.FixtureRepo repo, out ProjectSnapshot snapshot)
    {
        var read = AppFixtures.Read(repo);
        snapshot = read with { Active = read.Active! with { Running = Run } };
        var board = new BoardHostViewModel(new FakeLauncher(), () => { });
        board.Apply(new ProjectView("invoicer", repo.Root, ProjectPhase.Ready, snapshot, null), skeleton: false, Now);
        return board;
    }

    private static FinalPanel? Panel(Testing.Repos.FixtureRepo repo, ProjectSnapshot snapshot, RerunProgress live, DateTimeOffset? at = null) =>
        FinalPanelDisplay.For(Facts(repo) with { Running = true }, live, at ?? Now);
}
