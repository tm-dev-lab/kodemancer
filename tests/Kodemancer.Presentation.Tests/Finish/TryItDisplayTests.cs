using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Delivery.TryIt;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using static Kodemancer.Presentation.Tests.Finish.FinishReaderTests;

namespace Kodemancer.Presentation.Tests.Finish;

/// <summary>M3-22i (gap5 FinalReportTryIt a, b, c): the report's "Try it" from the try-it the final check confirmed.</summary>
public sealed class TryItDisplayTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 10, 17, 0, 0, TimeSpan.Zero);

    internal static readonly TryItPlan Run = new(TryItKind.Run, "Start the shop and open the cart.")
    {
        Steps =
        [
            new TryItStep("Install what it needs", "npm install", null),
            new TryItStep("Run the tests", "npm test", null),
            new TryItStep("Start the shop", "npm start", "Then open the address below."),
        ],
        LookAt = new TryItLookAt("The cart shows the new discount line.", "http://localhost:3000/cart"),
        Source = new TryItSource("README.md", "Getting started"),
    };

    internal static readonly TryItPlan Library = new(TryItKind.Library, "A function that works out the cost.")
    {
        Where = new TryItWhere("src/cost.ts", "costOf", "the function `costOf`"),
        Usage = "const total = costOf(cart);",
        ProofCommand = "npm test",
    };

    internal static readonly TryItPlan Nothing = new(TryItKind.None, "Nothing to run: the retry logic changed.")
    {
        Area = "the sync worker",
        WhyNothing = "It only changes how `retry` waits between tries.",
        ProofCommand = "npm test",
    };

    internal static FinishFacts With(FinishFacts facts, TryItPlan? tryIt, FinalVerificationStatus status = FinalVerificationStatus.Passed,
        string handoff = HandoffCodes.Delivered) => facts with
    {
        Final = new FinalVerificationState(status, "", [], [], At)
        {
            TryIt = tryIt,
            Proofs = [new ProofRun("npm test", 0, false, 1800, "")],
        },
        Handoff = new HandoffState(handoff, "", null, At),
    };

    [Fact]
    public void Section_Run_IsTheNumberedSteps_FromTheReadme()
    {
        using var repo = AppFixtures.FinalPassed();

        var section = TryItDisplay.Section(With(Facts(repo), Run));

        Assert.NotNull(section);
        Assert.True(section.IsRun);
        Assert.Equal(FinishText.TryItFromReadme, section.Caption);
        Assert.Equal([1, 2, 3], section.Steps.Select(s => s.Number));
        Assert.Equal(FinishText.SameTestsPassed, section.Steps[1].Note); // the command the final check ran and passed
        Assert.Equal(string.Empty, section.Steps[0].Note);
        Assert.Equal("Then open the address below.", section.Steps[2].Note);
        Assert.Equal("http://localhost:3000/cart", section.LookAt!.Command);
        Assert.Equal(FinishText.CopyAddress, section.LookAt.CopyName);
        Assert.Equal("From README.md › Getting started", section.SourceLine);
        Assert.Equal(("README.md", "Open README.md"), (section.OpenPath, section.OpenLabel));
    }

    [Fact]
    public void Section_Library_IsWhereAndUsage_AndOpensThePart()
    {
        using var repo = AppFixtures.FinalPassed();

        var section = TryItDisplay.Section(With(Facts(repo), Library));

        Assert.NotNull(section);
        Assert.Equal(FinishText.TryItPart, section.Caption);
        Assert.Empty(section.Steps);
        Assert.Equal(new TextPart("src/cost.ts", TextPartStyle.Code), section.Where[0]);
        Assert.Contains(new TextPart("costOf", TextPartStyle.Code), section.Where);
        Assert.Equal(("const total = costOf(cart);", FinishText.CopyUsage), (section.Usage!.Command, section.Usage.CopyName));
        Assert.Equal((FinishText.RunItsTests, FinishText.CopyTests), (section.Proof!.Title, section.Proof.CopyName));
        Assert.Equal((FinishText.FromDeliveredFiles, "Open cost.ts"), (section.SourceLine, section.OpenLabel));
    }

    [Fact]
    public void Section_Nothing_SaysWhy_AndTheProof()
    {
        using var repo = AppFixtures.FinalPassed();

        var section = TryItDisplay.Section(With(Facts(repo), Nothing));

        Assert.NotNull(section);
        Assert.True(section.IsNothing);
        Assert.Equal(FinishText.TryItChecked, section.Caption);
        Assert.Equal("Nothing to run: an internal change in the sync worker", section.NothingTitle);
        Assert.Contains(new TextPart("retry", TextPartStyle.Code), section.NothingBody);
        Assert.Equal((FinishText.TheProof, FinishText.CopyProof), (section.Proof!.Title, section.Proof.CopyName));
        Assert.Null(section.OpenPath);
    }

    [Theory]
    [InlineData(FinalVerificationStatus.Failed, HandoffCodes.Delivered)]
    [InlineData(FinalVerificationStatus.Passed, "blocked")]
    public void Section_NotPassedOrNotOnTheBranch_IsHidden(FinalVerificationStatus status, string handoff)
    {
        using var repo = AppFixtures.FinalPassed();

        Assert.Null(TryItDisplay.Section(With(Facts(repo), Run, status, handoff)));
    }

    [Fact]
    public void Section_NothingConfirmed_IsHidden_NeverThePlannersText()
    {
        using var repo = AppFixtures.FinalPassed();

        Assert.Null(TryItDisplay.Section(With(Facts(repo), null)));
    }

    [Fact]
    public void Markdown_HasTheCommandsInCodeSpans_AndNothingWithoutASection()
    {
        using var repo = AppFixtures.FinalPassed();

        var md = TryItDisplay.Markdown(TryItDisplay.Section(With(Facts(repo), Run)));

        Assert.StartsWith("## Try it", md, StringComparison.Ordinal);
        Assert.Contains("3. Start the shop: `npm start`", md, StringComparison.Ordinal);
        Assert.Contains("`http://localhost:3000/cart`", md, StringComparison.Ordinal);
        Assert.Equal(string.Empty, TryItDisplay.Markdown(null));
    }

    [Fact]
    public void Report_PutsTryItBeforeWhatYouAskedFor_OnlyWhenThereIsOne()
    {
        using var repo = AppFixtures.FinalPassed();
        var facts = Facts(repo) with { Status = SpecStatus.Completed };

        var (runFacts, noneFacts) = (With(facts, Run), With(facts, null));
        var with = ReportDisplay.Page(runFacts, At);
        var without = ReportDisplay.Page(noneFacts, At);
        var md = ReportDisplay.Markdown(with, runFacts);

        Assert.NotNull(with.TryIt);
        Assert.Null(without.TryIt);
        Assert.True(md.IndexOf("## Try it", StringComparison.Ordinal) is var i && i >= 0, md);
        Assert.True(i < md.IndexOf("What you asked for", StringComparison.Ordinal), md);
        Assert.DoesNotContain("## Try it", ReportDisplay.Markdown(without, noneFacts), StringComparison.Ordinal);
    }

    [Fact]
    public void PlanTryIt_Of_SplitsCode_AndLeadsNothingWithItsWords()
    {
        var run = PlanTryIt.Of(Run with { Summary = "Run `npm start` and open the cart." });
        var nothing = PlanTryIt.Of(Nothing);

        Assert.NotNull(run);
        Assert.Contains(new TextPart("npm start", TextPartStyle.Code), run.Parts);
        Assert.False(run.Nothing);
        Assert.NotNull(nothing);
        Assert.True(nothing.Nothing);
        Assert.Equal(TextPartStyle.Strong, nothing.Parts[0].Style);
        Assert.Single(nothing.Parts, p => p.Text.Contains("Nothing to run", StringComparison.Ordinal));
        Assert.Null(PlanTryIt.Of(null));
    }
}
