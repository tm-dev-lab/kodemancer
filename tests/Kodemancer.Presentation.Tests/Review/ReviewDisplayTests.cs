using System.Text.RegularExpressions;
using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Review;

/// <summary>M3-12: the words of main/Review from the fixtures' facts, and the plain-words rule on the page's main path.</summary>
public sealed partial class ReviewDisplayTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 14, 20, 0, TimeSpan.Zero);

    private static string? Labs(string model) => model.StartsWith("gpt", StringComparison.Ordinal) ? "openai"
        : model.StartsWith("claude", StringComparison.Ordinal) ? "anthropic" : null;

    [Fact]
    public void Page_DeliveredOnTheSecondTry_ReadsAsDrawn()
    {
        using var repo = AppFixtures.Review();
        var page = ReviewDisplay.Page(ReviewReaderTests.Facts(repo, new ReviewTarget("012", "T03")), Labs, Now);

        Assert.Equal("Export invoices as CSV › Task 3 of 5", page.Crumb);
        Assert.Equal(ReviewText.AddedByItself, page.Badge);
        Assert.Equal("A second AI approved this on the second try", page.Verdict);
        Assert.Equal("The first try was turned down. The reviewer found: “Memory grew with the size of the account: every row was read before the file was written.” "
            + "One note, not blocking: “There is no test for an account with no invoices.”", page.VerdictBody);
        Assert.Equal(ReviewText.ProvenDelivered, page.ProofBadge);
        Assert.Equal(["Kodemancer ran the tests itself: 2 checks passed.", ReviewText.SameCode], page.Checks.Select(c => c.Text));
        Assert.All(page.Checks, c => Assert.Equal(ReviewTone.Success, c.Tone));
        Assert.Equal(2, page.Commands.Count);
        Assert.Equal(ReviewText.NoOutput, page.Commands[1].Output);
        Assert.Equal(["Try 1", "Try 2"], page.Attempts.Select(a => a.Name));
        Assert.Equal([ReviewText.TurnedDownWord, ReviewText.ApprovedWord], page.Attempts.Select(a => a.Result)); // a fixed finding: the first was turned down
        Assert.Equal("2 tries", page.Tries);
        Assert.Equal("$1.71", page.Cost);
        Assert.Equal(ReviewText.SameCommit, page.SameCommit);
        Assert.False(page.Supervised);
        Assert.NotEmpty(page.DeliveredLine);
        Assert.All(page.Proven, p => Assert.True(p.Met));
    }

    [Fact]
    public void Page_WaitingForAcceptance_IsSupervised_AndCopiesTheReviewedCommit()
    {
        using var repo = AppFixtures.ReviewSupervised();
        var facts = ReviewReaderTests.Facts(repo, new ReviewTarget("012", "T04"));
        var page = ReviewDisplay.Page(facts, Labs, Now);

        Assert.True(page.Supervised);
        Assert.Equal(ReviewText.WaitsForYou, page.Badge);
        Assert.Equal(ReviewText.ProvenWaiting, page.ProofBadge);
        Assert.Equal(ReviewText.TestsPassedNoCount, page.Checks[0].Text);
        Assert.Equal(ReviewText.ResultsAfterDelivery, page.CommandsNote);
        Assert.Equal(string.Empty, page.DeliveredLine);
        Assert.Equal(facts.ReviewedSha, page.CopyableCommit);
    }

    [Fact]
    public void Page_TestedIsNotReviewed_SaysSoInRed()
    {
        using var repo = AppFixtures.ReviewSupervised();
        var facts = ReviewReaderTests.Facts(repo, new ReviewTarget("012", "T04"));
        facts = facts with { State = facts.State with { TestedSha = new string('a', 40) } };

        var page = ReviewDisplay.Page(facts, Labs, Now);

        Assert.Contains(page.Checks, c => c.Text == ReviewText.DifferentCode && c.Tone == ReviewTone.Error);
        Assert.Equal(string.Empty, page.SameCommit);
    }

    [Fact]
    public void Page_DeliveredWithoutReceipt_SaysTheResultsCannotBeShown()
    {
        using var repo = AppFixtures.Review();
        var page = ReviewDisplay.Page(ReviewReaderTests.Facts(repo, new ReviewTarget("012", "T01")), Labs, Now);

        Assert.Equal(ReviewText.NoReceipt, page.Checks[0].Text);
        Assert.Equal(ReviewTone.Muted, page.Checks[0].Tone);
    }

    [Theory]
    [InlineData("T03", false)]
    [InlineData("T01", false)]
    [InlineData("T04", true)]
    public void MainPath_HasNoIdsModelsTiersOrTokens(string task, bool supervised)
    {
        // "Simple first frames": models, tries, commits and commands sit behind Show details; the first frame is plain words.
        using var repo = supervised ? AppFixtures.ReviewSupervised() : AppFixtures.Review();
        var page = ReviewDisplay.Page(ReviewReaderTests.Facts(repo, new ReviewTarget("012", task)), Labs, Now);

        var words = new[] { page.Crumb, page.Title, page.Badge, page.Verdict, page.VerdictBody, page.ProofBadge, page.Tries, page.Cost }
            .Concat(page.Proven.SelectMany(p => new[] { p.Text, p.Evidence }))
            .Concat(page.Checks.Select(c => c.Text));
        foreach (var text in words)
            Assert.False(Engine().IsMatch(text), $"{task}: \"{text}\" shows an engine term");
    }

    [Theory]
    [InlineData(1, "A second AI approved this on the first try")]
    [InlineData(3, "A second AI approved this on the third try")]
    [InlineData(7, "A second AI approved this after 7 tries")]
    public void Verdict_NamesTheTry(int tries, string expected) => Assert.Equal(expected, ReviewText.Verdict(tries));

    [Fact]
    public void Counts_UseTheMinusSign() => Assert.Equal("3 files · +84 −21", ReviewText.Counts(3, 84, 21));

    [Fact]
    public void Page_EarlierTryWithoutAFixedFinding_IsNotCalledTurnedDown()
    {
        using var repo = AppFixtures.Review();
        var facts = ReviewReaderTests.Facts(repo, new ReviewTarget("012", "T03"));

        // Two tries, but no finding the reviewer raised was fixed: the first try ended another way (its tests failed).
        var page = ReviewDisplay.Page(facts with { State = facts.State with { Findings = [] } }, Labs, Now);

        Assert.DoesNotContain("turned down", page.VerdictBody, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ReviewText.ReplacedWord, page.Attempts[0].Result);
    }

    [Fact]
    public void Page_UnknownSpend_ShowsNoCost()
    {
        using var repo = AppFixtures.Review();
        var facts = ReviewReaderTests.Facts(repo, new ReviewTarget("012", "T03"));

        Assert.Equal(string.Empty, ReviewDisplay.Page(facts with { Usd = null }, Labs, Now).Cost);
        Assert.Equal("$0.00", ReviewDisplay.Page(facts with { Usd = 0m }, Labs, Now).Cost); // a real zero is still shown
    }

    /// <summary>Review F-02: an allowlist of passive types; everything else, no extension included, uses the edit verb.</summary>
    [Theory]
    [InlineData(@"C:\p\src\a.ts", OpenVerb.Open)]
    [InlineData("/p/docs/readme.md", OpenVerb.Open)]
    [InlineData(@"C:\p\data\rows.CSV", OpenVerb.Open)]
    [InlineData(@"C:\p\img\logo.png", OpenVerb.Open)]
    [InlineData(@"C:\p\notes.txt.", OpenVerb.Open)] // Windows reads it as notes.txt
    [InlineData(@"C:\p\tools\setup.PS1", OpenVerb.Edit)]
    [InlineData(@"C:\p\run.cmd", OpenVerb.Edit)]
    [InlineData(@"C:\p\scripts\build.js", OpenVerb.Edit)]
    [InlineData(@"C:\p\Makefile", OpenVerb.Edit)]
    [InlineData(@"C:\p\.hidden", OpenVerb.Edit)]
    [InlineData(@"C:\p\app.pyz", OpenVerb.Edit)]
    [InlineData(@"C:\p\app.pyzw", OpenVerb.Edit)]
    [InlineData(@"C:\p\app.pyc", OpenVerb.Edit)]
    [InlineData(@"C:\p\app.py", OpenVerb.Edit)]
    [InlineData(@"C:\p\pkg.appxbundle", OpenVerb.Edit)]
    [InlineData(@"C:\p\pkg.msixbundle", OpenVerb.Edit)]
    [InlineData(@"C:\p\help.chm", OpenVerb.Edit)]
    [InlineData(@"C:\p\tool.exe", OpenVerb.Edit)]
    [InlineData(@"C:\p\link.lnk", OpenVerb.Edit)]
    [InlineData(@"C:\p\page.html", OpenVerb.Edit)]
    [InlineData(@"C:\p\app.rb", OpenVerb.Edit)]
    [InlineData(@"C:\p\ui.jsx", OpenVerb.Edit)]
    [InlineData(@"C:\p\icon.svg", OpenVerb.Edit)]
    [InlineData(@"C:\p\App.csproj", OpenVerb.Edit)]
    [InlineData(@"C:\p\x.cmd.", OpenVerb.Edit)] // trailing dot: Windows opens x.cmd
    [InlineData(@"C:\p\x.cmd ", OpenVerb.Edit)] // trailing space: the same
    [InlineData(@"C:\p\x.cmd. .", OpenVerb.Edit)]
    [InlineData("/p/x.ts.cmd", OpenVerb.Edit)]
    [InlineData(@"C:\p\a.txt:run.exe", OpenVerb.Edit)] // a stream: never opened
    [InlineData(@"C:\p\a.exe:x.txt", OpenVerb.Edit)]
    [InlineData(@"C:\p.txt\run", OpenVerb.Edit)] // the folder's extension is not the file's
    public void EditorRule_NeverRunsWhatItOpens(string path, OpenVerb verb) => Assert.Equal(verb, EditorRule.VerbFor(path));

    /// <summary>The fixtures' spec id, task ids, models, tier names, tokens, SHAs.</summary>
    [GeneratedRegex(@"(?<![\d,.])0\d\d\b|\bT\d+\b|gpt|claude|gemini|NORMAL|COMPLEX|Standard|Deep\b|Quick\b|tokens?\b|\b[0-9a-f]{7,40}\b|\bF-\d", RegexOptions.IgnoreCase)]
    private static partial Regex Engine();
}
