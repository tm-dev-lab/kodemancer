using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-14 on Linux: the Conversation page's view model on the fixtures (Main, PlannerStates, StatesA) with a fake planner.
/// Everything shown is read back from disk; the planner's calls are recorded, never sent to a model.
/// </summary>
public sealed class ConversationViewModelTests
{
    private readonly ConversationRig _rig = new();

    private ConversationViewModel Vm => _rig.ViewModel;

    [Fact]
    public void New_NoProject_IsEmpty()
    {
        Assert.Equal(ConversationState.Empty, Vm.State);
        Assert.Equal("empty", Vm.Scene);
        Assert.False(Vm.CanReply);
    }

    [Fact]
    public async Task Open_QuestionsWaiting_ShowsThemAndSendAnswersWaitsForEveryChoice()
    {
        using var repo = AppFixtures.Base();

        await Vm.OpenAsync(repo.Root, "013");

        Assert.Equal(ConversationState.Content, Vm.State);
        Assert.Equal("questions", Vm.Scene);
        Assert.Equal("Multi-currency totals", Vm.Request);
        Assert.Equal("Two questions before I write the plan.", Vm.Intro);
        Assert.Equal(["Question 1 of 2", "Question 2 of 2"], Vm.Questions.Select(q => q.Heading));
        var first = Vm.Questions[0];
        Assert.Equal("Why the AI recommends it: The invoice keeps the rate it was issued with.", first.Why);
        Assert.Equal([false, true], first.Options.Select(o => o.IsRecommended));
        Assert.All(first.Options, o => Assert.True(o.IsOpen));
        Assert.Equal("The rate stored on each invoice, Recommended", first.Options[1].Name);
        Assert.Equal(ConversationText.ChooseEach, Vm.AnswersHint);
        Assert.False(Vm.SendAnswersCommand.CanExecute(null));
        Assert.False(Vm.CanReply);
        Assert.Equal(ConversationText.ReplyWhileQuestions, Vm.ReplyPlaceholder);
        Assert.Null(Vm.Pane);
    }

    [Fact]
    public async Task SendAnswers_EveryQuestionChosen_SendsTheChoicesWithTheirNotes()
    {
        using var repo = AppFixtures.Base();
        await Vm.OpenAsync(repo.Root, "013");

        Vm.Questions[0].Options[1].IsChosen = true;
        Vm.Questions[1].Options[0].IsChosen = true;
        Vm.Questions[1].Note = "  Euro accounts first.  ";
        Vm.Questions[0].Options[0].IsChosen = true; // a second pick replaces the first

        Assert.Equal(string.Empty, Vm.AnswersHint);
        Assert.False(Vm.Questions[0].Options[1].IsChosen);
        Assert.True(Vm.SendAnswersCommand.CanExecute(null));
        await Vm.SendAnswersCommand.ExecuteAsync(null);

        var call = Assert.Single(_rig.Planner.Calls);
        Assert.Equal("013", call.SpecId);
        Assert.Equal([new PlanAnswer("Q1", "a"), new PlanAnswer("Q2", "a", "Euro accounts first.")], call.Answers);
        Assert.Null(call.Change);
    }

