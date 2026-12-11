using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Finish;
using Kodemancer.Testing.Repos;
using Kodemancer.Presentation.Tests.Board;
using static Kodemancer.Presentation.Tests.Finish.FinishReaderTests;

namespace Kodemancer.Presentation.Tests.Finish;

/// <summary>M3-33: the held panels' words (gap3/HeldPlanFix frames 1, 2 and 5 as approved) and their variants.</summary>
public sealed class HoldDisplayTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 17, 0, 0, TimeSpan.Zero);

    private const string Goal = "The invoice list's Export button downloads the file from the endpoint.";

    private static FixtureRepo NotChecked()
    {
        var repo = AppFixtures.FinalFailed();
        var state = repo.PathOf(".kodemancer/state/012.json");
        repo.Write(".kodemancer/state/012.json", File.ReadAllText(state).Replace("\"held_not_proven\"", "\"held_not_checked\"", StringComparison.Ordinal));
        return repo;
    }

    [Fact]
    public void Delivery_Held_Frame1_WordForWord_NoCommandNoProven()
    {
        using var repo = AppFixtures.FinalFailed();

        var page = DeliveryDisplay.Page(Facts(repo), Now);
        var hold = page.Hold!;

        Assert.Equal(("Export invoices as CSV is on hold", false, true), (page.Headline, page.Proven, page.IsHeld));
        Assert.Equal("It was not added to your main code, because one goal was not met. Nothing was pushed to GitHub or any other server.", page.Lede);
        Assert.Equal(["6 of 6", "2 of 3", "1 goal"], page.Tiles.Where((_, i) => i != 2).Select(t => t.Value));
        Assert.Equal("spent, limit $15.00", page.Tiles[2].Caption);
        var fix = page.Rows[^1];
        Assert.Equal((FinishText.FixTaskTitle, "finished, but the goal is still not met"), (fix.Title, fix.Note));
        Assert.All(page.Rows.Take(5), r => Assert.False(r.HasNote));
        Assert.Equal("One goal was not met", hold.Title);
        Assert.Equal("Kodemancer adds work to your main code only when every goal you asked for is proven. This one was not, so your main code was not changed.", hold.Body);
        Assert.Equal("The goal that was not met", hold.GoalsHeading);
        var row = Assert.Single(hold.Goals);
        Assert.Equal((Goal, "What the reviewer saw: the button opens the file in a new tab; it is never downloaded."), (row.Goal, row.Saw));
        Assert.Equal("The finished work is kept safe. Nothing in your project folder was changed.", hold.Safe);
        Assert.Equal("Plan the fix opens a conversation where the AI explains what went wrong and proposes a fix.", hold.Lead);
        Assert.Equal(["You and the AI agree on a small fix.", "It is built and every goal is checked again.", "It is added to your main code only once it is proven."], hold.Steps);
        Assert.True(hold.CanPlanFix);
        Assert.False(hold.HasInfo);
        Assert.Null(page.Command);
        Assert.Null(page.RunIn);
        Assert.Equal(string.Empty, page.Code);
        Assert.False(page.IsLeftAsIs); // its own panel, never the fallback card
    }

    [Fact]
    public void Delivery_HeldNotChecked_Frame5_CheckAgainNoPlanTheFix()
    {
        using var repo = NotChecked();

        var page = DeliveryDisplay.Page(Facts(repo), Now);
        var hold = page.Hold!;

        Assert.Equal("It was not added to your main code, because the final check could not run. Nothing was pushed to GitHub or any other server.", page.Lede);
        Assert.Equal(("The check", "left to do"), (page.Tiles[3].Value, page.Tiles[3].Caption));
        Assert.Equal("The final check could not run", hold.Title);
        Assert.Equal("The AI service did not answer, so nobody could check your goals on the finished work. Kodemancer never adds unchecked work to your main code.", hold.Body);
        Assert.Equal("There is nothing to fix yet: no goal was found missing, they were just not checked. Check again runs the final check once more, and the feature is added to your main code if every goal is met.", hold.Info);
        Assert.False(hold.CanPlanFix);
        Assert.False(hold.HasGoals);
        Assert.False(hold.HasSteps);
        Assert.True(page.CanCheckAgain);
        Assert.All(page.Rows, r => Assert.False(r.HasNote));
    }

    [Fact]
    public void FinalCheck_Held_Frame2_WordForWord()
    {
        using var repo = AppFixtures.FinalFailed();

        var page = FinalCheckDisplay.Page(Facts(repo), RerunProgress.None);
        var hold = page.Hold!;

        Assert.Equal(("1 of 3 goals not met", true), (page.Badge, page.BadgeIsError));
        Assert.Contains(page.Goals, g => g.Note == "Not met: the button opens the file in a new tab; it is never downloaded.");
        Assert.Equal("One goal is still not met", hold.Title);
        Assert.Equal("Kodemancer tried one fix on its own, and it did not solve it: the button opens the file in a new tab; it is never downloaded. "
            + "The feature is on hold, and your main code was not changed.", hold.Body);
        Assert.False(hold.HasGoals); // the goals are on the left
        Assert.Equal(HoldDisplay.Steps, hold.Steps);
    }

    [Fact]
    public void HoldFacts_Variants_SeveralGoals_TestFailed_NoFixTried_ApprovedFix()
    {
        IReadOnlyList<GlobalCriterion> goals = [new("G1", "One."), new("G2", "Two.")];
        var criteria = new List<FinalCriterion> { new("G1", "One.", FinalCriterionStatus.NotMet, "x"), new("G2", "Two.", FinalCriterionStatus.NotMet, null) };
        var two = new FinalVerificationState(FinalVerificationStatus.Failed, "d", [], [], Now) { Criteria = criteria };
        var failedTest = new FinalVerificationState(FinalVerificationStatus.Failed, "d", [], [], Now)
        {
            Proofs = [new ProofRun("npm test", 1, false, 10, "boom")],
        };

        var several = HoldFacts.Of(HandoffCodes.HeldNotProven, two, goals, 3, 0)!;
        var test = HoldFacts.Of(HandoffCodes.HeldNotProven, failedTest, goals, 3, 0)!;
        var afterYours = several with { Rounds = 1 };

        Assert.Null(HoldFacts.Of(HandoffCodes.Delivered, two, goals, 3, 0));
        Assert.Equal("Two goals were not met", FinishText.HoldTitle(several));
        Assert.Equal("The goals that were not met", HoldDisplay.Panel(several, HoldPlace.Delivery, "F").GoalsHeading);
        Assert.Equal("Two goals are not met", FinishText.HoldCheckTitle(several)); // no fix was tried: never "still"
        Assert.Equal("The final check found them on the finished work. The feature is on hold, and your main code was not changed.", FinishText.HoldCheckBody(several));
        Assert.Equal("The fix you approved did not solve them. The feature is on hold, and your main code was not changed.", FinishText.HoldCheckBody(afterYours));
        Assert.Equal("Two goals are still not met", FinishText.HoldCheckTitle(afterYours));
        // Review: "on its own" only when the mode confirmed the automatic fix; a person's confirmation reads neutral.
        var byMode = several with { AutoFixFailed = true, FixOnItsOwn = true };
        Assert.StartsWith("Kodemancer tried one fix on its own, and it did not solve them.", FinishText.HoldCheckBody(byMode), StringComparison.Ordinal);
        Assert.StartsWith("One fix was tried after the final check, and it did not solve them.", FinishText.HoldCheckBody(byMode with { FixOnItsOwn = false }),
            StringComparison.Ordinal);
        Assert.True(test.TestFailed);
        Assert.Equal("A test failed on the finished work", FinishText.HoldTitle(test));
        Assert.DoesNotContain("npm test", FinishText.HoldWhy(test), StringComparison.Ordinal); // never the raw command
        Assert.Equal("All 3 tasks are finished, but a test failed when every test ran again on the finished work. Kodemancer did not add the feature to your main code. "
            + "Plan the fix opens a conversation where the AI explains what went wrong and proposes a fix for you to approve.", FinishText.HoldNeedsBody(test));
    }

    [Fact]
    public void Delivery_HeldOnAnotherBaseBranch_StillSaysYourMainCode()
    {
        using var repo = AppFixtures.FinalFailed();
        var state = repo.PathOf(".kodemancer/state/012.json");
        repo.Write(".kodemancer/state/012.json", File.ReadAllText(state).Replace("\"base_branch\": \"main\"", "\"base_branch\": \"trunk\"", StringComparison.Ordinal));

        var page = DeliveryDisplay.Page(Facts(repo), Now);

        Assert.Contains("your main code", page.Lede, StringComparison.Ordinal);
        Assert.DoesNotContain("trunk", page.Lede + page.Headline + page.Hold!.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Delivery_NoLimitSet_SpendTileHasNoLimit()
    {
        using var repo = AppFixtures.FinalFailed();

        var page = DeliveryDisplay.Page(Facts(repo) with { CapUsd = null }, Now);

        Assert.Equal("spent", page.Tiles[2].Caption);
    }
}
