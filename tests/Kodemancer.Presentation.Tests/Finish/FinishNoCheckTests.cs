using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Repos;
using static Kodemancer.Presentation.Tests.Finish.FinishReaderTests;

namespace Kodemancer.Presentation.Tests.Finish;

/// <summary>
/// M3-13 review round 2 (F-05): a feature that finished with no final check (no `final` in its state: the plan had no overall
/// goals, or it ran without the check) is said plainly: no rerun stage, no goals tile or "n of n", no "See the final check".
/// </summary>
public sealed class FinishNoCheckTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 17, 0, 0, TimeSpan.Zero);

    private static FixtureRepo NoCheck() => AppFixtures.Final("invoicer-final-none");

    [Fact]
    public void FinalCheck_DeliveredWithoutFinal_SaysNoFinalCheckRan_NeverRerunning_F05()
    {
        using var repo = NoCheck();
        var facts = Facts(repo);

        var page = FinalCheckDisplay.Page(facts, RerunProgress.None);

        Assert.True(facts.NoFinalCheck);
        Assert.False(facts.AtFinalCheck);
        Assert.Equal(FinalCheckStage.None, page.Stage);
        Assert.Equal(("No final check ran", FinishText.NoCheckBody), (page.OutcomeTitle, page.OutcomeBody));
        Assert.Equal(string.Empty, page.Badge);
        Assert.Null(page.Fix);
    }

    [Fact]
    public void FinalCheck_NoOverallGoals_SaysThereIsNothingToCheck_F05()
    {
        using var repo = NoCheck();
        var facts = Facts(repo) with { Goals = [] };

        var page = FinalCheckDisplay.Page(facts, RerunProgress.None);

        Assert.Equal(FinalCheckStage.None, page.Stage);
        Assert.Equal("No final check for this feature", page.OutcomeTitle);
        Assert.StartsWith("The plan has no overall goals", page.OutcomeBody, StringComparison.Ordinal);
    }

    [Fact]
    public void FinalCheck_NoOverallGoals_EveryTaskDelivered_StillNotRunning_F05()
    {
        using var repo = AppFixtures.Final(); // every task delivered, the check due
        var facts = Facts(repo) with { Goals = [] };

        Assert.False(facts.AtFinalCheck);
        Assert.Equal(FinalCheckStage.None, FinalCheckDisplay.StageOf(facts));
    }

    [Fact]
    public void Delivery_DeliveredWithoutFinal_NoGoalsTile_NoSeeTheFinalCheck_SaysSo_F05()
    {
        using var repo = NoCheck();

        var page = DeliveryDisplay.Page(Facts(repo), Now);

        Assert.Equal(DeliveryStage.Delivered, page.Stage);
        Assert.False(page.Proven);
        Assert.True(page.NoFinalCheck); // the App hides "See the final check" on it
        Assert.StartsWith("No final check ran, so the overall goals are not proven. ", page.Lede, StringComparison.Ordinal);
        Assert.Equal([FinishText.TasksFinished, "spent, limit $15.00", FinishText.LeftToDo], page.Tiles.Select(t => t.Caption));
        Assert.Equal(["5 of 5", FinishText.Nothing], new[] { page.Tiles[0].Value, page.Tiles[2].Value });
        Assert.DoesNotContain(page.Tiles, t => t.Caption == FinishText.GoalsMet || t.Value.Contains(" of 3", StringComparison.Ordinal));
    }

    [Fact]
    public void Report_DeliveredWithoutFinal_HeadlineSaysWithoutAFinalCheck_GoalsNotChecked_F05()
    {
        using var repo = NoCheck();
        var facts = Facts(repo);

        var page = ReportDisplay.Page(facts, Now);
        var md = ReportDisplay.Markdown(page, facts);

        Assert.Equal("Export invoices as CSV is finished and on your main branch, without a final check", page.Headline);
        Assert.False(page.AllMet);
        Assert.Equal(3, page.Tiles.Count);
        Assert.Equal(FinishText.FromPlanToDelivery, page.Tiles[^1].Caption);
        Assert.All(page.Goals, g => Assert.Equal(GoalTone.NotChecked, g.Tone));
        Assert.DoesNotContain("[x]", md, StringComparison.Ordinal);
        Assert.DoesNotContain("something missing", page.Headline, StringComparison.Ordinal);
    }

    /// <summary>Review round 2: while Check again's run checks once more, the page shows the rerun and Check again is off.</summary>
    [Fact]
    public void HeldNotChecked_WhileItsRunIsLive_Rerunning_AndCheckAgainIsOff()
    {
        using var repo = AppFixtures.FinalFailed();
        var facts = Facts(repo);
        facts = facts with
        {
            Final = facts.Final! with { Status = Core.Delivery.FinalVerificationStatus.Unavailable },
            Handoff = facts.Handoff! with { Code = Core.Delivery.Runner.HandoffCodes.HeldNotChecked },
        };

        Assert.Equal(FinalCheckStage.NotRun, FinalCheckDisplay.StageOf(facts));
        Assert.True(DeliveryDisplay.Page(facts, Now).CanCheckFinalAgain);

        var running = facts with { Running = true };
        Assert.Equal(FinalCheckStage.Rerunning, FinalCheckDisplay.StageOf(running));
        Assert.False(DeliveryDisplay.Page(running, Now).CanCheckAgain);
    }

    [Fact]
    public void Board_CompletedWithoutFinal_TheLaneOffersNoFinalCheck_NoGoalsPlanNeither_F05()
    {
        using var repo = AppFixtures.Final(); // every task delivered, still in progress: the check is due
        Assert.True(BoardDisplay.Lane(AppFixtures.Read(repo).Active!).AtFinalCheck);

        var spec = repo.PathOf(".kodemancer/specs/012/spec.md");
        var text = File.ReadAllText(spec);
        repo.Write(".kodemancer/specs/012/spec.md", text[..text.IndexOf("## Global Acceptance Criteria", StringComparison.Ordinal)] + "## Global Acceptance Criteria\n");

        Assert.False(BoardDisplay.Lane(AppFixtures.Read(repo).Active!).AtFinalCheck); // no overall goals: the engine skips it
    }
}
