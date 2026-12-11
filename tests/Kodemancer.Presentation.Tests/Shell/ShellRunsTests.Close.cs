using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Shell;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>M3-28: the close paths that end at a safe point, and the switch back to Guided restarting the run in the app.</summary>
public sealed partial class ShellRunsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The project was closed while its run was live: the window does not close until that run has stopped at its safe point.
    /// The model call holds past the cancellation (as a slow provider does), so the run is still stopping when the window closes.
    /// </summary>
    [Fact]
    public async Task CloseProject_WhileBuilding_TheWindowWaitsForTheSafePoint()
    {
        _box.Approve("021");
        using var inCall = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _box.Override = _ =>
        {
            if (!inCall.IsSet)
            {
                inCall.Set();
                Assert.True(release.Wait(TimeSpan.FromSeconds(30)), "the test never released the model call");
            }
            return null;
        };
        var shell = Shell();
        var closed = false;
        shell.WindowCanClose += () => closed = true;
        await OpenAndContinue(shell);
        await Task.Run(() => Assert.True(inCall.Wait(TimeSpan.FromSeconds(30)), "the run never called the model"));
        _ui.Drain();

        shell.CloseProject(); // the run is cancelled; its model call is still out

        Assert.False(shell.RequestWindowClose());
        Assert.True(shell.CloseRunning.IsOpen);
        Assert.True(shell.CloseRunning.IsFinishing); // nothing to choose: it is stopping already
        release.Set();
        await Settle(() => closed, "the window closes once the run has stopped");
        Assert.False(_box.AnyLockLive());
        Assert.False(shell.CloseRunning.IsOpen);
    }

    /// <summary>The close dialog is open and the run ends by itself: the close the person asked for goes through, nothing cut.</summary>
    [Fact]
    public async Task CloseWindow_RunEndsByItselfWhileAsked_ClosesWithNothingCut()
    {
        _box.Approve("021");
        _box.Gate.Arm();
        var shell = Shell();
        var closed = false;
        shell.WindowCanClose += () => closed = true;
        await OpenAndContinue(shell);
        await _box.Gate.Entered;
        _ui.Drain();

        Assert.False(shell.RequestWindowClose());
        Assert.True(shell.CloseRunning.IsOpen);
        Assert.False(shell.CloseRunning.IsFinishing);
        _box.Gate.Open(); // no answer yet: the run goes on and ends by itself

        await Settle(() => closed, "the window closes once the run has ended");
        Assert.False(_box.AnyLockLive());
        Assert.False(shell.CloseRunning.IsOpen);
    }

    /// <summary>M3-24 withdraw (review F-03) with the run hosted: it stops at a safe point, then the feature runs again Guided.</summary>
    [Fact]
    public async Task Withdraw_HostedAutonomousRun_StopsThenRunsAgainGuided_M3_24()
    {
        _box.Approve("021");
        Assert.True(AutonomyConsents.Record(_box.Paths, new AutonomyConsent(ConsentScope.Feature, "021", "Ana", Now, null)).IsSuccess);
        var withdrawn = false;
        _box.Override = request =>
        {
            // The person switches back to Guided while T1's executor works.
            if (!withdrawn && FakeKey.From(request) is { Role: FakeRole.Executor, TaskId: "T1" })
            {
                withdrawn = true;
                Assert.Null(AutonomyConsents.Withdraw(_box.Paths, ConsentScope.Feature, "021"));
            }
            return null;
        };
        var shell = Shell();
        var reports = new List<string?>();
        await OpenAndContinue(shell);
        shell.Runs.Session!.StatusChanged += s => reports.Add(s.LastReport?.Code);

        await Settle(() => Ended(shell, "021"), "021 delivered Guided after the switch");

        Assert.True(withdrawn);
        Assert.Contains(AutonomyCodes.Withdrawn, reports); // it did stop, and started again by itself
        Assert.Equal(SpecStatus.Completed, _box.State("021").Status);
        Assert.Equal(RunActivity.None, shell.Runs.View.Activity); // a switch back to Guided is never a failure
    }
}
