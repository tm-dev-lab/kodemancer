using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using static Kodemancer.Presentation.Tests.Finish.FinishReaderTests;

namespace Kodemancer.Presentation.Tests.Finish;

/// <summary>M3-13: the three pages' words from the facts (main/FinalCheck, main/Handoff, gap2/FinalReport, gap2/StatesB).</summary>
public sealed class FinishDisplayTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 17, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FinalCheck_TasksStillRunning_StartsWhenEveryTaskIsFinished()
    {
        using var repo = AppFixtures.Review();

        var page = FinalCheckDisplay.Page(Facts(repo), RerunProgress.None);

        Assert.Equal(FinalCheckStage.NotYet, page.Stage);
        Assert.Equal(FinishText.StartsWhenFinished, page.OutcomeTitle);
        Assert.Equal("3 of 5 tasks are done. Then Kodemancer runs every test again on the finished work.", page.OutcomeBody);
        Assert.Empty(page.Goals);
    }

    [Fact]
    public void FinalCheck_Due_EveryStepWaits_UntilEventsSayOtherwise()
    {
        using var repo = AppFixtures.Final();
        var facts = Facts(repo);

        var page = FinalCheckDisplay.Page(facts, RerunProgress.None);

        Assert.Equal(FinalCheckStage.Rerunning, page.Stage);
        Assert.Equal(5, page.Rerun.Count);
        Assert.All(page.Rerun, r => Assert.Equal(RowState.Pending, r.State));
        Assert.Equal("0 of 5", page.RerunProgress);
    }

    [Fact]
    public void FinalCheck_LiveEvents_MoveTheSteps_AndTaskEventsAreIgnored()
    {
        using var repo = AppFixtures.Final();
        var facts = Facts(repo);
        var live = RerunProgress.None;
        foreach (var e in new DeliveryEvent[]
        {
            new ProofEntryStarted("012", null, 0, false),
            new ProofEntryFinished("012", null, 0, false, "passed", 0),
            new ProofEntryStarted("012", null, 1, false),
            new ProofEntryFinished("012", "T02", 1, false, "failed", 1), // a task's own proof, not the final check's
        })
            live = live.Apply(e);

        var page = FinalCheckDisplay.Page(facts, live);

        Assert.Equal(RowState.Passed, page.Rerun[0].State);
        Assert.Equal(RowState.Running, page.Rerun[1].State);
        Assert.Equal(RowState.Pending, page.Rerun[4].State);
        Assert.Equal("1 of 5", page.RerunProgress);
        Assert.Same(live, live.Apply(new ReviewVerdictGiven("012", "T01", "APPROVED", [])));
    }

    [Fact]
    public void FinalCheck_AllMet_SaysSo_WithEachGoalsEvidence()
    {
        using var repo = AppFixtures.FinalMet();

        var page = FinalCheckDisplay.Page(Facts(repo), RerunProgress.None);

        Assert.True(page.AllMet);
        Assert.Equal(("3 of 3 goals met", false), (page.Badge, page.BadgeIsError));
        Assert.Equal(FinishText.AllMetTitle, page.OutcomeTitle);
        Assert.Equal("A test compares the CSV with the JSON export.", page.Goals[0].Note);
        Assert.Equal(FinishText.TestsPassedAgain(5), page.TestsLine);
        Assert.All(page.Rerun, r => Assert.Equal(RowState.Passed, r.State));
        Assert.Equal(6, page.Proofs.Count);
        Assert.Equal(("exit 0", "1.8 s"), (page.Proofs[0].Result, page.Proofs[0].Time));
    }

    [Fact]
    public void FinalCheck_FixConfirmedByTheMode_FixingByItself_ConfirmedAutomaticallyBehindDetails()
    {
        using var repo = AppFixtures.FinalFix();

        var page = FinalCheckDisplay.Page(Facts(repo), RerunProgress.None);

        Assert.Equal(FinalCheckStage.Checked, page.Stage);
        Assert.Equal(("1 of 3 goals not met", true), (page.Badge, page.BadgeIsError));
        var fix = Assert.IsType<FixPanel>(page.Fix);
        Assert.Equal((FinishText.FixingByItself, true), (fix.Title, fix.Automatic));
        Assert.Equal(FinishText.ConfirmedAutomatically, fix.ConfirmedWord);
        Assert.Equal("Building · first try", fix.Status);
        Assert.StartsWith("Done when the invoice list's Export button", fix.DoneWhen, StringComparison.Ordinal);
        Assert.Equal("Not met: the button opens the file in a new tab; it is never downloaded.", page.Goals[2].Note);
    }

    [Fact]
    public void FinalCheck_FixProposed_ReadsAsTheRunsOwn_M3_37()
    {
        using var repo = AppFixtures.FinalFixProposed();

        var page = FinalCheckDisplay.Page(Facts(repo), RerunProgress.None);

        var fix = Assert.IsType<FixPanel>(page.Fix);
        // A fix proposed and not confirmed yet (a run stopped in between): the next run confirms and starts it by itself; nothing
        // waits for the person (the Supervised inset left v1).
        Assert.Equal((FinishText.FixingByItself, true, string.Empty, string.Empty), (fix.Title, fix.Automatic, fix.ConfirmedWord, fix.ConfirmedLine));
        Assert.Equal("Starting · first try", fix.Status);
    }

    [Fact]
    public void FinalCheck_SecondFailure_Held_MainNotChanged_StatesB()
    {
        using var repo = AppFixtures.FinalFailed();

        var page = FinalCheckDisplay.Page(Facts(repo), RerunProgress.None);

        Assert.Equal(FinalCheckStage.StillNotMet, page.Stage);
        Assert.Null(page.Fix);
        Assert.Equal("One goal is still not met", page.OutcomeTitle);
        // gap2/StatesB as approved, word for word.
        Assert.Equal("The fix did not solve it, so Kodemancer stopped. Your main branch was not changed; the work is kept.", page.OutcomeBody);
        Assert.Equal(("1 of 3 goals not met", true), (page.Badge, page.BadgeIsError));
    }

    [Fact]
    public void FinalCheck_RerunFailed_GoalsNotChecked_NoCount_TheFailedTestLeads_F01()
    {
        using var repo = AppFixtures.FinalRerunFailed();

        var page = FinalCheckDisplay.Page(Facts(repo), RerunProgress.None);

        Assert.Equal(FinalCheckStage.StillNotMet, page.Stage);
        Assert.All(page.Goals, g => Assert.Equal(GoalTone.NotChecked, g.Tone));
        Assert.All(page.Goals, g => Assert.StartsWith("Not checked: ", g.AutomationName, StringComparison.Ordinal));
        Assert.Equal((FinishText.TestFailedBadge, true), (page.Badge, page.BadgeIsError));
        Assert.DoesNotContain(" of 3", page.GoalsCaption, StringComparison.Ordinal);
        Assert.False(page.AllMet);
        Assert.True(page.TestsFailed);
        Assert.StartsWith("A test failed on the finished work: the tests of", page.TestsLine, StringComparison.Ordinal);
        Assert.Equal(FinishText.StillFailing, page.OutcomeTitle);
        Assert.Contains(page.Proofs, p => p.Failed && p.Result == "exit 2");
    }

    [Fact]
    public void FinalCheck_RerunFailed_StopsAtTheFirstFailure_TheRestIsNotRun()
    {
        using var repo = AppFixtures.FinalRerunFailed();
        var facts = Facts(repo);
        var live = RerunProgress.None;
        foreach (var e in new DeliveryEvent[]
        {
            new ProofEntryStarted("012", null, 0, false),
            new ProofEntryFinished("012", null, 0, false, "failed", 1),
        })
            live = live.Apply(e);
        var rerunning = facts with { Final = null };

        var page = FinalCheckDisplay.Page(rerunning, live);

        Assert.Equal(RowState.Failed, page.Rerun[0].State);
        Assert.All(page.Rerun.Skip(1).Where(r => r.State != RowState.Failed), r => Assert.Equal(RowState.NotRun, r.State));
        Assert.EndsWith(": not run", page.Rerun[^1].AutomationName, StringComparison.Ordinal);
    }

    [Fact]
    public void RerunProgress_CancelledCommand_IsNotFailed()
    {
        var live = RerunProgress.None.Apply(new ProofEntryStarted("012", null, 0, false)).Apply(new ProofEntryFinished("012", null, 0, false, "cancelled", null));

        Assert.Equal(RowState.Pending, live.State(0));
    }

    [Fact]
    public void FixCard_FirstProofFailure_NamesTheTest_NotARawCommandAsAGoal_F01()
    {
        using var repo = AppFixtures.FinalRerunFailed();
        var facts = Facts(repo);
        var proposed = facts with { Status = Core.Delivery.SpecStatus.InProgress, Final = facts.Final! with { Status = Core.Delivery.FinalVerificationStatus.FixProposed, ConfirmedBy = null } };

        var page = FinalCheckDisplay.Page(proposed, RerunProgress.None);

        var fix = Assert.IsType<FixPanel>(page.Fix);
        Assert.Equal(FinishText.FixingByItself, fix.Title); // M3-37: a proposed fix is the run's own, nothing waits for you
        Assert.StartsWith(FinishText.FixWaitsTestFailed, fix.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("npm run typecheck", fix.DoneWhen, StringComparison.Ordinal);
        Assert.StartsWith("Done when the tests of “", fix.DoneWhen, StringComparison.Ordinal);
        Assert.All(page.Goals, g => Assert.Equal(GoalTone.NotChecked, g.Tone));
    }

    [Fact]
    public void Delivery_RerunFailed_TilesSayNotChecked_Held_F01()
    {
        using var repo = AppFixtures.FinalRerunFailed();

        var page = DeliveryDisplay.Page(Facts(repo), Now);

        Assert.Equal(DeliveryStage.Held, page.Stage);
        Assert.Equal((FinishText.NotCheckedWord, FinishText.GoalsNotChecked), (page.Tiles[1].Value, page.Tiles[1].Caption));
        Assert.Equal("Export invoices as CSV is on hold", page.Headline);
        Assert.Equal("It was not added to your main code, because a test failed on the finished work. Nothing was pushed to GitHub or any other server.", page.Lede);
        Assert.False(page.Proven);
        Assert.False(page.CanCheckAgain);
        // M3-33: no command, no folder, no code on a held feature; Plan the fix replaces them.
        Assert.Null(page.Command);
        Assert.Null(page.RunIn);
        Assert.Null(page.Reason);
        Assert.Equal(string.Empty, page.Code);
        Assert.Equal((FinishText.FixWaitsTestFailed, true), (page.Hold!.Title, page.Hold.CanPlanFix));
        Assert.Equal("1 test", page.Tiles[3].Value);
    }

    [Fact]
    public void Report_RerunFailed_NeverMarksAGoalMet_F01()
    {
        using var repo = AppFixtures.FinalRerunFailed();
        var facts = Facts(repo);

        var page = ReportDisplay.Page(facts, Now);
        var md = ReportDisplay.Markdown(page, facts);

        Assert.DoesNotContain("[x]", md, StringComparison.Ordinal);
        Assert.False(page.AllMet);
        Assert.Equal(FinishText.HeldWorth(notChecked: false), page.Worth[0].Text);
        Assert.DoesNotContain(page.Worth, w => w.Text == FinishText.NothingWaiting);
        Assert.Contains(page.Events, e => e.Title == FinishText.HeldEvent);
        Assert.Equal("Export invoices as CSV is finished but not proven; your main branch was not changed", page.Headline);
    }

    [Fact]
    public void Delivery_Delivered_NamesTheBranch_AdvancedLineBehindDetails()
    {
        using var repo = AppFixtures.FinalMet();

        var page = DeliveryDisplay.Page(Facts(repo), Now);

        Assert.Equal(DeliveryStage.Delivered, page.Stage);
        Assert.Equal(("Export invoices as CSV is in your project", true), (page.Headline, page.Proven));
        Assert.Equal("Your project folder already shows the new work.", page.Lede);
        Assert.Equal("Adding it to your project", page.MovingStep);
        Assert.Equal("main advanced to 4d90b6f (fast-forward from 9a1c2e3)", page.AdvancedLine);
        Assert.Equal(["5 of 5", "3 of 3", "Nothing"], page.Tiles.Where((_, i) => i != 2).Select(t => t.Value));
        Assert.Equal("spent, limit $15.00", page.Tiles[2].Caption);
        Assert.Equal(5, page.Commits.Count);
        Assert.Null(page.Reason);
    }

    [Fact]
    public void Delivery_FilesInTheWay_NamesThem_CommandVerbatim_NeverAStash()
    {
        using var repo = AppFixtures.FinalFallback();

        var page = DeliveryDisplay.Page(Facts(repo), Now);

        Assert.Equal(DeliveryStage.LeftAsIs, page.Stage);
        Assert.Equal("Export invoices as CSV is finished", page.Headline);
        Assert.Equal(["web/dist/export.js", "web/dist/index.html"], page.Files);
        Assert.Equal("git switch main; if ($?) { git merge --ff-only kodemancer/012 }", page.Command);
        Assert.Equal("Move these two files out of the project folder, then check again:", page.Reason!.Action);
        Assert.Equal("Code: checkout_files_in_the_way", page.Code);
    }

    [Theory]
    [InlineData(HandoffCodes.FilesInTheWay)]
    [InlineData(HandoffCodes.CheckoutDirty)]
    [InlineData(HandoffCodes.BaseMoved)]
    [InlineData(HandoffCodes.NotFastForward)]
    [InlineData(HandoffCodes.BaseCheckedOut)]
    [InlineData(HandoffCodes.BaseUnknown)]
    [InlineData(HandoffCodes.CheckoutFailed)]
    [InlineData(HandoffCodes.GitFailed)]
    [InlineData(HandoffCodes.HeldNotProven)]
    [InlineData(HandoffCodes.HeldNotChecked)]
    public void HandoffReason_EveryCode_PlainWords_NeverAStash(string code)
    {
        var handoff = new HandoffState(code, "Stash your changes (git stash) and run it again", "git switch main", Now) { InTheWayCount = 3, InTheWay = ["a", "b", "c"] };

        var reason = HandoffText.Reason(handoff, "main");

        var words = string.Join(' ', reason.Title, reason.Body, reason.Action);
        Assert.DoesNotContain("stash", words, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(handoff.Detail, words, StringComparison.Ordinal);
        Assert.NotEmpty(reason.Title);
        // M3-36: no Git words on the main path (the command and the branch stay behind Show details).
        foreach (var jargon in new[] { "commit", "git ", "branch", "merge", "checkout", "fast-forward" })
            Assert.DoesNotContain(jargon, words, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HandoffReason_FilesAppliedOrNoCommand_NeverSaysNothingChanged_F03()
    {
        var moved = new HandoffState(HandoffCodes.BaseMoved, "d", null, Now) { FilesApplied = true };
        var failed = new HandoffState(HandoffCodes.GitFailed, "d", "git switch trunk", Now) { FilesApplied = true };

        var movedReason = HandoffText.Reason(moved, "trunk");
        var failedReason = HandoffText.Reason(failed, "trunk");

        Assert.False(movedReason.Safe);
        Assert.False(failedReason.Safe);
        Assert.DoesNotContain("command in the details", movedReason.Action, StringComparison.Ordinal); // there is none
        Assert.Equal("Your project changed during the final check", movedReason.Title); // M3-35: never the branch name
        Assert.True(HandoffText.Reason(moved with { FilesApplied = false }, "trunk").Safe);
    }

    [Fact]
    public void HandoffReason_OldStateWithoutACount_SaysNoNumber()
    {
        var reason = HandoffText.Reason(new HandoffState(HandoffCodes.FilesInTheWay, "d", null, Now), "main");

        Assert.DoesNotContain("0", reason.Body + reason.Action, StringComparison.Ordinal);
    }

    [Fact]
    public void HandoffReason_ManyFilesInTheWay_SaysHowManyItNames()
    {
        var handoff = new HandoffState(HandoffCodes.FilesInTheWay, "d", null, Now) { InTheWay = [.. Enumerable.Range(0, 20).Select(i => $"f{i}")], InTheWayCount = 31 };

        var reason = HandoffText.Reason(handoff, "main");

        Assert.Equal("Move these 31 files out of the project folder, then check again. The first 20:", reason.Action);
        Assert.StartsWith("31 files in your project folder", reason.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Delivery_NotFinished_NotDeliveredYet()
    {
        using var repo = AppFixtures.Final();

        var page = DeliveryDisplay.Page(Facts(repo), Now);

        Assert.Equal((DeliveryStage.NotYet, FinishText.NotDeliveredYet), (page.Stage, page.Title));
    }

    [Fact]
    public void Delivery_Unpriced_SaysSpendShowsAsZero_M3_27()
    {
        using var repo = AppFixtures.Final("invoicer-final-met", "invoicer-unpriced");

        var page = DeliveryDisplay.Page(Facts(repo), Now);

        Assert.Equal(["One AI model has no price list, so its spend shows as $0"], page.Unpriced); // M3-35: no model name on the main path
        Assert.StartsWith("No price found for ", Assert.Single(page.UnpricedDetails), StringComparison.Ordinal); // review F2: named in details
    }

    [Fact]
    public void Report_Unpriced_SaysSpendShowsAsZero_OnThePageAndInTheFile_M3_27()
    {
        using var repo = AppFixtures.Final("invoicer-final-met", "invoicer-unpriced");
        var facts = Facts(repo);

        var page = ReportDisplay.Page(facts, Now);

        const string line = "One AI model has no price list, so its spend shows as $0";
        Assert.Contains(page.Worth, w => w.Text == line && w.Info);
        Assert.Contains(line, ReportDisplay.Markdown(page, facts), StringComparison.Ordinal);
        // M3-35 review F2: the model is named behind Show details and in the saved file.
        var named = Assert.Single(page.UnpricedDetails);
        Assert.StartsWith("No price found for ", named, StringComparison.Ordinal);
        Assert.Contains("## " + FinishText.NoPriceHeading + "\n\n- " + named, ReportDisplay.Markdown(page, facts), StringComparison.Ordinal);
    }

    [Fact]
    public void Report_Done_HeadlineTilesAndHowItWent()
    {
        using var repo = AppFixtures.FinalMet();

        var page = ReportDisplay.Page(Facts(repo), Now);

        Assert.True(page.Ready);
        Assert.Equal("Export invoices as CSV is done and in your project", page.Headline);
        Assert.Equal(FinishText.ReportBodyProven, page.Lede);
        Assert.Equal(("7 h 30 min", FinishText.FromPlanToDelivery), (page.Tiles[3].Value, page.Tiles[3].Caption));
        Assert.Equal([FinishText.YouApprovedPlan, FinishText.Retried(1), FinishText.DeliveredEvent], page.Events.Select(e => e.Title));
        Assert.Contains(page.Worth, w => w.Text == "There is no test for an account with no invoices.");
        Assert.Equal(FinishText.NothingWaiting, page.Worth[^1].Text);
        Assert.True(page.OfferAutonomous);
    }

    [Fact]
    public void Report_SecondFailure_Held_TheGapIsAnEvent_NothingWaitingIsNotSaid()
    {
        using var repo = AppFixtures.FinalFailed();

        var page = ReportDisplay.Page(Facts(repo), Now);

        var gap = Assert.Single(page.Events, e => e.Title == FinishText.FinalCheckFoundGap);
        Assert.Equal(FinishText.NotFixed, gap.Sub);
        Assert.Equal("Export invoices as CSV is finished but not proven; your main branch was not changed", page.Headline);
        Assert.Contains(page.Worth, w => w.Text.StartsWith("Not proven on the finished work: The invoice list", StringComparison.Ordinal));
        Assert.DoesNotContain(page.Worth, w => w.Text == FinishText.NothingWaiting);
        Assert.DoesNotContain(page.Events, e => e.Title == FinishText.DeliveredEvent);
    }

    [Fact]
    public void Report_LeftAsIs_SaysWhatIsWaiting_F03()
    {
        using var repo = AppFixtures.FinalFallback();

        var page = ReportDisplay.Page(Facts(repo), Now);

        Assert.Equal(FinishText.LeftAsItWasWorth, page.Worth[0].Text);
        Assert.DoesNotContain(page.Worth, w => w.Text == FinishText.NothingWaiting);
    }

    [Fact]
    public void Report_NotFinished_IsNotReady()
    {
        using var repo = AppFixtures.Final();

        Assert.False(ReportDisplay.Page(Facts(repo), Now).Ready);
    }

    [Fact]
    public void Report_Save_WritesMarkdownIntoTheProject()
    {
        using var repo = AppFixtures.FinalMet();
        var facts = Facts(repo);
        var page = ReportDisplay.Page(facts, Now);

        var saved = ReportDisplay.Save(repo.Root, page, facts);

        Assert.True(saved.IsSuccess);
        Assert.Equal(Path.Combine(repo.Root, ".kodemancer", "reports", "012.md"), saved.Value);
        var text = File.ReadAllText(saved.Value);
        Assert.StartsWith("# Export invoices as CSV is done and in your project\n", text, StringComparison.Ordinal);
        Assert.Contains("`npm run typecheck` exit 0, 6.1 s", text, StringComparison.Ordinal);
        Assert.False(File.Exists(saved.Value + ".tmp"));
    }

    [Fact]
    public void Report_SaveWhereAFileBlocksTheFolder_IsCoded()
    {
        using var repo = AppFixtures.FinalMet();
        var facts = Facts(repo);
        File.WriteAllText(Path.Combine(repo.Root, ".kodemancer", "reports"), "in the way");

        var saved = ReportDisplay.Save(repo.Root, ReportDisplay.Page(facts, Now), facts);

        Assert.False(saved.IsSuccess);
        Assert.Equal(FinishCodes.ReportNotSaved, saved.Error.Code);
    }

    [Fact]
    public void Board_LaneAndLastDelivered_M3_13()
    {
        using var due = AppFixtures.Final("invoicer-unpriced");
        using var done = AppFixtures.FinalMet();

        var lane = BoardDisplay.Lane(AppFixtures.Read(due).Active!);
        var snapshot = AppFixtures.Read(done);

        Assert.True(lane.AtFinalCheck);
        Assert.Equal(["One AI model has no price list, so its spend shows as $0"], lane.NoPrice);
        Assert.Equal(["No price found for gpt-5 on openai; spend shows as $0"], lane.NoPriceDetails);
        Assert.StartsWith("Last delivered: Export invoices as CSV · 5 tasks · $", BoardDisplay.LastDelivered(snapshot.LastDelivered!), StringComparison.Ordinal);
        Assert.EndsWith(" · added to your project", BoardDisplay.LastDelivered(snapshot.LastDelivered!), StringComparison.Ordinal); // M3-35: no branch or SHA
        Assert.DoesNotContain("trunk", BoardDisplay.LastDelivered(snapshot.LastDelivered! with { BaseBranch = "trunk" }), StringComparison.Ordinal);
        using var held = AppFixtures.FinalFailed();
        Assert.EndsWith(" · " + FinishText.HeldShort, BoardDisplay.LastDelivered(AppFixtures.Read(held).LastDelivered!), StringComparison.Ordinal);
    }
}
