using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-14 review round 1: one plan at a time without losing a request (F-01), approving is not thinking (F-02), an
/// unexpected error never leaves the page stuck (F-03), the approved plan says plainly that building is not started (F-04),
/// and the page has one primary at a time.
/// </summary>
public sealed class ConversationBusyTests : IDisposable
{
    private readonly ConversationRig _rig = new();
    private readonly ShellHarness _h = new(connections: 1);

    private ConversationViewModel Vm => _rig.ViewModel;

    public void Dispose() => _h.Dispose();

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition(), "the condition never held");
    }

    [Fact]
    public async Task Approve_WhileItRuns_IsCheckingThePlanNotThinking()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");
        var hold = new TaskCompletionSource();
        _rig.Planner.ApproveHold = hold;

        var approving = Vm.ApproveCommand.ExecuteAsync(null);
        await WaitUntil(() => _rig.Planner.Approved.Count == 1);

        Assert.True(Vm.IsApproving);
        Assert.False(Vm.IsThinking); // no thinking card, no spend line, no Stop: no AI runs
        Assert.Equal("approving", Vm.Scene);
        Assert.NotEqual("thinking", Vm.Scene);
        Assert.Equal(ConversationText.CheckingPlan, Vm.ApproveReason);
        Assert.Equal(ConversationText.ReplyWhileChecking, Vm.ReplyPlaceholder);
        Assert.True(Vm.IsBusy);
        Assert.False(Vm.CanApprove);
        Assert.False(Vm.CanReply);

        hold.SetResult();
        await approving;

        Assert.False(Vm.IsApproving);
        Assert.False(Vm.IsBusy);
        Assert.Equal(1, _rig.BoardOpened);
    }

    [Fact]
    public async Task Approve_Throws_ThePageRecoversAndSaysSoWithTheCode()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");
        _rig.Planner.ApproveThrow = new InvalidOperationException("broke with key sk-" + "test0123456789abcdef");

        await Vm.ApproveCommand.ExecuteAsync(null);

        Assert.False(Vm.IsApproving);
        Assert.False(Vm.IsBusy);
        Assert.Equal(0, _rig.BoardOpened);
        var panel = Vm.Panel!;
        Assert.Equal((ConversationText.NotApprovedTitle, ConversationText.NotApprovedUnexpectedBody), (panel.Title, panel.Body));
        Assert.Equal(PlannerCallCodes.InternalError, panel.Code);
        Assert.StartsWith("InvalidOperationException: broke with key ", panel.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-" + "test0123456789abcdef", panel.Detail, StringComparison.Ordinal);
        Assert.True(Vm.CanApprove); // approving again is possible
    }

    [Fact]
    public async Task Call_PlannerThrows_ThePageRecoversAndShowsTheError()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");
        _rig.Planner.Throw = new InvalidOperationException("boom");
        Vm.ReplyText = "Split the PDF task.";

        await Vm.SendCommand.ExecuteAsync(null);

        Assert.False(Vm.IsThinking);
        Assert.False(Vm.IsBusy);
        Assert.Equal("failed", Vm.Scene);
        var panel = Vm.Panel!;
        Assert.Equal((ConversationText.UnexpectedTitle, ConversationText.UnexpectedBody, PanelAction.TryAgain), (panel.Title, panel.Body, panel.Action));
        Assert.Equal("internal_error · InvalidOperationException: boom", panel.CodeLine);
        Assert.True(Vm.CanReply);

        _rig.Planner.Throw = null;
        await Vm.ActCommand.ExecuteAsync(null);

        Assert.Equal(2, _rig.Planner.Calls.Count);
        Assert.Null(Vm.Panel);
    }

    [Fact]
    public async Task StartNew_WhileAnotherFeaturesCallHolds_KeepsTheRequestWithContinuePlanning()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");
        var hold = new TaskCompletionSource();
        _rig.Planner.Hold = hold;
        Vm.ReplyText = "Split the PDF task.";
        var sending = Vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => Vm.IsThinking);

        await Vm.StartNewAsync(repo.Root, "016", "Dark theme for PDF invoices.");

        Assert.Equal("016", Vm.SpecId);
        Assert.Equal("Dark theme for PDF invoices.", Vm.Request);
        Assert.Equal((ConversationText.StoppedTitle, PanelAction.Continue), (Vm.Panel!.Title, Vm.Panel.Action));
        Assert.Single(_rig.Planner.Calls);

        _rig.Planner.Hold = null;
        hold.SetResult();
        await sending;
        await Vm.ActCommand.ExecuteAsync(null);

        Assert.Equal(("016", "Dark theme for PDF invoices."), (_rig.Planner.Calls[1].SpecId, _rig.Planner.Calls[1].Request));
    }

    [Fact]
    public void Internal_IsTheCliShapeWithSecretsRedacted()
    {
        var error = PlannerCallCodes.Internal(new ArgumentException("Bearer abcdefghijklmnop"));

        Assert.Equal("internal_error", error.Code);
        Assert.StartsWith("ArgumentException: ", error.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("abcdefghijklmnop", error.Detail, StringComparison.Ordinal);
        Assert.Equal((ConversationText.UnexpectedTitle, ConversationText.UnexpectedBody), ConversationText.Failure(PlannerEnd.Failed, error.Code));
    }

    [Fact]
    public async Task FailedChange_WithAPlanToApprove_ApproveIsTheOnePrimary()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");
        _rig.Planner.Answer = _ => new PlanCallResult(PlannerEnd.Failed, PlannerCodes.PlannerStopped, "429");
        Vm.ReplyText = "Split the PDF task.";

        await Vm.SendCommand.ExecuteAsync(null);

        Assert.Equal(PanelAction.TryAgain, Vm.Panel!.Action);
        Assert.True(Vm.CanApprove);
        Assert.False(Vm.PanelIsPrimary);
    }

    [Fact]
    public async Task FailedFix_PlanWithProblems_ThePanelActionIsThePrimary()
    {
        using var repo = AppFixtures.PlanningProblems();
        await Vm.OpenAsync(repo.Root, "015");
        _rig.Planner.Answer = _ => new PlanCallResult(PlannerEnd.Failed, PlannerCodes.PlannerStopped, "429");

        await Vm.FixProblemsCommand.ExecuteAsync(null);

        Assert.NotNull(Vm.Panel);
        Assert.True(Vm.PanelIsPrimary);
    }

    /// <summary>F-04, F-05: approving saves the plan; the app does not start building yet, and the notes name no command.</summary>
    [Fact]
    public void ApprovedWording_SaysBuildingIsNotStartedWithoutACommand()
    {
        Assert.Equal("Approved feature · saved, building not started yet", ConversationText.ApprovedPaneEyebrow);
        Assert.Equal("Approving saves the plan. Building it from the app comes in a later version.", ConversationText.GuidedNote);
        Assert.Equal("Approving saves the plan. Building it from the app comes in a later version; once started, it runs on its own.",
            ConversationText.AutonomousNote);
        Assert.DoesNotContain("kodemancer", ConversationText.GuidedNote + ConversationText.AutonomousNote, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("015", @"C:\Users\Ana\invoicer", @"kodemancer deliver 015 --repo 'C:\Users\Ana\invoicer'")]
    [InlineData("015", @"C:\My Projects\$app`s", @"kodemancer deliver 015 --repo 'C:\My Projects\$app`s'")]
    [InlineData("011", @"C:\Ana's code\invoicer", @"kodemancer deliver 011 --repo 'C:\Ana''s code\invoicer'")]
    public void DeliverCommand_IsTheCliCommandWithThePathQuotedForPowerShell(string spec, string root, string expected) =>
        Assert.Equal(expected, ConversationText.DeliverCommand(spec, root));

    [Fact]
    public async Task ApprovedPlan_OffersTheDeliverCommandBehindShowDetails()
    {
        using var repo = AppFixtures.Base();

        await Vm.OpenAsync(repo.Root, "011");

        Assert.True(Vm.IsApproved);
        Assert.Equal(ConversationText.DeliverCommand("011", repo.Root), Vm.DeliverCommand);

        await Vm.OpenAsync(repo.Root, "013");
        Assert.Equal(string.Empty, Vm.DeliverCommand);
    }

    /// <summary>Review round 2 notes: another feature's call holds; Approve and the actions are off with the reason.</summary>
    [Fact]
    public async Task AnotherFeaturesCallHolds_ApproveAndTheActionsAreOffWithTheReason()
    {
        using var repo = AppFixtures.Planning();
        var hold = new TaskCompletionSource();
        _rig.Planner.Hold = hold;
        var starting = Vm.StartNewAsync(repo.Root, "016", "Dark theme for PDF invoices.");
        await WaitUntil(() => Vm.IsThinking);

        await Vm.OpenAsync(repo.Root, "015");

        Assert.False(Vm.IsThinking);
        Assert.False(Vm.CanApprove);
        Assert.Equal(ConversationText.WaitsForOtherPlan, Vm.ApproveReason);
        Assert.False(Vm.ActCommand.CanExecute(null));
        Assert.False(Vm.FixProblemsCommand.CanExecute(null));
        Assert.Equal(ConversationText.WaitsForOtherPlan, Vm.ActReason);

        hold.SetResult();
        await starting;
        await Vm.RefreshAsync();

        Assert.True(Vm.CanApprove);
        Assert.Equal(string.Empty, Vm.ApproveReason);
        Assert.True(Vm.ActCommand.CanExecute(null));
        Assert.Equal(string.Empty, Vm.ActReason);
    }

    [Fact]
    public async Task OwnCallFails_ThePanelsActionIsOnWithoutAReason()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");
        _rig.Planner.Answer = _ => new PlanCallResult(PlannerEnd.Failed, PlannerCodes.PlannerStopped, "429");
        Vm.ReplyText = "Split the PDF task.";

        await Vm.SendCommand.ExecuteAsync(null);

        Assert.NotNull(Vm.Panel);
        Assert.True(Vm.ActCommand.CanExecute(null));
        Assert.Equal(string.Empty, Vm.ActReason);
        Assert.Equal(string.Empty, Vm.ApproveReason);
    }

    private async Task<(ShellViewModel Shell, FakePlanner Planner)> OpenShell(Testing.Repos.FixtureRepo repo)
    {
        var planner = new FakePlanner();
        var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root, SpendCapUsd = 15.00m }, services: _h.Services with { Planner = planner });
        await shell.InitializeAsync();
        return (shell, planner);
    }

    [Fact]
    public async Task NewFeature_WhileThePlannerHolds_StartIsOffWithTheReasonAndTheTextStays()
    {
        using var repo = AppFixtures.Planning();
        var (shell, planner) = await OpenShell(repo);
        using var _ = shell;
        var hold = new TaskCompletionSource();
        planner.Hold = hold;
        shell.Board.OpenRow("015");
        await WaitUntil(() => shell.SceneState == "conversation:plan");
        shell.Conversation.ReplyText = "Split the PDF task.";
        var sending = shell.Conversation.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => shell.Conversation.IsThinking);

        shell.Conversation.NewFeatureCommand.Execute(null);
        shell.NewFeature.Text = "Dark theme for PDF invoices.";

        Assert.True(shell.NewFeature.IsOpen);
        Assert.True(shell.NewFeature.PlannerBusy);
        Assert.True(shell.NewFeature.ShowBusy);
        Assert.False(shell.NewFeature.StartPlanningCommand.CanExecute(null));
        await shell.NewFeature.StartPlanningCommand.ExecuteAsync(null); // Ctrl+Enter checks CanExecute; even so, nothing is lost
        Assert.Equal("Dark theme for PDF invoices.", shell.NewFeature.Text);
        Assert.True(shell.NewFeature.IsOpen);
        Assert.Single(planner.Calls);

        hold.SetResult();
        await sending;
        await WaitUntil(() => !shell.NewFeature.PlannerBusy);

        Assert.True(shell.NewFeature.StartPlanningCommand.CanExecute(null));
        Assert.False(shell.NewFeature.ShowBusy);
    }

    [Fact]
    public async Task PlanThis_WhileThePlannerHolds_IsOffWithTheReasonAndStaysOnTheBoard()
    {
        using var repo = AppFixtures.Planning();
        var (shell, planner) = await OpenShell(repo);
        using var _ = shell;
        var hold = new TaskCompletionSource();
        planner.Hold = hold;
        shell.Board.OpenRow("015");
        await WaitUntil(() => shell.SceneState == "conversation:plan");
        shell.Conversation.ReplyText = "Split the PDF task.";
        var sending = shell.Conversation.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => shell.Conversation.IsThinking);
        shell.Navigate(ShellPage.Board);

        Assert.Equal(ConversationText.PlanThisBusy, shell.Board.PlanBlocked);
        Assert.All(shell.Board.Ideas, i => Assert.False(i.CanPlan));
        shell.Board.PlanIdeaRow("014");
        Assert.Equal(ShellPage.Board, shell.Page);
        Assert.Single(planner.Calls);

        hold.SetResult();
        await sending;
        await WaitUntil(() => shell.Board.PlanBlocked.Length == 0);

        Assert.All(shell.Board.Ideas, i => Assert.True(i.CanPlan));
    }

    [Fact]
    public async Task PlanThis_NoAiService_IsOffWithTheReason()
    {
        using var repo = AppFixtures.Base();
        _h.Connections.Value = 0;
        var (shell, planner) = await OpenShell(repo);
        using var _ = shell;
        shell.Navigate(ShellPage.Board);

        Assert.Equal(ConversationText.PlanThisNeedsService, shell.Board.PlanBlocked);
        Assert.Contains(shell.Board.Ideas, i => i.SpecId == "014" && !i.CanPlan);
        shell.Board.PlanIdeaRow("014");
        Assert.Equal(ShellPage.Board, shell.Page);
        Assert.Empty(planner.Calls);

        _h.Connections.Value = 1; // set up in Settings, then back to the Board
        shell.Navigate(ShellPage.Settings);
        shell.Navigate(ShellPage.Board);

        Assert.Equal(string.Empty, shell.Board.PlanBlocked);
        Assert.Contains(shell.Board.Ideas, i => i.SpecId == "014" && i.CanPlan);
    }
}