    [Fact]
    public async Task Open_CheckedPlan_ShowsThePlanReadyToApprove()
    {
        using var repo = AppFixtures.Planning();

        await Vm.OpenAsync(repo.Root, "015");

        Assert.Equal("plan", Vm.Scene);
        Assert.Equal("Monthly statement for each customer", Vm.Title);
        Assert.Equal(ConversationText.PlanningEyebrow, Vm.Eyebrow);
        Assert.StartsWith("Customers need a monthly statement", Vm.Request, StringComparison.Ordinal);
        Assert.Equal(["Question 1 of 2 · answered", "Question 2 of 2 · answered"], Vm.Questions.Select(q => q.Heading));
        Assert.All(Vm.Questions.SelectMany(q => q.Options), o => Assert.False(o.IsOpen));
        Assert.Equal(["Q1:a", "Q2:a"], Vm.Questions.Select(q => q.Id + ":" + q.Chosen!.Id));
        Assert.Equal([false, true], Vm.Questions.Select(q => q.HasNote));
        Assert.Equal("Send from billing@ so replies reach the billing team.", Vm.Questions[1].Note);
        Assert.Equal("The plan is on the right: 5 tasks.", Vm.PlanLine);
        Assert.Equal("Planning has cost $0.93 so far", Vm.PlanningCost);
        Assert.True(Vm.CanApprove);
        Assert.True(Vm.ApproveCommand.CanExecute(null));
        Assert.Equal(string.Empty, Vm.ApproveReason);
        Assert.True(Vm.CanReply);
        Assert.Null(Vm.Panel);
        var pane = Vm.Pane!;
        Assert.Equal(ConversationText.ProposedEyebrow, pane.Eyebrow);
        Assert.Equal(3, pane.Goals.Count);
        Assert.Equal(["1", "2", "3", "4", "5"], pane.Tasks.Select(t => t.Number));
        Assert.Equal(["Starts first", "After task 1", "After task 2", "After task 2", "After tasks 3 and 4"], pane.Tasks.Select(t => t.After));
        Assert.Equal(ConversationText.NoLimit, pane.Limit);
        Assert.Equal("pdf-layout (for the builder, new)", pane.KnowHow);
        Assert.False(pane.HasErrors);
    }

    [Fact]
    public async Task Open_PlanWithProblems_ListsThemAndApproveWaits()
    {
        using var repo = AppFixtures.PlanningProblems();

        await Vm.OpenAsync(repo.Root, "015");

        Assert.Equal("problems", Vm.Scene);
        Assert.False(Vm.CanApprove);
        Assert.False(Vm.ApproveCommand.CanExecute(null));
        Assert.Equal("Fix the two problems first", Vm.ApproveReason);
        Assert.Equal("Two things to fix before you can approve", Vm.ProblemsTitle);
        Assert.Equal(string.Empty, Vm.PlanLine);
        var pane = Vm.Pane!;
        Assert.Equal(ConversationText.ProblemsEyebrow, pane.Eyebrow);
        Assert.Contains(pane.Errors, e => e.Code == PlanCodes.DependencyCycle && e.Text.Contains("wait for each other", StringComparison.Ordinal));
        Assert.Contains(pane.Errors, e => e.Code == PlanCodes.ProofShellOperator && e.Text.StartsWith("Task 3: one check runs two commands", StringComparison.Ordinal));
        Assert.Contains(pane.Warnings, w => w.Text == "Nothing checks goal 3: The customer page has a Statement button that downloads the latest statement.");
        Assert.All(pane.Errors.Concat(pane.Warnings), i => Assert.Contains(i.Code, i.CodeLine, StringComparison.Ordinal));
    }

    [Fact]
    public async Task FixProblems_SendsANewTurnWithoutWords()
    {
        using var repo = AppFixtures.PlanningProblems();
        await Vm.OpenAsync(repo.Root, "015");

        await Vm.FixProblemsCommand.ExecuteAsync(null);

        var call = Assert.Single(_rig.Planner.Calls);
        Assert.Equal((null, null, null), (call.Request, call.Answers, call.Change));
    }

    [Fact]
    public async Task Send_AChange_GoesToThePlannerAndTheBoxEmpties()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");

        Vm.ReplyText = "  Make the email its own feature.  ";
        Assert.True(Vm.SendCommand.CanExecute(null));
        await Vm.SendCommand.ExecuteAsync(null);

