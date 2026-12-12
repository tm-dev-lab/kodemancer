using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Delivery.Setup;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-22d (gap4): the Ready cards (number, order, proof), the "Decided alone" rows, the stopped lane with its title-bar chip, the
/// plan's own-answer choice and the copy fix, as the Board, the title bar and Conversation draw them.
/// </summary>
public sealed class Gap4ScreensTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 14, 5, 0, TimeSpan.Zero);

    private static TaskCard Card(BoardColumn column = BoardColumn.Ready) =>
        new("T03", "Add the cart: add, remove and change how many of each part", column, CardBadge.None, DeliveryTaskStatus.Todo, null,
            0, 0, null, null, 0m, null, null, null)
        {
            Number = 3,
            After = [2],
            ProofName = "the cart test",
            FirstProof = "npm test -- cart",
        };

    [Fact]
    public void Card_Ready_NumberOrderAndProof_M3_22d()
    {
        var card = BoardDisplay.Card(Card(), 2);

        Assert.Equal((CardSize.Full, "3", "After task 2", "Proof: the cart test"), (card.Size, card.Number, card.Corner, card.Proof));
        Assert.Equal("Add the cart: add, remove and change how many of each part · Ready · After task 2 · Proof: the cart test", card.AutomationName);
    }

    [Theory]
    [InlineData("the cart test", "npm test", "Proof: the cart test")]
    [InlineData(null, "npm test -- cart", "Proof: npm test -- cart")]
    [InlineData(null, null, null)]
    public void Proof_NameElseTheFirstProofLine_M3_22d(string? name, string? first, string? expected) =>
        Assert.Equal(expected, BoardText.Proof(name, first));

    [Fact]
    public void Card_Started_TryTakesTheCornerFromTheOrder_M3_22d()
    {
        var card = BoardDisplay.Card(Card(BoardColumn.Building) with { Attempt = 1, Usd = 0.02m }, 2);

        Assert.Equal(("First try", "$0.02"), (card.Corner, card.Spend));
    }

    [Fact]
    public void DecidedAlone_AutonomousWithPassedSetup_SetupRowFirstThenDecisionsInTime_M3_22d()
    {
        var card = Card(BoardColumn.Building) with
        {
            Setup = ["npm ci"],
            LastSetup = new SetupResult(SetupStatus.Passed, "npm ci", 0, null, null, T0),
            Decisions =
            [
                AloneDecision.Of(DecisionKind.QuestionAnswered, AutonomyCodes.MostCarefulOption, T0.AddMinutes(9),
                    ["Turn strict checks off?", CarefulAnswer.ChosenPrefix + "keep TypeScript's strict checks on", CarefulAnswer.NotTakenPrefix + "turn the strict checks off"]),
                AloneDecision.Of(DecisionKind.CommandDenied, "denied", T0.AddMinutes(3), ["Remove-Item dist -Recurse"]),
            ],
        };

        var rows = DecidedAloneDisplay.Rows(card, autonomous: true, TimeZoneInfo.Utc);

        Assert.Equal([DecisionIcon.Setup, DecisionIcon.Refused, DecisionIcon.Question], rows.Select(r => r.Icon));
        Assert.Equal(("Ran the setup:", "npm ci", "The project's setup from the plan, before the tests · 14:05"), (rows[0].Lead, rows[0].Command, rows[0].Sub));
        Assert.Equal(("A command was not allowed:", "Remove-Item dist -Recurse"), (rows[1].Lead, rows[1].Command));
        Assert.Equal("Answered the AI's question with the most careful option: keep TypeScript's strict checks on", rows[2].Lead);
        Assert.Equal("The other option was “turn the strict checks off” · 14:14", rows[2].Sub);
        var shown = BoardDisplay.Card(card, 2, autonomous: true, zone: TimeZoneInfo.Utc);
        Assert.Equal(("Decided alone · 3", "Decided alone 3 times: show what was decided", 3), (shown.DecidedAlone, shown.DecidedAloneOpen, shown.Decisions.Count));
        Assert.Equal("Task 3 · Add the cart: add, remove and change how many of each part", shown.DecisionsTask);
        Assert.True(shown.HasDecisions);
        Assert.False(BoardDisplay.Card(Card(BoardColumn.Building), 2, autonomous: true, zone: TimeZoneInfo.Utc).HasDecisions);
    }

    [Fact]
    public void DecidedAlone_GuidedOrSetupNotPassed_NoSetupRow_M3_22d()
    {
        var card = Card() with { Setup = ["npm ci"], LastSetup = new SetupResult(SetupStatus.Failed, "npm ci", 1, null, null, T0) };

        Assert.Empty(DecidedAloneDisplay.Rows(card, autonomous: true, TimeZoneInfo.Utc));
        Assert.Empty(DecidedAloneDisplay.Rows(card with { LastSetup = card.LastSetup! with { Status = SetupStatus.Passed } }, autonomous: false, TimeZoneInfo.Utc));
    }

    private static (ProjectView View, ProjectSnapshot Snapshot) StoppedAlone(Kodemancer.Testing.Repos.FixtureRepo repo, bool answered = false, string code = "rejections")
    {
        var snapshot = AppFixtures.Read(repo, AppFixtures.Options(null, false));
        var parked = snapshot.Parked[0];
        var only = snapshot with
        {
            Active = null,
            Parked = [parked with { Wait = null, Answered = answered, Park = parked.Park with { Code = code, TaskId = "T03" } }],
        };
        return (new ProjectView("invoicer", repo.Root, ProjectPhase.Ready, only, null), only);
    }

    [Fact]
    public void StoppedLane_NoOtherFeature_KeepsItsLaneReadOnly_M3_22d()
    {
        using var repo = AppFixtures.Parked();
        var (view, _) = StoppedAlone(repo);
        var board = new BoardHostViewModel(new FakeLauncher(), () => { });
        board.Apply(view, skeleton: false, ShellHarness.Now);

        var lane = board.Lane.Display;
        Assert.True(lane.Stopped);
        Assert.False(board.ShowNoFeature);
        Assert.False(board.IsAutonomous);
        Assert.Equal(("Stopped on its own: task 3 is still stuck after the AI rewrote it", RunningTone.Stuck, "the work so far is kept"),
            (lane.Running, lane.RunningTone, lane.StoppedNote));
        Assert.All(lane.Cards.Where(c => c.Column == (int)BoardColumn.Ready), c => Assert.True(c.Dimmed));
        Assert.Empty(board.Parked); // the lane and its row are never both drawn
        Assert.Equal(("See what's stuck", true), (board.StoppedActionText, board.HasStoppedAction));
        Assert.Equal("A feature that stops on its own keeps its place above; approved plans go on in order.", board.QueueCaption);
    }

    [Fact]
    public void StoppedLane_TitleChipSaysStoppedNeedsYou_M3_22d()
    {
        using var repo = AppFixtures.Parked();
        var (view, _) = StoppedAlone(repo);

        var chip = TitleChip.For(view);

        Assert.Equal((ChipKind.Error, "Stopped · needs you", (double?)null), (chip.Kind, chip.Text, chip.Fraction));
    }

    [Fact]
    public void RecentProjectRow_StoppedAlone_StatusSaysSoNotNoActiveFeature_M3_22d()
    {
        using var repo = AppFixtures.Parked();

        Assert.Equal(("Stopped · needs you", RecentStatusTone.Attention), RecentProjectRow.StatusOf(StoppedAlone(repo).Snapshot));
        Assert.Equal(("Stopped · goes on next", RecentStatusTone.Plain), RecentProjectRow.StatusOf(StoppedAlone(repo, answered: true).Snapshot));
    }

    [Theory]
    [InlineData(DecisionKind.ScopeRequested, new[] { "needs_scope", "docs/api.md", "src/a.ts" }, DecisionIcon.Files,
        "The AI asked to change files beyond the task's plan:", "docs/api.md, src/a.ts", "It went on; the reviewer judges those files · 14:05")]
    [InlineData(DecisionKind.ScopeAccepted, new[] { "docs/api.md" }, DecisionIcon.Files,
        "Kept changes beyond the task's plan:", "docs/api.md", "The reviewer approved them · 14:05")]
    [InlineData(DecisionKind.TaskRewritten, new string[0], DecisionIcon.Rewrite, "Rewrote the stuck task once", null, "It got one more try · 14:05")]
    [InlineData(DecisionKind.WeakenedChecksRejected, new string[0], DecisionIcon.Checks,
        "Turned down work that weakened the tests", null, "The AI redid it; the weaker version never reached your project · 14:05")]
    [InlineData(DecisionKind.QuestionAnswered, new[] { "Which file?" }, DecisionIcon.Question,
        "Answered the AI's question: Which file?", null, "It gave no options, so the AI took the path that changes the least · 14:05")]
    public void DecidedAlone_OtherKinds_PlainWordsAndTheTime_M3_22d(DecisionKind kind, string[] details, DecisionIcon icon, string lead,
        string? command, string sub)
    {
        var row = DecidedAloneDisplay.Row(new AloneDecision(kind, "code", T0, details), TimeZoneInfo.Utc);

        Assert.Equal((icon, lead, command, sub), (row.Icon, row.Lead, row.Command, row.Sub));
    }

    [Fact]
    public void StoppedLane_Answered_GoesOnNext_M3_22d()
    {
        using var repo = AppFixtures.Parked();
        var (view, snapshot) = StoppedAlone(repo, answered: true);

        Assert.Equal((ChipKind.Paused, "Stopped · goes on next"), (TitleChip.For(view).Kind, TitleChip.For(view).Text));
        Assert.Null(StoppedLaneDisplay.Lane(snapshot.Parked[0]).StoppedNote);
    }

    [Fact]
    public void StoppedLane_ByItsLimit_SaysSoAndRaises_M3_22d()
    {
        using var repo = AppFixtures.Parked();
        var (view, _) = StoppedAlone(repo, code: "spec_budget");
        var board = new BoardHostViewModel(new FakeLauncher(), () => { });
        board.Apply(view, skeleton: false, ShellHarness.Now);

        Assert.Equal(("Stopped by its $15.00 spending limit", RunningTone.Waiting), (board.Lane.Display.Running, board.Lane.Display.RunningTone));
        Assert.True(board.StoppedActionRaises);
    }

    [Fact]
    public void StoppedLane_SomethingActive_StaysARow_M3_22d()
    {
        using var repo = AppFixtures.Parked();
        var snapshot = AppFixtures.Read(repo, AppFixtures.Options(null, false));

        Assert.Null(StoppedLaneDisplay.Pick(snapshot.Active, snapshot.Parked));
    }

    [Fact]
    public void Lists_BothEmpty_SideBySide_M3_22d()
    {
        using var repo = AppFixtures.Parked();
        var (view, _) = StoppedAlone(repo);
        var board = new BoardHostViewModel(new FakeLauncher(), () => { });
        board.Apply(view, skeleton: false, ShellHarness.Now);

        Assert.Equal(!board.HasQueue && !board.HasIdeas, board.ListsSideBySide);
    }

    [Fact]
    public void StoppedFixture_ReadThroughTheReader_LaneChipAndStuckPanel_M3_22d()
    {
        using var repo = AppFixtures.Stopped();
        var snapshot = AppFixtures.Read(repo, AppFixtures.Options(null, false));
        var view = new ProjectView("invoicer", repo.Root, ProjectPhase.Ready, snapshot, null);

        Assert.Null(snapshot.Active);
        Assert.Empty(snapshot.Problems);
        var lane = StoppedLaneDisplay.Lane(Assert.Single(snapshot.Parked), TimeZoneInfo.Utc);
        Assert.Equal("Stopped on its own: task 3 is still stuck after the AI rewrote it", lane.Running);
        var t03 = lane.Cards.Single(c => c.Key == "T03");
        Assert.Equal(("Decided alone · 3", CardTone.Stuck), (t03.DecidedAlone, t03.Tone));
        Assert.Equal((ChipKind.Error, "Stopped · needs you"), (TitleChip.For(view).Kind, TitleChip.For(view).Text));

        var item = NeedsYouList.Build(snapshot, []).Single(i => i.Kind == WaitKind.Stuck);
        var panel = new DecisionPanelViewModel(item, repo.Root, (_, _, _, _, _, _) => null, new FakeLauncher());
        Assert.Equal("Its tests did not pass. It tried 4 times and the AI rewrote the task once.", panel.Body);
        Assert.Equal("Where it failed · the tests, on try 4", panel.Stuck!.FailedHeading);
        Assert.Equal("The app answered: stop and wait, the most careful option.", panel.Stuck.Took);
        Assert.Contains("Try 4 · Deep · Haiku 5.5 · high effort", panel.Details);
        Assert.Contains("The AI rewrote the task once, after try 3.", panel.Details);
        Assert.EndsWith(Path.Combine(".kodemancer", "logs", "012", "T03"), panel.Facts!.LogFolder, StringComparison.Ordinal);
    }

    [Fact]
    public void NoFeatureBody_CopyFix_WhatDoneMeans_M3_22d() =>
        Assert.Contains("proposes the feature: what Done means, the tasks in order and the proof of each.", ShellText.NoFeatureBody, StringComparison.Ordinal);

    private static PlanQuestion Question() =>
        new("q1", "Where are orders kept?", [new PlanOption("a", "A file"), new PlanOption("b", "A database")], "a", "Simplest to start.");

    [Fact]
    public void OwnAnswer_PickedAndWritten_IsTheAnswerWithNoOptionOrNote_M3_22d()
    {
        var changes = 0;
        var q = new QuestionViewModel("015", Question(), 1, 1, null, () => changes++);
        q.Options[0].IsChosen = true;
        q.Note = "a note";

        q.OwnChosen = true;
        Assert.Null(q.Answer); // nothing written yet: Send stays off
        Assert.Null(q.Chosen);
        Assert.Equal((false, true), (q.ShowNote, q.ShowOwnBox));
        q.Own = "  Keep them in SQLite  ";

        Assert.Equal(PlanAnswer.Written("q1", "Keep them in SQLite"), q.Answer);
        Assert.Equal((string.Empty, (string?)null), (q.Answer!.OptionId, q.Answer.Note));
        Assert.True(changes >= 2);
        Assert.Equal("Other: write your own answer", q.OtherText);
    }

    [Fact]
    public void OwnAnswer_ChoosingAnOptionAfterwards_ClearsOther_M3_22d()
    {
        var q = new QuestionViewModel("015", Question(), 1, 1, null, () => { }) { OwnChosen = true, Own = "mine" };

        q.Options[1].IsChosen = true;

        Assert.False(q.OwnChosen);
        Assert.Equal(new PlanAnswer("q1", "b", null), q.Answer);
    }

    [Fact]
    public void OwnAnswer_Answered_ShowsYourAnswer_M3_22d()
    {
        var q = new QuestionViewModel("015", Question(), 1, 1, PlanAnswer.Written("q1", "Keep them in SQLite"), () => { });

        Assert.Equal((true, "Keep them in SQLite", false, false), (q.HasOwnAnswer, q.Own, q.ShowOwnBox, q.ShowNote));
    }
}
