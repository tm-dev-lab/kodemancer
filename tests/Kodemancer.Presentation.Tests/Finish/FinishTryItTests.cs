using Kodemancer.Core.Delivery.TryIt;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Tests.Session;
using Kodemancer.Presentation.Tests.Shell;
using Kodemancer.Testing.Fakes;
using static Kodemancer.Presentation.Tests.Finish.FinishReaderTests;

namespace Kodemancer.Presentation.Tests.Finish;

/// <summary>M3-22i: the try-it the final check saved, read from the state file to the report's card (gap5 FinalReportTryIt a).</summary>
public sealed class FinishTryItTests
{
    private sealed class Opener : IFileOpener
    {
        public List<string> Opened { get; } = [];

        public bool Open(string path, OpenVerb verb)
        {
            Opened.Add(path);
            return true;
        }
    }

    [Fact]
    public void Read_SavedTryIt_IsTheReportsSection()
    {
        using var repo = AppFixtures.TryIt();

        var facts = Facts(repo);
        var section = TryItDisplay.Section(facts);

        Assert.Equal(TryItKind.Run, facts.Final!.TryIt!.Kind);
        Assert.NotNull(section);
        Assert.Equal(["npm install", "npm test -- src/export/csv.test.ts", "npm run dev"], section.Steps.Select(s => s.Command));
        Assert.Equal(FinishText.SameTestsPassed, section.Steps[1].Note);
        Assert.Equal("curl -o invoices.csv http://localhost:3000/invoices/export", section.Request!.Command);
        Assert.Equal(FinishText.TryItFromReadme, section.Caption);
    }

    [Theory]
    [InlineData("invoicer-try-it-library", TryItKind.Library, "Open csv.ts")]
    [InlineData("invoicer-try-it-none", TryItKind.None, "")]
    public void Read_SavedTryIt_TheSceneLayers_ArePartAndNothing(string layer, TryItKind kind, string open)
    {
        using var repo = AppFixtures.Final("invoicer-final-met", "invoicer-try-it", layer);

        var section = TryItDisplay.Section(Facts(repo));

        Assert.NotNull(section);
        Assert.Equal((kind, open), (section.Kind, section.OpenLabel));
        Assert.NotNull(section.Proof);
    }

    [Fact]
    public async Task Follow_Report_HasTheCard_OpensTheReadmeInTheProject_AndKeepsItOnAReloadWithTheSameSection()
    {
        using var repo = AppFixtures.TryIt();
        using var ui = new QueuedDispatcher();
        var opener = new Opener();
        var deps = new FinishDeps(ui, new ManualTimeProvider(), new FakeClipboard(), new FakeLauncher(), _ => 15.00m,
            (_, _) => new PresentationError("x", "no check in this test")) { Opener = opener };
        using var vm = new FinishViewModel(deps) { Shown = FinishPageKind.Report };

        vm.Follow(repo.Root, AppFixtures.Read(repo));
        await ui.DrainUntil(() => vm.State == FinishState.Content, "the report shown");

        Assert.True(vm.HasTryIt);
        var card = vm.TryIt!;
        card.Steps[0].Line.CopyCommand.Execute(null);
        card.OpenSourceCommand.Execute(null);
        Assert.Equal([Path.Combine(vm.Root!, "README.md")], opener.Opened);

        var page = vm.Report;
        var state = Path.Combine(repo.Root, ".kodemancer", "state", "012.json");
        File.WriteAllText(state, File.ReadAllText(state).Replace("2026-12-10T16:42:00+00:00", "2026-12-10T16:43:00+00:00", StringComparison.Ordinal));
        // another hand-off time: the report is drawn again, its "Try it" is the same
        await ui.DrainUntil(vm.OpenAsync(repo.Root, "012"), "read again");
        Assert.NotSame(page, vm.Report);

        Assert.Same(card, vm.TryIt);
        Assert.True(card.Steps[0].Line.Copied);
    }
}
