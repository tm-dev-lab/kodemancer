using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>M3-10: Needs you in the window: Ctrl+4 and the card, "See what's stuck", the scene words, one count everywhere.</summary>
public sealed class ShellNeedsYouTests : IDisposable
{
    private readonly ShellHarness _h = new();

    /// <summary>M3-10: Ctrl+4 and the navigation's card open the Needs you page on its first item; with no project, the start.</summary>
    [Fact]
    public async Task GoToNeedsYou_OpensThePageOnTheFirstItem_NoProjectIsTheStart()
    {
        using var repo = AppFixtures.Blocked();
        using var shell = _h.Shell(LaunchOptions.Default with { SpendCapUsd = 15.00m });
        shell.GoToNeedsYouCommand.Execute(null);
        Assert.Equal(ShellPage.Start, shell.Page);

        await shell.OpenPathAsync(repo.Root);
        shell.GoToNeedsYouCommand.Execute(null);

        Assert.Equal((ShellPage.NeedsYou, "needs-you:stuck"), (shell.Page, shell.SceneState));
        Assert.Equal("wait:012/T04/rejections", shell.Waits.Page.Key);
        Assert.Equal(shell.NeedsYou.Count, shell.Waits.Count);
    }

    /// <summary>M3-10: the UI scenes' words (Scenes.NeedsYou), proven here: the Board first, then the page on the first item.</summary>
    [Theory]
    [InlineData("invoicer-parked", "board:content", "needs-you:budget")]
    [InlineData("invoicer-needs-scope", "board:content", "needs-you:scope")]
    [InlineData("invoicer-question", "board:content", "needs-you:question")]
    [InlineData("invoicer-weakened", "board:content", "needs-you:weakenedchecks")]
    [InlineData("invoicer-blocked", "board:content", "needs-you:stuck")]
    [InlineData(null, "board:no-feature", "needs-you:empty")]
    public async Task GoToNeedsYou_SceneWords(string? layer, string before, string after)
    {
        var layers = new List<string> { FixtureRepo.SourcePath("tests/fixtures/app/invoicer") };
        if (layer is not null)
            layers.Add(FixtureRepo.SourcePath("tests/fixtures/app/" + layer));
        using var repo = FixtureRepo.Build([.. layers]);
        if (layer is null) // the empty page: the base project's planner questions removed, as the scene does
            File.Delete(Path.Combine(repo.Root, ".kodemancer", "state", "013.planner.json"));
        using var shell = _h.Shell(LaunchOptions.Default with { SpendCapUsd = layer is null or "invoicer-blocked" ? 15.00m : null });
        await shell.OpenPathAsync(repo.Root);
        Assert.Equal(before, shell.SceneState);

        shell.GoToNeedsYouCommand.Execute(null);

        Assert.Equal(after, shell.SceneState);
    }

    /// <summary>M3-10: "See what's stuck" on a stopped feature opens the page on that feature's item.</summary>
    [Fact]
    public async Task SeeWhatsStuck_OpensThePageOnThatFeature()
    {
        using var repo = AppFixtures.Blocked();
        using var shell = _h.Shell(LaunchOptions.Default with { SpendCapUsd = 15.00m });
        await shell.OpenPathAsync(repo.Root);

        shell.Board.OpenNeedsYou!("012");

        Assert.Equal((ShellPage.NeedsYou, "wait:012/T04/rejections"), (shell.Page, shell.Waits.Page.Key));
    }

    /// <summary>Review round 1: the badge, the card's line, the Board header and the rows read one list, so they cannot differ.</summary>
    [Fact]
    public async Task NeedsYou_BadgeCardHeaderAndRows_AreOneList()
    {
        using var repo = AppFixtures.Blocked();
        using var shell = _h.Shell(LaunchOptions.Default with { SpendCapUsd = 15.00m });
        await shell.OpenPathAsync(repo.Root);

        Assert.Equal(1, shell.Waits.Count);
        Assert.Equal((shell.Waits.Count, shell.Waits.Rows.Count), (shell.NeedsYou.Count, shell.Waits.Items.Count));
        Assert.Equal(shell.Waits.NavLines[0].Text, shell.NeedsYou.Text);
        Assert.Contains(NeedsYouList.Count(shell.Waits.Count), shell.Board.Subtitle, StringComparison.Ordinal);
    }

    public void Dispose() => _h.Dispose();
}
