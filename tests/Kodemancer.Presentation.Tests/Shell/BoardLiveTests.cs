using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Watch;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-06 vertical slice on Linux: the shell opens a real <c>.kodemancer</c> project and the Board follows the files a CLI
/// <c>deliver</c> writes, through the feed's debounce (M3-04) and the dispatcher, with the card moved in place.
/// </summary>
public sealed class BoardLiveTests : IDisposable
{
    private readonly ShellHarness _h = new();

    private static string StateFile(FixtureRepo repo) => Path.Combine(repo.Root, ".kodemancer", "state", "012.json");

    /// <summary>
    /// Writes the proving state as the CLI does, through <see cref="AtomicFile"/>: a temporary file, then a rename over the
    /// old one under the path's in-process lock, retried while a reader holds the file. A bare <c>File.Move</c> (as before)
    /// failed on Windows when the shell's background read of the state had it open (CI ci/M3-16b): on Windows any open
    /// handle blocks a rename over the file, even one sharing Delete.
    /// </summary>
    private static void DeliverMovesT03ToTesting(FixtureRepo repo)
    {
        var source = FixtureRepo.SourcePath("tests/fixtures/app/invoicer-live-proving/files/.kodemancer/state/012.json");
        var current = AtomicFile.Read(StateFile(repo));
        Assert.True(current.IsSuccess, current.IsSuccess ? null : current.Error.ToString());
        var written = AtomicFile.Write(StateFile(repo), File.ReadAllBytes(source), current.Value.Hash);
        Assert.True(written.IsSuccess, written.IsSuccess ? null : written.Error.ToString());
    }

    private async Task<ShellViewModel> OpenLive(FixtureRepo repo)
    {
        var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root, SpendCapUsd = 15.00m });
        await shell.InitializeAsync();
        return shell;
    }

    [Fact]
    public async Task Open_LiveProject_ShowsTheLaneTheLineAndTheIdeas()
    {
        using var repo = AppFixtures.Live();
        using var shell = await OpenLive(repo);

        Assert.Equal("board:content", shell.SceneState);
        Assert.True(shell.Board.Lane.HasLane);
        Assert.Equal("Export invoices as CSV", shell.Board.Lane.Display.Title);
        Assert.Equal(["Rate-limit login attempts", "Multi-currency totals"], shell.Board.Queue.Select(r => r.Title));
        Assert.Equal(BoardText.InLineRunning, shell.Board.QueueCaption);
        Assert.Equal(["Dark theme for PDF invoices"], shell.Board.Ideas.Select(i => i.Title));
        Assert.Equal((true, false, true), (shell.Board.ShowLists, shell.Board.ShowNoFeature, shell.Board.HasIdeas));
        Assert.Equal("T01:Delivered,T02:Delivered,T03:Building,T04:Ready,T05:Ready", shell.Board.Digest);
    }

    [Fact]
    public async Task FileChange_AfterTheQuietPeriod_MovesTheSameCardToTesting()
    {
        using var repo = AppFixtures.Live();
        using var shell = await OpenLive(repo);
        var t03 = shell.Board.Lane.Cards.Single(c => c.Key == "T03");
        var moves = new List<CardMove>();
        shell.Board.Lane.Moved += moves.AddRange;

        DeliverMovesT03ToTesting(repo);
        _h.Watch.Raise(StateFile(repo));
        _h.Time.Advance(BoardFeed.DefaultDebounce - TimeSpan.FromMilliseconds(1));
        Assert.Empty(moves); // still inside the quiet period

        _h.Time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal([new CardMove("T03", (int)BoardColumn.Building, (int)BoardColumn.Testing)], moves);
        Assert.Same(t03, shell.Board.Lane.Cards.Single(c => c.Key == "T03"));
        Assert.Equal("T01:Delivered,T02:Delivered,T03:Testing,T04:Ready,T05:Ready", shell.Board.Digest);
        Assert.Equal("board:content", shell.SceneState);
    }

    [Fact]
    public async Task FileChanges_InABurst_AreOneReload()
    {
        using var repo = AppFixtures.Live();
        using var shell = await OpenLive(repo);
        var reloads = 0;
        shell.Board.Lane.PropertyChanged += (_, e) => reloads += e.PropertyName == nameof(LaneViewModel.Display) ? 1 : 0;

        DeliverMovesT03ToTesting(repo);
        for (var i = 0; i < 5; i++)
        {
            _h.Watch.Raise(StateFile(repo));
            _h.Time.Advance(TimeSpan.FromMilliseconds(100));
        }
        _h.Time.Advance(BoardFeed.DefaultDebounce);

        Assert.Equal(1, reloads);
    }

    [Fact]
    public async Task FileChange_UnderLogs_DoesNotReload()
    {
        using var repo = AppFixtures.Live();
        using var shell = await OpenLive(repo);
        var reloads = 0;
        shell.Board.Lane.PropertyChanged += (_, e) => reloads += e.PropertyName == nameof(LaneViewModel.Display) ? 1 : 0;

        _h.Watch.Raise(Path.Combine(repo.Root, ".kodemancer", "logs", "run.jsonl"));
        _h.Time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(0, reloads);
    }

    [Fact]
    public async Task Open_NoActiveFeature_IsNoFeatureRunningWithTheLine()
    {
        using var repo = AppFixtures.Base();
        using var shell = await OpenLive(repo);

        Assert.Equal("board:no-feature", shell.SceneState);
        Assert.Equal((false, true), (shell.Board.Lane.HasLane, shell.Board.ShowNoFeature));
        Assert.Equal("Rate-limit login attempts is next in line.", shell.Board.NoFeatureBody);
        Assert.Equal(3, shell.Board.Queue.Count);
        Assert.Equal(ShellText.QueueOneAtATime, shell.Board.QueueCaption);
    }

    [Fact]
    public async Task Open_UnreadableState_KeepsTheListsAndLeavesTheLaneOut()
    {
        using var repo = ShellStatusTests.Newer(); // M3-36: a damaged one is rebuilt on open; a newer app's file is not
        using var shell = await OpenLive(repo);

        Assert.Equal("board:error", shell.SceneState);
        Assert.Equal((false, false, true), (shell.Board.Lane.HasLane, shell.Board.ShowNoFeature, shell.Board.ShowLists));
        Assert.NotEmpty(shell.Board.Queue);
    }

    [Fact]
    public async Task Open_NewProject_ShowsNoContent()
    {
        using var repo = AppFixtures.Ledgerly();
        using var shell = await OpenLive(repo);

        Assert.Equal("board:intake-no-service", shell.SceneState); // M3-23: the code gets the analysis offer
        Assert.Equal((false, false, false), (shell.Board.Lane.HasLane, shell.Board.ShowNoFeature, shell.Board.ShowLists));
    }

    public void Dispose() => _h.Dispose();
}
