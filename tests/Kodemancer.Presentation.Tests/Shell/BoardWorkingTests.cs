using Kodemancer.Core.Delivery.Events;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-22j in the shell: the live block sits only on the card in flight while the run works, follows the run's events, and its
/// flyout's clock ticks only while it is open.
/// </summary>
public sealed class BoardWorkingTests : IDisposable
{
    private readonly ShellHarness _h = new();

    private async Task<ShellViewModel> Open(Testing.Repos.FixtureRepo repo, LaunchOptions? options = null)
    {
        var shell = _h.Shell((options ?? LaunchOptions.Default) with { Path = repo.Root });
        await shell.InitializeAsync();
        shell.Board.WorkingZone = TimeZoneInfo.Utc;
        return shell;
    }

    [Fact]
    public async Task Board_LiveRun_OnlyTheCardInFlightHasTheBlock_FromTheState()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);

        var t03 = shell.Board.Lane.Cards.Single(c => c.Key == "T03");
        Assert.True(t03.HasWorking);
        Assert.Equal("Building with gpt-5. Working on the code. Show who is working", t03.Working!.Name);
        Assert.All(shell.Board.Lane.Cards.Where(c => c.Key != "T03"), c => Assert.False(c.HasWorking));
    }

    [Fact]
    public async Task Board_SessionEvents_UpdateTheBlock_IntegratedRemovesIt()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        var t03 = shell.Board.Lane.Cards.Single(c => c.Key == "T03");

        foreach (var e in SceneWorking.Events("builder", "012", "T03", 2, ShellHarness.Now))
            shell.Board.OnDelivery(e);

        Assert.StartsWith("Building with Haiku 5.5, high effort. Running ", t03.Working!.Name, StringComparison.Ordinal);
        Assert.Equal("for 6 s", t03.Working.StepFor);

        shell.Board.OnDelivery(new SessionStep("012", "T03", SessionRole.Builder, StepKind.Change, ShellHarness.Now));
        Assert.StartsWith("Building with Haiku 5.5, high effort. Changing the code.", t03.Working!.Name, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Board_FlyoutOpen_ClockTicksEverySecond_ClosedItStops()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        var t03 = shell.Board.Lane.Cards.Single(c => c.Key == "T03");
        foreach (var e in SceneWorking.Events("builder", "012", "T03", 2, ShellHarness.Now))
            shell.Board.OnDelivery(e);

        t03.WorkingOpen = true;
        _h.Time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal("for 8 s", t03.Working!.StepFor);

        t03.WorkingOpen = false;
        _h.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal("for 8 s", t03.Working!.StepFor); // closed: nothing ticks
    }

    [Fact]
    public async Task Board_StoppedRun_NoBlock()
    {
        using var repo = AppFixtures.Stopped();
        using var shell = await Open(repo);

        Assert.All(shell.Board.Lane.Cards, c => Assert.False(c.HasWorking));
    }

    [Fact]
    public async Task OpenWorkingLog_NoLogYet_SaysSo()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        var t03 = shell.Board.Lane.Cards.Single(c => c.Key == "T03");

        shell.Board.OpenWorkingLog("T03");

        Assert.True(t03.LogMissing);
    }

    [Fact]
    public async Task SceneWorking_Reviewer_OnTheReviewingFixture_ShowsTheReviewer()
    {
        using var repo = AppFixtures.LiveReviewing();
        using var shell = await Open(repo, LaunchOptions.Default with { Working = "reviewer" });

        var t03 = shell.Board.Lane.Cards.Single(c => c.Key == "T03");
        Assert.Equal("Reviewing with Opus 5.5, high effort. Reading the code. Show who is working", t03.Working!.Name);
    }

    /// <summary>Review F-01: on the proving card "Running …" appears only once the proof's first line started.</summary>
    [Fact]
    public async Task Board_Proving_RunningOnlyAfterProofEntryStarted()
    {
        using var repo = AppFixtures.LiveProving();
        using var shell = await Open(repo);
        var t03 = shell.Board.Lane.Cards.Single(c => c.Key == "T03");
        Assert.Equal("Testing, run by Kodemancer. Working on the code. Show who is working", t03.Working!.Name);

        shell.Board.OnDelivery(new ProofEntryStarted("012", "T03", 0, false));

        Assert.StartsWith("Testing, run by Kodemancer. Running ", t03.Working!.Name, StringComparison.Ordinal);
        Assert.Equal("for 0 s", t03.Working.StepFor);
    }

    public void Dispose() => _h.Dispose();
}
