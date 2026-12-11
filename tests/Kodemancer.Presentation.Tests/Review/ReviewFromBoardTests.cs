using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Tests.Shell;

namespace Kodemancer.Presentation.Tests.Review;

/// <summary>M3-12: a lane card opens its task in Review only when the page has something to show for it.</summary>
public sealed class ReviewFromBoardTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 14, 20, 0, TimeSpan.Zero);

    [Fact]
    public void OpenCard_DeliveredOrWaitingCard_OpensItsTask_OthersDoNot()
    {
        using var repo = AppFixtures.ReviewSupervised();
        var project = new ProjectView("invoicer", repo.Root, ProjectPhase.Ready, AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false)), null);
        var board = new BoardHostViewModel(new FakeLauncher(), () => { });
        var opened = new List<ReviewTarget>();
        board.OpenReview = opened.Add;
        board.Apply(project, skeleton: false, Now);

        Assert.False(board.ShowNoFeature); // the UI scenes wait for board:content before opening Review

        Assert.True(board.Lane.Cards.Single(c => c.Key == "T03").Display.Reviewable);
        Assert.True(board.Lane.Cards.Single(c => c.Key == "T04").Display.Reviewable);
        Assert.False(board.Lane.Cards.Single(c => c.Key == "T05").Display.Reviewable);

        Assert.True(board.OpenCard("T04"));
        Assert.False(board.OpenCard("T05"));
        Assert.False(board.OpenCard("T99"));
        Assert.Equal([new ReviewTarget("012", "T04")], opened);
    }
}