        Assert.Equal("Make the email its own feature.", Assert.Single(_rig.Planner.Calls).Change);
        Assert.Equal(string.Empty, Vm.ReplyText);
    }

    [Fact]
    public async Task Send_EmptyBox_IsOff()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");

        Vm.ReplyText = "   ";

        Assert.False(Vm.SendCommand.CanExecute(null));
    }

    [Fact]
    public async Task AskForChanges_OnlyAsksTheViewForTheReplyBox()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");
        var asked = 0;
        Vm.ReplyRequested += () => asked++;

        Vm.AskForChangesCommand.Execute(null);

        Assert.Equal(1, asked);
        Assert.Empty(_rig.Planner.Calls);
    }

    [Fact]
    public async Task Approve_Accepted_OpensTheBoard()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");

        await Vm.ApproveCommand.ExecuteAsync(null);

        Assert.Equal(["015"], _rig.Planner.Approved);
        Assert.Equal(1, _rig.BoardOpened);
        Assert.Null(Vm.Panel);
    }

    [Fact]
    public async Task Approve_Refused_SaysSoWithTheCodeAndStays()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");
        _rig.Planner.Approval = new ApproveOutcome(new PresentationError(PlanCodes.DependencyCycle, "T02 -> T03 -> T02"));

        await Vm.ApproveCommand.ExecuteAsync(null);

        Assert.Equal(0, _rig.BoardOpened);
        Assert.Equal(ConversationText.NotApprovedTitle, Vm.Panel!.Title);
        Assert.Equal("dependency_cycle · T02 -> T03 -> T02", Vm.Panel.CodeLine);
    }

    [Fact]
    public async Task Call_FailsForWantOfAService_ShowsThePanelAndOffersAnotherService()
    {
        using var repo = AppFixtures.PlanningProblems();
        await Vm.OpenAsync(repo.Root, "015");
        _rig.Planner.Answer = _ => new PlanCallResult(PlannerEnd.Failed, PlannerCodes.PlannerUnavailable, "no connection for the deep tier");

        await Vm.FixProblemsCommand.ExecuteAsync(null);

        Assert.Equal("failed", Vm.Scene);
        var panel = Vm.Panel!;
        Assert.Equal((ConversationText.NoServiceReadyTitle, PanelAction.TryAgain, true, true), (panel.Title, panel.Action, panel.IsError, panel.OffersService));
        Assert.Equal("planner_unavailable · no connection for the deep tier", panel.CodeLine);

        _rig.Planner.Answer = _ => new PlanCallResult(PlannerEnd.Planned, "planned", null);
        await Vm.ActCommand.ExecuteAsync(null);

        Assert.Equal(2, _rig.Planner.Calls.Count);
        Assert.Null(Vm.Panel);
    }

    [Fact]
    public async Task Thinking_ShowsTheCardAndStopEndsTheCallKeepingEverything()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");
        _rig.Planner.Hold = new TaskCompletionSource();
        Vm.ReplyText = "Split the PDF task.";

        var sending = Vm.SendCommand.ExecuteAsync(null);

        Assert.True(Vm.IsThinking);
        Assert.Equal("thinking", Vm.Scene);
        Assert.True(Vm.IsBusy);
        Assert.False(Vm.CanReply);
        Assert.False(Vm.CanApprove);
        Assert.Equal(ConversationText.ReplyWhileThinking, Vm.ReplyPlaceholder);
        Assert.Equal("$0.93 spent so far", Vm.ThinkingSpend);

        Vm.StopCommand.Execute(null);
        await sending;

        Assert.False(Vm.IsThinking);
        // M3-22c: the plan on disk is untouched and still ready, so no "Planning stopped before the plan was ready" beside it.
        Assert.Null(Vm.Panel);
        Assert.True(Vm.CanApprove);
        Assert.Equal(5, Vm.Pane!.Tasks.Count);
    }

    [Fact]
    public async Task OneCallAtATime_ASecondSendWhileThinkingIsDropped()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");
        var hold = new TaskCompletionSource();
        _rig.Planner.Hold = hold;
        Vm.ReplyText = "First.";
        var first = Vm.SendCommand.ExecuteAsync(null);

        await Vm.FixProblemsCommand.ExecuteAsync(null);
        hold.SetResult();
        await first;

        Assert.Single(_rig.Planner.Calls);
    }

    [Fact]
    public async Task StartNew_ShowsTheRequestOnItsIdAndRunsThePlanner()
    {
        using var repo = AppFixtures.Planning();
        _rig.Planner.Hold = new TaskCompletionSource();

        var starting = Vm.StartNewAsync(repo.Root, "016", "  Dark theme for PDF invoices.\nKeep light as the default.  ");
        await WaitUntil(() => Vm.IsThinking && _rig.Planner.Calls.Count == 1);

        Assert.Equal("016", Vm.SpecId);
        Assert.Equal("Dark theme for PDF invoices.\nKeep light as the default.", Vm.Request);
        Assert.Equal("Dark theme for PDF invoices.", Vm.Title);
        var call = Assert.Single(_rig.Planner.Calls);
        Assert.Equal(("016", "Dark theme for PDF invoices.\nKeep light as the default."), (call.SpecId, call.Request));
        Assert.Equal("thinking", Vm.Scene);

        _rig.Planner.Hold.SetResult();
        await starting;
    }

    [Fact]
    public async Task StartNew_RequestNeverSaved_TryAgainSendsItAgain()
    {
        using var repo = AppFixtures.Planning();
        _rig.Planner.Answer = _ => new PlanCallResult(PlannerEnd.Failed, PlanService.NoCommits, null);

        await Vm.StartNewAsync(repo.Root, "016", "Dark theme for PDF invoices.");

        Assert.Equal(ConversationText.NoCommitsTitle, Vm.Panel!.Title);
        Assert.Equal("Dark theme for PDF invoices.", Vm.Request);
        await Vm.ActCommand.ExecuteAsync(null);

        Assert.Equal("Dark theme for PDF invoices.", _rig.Planner.Calls[1].Request);
    }

    [Fact]
    public async Task PlanIdea_TurnsTheIdeaIntoADraftAndRunsThePlannerOnIt()
    {
        using var repo = AppFixtures.Base();

        await Vm.PlanIdeaAsync(repo.Root, "014");

        var call = Assert.Single(_rig.Planner.Calls);
        Assert.Equal(("014", null), (call.SpecId, call.Request));
        Assert.False(File.Exists(new DeliveryPaths(repo.Root).SpecFile("014"))); // the idea is now a draft being planned
        Assert.Equal("Dark theme for PDF invoices", Vm.Request);
    }

    [Fact]
    public async Task PlanIdea_NeverFlashesPlanningStoppedBeforeItsFirstCall()
    {
        using var repo = AppFixtures.Base();
        var hold = new TaskCompletionSource();
        _rig.Planner.Hold = hold;
        var panels = new List<string>();
        Vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ConversationViewModel.Panel) && Vm.Panel is { } p)
                panels.Add(p.Title);
        };

        var planning = Vm.PlanIdeaAsync(repo.Root, "014");
        await WaitUntil(() => Vm.IsThinking && _rig.Planner.Calls.Count == 1);
        var beforeTheCall = panels.ToList();
        hold.SetResult();
        await planning;

        Assert.DoesNotContain(ConversationText.StoppedTitle, beforeTheCall);
    }

    [Fact]
    public async Task Open_PlanFileGone_SaysTheConversationIsKeptAndOffersToPlanAgain()
    {
        using var repo = AppFixtures.Planning();
        File.Delete(new DeliveryPaths(repo.Root).SpecFile("015"));

        await Vm.OpenAsync(repo.Root, "015");

        Assert.Equal("missing", Vm.Scene);
        Assert.Equal((ConversationText.MissingTitle, PanelAction.PlanAgain), (Vm.Panel!.Title, Vm.Panel.Action));
        Assert.Equal(2, Vm.Questions.Count); // the conversation is still here
    }

    [Fact]
    public async Task Open_PlannerFileDamaged_IsUnreadableAndOpensTheFolder()
    {
        using var repo = AppFixtures.Planning();
        var paths = new DeliveryPaths(repo.Root);
        File.WriteAllText(Path.Combine(paths.StateDir, "015.planner.json"), "{ not json");

        await Vm.OpenAsync(repo.Root, "015");

        Assert.Equal(ConversationState.Unreadable, Vm.State);
        Assert.Equal("unreadable", Vm.Scene);
        Assert.NotNull(Vm.ReadProblem);
        await Vm.ActCommand.ExecuteAsync(null);
        Assert.Equal([paths.StateDir], _rig.Launcher.Opened);
        Assert.Empty(_rig.Planner.Calls);
    }

    [Fact]
    public async Task NoService_PlanningWaitsAndNothingIsLocked()
    {
        var rig = new ConversationRig(connections: 0);
        using var repo = AppFixtures.Planning();

        await rig.ViewModel.OpenAsync(repo.Root, "015");

        Assert.True(rig.ViewModel.NeedsService);
        Assert.False(rig.ViewModel.CanReply);
        Assert.Equal(ConversationText.ReplyNeedsService, rig.ViewModel.ReplyPlaceholder);
        Assert.NotNull(rig.ViewModel.Pane); // the plan is still shown
        rig.ViewModel.OpenSettingsCommand.Execute(null);
        Assert.Equal(1, rig.SettingsOpened);
    }

    [Fact]
    public async Task OpenTaskFiles_OpensTheTasksFolder()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");

        Vm.OpenTaskFilesCommand.Execute(null);

        Assert.Equal([new DeliveryPaths(repo.Root).TasksDir("015")], _rig.Launcher.Opened);
    }

    [Fact]
    public async Task Details_AreClosedOnOpenAndToggle()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");

        Assert.False(Vm.ShowDetails);
        Vm.ToggleDetailsCommand.Execute(null);
        Assert.True(Vm.ShowDetails);
        Vm.ToggleCodesCommand.Execute(null);
        Assert.True(Vm.ShowCodes);

        await Vm.OpenAsync(repo.Root, "013");
        Assert.False(Vm.ShowDetails);
        Assert.False(Vm.ShowCodes);
    }

    [Fact]
    public async Task Autonomous_OpensTheConsentAndGuidedWithdrawsIt()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");

        await Vm.ChooseAutonomousCommand.ExecuteAsync(null);

        Assert.True(Vm.Consent.IsOpen);
        Assert.Equal("autonomous-consent", Vm.Scene);
        Assert.False(Vm.IsAutonomous); // nothing changes until the consent is accepted
        Vm.Consent.Cancel();

        var paths = new DeliveryPaths(repo.Root);
        Assert.True(AutonomyConsents.Record(paths, new AutonomyConsent(ConsentScope.Feature, "015", "Ana", ShellHarness.Now, 12m)).IsSuccess);
        await Vm.RefreshAsync();
        Assert.True(Vm.IsAutonomous);
        Assert.Equal("$12.00", Vm.Pane!.Limit);

        await Vm.ChooseGuidedCommand.ExecuteAsync(null);

        Assert.False(Vm.IsAutonomous);
        Assert.Null(AutonomyConsents.ForFeature(paths, "015"));
    }

    [Fact]
    public async Task Follow_PicksTheFirstFeatureBeingPlannedAndClearsWhenTheProjectCloses()
    {
        using var repo = AppFixtures.Planning();
        var snapshot = AppFixtures.Read(repo);
        var expected = snapshot.Queue.First(q => q.Status is Kodemancer.Presentation.Board.QueueStatus.Planning or Kodemancer.Presentation.Board.QueueStatus.AwaitingApproval).SpecId;

        Vm.Follow(repo.Root, snapshot);
        await WaitUntil(() => Vm.State == ConversationState.Content);

        Assert.Equal(expected, Vm.SpecId);

        Vm.Follow(null, null);
        Assert.Equal(ConversationState.Empty, Vm.State);
        Assert.Null(Vm.SpecId);
    }

    [Fact]
    public async Task Follow_ProjectOpening_ShowsLoading()
    {
        using var repo = AppFixtures.Planning();

        Vm.Follow(repo.Root, null, opening: true, skeleton: true);

        Assert.Equal(ConversationState.Loading, Vm.State);
        Assert.Equal("loading", Vm.Scene);
        await Task.CompletedTask;
    }

    [Theory]
    [InlineData("A short request", "A short request")]
    [InlineData("  First line\nsecond line", "First line")]
    public void FirstLine_TakesTheFirstLine(string text, string expected) => Assert.Equal(expected, ConversationViewModel.FirstLine(text));

    [Fact]
    public void FirstLine_LongLine_EndsWithAnEllipsisWithin80()
    {
        var line = ConversationViewModel.FirstLine(new string('a', 200));

        Assert.Equal(80, line.Length);
        Assert.EndsWith("…", line, StringComparison.Ordinal);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition(), "the condition never held");
    }
}
