using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>M3-28: the hosted run laid over the snapshot, and the run cap from one source. Pure rules, no run.</summary>
public sealed class RunViewTests
{
    private static SessionStatus Status(SessionPhase phase, SessionError? error = null) => new(phase, "012", null, error, 1);

    [Theory]
    [InlineData(SessionPhase.Opening, 0, RunActivity.Starting)]
    [InlineData(SessionPhase.Running, 0, RunActivity.Building)]
    [InlineData(SessionPhase.Running, 1, RunActivity.WaitingForYou)]
    [InlineData(SessionPhase.CloseRequested, 0, RunActivity.Building)]
    [InlineData(SessionPhase.Cancelling, 0, RunActivity.Stopping)]
    [InlineData(SessionPhase.Idle, 0, RunActivity.None)]
    [InlineData(SessionPhase.NotOpened, 0, RunActivity.None)]
    public void For_Phase_IsTheActivity(SessionPhase phase, int approvals, RunActivity expected) =>
        Assert.Equal(expected, RunView.For(Status(phase), approvals, null).Activity);

    [Theory]
    [InlineData(SessionCodes.NotReady)]
    [InlineData(SessionCodes.Faulted)]
    [InlineData(DeliveryCodes.IoError)]
    public void For_IdleWithAnError_IsAFailureWithItsCode(string code)
    {
        var view = RunView.For(Status(SessionPhase.Idle, new SessionError(code, "detail")), 0, null);

        Assert.Equal(RunActivity.Failed, view.Activity);
        Assert.Equal(code, view.Problem!.Code);
        Assert.Equal("failed", view.Word);
        Assert.False(string.IsNullOrWhiteSpace(RunText.NotStarted(code)));
    }

    [Theory]
    [InlineData(RunnerCodes.Cancelled)]
    [InlineData(AutonomyCodes.Paused)]
    [InlineData(AutonomyCodes.Withdrawn)]
    public void For_AStopOnPurpose_IsNeverAFailure(string code) =>
        Assert.Equal(RunActivity.None, RunView.For(Status(SessionPhase.Idle, new SessionError(code, "")), 0, null).Activity);

    [Fact]
    public void For_RefusedByTheProjectLock_IsElsewhereOnlyWhileTheLaneRuns()
    {
        using var repo = AppFixtures.Live();
        var lane = AppFixtures.Read(repo).Active!;
        var refused = Status(SessionPhase.Idle, new SessionError(DeliveryCodes.LockHeld, "held", "012"));

        Assert.Equal(RunActivity.Elsewhere, RunView.For(refused, 0, lane).Activity);
        Assert.Equal(RunActivity.None, RunView.For(refused, 0, null).Activity);
    }

    [Fact]
    public void Snapshot_ALockAnotherProcessHolds_IsRunElsewhere()
    {
        using var repo = AppFixtures.Live(); // the lock names PID 4242; the fixtures' probe is PID 1

        Assert.True(AppFixtures.Read(repo).Active!.RunElsewhere);
        Assert.Equal(4242, RunLock.HolderPid(new DeliveryPaths(repo.Root).LockFile("012")));
        Assert.Equal(RunActivity.Elsewhere, RunView.For(null, 0, AppFixtures.Read(repo).Active).Activity);
    }

