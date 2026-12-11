using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Tests.Shell;

namespace Kodemancer.Presentation.Tests.Review;

/// <summary>M3-12 in the shell: the page follows the open project, and a Board card opens its own task there.</summary>
public sealed class ShellReviewTests : IDisposable
{
    private readonly ShellHarness _h = new();

    [Fact]
    public async Task OpenProject_ReviewFollowsTheLastDelivered_AndNavigatingShowsIt()
    {
        using var repo = AppFixtures.Review();
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
        await shell.InitializeAsync();

        shell.Navigate(ShellPage.Review);
        await WaitFor(() => shell.SceneState == "review:content");

        Assert.True(shell.Review.IsShown);
        Assert.Equal(new ReviewTarget("012", "T03"), shell.Review.Target);
    }

    [Fact]
    public async Task OpenCard_ShowsItsTaskOnReview()
    {
        using var repo = AppFixtures.ReviewApproved();
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
        await shell.InitializeAsync();

        Assert.True(shell.Board.OpenCard("T04"));

        Assert.Equal(ShellPage.Review, shell.Page);
        Assert.StartsWith("review:", shell.SceneState, StringComparison.Ordinal);
        await WaitFor(() => shell.SceneState == "review:content");
        Assert.Equal(new ReviewTarget("012", "T04"), shell.Review.Target); // pinned: not the last delivered task the page would pick
        Assert.Null(shell.OpenedCard);
    }

    private static async Task WaitFor(Func<bool> done)
    {
        for (var i = 0; i < 300 && !done(); i++)
            await Task.Delay(10);
        Assert.True(done());
    }

    public void Dispose() => _h.Dispose();
}
