using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Watch;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-09 on Linux: the shell opens a real project and a model call logged by the run reaches the title-bar chip, the lane,
/// the cards and the details within the tail's capped wait, without the Board's full reread; announcements only on crossing a
/// notice threshold; a model with no price is said plainly.
/// </summary>
public sealed class LiveCostTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 14, 5, 0, TimeSpan.Zero);

    private readonly ShellHarness _h = new();

    public void Dispose() => _h.Dispose();

    private static string SpendFile(FixtureRepo repo) => new DeliveryPaths(repo.Root).SpendFile("012");

    private static void Call(FixtureRepo repo, string task, decimal usd, string model = "gpt-5") =>
        Assert.True(SpendLog.Append(SpendFile(repo), new SpendEntry(Now, "012", task, "executor", "openai", model, 40_000, 2_000, usd)).IsSuccess);

    private async Task<ShellViewModel> Open(FixtureRepo repo, decimal? cap = 15.00m)
    {
        var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root, SpendCapUsd = cap });
        await shell.InitializeAsync();
        return shell;
    }

    /// <summary>The spend log moved: only the tail reads it (the Board's debounce is longer and is not let run).</summary>
    private void Logged(FixtureRepo repo)
    {
        _h.Watch.Raise(SpendFile(repo));
        _h.Time.Advance(LiveSpendFeed.Quiet);
    }

    [Fact]
    public async Task ModelCall_ReachesTheChipTheLaneAndTheCardWithinOneSecond()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        var figures = new List<LaneFigures>();
        shell.Board.Lane.FiguresChanged += figures.Add;
        var key = shell.Chip.AnnounceKey;

        Call(repo, "T03", 1.52m);
        Logged(repo);

        Assert.True(LiveSpendFeed.Quiet < TimeSpan.FromSeconds(1));
        // The live fixture had spent $4.68 ($1.52 on T03): the call adds $1.52.
        Assert.Equal("$6.20 / $15.00", shell.Chip.Spend);
        Assert.Equal("$6.20", shell.Board.Lane.Display.Spent);
        Assert.Equal("$3.04", shell.Board.Lane.Cards.Single(c => c.Key == "T03").Display.Spend);
        Assert.Contains("gpt-5 784k · $4.29", shell.Board.Lane.Display.ModelLines);
        Assert.Equal([LaneFigures.SpendAmount], figures); // drawn, not read out
        Assert.Equal(key, shell.Chip.AnnounceKey);
    }

    /// <summary>
    /// Review round 1: crossing 80% is said once, by one region. This Guided feature has no notice (M3-24's is Autonomous-only),
    /// so its lane spend text says it; the chip only redraws, and the next call only fades.
    /// </summary>
    [Fact]
    public async Task ModelCall_CrossingEightyPercent_IsAnnouncedOnceByOneRegion()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        var figures = new List<LaneFigures>();
        shell.Board.Lane.FiguresChanged += figures.Add;
        var key = shell.Chip.AnnounceKey;

        Call(repo, "T03", 7.40m); // $4.68 + $7.40 = $12.08, 80.5% of $15.00
        Logged(repo);
        Call(repo, "T03", 0.30m);
        Logged(repo);

        Assert.False(shell.Board.Lane.Display.Autonomous);
        Assert.Null(shell.Board.Notice);
        Assert.Equal([LaneFigures.Spend, LaneFigures.SpendAmount], figures);
        Assert.Equal(key, shell.Chip.AnnounceKey); // the chip is not read out
        Assert.True(shell.Chip.Warn);
    }

    /// <summary>Review round 1: an Autonomous feature with a limit: its notice says the crossing; the lane and the chip only redraw.</summary>
    [Fact]
    public async Task ModelCall_CrossingEightyPercent_Autonomous_OnlyTheNoticeSaysIt()
    {
        using var repo = AppFixtures.Autonomous(); // the feature's own yes, limit $15.00
        using var shell = await Open(repo, cap: null);
        var figures = new List<LaneFigures>();
        shell.Board.Lane.FiguresChanged += figures.Add;
        var key = shell.Chip.AnnounceKey;
        Assert.True(shell.Board.Lane.Display.Autonomous);
        Assert.Null(shell.Board.Notice);

        Call(repo, "T03", 7.40m); // $4.68 + $7.40 = $12.08, 80.5% of $15.00
        Logged(repo);

        Assert.NotNull(shell.Board.Notice); // the one announcement (SpendNoticeView, once when it appears)
        Assert.Equal([LaneFigures.SpendAmount], figures);
        Assert.Equal(key, shell.Chip.AnnounceKey);
        Assert.True(shell.Chip.Warn);
    }

    [Fact]
    public async Task HostedEvent_ReadsAtOnce()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);

        Call(repo, "T03", 0.25m);
        // The hosted path: the run's SpendAppended pokes the feed (no watch, no timer).
        shell.OnSpendEvent(new Core.Delivery.Events.SpendAppended("012", "T03", "executor", "gpt-5", 40_000, 2_000, 0.25m));

        Assert.Equal("$4.93 / $15.00", shell.Chip.Spend);
    }

    /// <summary>
    /// Non-inline UI thread, reads on the thread pool (the app's default): the hosted event's read runs off the UI thread, the
    /// result waits for the UI thread; a close in between draws nothing.
    /// </summary>
    [Fact]
    public async Task HostedEvent_QueuedDispatcher_ReadsOffTheUiThreadAndDrawsOnIt_AndNothingAfterClose()
    {
        using var ui = new Session.QueuedDispatcher();
        using var repo = AppFixtures.Live();
        var services = _h.Services with { Dispatcher = ui, SpendFeeds = (root, time) => new LiveSpendFeed(root, _h.Watch, time) };
        using var shell = _h.Shell(LaunchOptions.Default with { SpendCapUsd = 15.00m }, services: services);
        var open = shell.OpenPathAsync(repo.Root);
        await ui.DrainUntil(() => shell.Chip.Spend == "$4.68 / $15.00", "the live project drawn");
        await ui.DrainUntil(open, "the open");

        Call(repo, "T03", 0.25m);
        shell.OnSpendEvent(new Core.Delivery.Events.SpendAppended("012", "T03", "executor", "gpt-5", 40_000, 2_000, 0.25m));
        Assert.Equal("$4.68 / $15.00", shell.Chip.Spend); // not read here: the poke only queued the read
        await ui.DrainUntil(() => shell.Chip.Spend == "$4.93 / $15.00", "the hosted call drawn");

        Call(repo, "T03", 0.25m);
        shell.OnSpendEvent(new Core.Delivery.Events.SpendAppended("012", "T03", "executor", "gpt-5", 40_000, 2_000, 0.25m));
        shell.CloseProject();
        ui.Drain(); // whatever the closed project's read posted (now or later) draws nothing: the open generation moved on
        Assert.Null(shell.Project);
        Assert.Equal(ChipKind.Hidden, shell.Chip.Kind);
    }

    [Fact]
    public async Task NoPriceModel_IsSaidPlainlyAndTheSkippedLineBehindDetails()
    {
        using var repo = AppFixtures.LiveCost();
        using var shell = await Open(repo);
        var lane = shell.Board.Lane;

        Assert.Equal("$4.68", lane.Display.Spent);
        Assert.Equal(["One AI model has no price list, so its spend shows as $0"], lane.Display.NoPrice); // M3-35: the model only behind details
        Assert.Equal(["No price found for qwen3-coder on local; spend shows as $0"], lane.Display.NoPriceDetails);
        Assert.Equal("One AI model has no price list, so its spend shows as $0", shell.Chip.NoPrice);
        Assert.True(shell.Chip.HasNoPrice); // review F-02: the chip's visible mark beside the amount
        Assert.Contains("No price found for qwen3-coder on local", shell.Chip.NoPriceTip, StringComparison.Ordinal); // M3-35 review F2
        Assert.Equal(["claude-opus-4-5 450k · $2.05", "gpt-5 742k · $2.63", "qwen3-coder 249k · $0.00"], lane.Display.ModelLines);
        Assert.Equal(SpendText.Skipped(1), lane.Display.SkippedNote);
        Assert.False(lane.SpendDetailsOpen);
        lane.ToggleSpendDetailsCommand.Execute(null);
        Assert.True(lane.SpendDetailsOpen);
    }

    [Fact]
    public void Card_StartedTaskWithNoSpend_ShowsZero()
    {
        var card = new TaskCard("T03", "Stream large exports", BoardColumn.Building, CardBadge.None, Core.Delivery.DeliveryTaskStatus.InProgress,
            null, 1, 0, null, "qwen3-coder", 0m, null, null, null);

        Assert.Equal("$0.00", BoardDisplay.Card(card, 0).Spend);
        Assert.Null(BoardDisplay.Card(card with { Attempt = 0, Column = BoardColumn.Ready }, 0).Spend);
    }

    [Fact]
    public async Task SpendLogRewritten_StartsOverWithoutDoubleCounting()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        Call(repo, "T03", 1.52m);
        Logged(repo);

        File.WriteAllText(SpendFile(repo), string.Empty);
        Call(repo, "T03", 0.40m);
        Logged(repo);

        Assert.Equal("$0.40 / $15.00", shell.Chip.Spend);
    }

    [Fact]
    public void Tokens_ShortForms()
    {
        Assert.Equal(["950", "12.4k", "742k", "1.2M"], new long[] { 950, 12_400, 742_000, 1_234_000 }.Select(SpendText.Tokens));
    }
}
