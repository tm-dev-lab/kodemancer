using Kodemancer.Hosting.Processes;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-38 (orchestrator, 2026-12-11): before any work is saved, the app asks for the Git name and email. Approve, Continue and
/// the other starts open the form when either is missing; Cancel starts nothing and says so; Save writes them, then starts.
/// </summary>
public sealed class StartIdentityTests : IDisposable
{
    private readonly ShellHarness _h = new();
    private bool _saved;

    public StartIdentityTests() => _h.Runner.Answer = args =>
    {
        if (args is ["config", "--global", "--", ..])
            _saved = true;
        if (args is ["config", "--global", "--get", ..])
            return new ProcessOutcome(1, string.Empty); // no global name before the save
        return args[0] != "config" || _saved ? new ProcessOutcome(0, "Ana Souza\n") : new ProcessOutcome(1, string.Empty);
    };

    public void Dispose() => _h.Dispose();

    private static async Task WaitFor(Func<bool> done)
    {
        for (var i = 0; i < 300 && !done(); i++)
            await Task.Delay(10);
        Assert.True(done());
    }

    private async Task<ShellViewModel> Opened(Kodemancer.Testing.Repos.FixtureRepo repo)
    {
        var shell = _h.Shell(services: _h.Services with { AskForIdentity = true });
        await shell.OpenPathAsync(repo.Root);
        return shell;
    }

    [Fact]
    public async Task Approve_NoIdentity_FormFirst_CancelStartsNothing_SaysSo()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Opened(repo);
        _h.Runner.Clear();

        shell.Conversation.Approved!("012");
        await WaitFor(() => shell.IsRunIdentityOpen);

        Assert.Equal("identity:start", shell.SceneState);
        Assert.True(shell.IsModalOpen);
        Assert.Equal(IdentityText.CancelNoteStart, shell.RunIdentityForm.CancelNote);
        shell.RunIdentityForm.CancelCommand.Execute(null);

        Assert.False(shell.IsRunIdentityOpen);
        Assert.Equal(IdentityText.NothingStarted, shell.Board.StartLine);
        Assert.DoesNotContain(_h.Runner.Runs, r => r.Args.StartsWith("config --global", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Continue_NoIdentity_SaveWritesThenStarts()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Opened(repo);
        shell.Board.ContinueRun!();
        await WaitFor(() => shell.IsRunIdentityOpen);
        shell.RunIdentityForm.Name = "Ana Souza";
        shell.RunIdentityForm.Email = "ana@invoicer.app";

        await shell.RunIdentityForm.SaveCommand.ExecuteAsync(null);

        Assert.False(shell.IsRunIdentityOpen);
        Assert.Equal(string.Empty, shell.Board.StartLine);
        Assert.Equal(["config --global --get user.name", "config --global -- user.name Ana Souza", "config --global -- user.email ana@invoicer.app"],
            _h.Runner.Runs.Select(r => r.Args).Where(a => a.StartsWith("config --global", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Continue_IdentitySet_NoForm()
    {
        _saved = true;
        using var repo = AppFixtures.Live();
        using var shell = await Opened(repo);

        shell.Board.ContinueRun!();
        await WaitFor(() => _h.Runner.Runs.Count(r => r.Args.StartsWith("config --get", StringComparison.Ordinal)) >= 2);
        await Task.Delay(50);

        Assert.False(shell.IsRunIdentityOpen);
    }

    private async Task<ShellViewModel> Held(Kodemancer.Testing.Repos.FixtureRepo repo)
    {
        var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root }, services: _h.Services with { AskForIdentity = true });
        await shell.InitializeAsync();
        _h.Runner.Clear();
        return shell;
    }

    private bool Written() => _h.Runner.Runs.Any(r => r.Args.StartsWith("config --global -- ", StringComparison.Ordinal));

    /// <summary>M3-33's Approve fix starts the reopened feature's run: the name and email first.</summary>
    [Fact]
    public async Task ApproveFix_NoIdentity_FormFirst_CancelStartsNothing_SaveStarts()
    {
        using var repo = AppFixtures.FinalFailed();
        using var shell = await Held(repo);

        shell.FixPlan.Approved!("012");
        await WaitFor(() => shell.IsRunIdentityOpen);
        shell.RunIdentityForm.CancelCommand.Execute(null);
        Assert.Equal(IdentityText.NothingStarted, shell.Board.StartLine);
        Assert.False(Written());

        shell.FixPlan.Approved!("012");
        await WaitFor(() => shell.IsRunIdentityOpen);
        shell.RunIdentityForm.Name = "Ana Souza";
        shell.RunIdentityForm.Email = "ana@invoicer.app";
        await shell.RunIdentityForm.SaveCommand.ExecuteAsync(null);

        Assert.False(shell.IsRunIdentityOpen);
        Assert.True(Written());
        Assert.Equal(string.Empty, shell.Board.StartLine); // the start ran (a window without a hosted run has nothing to kick)
    }

    /// <summary>M3-33's Check again from Needs you: the name and email first; Cancel says on the Delivery page that nothing ran.</summary>
    [Fact]
    public async Task NeedsYouCheckAgain_NoIdentity_CancelSaysNotStarted_OnDelivery_SaveStartsTheCheck()
    {
        using var repo = AppFixtures.FinalFailed();
        using var shell = await Held(repo);
        var pageBefore = shell.Page;

        shell.Waits.OpenHeld!("012", DecisionPanelViewModel.CheckFinalOption);
        await WaitFor(() => shell.IsRunIdentityOpen);
        Assert.Equal(pageBefore, shell.Page); // nothing ran, no page yet
        shell.RunIdentityForm.CancelCommand.Execute(null);
        await WaitFor(() => shell.Page == ShellPage.Delivery && shell.Finish.CheckOutcome == FinishText.FinalAgainNotStarted);
        Assert.Equal(string.Empty, shell.Finish.CheckCode);
        await shell.Finish.ReloadAsync(); // a reload keeps the line
        await Task.Delay(100);
        Assert.Equal(FinishText.FinalAgainNotStarted, shell.Finish.CheckOutcome);
        Assert.False(Written());

        shell.Waits.OpenHeld!("012", DecisionPanelViewModel.CheckFinalOption);
        await WaitFor(() => shell.IsRunIdentityOpen);
        shell.RunIdentityForm.Name = "Ana Souza";
        shell.RunIdentityForm.Email = "ana@invoicer.app";
        await shell.RunIdentityForm.SaveCommand.ExecuteAsync(null);

        Assert.True(Written());
        // The check was asked for: this window hosts no run, so it is refused, and the page says so in place of the old line.
        await WaitFor(() => shell.Page == ShellPage.Delivery && shell.Finish.CheckOutcome == FinishText.FinalAgainRefused);
    }
}
