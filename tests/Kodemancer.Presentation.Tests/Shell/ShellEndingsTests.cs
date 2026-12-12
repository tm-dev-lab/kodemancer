using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-22h in the shell: the Board's final-check panel comes from the Final check pages' own reads (no page opened), its clock
/// from the run's events, and a delivery on the idle Board opens the Final report by itself after the hold.
/// </summary>
public sealed class ShellEndingsTests : IDisposable
{
    private readonly ShellHarness _h = new();

    [Fact]
    public async Task Board_CheckRunsUnderARun_ShowsThePanel_ClockFromTheEvent()
    {
        using var repo = AppFixtures.Final();
        using var held = Lock(repo);
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
        await shell.InitializeAsync();
        Assert.Equal(ShellPage.Board, shell.Page);

        await WaitFor(() => shell.Board.HasFinalPanel);
        Assert.Equal("All tasks delivered · Final check running", shell.Board.FinalPanel!.Title);
        Assert.Equal(string.Empty, shell.Board.FinalClock); // no event seen yet: no clock is guessed

        shell.Finish.OnDelivery(new FinalCheckStarted("012", ShellHarness.Now, 1));
        Assert.Equal("Running for 0:00", shell.Board.FinalClock);

        _h.Time.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal("Running for 0:03", shell.Board.FinalClock);
    }

    [Fact]
    public async Task Board_CheckPassedUnderARun_MetPanel_DeliveredOnTheIdleBoard_OpensTheReportAfterTheHold()
    {
        using var repo = AppFixtures.FinalPassed();
        using var held = Lock(repo);
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
        await shell.InitializeAsync();
        await WaitFor(() => shell.Board.FinalPanel?.Tone == FinalPanelTone.Met);

        await shell.Endings.EndAsync("012", FeatureEnding.Delivered);

        Assert.Equal(BoardText.FeatureDelivered, shell.Board.FinalPanel!.Title);
        Assert.EndsWith(" is delivered.", shell.Endings.Announcement, StringComparison.Ordinal);
        Assert.Equal(ShellPage.Board, shell.Page);
        _h.Time.Advance(MotionCatalog.ReportOpenHold);
        Assert.Equal(ShellPage.Report, shell.Page);
        Assert.Equal("ending:none", shell.EndingWord);
    }

    [Fact]
    public async Task OtherPage_Gap_Banner_ActionOpensTheFinalCheck_AnUnsentNoticeDoesNot()
    {
        using var repo = AppFixtures.FinalFix();
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
        await shell.InitializeAsync();
        shell.Navigate(ShellPage.Settings);

        await shell.Endings.EndAsync("012", FeatureEnding.FixStarted);

        Assert.Equal("ending:gap", shell.EndingWord);
        // Review F-02: the window was in front, so no notification was sent: a click on one (another project's) opens nothing.
        Assert.False(shell.ActivateNotice(EndingDisplay.Argument(ShellPage.FinalCheck, "012")));
        Assert.Equal(ShellPage.Settings, shell.Page);
        shell.Endings.ActCommand.Execute(null);
        Assert.Equal(ShellPage.FinalCheck, shell.Page);
        Assert.Equal("ending:none", shell.EndingWord);
    }

    /// <summary>Review F-03 (gap5/DeliveredTransition step 2): a read during the hold, with the feature gone from the lane, keeps the lane and "Feature delivered".</summary>
    [Fact]
    public async Task Board_ReloadDuringTheDeliveredHold_KeepsTheLaneAndPanel_UntilTheReportOpens()
    {
        using var repo = AppFixtures.FinalPassed();
        using var held = Lock(repo);
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
        await shell.InitializeAsync();
        await WaitFor(() => shell.Board.FinalPanel?.Tone == FinalPanelTone.Met);
        var snapshot = shell.Project!.Snapshot!;

        await shell.Endings.EndAsync("012", FeatureEnding.Delivered);
        shell.Board.UseFinalPanel(null); // the Final check pages read the hand-off: no panel of their own any more
        shell.Board.Apply(new ProjectView("invoicer", repo.Root, ProjectPhase.Ready, snapshot with { Active = null }, null), skeleton: false, ShellHarness.Now);

        Assert.True(shell.Board.Lane.HasLane);
        Assert.False(shell.Board.ShowNoFeature);
        Assert.Equal(BoardText.FeatureDelivered, shell.Board.FinalPanel!.Title);

        _h.Time.Advance(MotionCatalog.ReportOpenHold);
        Assert.Equal(ShellPage.Report, shell.Page);
        Assert.False(shell.Board.Lane.HasLane);
        Assert.True(shell.Board.ShowNoFeature);
    }

    private static RunLock Lock(FixtureRepo repo)
    {
        var other = System.Diagnostics.Process.GetProcesses().Select(p => p.Id).Where(id => id != Environment.ProcessId)
            .First(id => Real.StartTimeOf(id) is not null);
        var lockFile = Path.Combine(repo.Root, ".kodemancer", "state", "012.lock");
        Assert.True(RunLock.Acquire(lockFile, new OtherProcess(other)).TryGetValue(out var held));
        return held;
    }

    private static readonly SystemProcessProbe Real = new();

    private sealed class OtherProcess(int pid) : IProcessProbe
    {
        public int CurrentPid => pid;

        public DateTimeOffset? StartTimeOf(int id) => Real.StartTimeOf(id);
    }

    private static async Task WaitFor(Func<bool> done)
    {
        for (var i = 0; i < 1000 && !done(); i++)
            await Task.Delay(10);
        Assert.True(done());
    }

    public void Dispose() => _h.Dispose();
}