    [Fact]
    public void Snapshot_NoLiveLock_IsNotElsewhere()
    {
        using var repo = AppFixtures.Live();

        Assert.False(AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false)).Active!.RunElsewhere);
    }

    [Fact]
    public void Chip_HostedRunStates_ComeBeforeTheFiles()
    {
        using var repo = AppFixtures.Base();
        var project = new ProjectView("invoicer", repo.Root, ProjectPhase.Ready, AppFixtures.Read(repo), null);

        Assert.Equal(RunText.Starting, TitleChip.For(project with { Run = new RunView(RunActivity.Starting, null, 0) }).Text);
        Assert.Equal(ChipKind.Spinner, TitleChip.For(project with { Run = new RunView(RunActivity.Starting, null, 0) }).Kind);
        Assert.Equal(ShellText.Building, TitleChip.For(project with { Run = new RunView(RunActivity.Building, null, 0) }).Text);
        Assert.Equal(BoardText.WaitingForYou, TitleChip.For(project with { Run = new RunView(RunActivity.WaitingForYou, null, 1) }).Text);
        var failed = TitleChip.For(project with { Run = new RunView(RunActivity.Failed, new PresentationError(SessionCodes.NotReady, ""), 0) });
        Assert.Equal((ChipKind.Error, RunText.CouldNotStart), (failed.Kind, failed.Text));
        Assert.Equal(PauseState.Pause, PauseControl.For(project with { Run = new RunView(RunActivity.Starting, null, 0) }).State);
        Assert.Equal(PauseState.Hidden, PauseControl.For(project).State);
    }

    [Fact]
    public void NeedsYou_ACommandWaitingInTheApp_IsCounted()
    {
        using var repo = AppFixtures.Live();
        var project = new ProjectView("invoicer", repo.Root, ProjectPhase.Ready, AppFixtures.Read(repo), null);
        var before = NeedsYouSummary.For(project).Count;

        var waiting = NeedsYouSummary.For(project with { Run = new RunView(RunActivity.WaitingForYou, null, 1) });

        Assert.Equal(before + 1, waiting.Count);
        Assert.StartsWith("Run a command? · ", waiting.Text, StringComparison.Ordinal);
    }

    /// <summary>M3-24 follow-up (c): the lane's limit and the session's run cap come from one source.</summary>
    [Theory]
    [InlineData(null, null, null)]
    [InlineData(15.0, null, 15.0)]
    [InlineData(null, 10.0, 10.0)]
    [InlineData(15.0, 10.0, 10.0)]
    [InlineData(10.0, 15.0, 10.0)]
    public void RunCaps_TheLaneAndTheSessionReadOneSource(double? launch, double? settings, double? expected)
    {
        using var repo = AppFixtures.Base();
        var caps = new RunCaps((decimal?)launch, _ => (decimal?)settings);

        var options = caps.Snapshot(repo.Root);
        Assert.Equal((decimal?)launch, options.CapUsd);
        Assert.Equal((decimal?)settings, options.SettingsCapUsd!());
        Assert.Equal((decimal?)launch, caps.Settings("012").MaxUsd); // Prepare adds the Settings limit, as for the command line
        Assert.Equal((decimal?)expected, caps.RunCapUsd(repo.Root));
        Assert.Equal((decimal?)expected, Hosting.ProjectSettingsStore.Min(caps.Settings("012").MaxUsd, caps.SettingsCapUsd(repo.Root)));
    }

    [Fact]
    public void CloseBody_NamesTheFeature()
    {
        Assert.StartsWith("Export invoices as CSV is being built", RunText.CloseBody("Export invoices as CSV"), StringComparison.Ordinal);
        Assert.StartsWith("A feature is being built", RunText.CloseBody(null), StringComparison.Ordinal);
    }

    /// <summary>Owner (M3-28): Continue is offered for a feature left part-way, never for one that waits for the human.</summary>
    [Theory]
    [InlineData(RunningKind.Stopped, true)]
    [InlineData(null, true)]
    [InlineData(RunningKind.Blocked, false)]
    [InlineData(RunningKind.WaitingForYou, false)]
    [InlineData(RunningKind.Running, false)]
    public void ReadyToContinue_TheActiveFeature_OnlyWhenItStoppedPartWay(RunningKind? kind, bool expected)
    {
        using var repo = AppFixtures.Live();
        var snapshot = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false));
        var lane = snapshot.Active! with { Running = kind is { } k ? new RunningLine(k, null, 0, null, null, null) : null };

        Assert.Equal(expected, RunView.ReadyToContinue(snapshot with { Active = lane }));
        Assert.False(RunView.ReadyToContinue(snapshot with { Active = lane with { RunElsewhere = true } }));
        Assert.False(RunView.ReadyToContinue(snapshot with { Active = lane with { Status = SpecStatus.Completed } }));
    }

    [Fact]
    public void ReadyToContinue_NoActiveFeature_OnlyWithAnApprovedOneInLine()
    {
        using var repo = AppFixtures.Live();
        var snapshot = AppFixtures.Read(repo) with { Active = null };
        var approved = new QueueItem(1, "011", "Approved", QueueStatus.Approved, 3, 0);
        var planning = new QueueItem(1, "013", "Planning", QueueStatus.Planning, 0, 0);

        Assert.True(RunView.ReadyToContinue(snapshot with { Queue = [planning, approved] }));
        Assert.False(RunView.ReadyToContinue(snapshot with { Queue = [planning], Parked = [] }));
        Assert.False(RunView.ReadyToContinue(null));
    }

    [Fact]
    public void Word_ContinueOffered_IsReady() => Assert.Equal("ready", (RunView.None with { CanContinue = true }).Word);

    private static BoardHostViewModel Board(ProjectView project)
    {
        var board = new BoardHostViewModel(new FakeLauncher(), () => { });
        board.Apply(project, skeleton: false, new DateTimeOffset(2026, 12, 10, 14, 5, 0, TimeSpan.Zero));
        return board;
    }

    /// <summary>Review note 5: while the Pause (or a close) winds the hosted run down, the lane never reads "Working on".</summary>
    [Fact]
    public void Lane_HostedRunWindingDown_SaysPausingOrFinishing()
    {
        using var repo = AppFixtures.Live();
        var snapshot = AppFixtures.Read(repo);
        var project = new ProjectView("invoicer", repo.Root, ProjectPhase.Ready, snapshot, null) { HostsRuns = true };

        var pausing = Board(project with { Snapshot = snapshot with { Paused = true }, Run = new RunView(RunActivity.Building, null, 0) });
        Assert.Equal(AutonomyText.Pausing, pausing.Lane.Display.Running);
        Assert.Equal(RunningTone.Paused, pausing.Lane.Display.RunningTone);

        var closing = Board(project with { Run = new RunView(RunActivity.Stopping, null, 0) });
        Assert.Equal(RunText.Stopping, closing.Lane.Display.Running);

        var building = Board(project with { Run = new RunView(RunActivity.Building, null, 0) });
        Assert.NotEqual(AutonomyText.Pausing, building.Lane.Display.Running);
    }

    [Fact]
    public void Board_ContinueOffered_ShowsTheLineAndTheOneAction()
    {
        using var repo = AppFixtures.Live();
        var snapshot = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false));
        var project = new ProjectView("invoicer", repo.Root, ProjectPhase.Ready, snapshot, null) { HostsRuns = true };
        var clicked = 0;
        Assert.True(RunView.ReadyToContinue(snapshot)); // 012 left part-way (the UI scene run/continue opens the same state)

        var board = Board(project with { Run = RunView.None with { CanContinue = true } });
        board.ContinueRun = () => clicked++;
        Assert.True(board.ShowContinue);
        Assert.Equal(RunText.ReadyToGoOn(snapshot.Active!.Title), board.ContinueText);
        board.ContinueCommand.Execute(null);
        Assert.Equal(1, clicked);
        Assert.False(board.ShowContinue);

        Assert.False(Board(project).ShowContinue);
    }
}
