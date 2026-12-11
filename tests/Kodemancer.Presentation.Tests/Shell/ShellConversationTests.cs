using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-14 in the shell: the Board's Open and "Plan this" lead to Conversation on that feature, New feature opens its flyout
/// on the Board, the harness's scene words, and the Conversation follows the project. No planner is wired here
/// (<see cref="NoPlanner"/>): a call says no AI service is ready.
/// </summary>
public sealed class ShellConversationTests : IDisposable
{
    private readonly ShellHarness _h = new(connections: 1);

    public void Dispose() => _h.Dispose();

    private async Task<ShellViewModel> Open(Testing.Repos.FixtureRepo repo)
    {
        var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root, SpendCapUsd = 15.00m });
        await shell.InitializeAsync();
        return shell;
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition(), "the condition never held");
    }

    [Fact]
    public async Task OpenRow_ShowsThatFeaturesQuestionsInConversation()
    {
        using var repo = AppFixtures.Planning();
        using var shell = await Open(repo);

        shell.Board.OpenRow("013");
        // The scene word, not State alone: the update sets State before the questions, and the load ends on another thread.
        await WaitUntil(() => shell.Conversation.SpecId == "013" && shell.SceneState == "conversation:questions");

        Assert.Equal(ShellPage.Conversation, shell.Page);
        Assert.Equal(ConversationState.Content, shell.Conversation.State);
    }

    [Fact]
    public async Task OpenRow_CheckedPlan_IsThePlanScene()
    {
        using var repo = AppFixtures.Planning();
        using var shell = await Open(repo);
        Assert.Contains(shell.Board.Queue, q => q.SpecId == "015" && q.OpenName == "Open Monthly statement for each customer"); // the UI scene presses it

        shell.Board.OpenRow("015");
        await WaitUntil(() => shell.Conversation.SpecId == "015" && shell.SceneState == "conversation:plan");

        Assert.Equal(5, shell.Conversation.Pane!.Tasks.Count);
    }

    [Fact]
    public async Task PlanIdea_WithoutAPlanner_SaysNoServiceIsReady()
    {
        using var repo = AppFixtures.Base();
        using var shell = await Open(repo);

        shell.Board.PlanIdeaRow("014");
        // The test dispatcher runs inline on pool threads, so wait for the settled state rather than the first panel.
        await WaitUntil(() => shell.Conversation.Panel?.Title == ConversationText.NoServiceReadyTitle && shell.SceneState == "conversation:failed");

        Assert.Equal(ShellPage.Conversation, shell.Page);
    }

    [Fact]
    public async Task NewFeature_OpensTheFlyoutOnTheBoardAndLeavingTheBoardClosesIt()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        shell.Navigate(ShellPage.Conversation);

        shell.Conversation.NewFeatureCommand.Execute(null);

        Assert.Equal(ShellPage.Board, shell.Page);
        Assert.True(shell.NewFeature.IsOpen);
        Assert.True(shell.NewFeature.SomethingRuns);
        Assert.Equal("board:new-feature", shell.SceneState);

        shell.Navigate(ShellPage.Settings);
        Assert.False(shell.NewFeature.IsOpen);
    }

    [Fact]
    public async Task Conversation_FollowsTheProjectAndEmptiesWhenItCloses()
    {
        using var repo = AppFixtures.Planning();
        using var shell = await Open(repo);
        await WaitUntil(() => shell.Conversation.State == ConversationState.Content);
        Assert.NotNull(shell.Conversation.SpecId);

        shell.CloseProject();

        Assert.Equal(ConversationState.Empty, shell.Conversation.State);
        Assert.False(shell.NewFeature.IsOpen);
    }
}
