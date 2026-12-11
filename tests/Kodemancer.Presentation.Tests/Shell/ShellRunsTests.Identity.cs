using Kodemancer.Core.Delivery;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Hosting.Processes;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>M3-38 review F-01: Resume of a hosted run starts work, so it asks for the Git name and email first, like Continue.</summary>
public sealed partial class ShellRunsTests
{
    private static bool Written(RecordingRunner runner) =>
        runner.Runs.Any(r => r.Args.StartsWith("config --global -- ", StringComparison.Ordinal));

    private async Task<(ShellViewModel Shell, RecordingRunner Git, Func<bool> SetMissing)> PausedWithoutIdentity()
    {
        var missing = false;
        var git = new RecordingRunner();
        git.Answer = args =>
        {
            if (args is ["config", "--global", "--", ..])
                missing = false; // saved: Git now has both
            return args switch
            {
                ["config", "--get", ..] when missing => new ProcessOutcome(1, string.Empty),
                ["config", "--get", ..] => new ProcessOutcome(0, "Ana Souza\n"),
                ["config", "--global", "--get", ..] => new ProcessOutcome(1, string.Empty),
                _ => new ProcessOutcome(0, string.Empty),
            };
        };
        _box.Approve("021");
        _box.Gate.Arm();
        var shell = Shell(processes: git, askForIdentity: true);
        await shell.OpenPathAsync(_box.Root);
        await Settle(() => shell.Board.ShowContinue, "Continue offered");
        shell.Board.ContinueCommand.Execute(null);
        await _ui.DrainUntil(_box.Gate.Entered, "the run reached its gate"); // Continue starts through the UI queue
        await Settle(() => shell.Pause.State == PauseState.Pause && shell.Project?.Snapshot is not null, "Pause offered");
        shell.TogglePauseCommand.Execute(null);
        await Settle(() => shell.Runs.Session!.Status.Phase == SessionPhase.Idle && shell.Pause.State == PauseState.Resume, "paused");
        return (shell, git, () => missing = true);
    }

    [Fact]
    public async Task Resume_Hosted_NoIdentity_FormFirst_SaveResumes()
    {
        var (shell, git, setMissing) = await PausedWithoutIdentity();
        setMissing();

        shell.TogglePauseCommand.Execute(null);
        await Settle(() => shell.IsRunIdentityOpen, "the form opened on Resume");

        Assert.True(ProjectPause.IsPaused(_box.Paths)); // nothing resumed
        Assert.True(shell.Runs.Session!.Status.Paused);
        Assert.False(Written(git));
        shell.RunIdentityForm.Name = "Ana Souza";
        shell.RunIdentityForm.Email = "ana@invoicer.app";
        await shell.RunIdentityForm.SaveCommand.ExecuteAsync(null);

        Assert.False(shell.IsRunIdentityOpen);
        Assert.True(Written(git));
        await Settle(() => !ProjectPause.IsPaused(_box.Paths) && !shell.Runs.Session!.Status.Paused, "resumed after Save");
    }

    [Fact]
    public async Task Resume_Hosted_NoIdentity_CancelResumesNothing()
    {
        var (shell, git, setMissing) = await PausedWithoutIdentity();
        setMissing();

        shell.TogglePauseCommand.Execute(null);
        await Settle(() => shell.IsRunIdentityOpen, "the form opened on Resume");
        shell.RunIdentityForm.CancelCommand.Execute(null);
        _ui.Drain();

        Assert.False(shell.IsRunIdentityOpen);
        Assert.Equal(IdentityText.NothingStartedResume, shell.Board.StartLine);
        Assert.True(ProjectPause.IsPaused(_box.Paths));
        Assert.True(shell.Runs.Session!.Status.Paused);
        Assert.False(Written(git));
    }

    /// <summary>Spy on the real start: Continue with no name and email starts no run on Cancel, and starts it after Save.</summary>
    [Fact]
    public async Task Continue_NoIdentity_CancelStartsNothing_SaveStarts()
    {
        var missing = true;
        var git = new RecordingRunner
        {
            Answer = args =>
            {
                if (args is ["config", "--global", "--", ..])
                    missing = false;
                return args is ["config", "--get", ..] && missing ? new ProcessOutcome(1, string.Empty)
                    : args is ["config", "--global", "--get", ..] ? new ProcessOutcome(1, string.Empty)
                    : new ProcessOutcome(0, args[0] == "config" ? "Ana Souza\n" : string.Empty);
            },
        };
        _box.Approve("021");
        var shell = Shell(processes: git, askForIdentity: true);
        await shell.OpenPathAsync(_box.Root);
        await Settle(() => shell.Board.ShowContinue && shell.Runs.Session is not null, "Continue offered");

        shell.Board.ContinueCommand.Execute(null);
        await Settle(() => shell.IsRunIdentityOpen, "the form opened on Continue");
        shell.RunIdentityForm.CancelCommand.Execute(null);
        _ui.Drain();
        Assert.Equal(SessionPhase.NotOpened, shell.Runs.Session!.Status.Phase); // nothing started

        shell.Board.ContinueRun!();
        await Settle(() => shell.IsRunIdentityOpen, "the form opened again");
        shell.RunIdentityForm.Name = "Ana Souza";
        shell.RunIdentityForm.Email = "ana@invoicer.app";
        await shell.RunIdentityForm.SaveCommand.ExecuteAsync(null);
        await Settle(() => Ended(shell, "021"), "021 delivered after Save"); // the hand-off reads the same fake Git (F-06)
    }
}
