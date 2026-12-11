using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Intake;
using Kodemancer.Presentation.Intake;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Tests.Shell;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Intake;

/// <summary>
/// M3-23 (gap2/IntakeResult): Looks right marks the profile checked with the chosen answer and adds the commands under
/// Settings' own rules; nothing is committed. The profile changes only by asking (owner Q4).
/// </summary>
public sealed class ProfileViewModelTests : IDisposable
{
    private readonly ShellHarness _h = new();

    private async Task<(ShellViewModel Shell, FakeIntake Intake)> Written(FixtureRepo repo, ProjectProfile profile)
    {
        var intake = new FakeIntake { Writes = profile };
        var shell = _h.Shell(services: _h.Services with { Intake = intake });
        await shell.OpenPathAsync(repo.Root);
        var running = shell.Intake.AnalyzeCommand.ExecuteAsync(null);
        intake.End(IntakeEnd.Written);
        await running;
        return (shell, intake);
    }

    private static string Head(FixtureRepo repo)
    {
        using var git = new LibGit2Sharp.Repository(repo.Root);
        return git.Head.Tip.Sha;
    }

    [Fact]
    public async Task LooksRight_SavesTheAnswerAddsTheCommandsAndOpensTheBoard()
    {
        using var repo = AppFixtures.Ledgerly();
        var head = Head(repo);
        var (shell, intake) = await Written(repo, FakeIntake.Profile());
        using var _ = shell;

        shell.Profile.Answer = 1;
        shell.Profile.LooksRightCommand.Execute(null);
        await shell.Intake.Settled;

        var saved = ProfileFormat.Read(new DeliveryPaths(repo.Root)).Value!;
        Assert.True(saved.Reviewed);
        Assert.Null(saved.Question);
        Assert.EndsWith("-> npm", saved.Decided.Single(), StringComparison.Ordinal);
        Assert.Equal(["yarn install --frozen-lockfile", "yarn test", "yarn lint", "git status"], intake.Store.Load().Policy.Allowed);
        Assert.Equal(ShellPage.Board, shell.Page);
        Assert.DoesNotContain("intake", shell.SceneState, StringComparison.Ordinal); // checked: the panel is gone
        Assert.Equal(head, Head(repo)); // nothing is committed by the app
    }

    [Fact]
    public async Task LooksRight_BoxUnchecked_AddsNoCommand()
    {
        using var repo = AppFixtures.Ledgerly();
        var (shell, intake) = await Written(repo, FakeIntake.Profile());
        using var _ = shell;

        var changed = new List<string?>();
        shell.Profile.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.StartsWith("Looks right also lets the AI run", shell.Profile.CommandsTitle, StringComparison.Ordinal);

        shell.Profile.AllowCommands = false;

        // M3-35 review F3: the title follows the (folded) box and says so when it changes.
        Assert.Equal("Looks right does not add the commands; the AI asks before it runs them", shell.Profile.CommandsTitle);
        Assert.Contains(nameof(ProfileViewModel.CommandsTitle), changed);
        shell.Profile.LooksRightCommand.Execute(null);

        Assert.Empty(intake.Store.Load().Policy.Allowed);
        Assert.Equal(ShellPage.Board, shell.Page);
    }

    [Fact]
    public async Task LooksRight_ACommandSettingsRefuses_IsNeitherCountedNorAdded()
    {
        using var repo = AppFixtures.Ledgerly();
        var (shell, intake) = await Written(repo, FakeIntake.Profile("yarn test", "node *"));
        using var _ = shell;

        Assert.Equal(ProfileText.CommandsTitle(1), shell.Profile.CommandsTitle); // LTP-072: an interpreter with a wildcard runs anything
        shell.Profile.LooksRightCommand.Execute(null);

        Assert.Equal(["yarn test"], intake.Store.Load().Policy.Allowed);
        Assert.Equal(ShellPage.Board, shell.Page);
    }

    [Fact]
    public async Task AskForChanges_SendsTheRequestAndShowsTheNewProfile()
    {
        using var repo = AppFixtures.Ledgerly();
        var (shell, intake) = await Written(repo, FakeIntake.Profile());
        using var _ = shell;
        intake.Writes = FakeIntake.Profile() with { Conventions = "Uses yarn workspaces." };

        shell.Profile.OpenChatCommand.Execute(null);
        Assert.Equal("profile:chat", shell.SceneState);
        shell.Profile.ChangeText = "It uses yarn workspaces.";
        var sending = shell.Profile.SendCommand.ExecuteAsync(null);
        Assert.Equal("profile:changing", shell.SceneState);
        intake.End(IntakeEnd.Written);
        await sending;

        Assert.Equal("It uses yarn workspaces.", intake.Runs[^1].Change);
        Assert.Equal("Uses yarn workspaces.", shell.Profile.Profile!.Conventions);
        Assert.Equal(ProfileText.Changed, shell.Profile.ChangeStatus);
        Assert.Equal("profile:chat", shell.SceneState);
    }

    [Fact]
    public async Task Open_UnreadableProfile_SaysSoWithTheCode()
    {
        using var repo = AppFixtures.Ledgerly();
        var (shell, _) = await Written(repo, FakeIntake.Profile());
        using var __ = shell;
        File.WriteAllText(new DeliveryPaths(repo.Root).ProfileFile, "not a profile");

        shell.Profile.Open(repo.Root, "ledgerly");

        Assert.Equal("profile:unreadable", shell.SceneState);
        Assert.StartsWith(IntakeCodes.ProfileUnreadable, shell.Profile.LoadCode, StringComparison.Ordinal);
        Assert.False(shell.Profile.LooksRightCommand.CanExecute(null));
    }

    public void Dispose() => _h.Dispose();
}
