using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-11: the host-setup page in the window: it opens from its Needs-you panel and from a stopped feature's row, the scene words
/// the UI harness waits on, and a pass that starts what can run. The check is a fake (no command runs).
/// </summary>
public sealed class ShellHostSetupTests : IDisposable
{
    private readonly ShellHarness _h = new();
    private readonly List<string> _checked = [];

    private ShellViewModel Shell(Func<DeliveryError?>? result = null) => _h.Shell(LaunchOptions.Default, services: _h.Services with
    {
        CheckSetup = (_, spec, task, _) =>
        {
            _checked.Add(spec + "/" + task);
            return Task.FromResult(result?.Invoke());
        },
    });

    [Theory]
    [InlineData(null, "host-setup:waiting")]
    [InlineData("several", "host-setup:waiting")]
    [InlineData("failing", "host-setup:still-failing")]
    public async Task NeedsYouPanel_SetUpYourComputer_OpensThePage(string? over, string scene)
    {
        using var repo = AppFixtures.HostSetup(over);
        using var shell = Shell();
        await shell.OpenPathAsync(repo.Root);
        Assert.Equal("board:content", shell.SceneState); // the UI scenes start here (Scenes.HostSetup)
        shell.GoToNeedsYouCommand.Execute(null);
        Assert.Equal("needs-you:hostsetup", shell.SceneState);

        shell.Waits.Page.Decision!.PrimaryActionCommand.Execute(null);

        Assert.Equal((ShellPage.HostSetup, scene), (shell.Page, shell.SceneState));
        Assert.Equal("wait:012/T03/host_setup", shell.HostSetup!.Key);
    }

    [Fact]
    public async Task StoppedRow_SetUpYourComputer_OpensThePageOfThatFeature()
    {
        using var repo = AppFixtures.HostSetup();
        using var shell = Shell();
        await shell.OpenPathAsync(repo.Root);

        shell.Board.OpenHostSetup!("012");

        Assert.Equal((ShellPage.HostSetup, "012"), (shell.Page, shell.HostSetup!.SpecId));
    }

    [Fact]
    public async Task OpenHostSetup_AnotherKind_ChangesNothing_AndThePageNeedsAStep()
    {
        using var repo = AppFixtures.Blocked();
        using var shell = Shell();
        await shell.OpenPathAsync(repo.Root);

        shell.OpenHostSetup("wait:012/T04/rejections");

        Assert.Null(shell.HostSetup);
        Assert.False(shell.CanNavigate(ShellPage.HostSetup));
        Assert.NotEqual(ShellPage.HostSetup, shell.Page);
    }

    [Fact]
    public async Task SetupDone_Passes_SceneIsDone_AndBackLeavesForTheBoard()
    {
        using var repo = AppFixtures.HostSetup();
        using var shell = Shell();
        await shell.OpenPathAsync(repo.Root);
        shell.Board.OpenHostSetup!("012");

        await shell.HostSetup!.SetupDoneCommand.ExecuteAsync(null);

        Assert.Equal(["012/T03"], _checked);
        Assert.Equal("host-setup:done", shell.SceneState);

        shell.HostSetup.GoBackCommand.Execute(null);

        Assert.Equal(ShellPage.Board, shell.Page);
    }

    [Fact]
    public async Task CloseProject_DropsThePage()
    {
        using var repo = AppFixtures.HostSetup();
        using var shell = Shell();
        await shell.OpenPathAsync(repo.Root);
        shell.Board.OpenHostSetup!("012");

        shell.CloseProject();

        Assert.Null(shell.HostSetup);
    }

    public void Dispose() => _h.Dispose();
}
