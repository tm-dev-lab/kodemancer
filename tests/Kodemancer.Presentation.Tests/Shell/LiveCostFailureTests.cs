using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Watch;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-09 review round 1 (F-01): a failed live read never replaces figures it does not have. With no good live read, the full
/// read's figures and models with no price are drawn and the problem is shown once; after a failure a newer full read wins over
/// the tail's older totals; the tail retries and, once it reads again, the problem goes away.
/// </summary>
public sealed class LiveCostFailureTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 14, 5, 0, TimeSpan.Zero);

    private readonly ShellHarness _h = new();
    private readonly FlakyRead _flaky = new();
    private BoardRead _board = BoardRead.Good;

    /// <summary>How the Board's full read goes: as the files say, failing (the older snapshot stays), or with its spend log unreadable.</summary>
    private enum BoardRead
    {
        Good,
        Fails,
        SpendUnreadable,
    }

    private BoardFeed BoardFeedFor(string root, SnapshotOptions options)
    {
        var feed = new BoardFeed(root, () => _board switch
        {
            BoardRead.Fails => new PresentationError(PresentationCodes.ReloadFailed, "the state could not be read"),
            BoardRead.SpendUnreadable => SpendUnreadable(root, ProjectSnapshotReader.Read(root, AppFixtures.Options(options.CapUsd)).Value),
            _ => ProjectSnapshotReader.Read(root, AppFixtures.Options(options.CapUsd)),
        }, _h.Watch, _h.Time);
        _h.Feeds.Add(feed);
        return feed;
    }

    /// <summary>As the full read draws a lane whose spend log it could not read: $0 and the log's problem.</summary>
    private static ProjectSnapshot SpendUnreadable(string root, ProjectSnapshot snap)
    {
        var lane = snap.Active!;
        var problem = new SpecProblem(lane.SpecId, new DeliveryPaths(root).SpendFile(lane.SpecId), DeliveryCodes.FileBusy, "held");
        return snap with
        {
            Active = lane with
            {
                Spend = lane.Spend with { Usd = 0m, Fraction = 0 },
                Cards = lane.Cards.Select(c => c with { Usd = 0m }).ToList(),
                Problems = [.. lane.Problems, problem],
            },
        };
    }

    public void Dispose() => _h.Dispose();

    private static string SpendFile(FixtureRepo repo) => new DeliveryPaths(repo.Root).SpendFile("012");

    private static void Call(FixtureRepo repo, string task, decimal usd) =>
        Assert.True(SpendLog.Append(SpendFile(repo), new SpendEntry(Now, "012", task, "executor", "openai", "gpt-5", 40_000, 2_000, usd)).IsSuccess);

    private async Task<ShellViewModel> Open(FixtureRepo repo)
    {
        var services = _h.Services with
        {
            Feeds = BoardFeedFor,
            SpendFeeds = (root, time) => new LiveSpendFeed(root, _h.Watch, time)
            {
                Background = work => work(),
                Tails = path => new SpendTail(path, _flaky.Read),
            },
        };
        var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root, SpendCapUsd = 15.00m }, services: services);
        await shell.InitializeAsync();
        return shell;
    }

    private void Logged(FixtureRepo repo)
    {
        _h.Watch.Raise(SpendFile(repo));
        _h.Time.Advance(LiveSpendFeed.Quiet);
    }

    private static int SpendProblems(ShellViewModel shell) =>
        shell.Project!.Snapshot!.Active!.Problems.Count(p => p.Code == PresentationCodes.SpendUnreadable);

    [Fact]
    public async Task FirstLiveReadFails_TheFullReadsFiguresAndNoPriceStay_AndTheProblemShowsOnce()
    {
        using var repo = AppFixtures.LiveCost();
        _flaky.Failing = true;
        using var shell = await Open(repo);
        var lane = shell.Board.Lane;

        Assert.Equal("$4.68 / $15.00", shell.Chip.Spend); // never a $0 for a read that failed
        Assert.Equal("$4.68", lane.Display.Spent);
        Assert.Equal(["One AI model has no price list, so its spend shows as $0"], lane.Display.NoPrice);
        Assert.Equal(["No price found for qwen3-coder on local; spend shows as $0"], lane.Display.NoPriceDetails);
        Assert.True(shell.Chip.HasNoPrice);
        Assert.Equal(SpendText.Unreadable(PresentationCodes.SpendUnreadable), lane.Display.SpendProblem);

        _h.Time.Advance(LiveSpendFeed.RetryAfter); // retried, the same failure: nothing new
        _h.Feeds[^1].Reload(); // a re-show of the project with the live read laid over it again
        shell.OnSpendEvent(new Core.Delivery.Events.SpendAppended("012", "T03", "executor", "gpt-5", 1, 1, 0m));
        Assert.Equal(1, SpendProblems(shell)); // shown once, never stacked across re-shows

        _flaky.Failing = false;
        _h.Time.Advance(LiveSpendFeed.RetryAfter);

        Assert.Equal(0, SpendProblems(shell)); // read again: the problem clears
        Assert.Null(lane.Display.SpendProblem);
        Assert.Equal("$4.68", lane.Display.Spent);
    }

    [Fact]
    public async Task LaterLiveReadFails_ANewerFullReadWins_ThenTheTailRecovers()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        Call(repo, "T03", 1.52m);
        Logged(repo);
        Assert.Equal("$6.20 / $15.00", shell.Chip.Spend);

        _flaky.Failing = true;
        Call(repo, "T03", 0.40m);
        Logged(repo);
        Assert.Equal("$6.20 / $15.00", shell.Chip.Spend); // the last good totals, with the problem
        Assert.Equal(1, SpendProblems(shell));

        _h.Feeds[^1].Reload(); // the Board's full read, newer than the tail's last good read
        Assert.Equal("$6.60 / $15.00", shell.Chip.Spend);
        Assert.Equal("$3.44", shell.Board.Lane.Cards.Single(c => c.Key == "T03").Display.Spend);
        Assert.Equal(1, SpendProblems(shell));

        _flaky.Failing = false;
        _h.Time.Advance(LiveSpendFeed.RetryAfter);

        Assert.Equal("$6.60 / $15.00", shell.Chip.Spend);
        Assert.Equal(0, SpendProblems(shell));
        Call(repo, "T03", 0.10m);
        Logged(repo);
        Assert.Equal("$6.70 / $15.00", shell.Chip.Spend); // live again, every line counted once
    }

    /// <summary>Advisor round: a failed Board reload keeps its older snapshot; it must not replace the tail's newer totals.</summary>
    [Fact]
    public async Task LiveReadFails_AFailedBoardReload_KeepsTheTailsLastGoodTotals()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        Call(repo, "T03", 1.52m);
        Logged(repo);
        _flaky.Failing = true;
        Call(repo, "T03", 0.40m);
        Logged(repo);

        _board = BoardRead.Fails;
        _h.Feeds[^1].Reload();

        Assert.Equal("$6.20 / $15.00", shell.Chip.Spend); // not the older snapshot's $4.68
        Assert.Equal(1, SpendProblems(shell));
    }

    /// <summary>A full read that could not read the spend log carries $0: it must not replace the tail's last good totals.</summary>
    [Fact]
    public async Task LiveReadFails_AFullReadWithItsSpendLogUnreadable_KeepsTheTailsLastGoodTotals()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        Call(repo, "T03", 1.52m);
        Logged(repo);
        _flaky.Failing = true;
        Call(repo, "T03", 0.40m);
        Logged(repo);

        _board = BoardRead.SpendUnreadable;
        _h.Feeds[^1].Reload();

        Assert.Equal("$6.20 / $15.00", shell.Chip.Spend); // never the $0 of a read that failed
        Assert.Equal("$3.04", shell.Board.Lane.Cards.Single(c => c.Key == "T03").Display.Spend);
    }

    /// <summary>Each Board snapshot pokes a read, so a run of the command line keeps updating even without a file watch.</summary>
    [Fact]
    public async Task EverySnapshot_PokesALiveRead()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        var before = _flaky.Calls;

        _h.Feeds[^1].Reload();

        Assert.True(_flaky.Calls > before);
    }

    /// <summary>A spend log read that fails while <see cref="Failing"/> holds, else the real read.</summary>
    private sealed class FlakyRead
    {
        private int _calls;

        public bool Failing { get; set; }

        public int Calls => Volatile.Read(ref _calls);

        public Result<SpendLogBytes, DeliveryError> Read(string path, long offset, int head)
        {
            Interlocked.Increment(ref _calls);
            return Failing ? new DeliveryError(DeliveryCodes.FileBusy, "held by another process") : SpendLog.ReadTail(path, offset, head);
        }
    }
}
