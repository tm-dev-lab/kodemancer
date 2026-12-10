using System.Text.RegularExpressions;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// BLUEPRINT principle 10 and the owner's "Simple first frames" decision: on the main path (the Board, the title bar chip,
/// the Needs-you card, the recent rows) no feature number, task id, model name, tier or token count is shown. They stay
/// keys and details. Checked on every fixture state the frames draw.
/// </summary>
public sealed partial class BoardPlainWordsTests
{
    public static TheoryData<string> Fixtures => ["live", "blocked", "base", "decided-alone"];

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void MainPath_HasNoIdsModelsTiersOrTokens(string fixture)
    {
        using var repo = fixture switch
        {
            "live" => AppFixtures.Live(),
            "blocked" => AppFixtures.Blocked(),
            "decided-alone" => AppFixtures.DecidedAlone(),
            _ => AppFixtures.Base(),
        };
        var project = new ProjectView("invoicer", repo.Root, ProjectPhase.Ready, AppFixtures.Read(repo), null);
        var board = new BoardHostViewModel(new FakeLauncher(), () => { });
        board.Apply(project, skeleton: false, new DateTimeOffset(2026, 12, 10, 14, 5, 0, TimeSpan.Zero));

        foreach (var text in Words(project, board))
            Assert.False(Engine().IsMatch(text), $"{fixture}: \"{text}\" shows an engine term");
    }

    private static IEnumerable<string> Words(ProjectView project, BoardHostViewModel board)
    {
        var chip = TitleChip.For(project);
        yield return chip.Text;
        yield return chip.AutomationName;
        yield return NeedsYouSummary.For(project).AutomationName;
        yield return RecentProjectRow.StatusOf(project.Snapshot!).Text;
        yield return board.Subtitle;
        yield return board.QueueCaption;
        yield return board.NoFeatureBody;
        var lane = board.Lane.Display;
        foreach (var text in new[] { lane.Title, lane.ProgressName, lane.SpendName })
            yield return text;
        foreach (var card in board.Lane.Cards)
            yield return card.Display.AutomationName;
        foreach (var row in board.Queue)
            yield return ShellText.Join([row.Position, row.Title, row.Detail, row.Status, row.OpenName]);
        foreach (var idea in board.Ideas)
            yield return ShellText.Join([idea.Title, idea.Added]);
    }

    /// <summary>Spec ids of the fixtures, task ids, the fixtures' models, tier names, tokens.</summary>
    [GeneratedRegex(@"(?<![\d,.])0\d\d\b|\bT\d+\b|gpt|claude|gemini|NORMAL|COMPLEX|Standard|Deep\b|Quick\b|tokens?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Engine();
}
