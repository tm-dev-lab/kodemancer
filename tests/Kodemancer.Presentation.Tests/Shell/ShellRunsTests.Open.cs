using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-28 review F-01: a project closed while its session is still being created never runs. Session creation is held (off the
/// UI thread, as in the app), the project is closed, another folder opened or the window closed, then creation goes on.
/// </summary>
public sealed partial class ShellRunsTests
{
    private sealed class HeldCreation : IDisposable
    {
        private readonly ManualResetEventSlim _entered = new();
        private readonly ManualResetEventSlim _release = new();

        public ProjectSession Create(string root, ProjectSessionOptions options)
        {
            _entered.Set();
            Assert.True(_release.Wait(TimeSpan.FromSeconds(30)), "the test never released the session's creation");
            return new ProjectSession(root, options);
        }

        public Task Entered() => Task.Run(() => Assert.True(_entered.Wait(TimeSpan.FromSeconds(30)), "the session was never created"));

        public void Release() => _release.Set();

        public void Dispose()
        {
            _entered.Dispose();
            _release.Dispose();
        }
    }

    /// <summary>What closing does while the session is created: close the project, open a plain folder, or close the window.</summary>
    public enum CloseWhileCreated
    {
        CloseProject,
        OpenPlainFolder,
        Dispose,
    }

    [Theory]
    [InlineData(CloseWhileCreated.CloseProject)]
    [InlineData(CloseWhileCreated.OpenPlainFolder)]
    [InlineData(CloseWhileCreated.Dispose)]
    public async Task ClosedWhileItsSessionIsCreated_NothingRuns_F01(CloseWhileCreated how)
    {
        _box.Approve("021");
        var waiting = File.ReadAllBytes(_box.Paths.StateFile("021"));
        using var held = new HeldCreation();
        var shell = Shell(sessions: held.Create);
        var opening = shell.OpenPathAsync(_box.Root);
        await held.Entered();

        var plain = Directory.CreateDirectory(Path.Combine(_data, "notes")).FullName;
        Task? other = null;
        switch (how)
        {
            case CloseWhileCreated.CloseProject:
                shell.CloseProject();
                break;
            case CloseWhileCreated.OpenPlainFolder:
                other = shell.OpenPathAsync(plain); // not a repository: the start screen shows why
                break;
            case CloseWhileCreated.Dispose:
                shell.Dispose();
                _shell = null;
                break;
        }
        held.Release();
        await _ui.DrainUntil(opening, "the open in flight ended");
        if (other is not null)
            await _ui.DrainUntil(other, "the plain folder opened");
        await Task.Delay(200); // a run that started by mistake would have moved 021's state by now
        _ui.Drain();

        Assert.Null(shell.Runs.Session);
        Assert.Equal(RunActivity.None, shell.Runs.View.Activity);
        Assert.False(shell.Runs.View.CanContinue);
        Assert.False(_box.AnyLockLive());
        Assert.Equal(waiting, File.ReadAllBytes(_box.Paths.StateFile("021"))); // 021 never started
    }

    /// <summary>
    /// Owner (M3-28): a plan approved while another feature stopped part-way does not resume that one (nobody clicked it): the
    /// approved plan waits in line and the stopped feature keeps its Continue.
    /// </summary>
    [Fact]
    public async Task ApprovePlan_AnotherFeatureStoppedPartWay_ResumesNothing_ContinueStays()
    {
        await LeaveInProgress("021");
        var stopped = File.ReadAllBytes(_box.Paths.StateFile("021"));
        var planner = new ApprovingPlanner(_box);
        var shell = Shell(planner);
        await shell.OpenPathAsync(_box.Root);
        await Settle(() => shell.Board.ShowContinue, "Continue offered for 021");
        Assert.Equal(RunText.ReadyToGoOn(shell.Project!.Snapshot!.Active!.Title), shell.Board.ContinueText);

        var opened = shell.Conversation.OpenAsync(_box.Root, "022");
        await _ui.DrainUntil(opened, "the plan opened");
        await opened;
        Assert.True(shell.Conversation.ApproveCommand.CanExecute(null), "Approve plan is off: " + shell.Conversation.ApproveReason);
        var approving = shell.Conversation.ApproveCommand.ExecuteAsync(null);
        await _ui.DrainUntil(approving, "approved");
        await approving;
        await Task.Delay(200); // a run resumed by mistake would have moved 021's state by now
        await Settle(() => Quiet(shell) && shell.Board.ShowContinue, "quiet, Continue still offered");

        Assert.Equal(["022"], planner.Approved);
        Assert.Equal(stopped, File.ReadAllBytes(_box.Paths.StateFile("021")));
        Assert.False(_box.AnyLockLive());
        Assert.Null(shell.Runs.Session!.Status.Error); // nothing to start is quiet, never a failure
    }

    /// <summary>Review note 3: the run ended by itself while the close was asked, then Keep working: a fresh session, nothing starts.</summary>
    [Fact]
    public async Task KeepWorking_AfterTheRunEndedByItself_AFreshSessionStartsNothing()
    {
        _box.Approve("021");
        _box.Gate.Arm();
        var shell = Shell();
        await OpenAndContinue(shell);
        await _box.Gate.Entered;
        _ui.Drain();
        var first = shell.Runs.Session!;

        Assert.False(shell.RequestWindowClose()); // the close dialog
        _box.Gate.Open(); // the run goes on and ends by itself before the UI thread hears of it
        await Task.Run(async () =>
        {
            for (var i = 0; i < 300 && first.Status.Phase != SessionPhase.Closed; i++)
                await Task.Delay(100);
        });
        Assert.Equal(SessionPhase.Closed, first.Status.Phase);
        shell.CloseRunning.KeepWorkingCommand.Execute(null); // lands after the end
        await Settle(() => shell.Runs.Session is { } s && !ReferenceEquals(s, first), "a fresh session");

        Assert.True(Quiet(shell));
        Assert.Equal(SessionPhase.NotOpened, shell.Runs.Session!.Status.Phase);
        Assert.False(shell.CloseRunning.IsOpen);
        Assert.Equal(SpecStatus.Completed, _box.State("021").Status);
        Assert.True(shell.RequestWindowClose()); // nothing runs any more
    }
}
