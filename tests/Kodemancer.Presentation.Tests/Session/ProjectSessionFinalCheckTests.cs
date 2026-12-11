using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Shell;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Presentation.Tests.Session;

/// <summary>
/// M3-13 review round 2: the app runs the final check (F-05; BLUEPRINT §4 step 5); a feature held off its base branch by that
/// check never stalls the queue silently: it is listed in Needs you and the next approved feature goes on (orchestrator, to
/// confirm with the owner); Check again on a check that could not run runs it once more.
/// </summary>
public sealed class ProjectSessionFinalCheckTests : IDisposable
{
    private readonly SessionSandbox _box = new();
    private readonly QueuedDispatcher _ui = new();

    public void Dispose() => _box.Dispose();

    /// <summary>The shell's own run settings, as <c>ProjectRuns</c> hands them to the session.</summary>
    private static readonly Func<string, Hosting.Delivery.DeliverySettings> AppSettings = new RunCaps(null, _ => null).Settings;

    [Fact]
    public async Task Start_TheAppsRunSettings_RunTheFinalCheck_F05()
    {
        Assert.True(AppSettings("021").FinalVerification);
        _box.Approve("021");
        await using var session = _box.Session(_ui, AppSettings);

        Assert.True(session.Start("021").IsSuccess);
        await session.Completion;
        _ui.Drain();

        var state = _box.State("021");
        Assert.Equal(SpecStatus.Completed, state.Status);
        Assert.Equal(FinalVerificationStatus.Passed, state.Final?.Status); // the plan's overall goal was checked on the finished work
        Assert.True(state.Handoff!.IsDelivered);
    }

    [Fact]
    public async Task Start_FinalCheckCouldNotRun_Held_TheQueueGoesOn_AndTheHeldFeatureIsListedInNeedsYou()
    {
        _box.Approve("021");
        _box.Approve("022");
        ReviewerDown(true);
        await using var session = _box.Session(_ui, AppSettings);

        Assert.True(session.Start("021").IsSuccess);
        await session.Completion;
        _ui.Drain();

        Assert.Equal(HandoffCodes.HeldNotChecked, _box.State("021").Handoff!.Code);
        Assert.Equal(SpecStatus.Completed, _box.State("022").Status); // the queue went on (its own check could not run either)
        Assert.Equal(HandoffCodes.HeldNotChecked, _box.State("022").Handoff!.Code);
        var held = NeedsYouList.Build(Read(), []);
        Assert.Equal(["021", "022"], held.Select(i => i.SpecId));
        Assert.All(held, i => Assert.Equal((WaitKind.Held, "A feature is on hold: the final check did not run"), (i.Kind, i.Title))); // M3-33
        Assert.Equal("The final check did not run · " + held[0].Feature, held[0].Nav);
        Assert.NotEqual("021", held[0].Feature); // the title, never the number

        Git("merge", "--ff-only", "kodemancer/021"); // brought in by hand: the state stays held, the item clears
        Assert.Equal(HandoffCodes.HeldNotChecked, _box.State("021").Handoff!.Code);
        Assert.Equal(["022"], NeedsYouList.Build(Read(), []).Select(i => i.SpecId));
        Git("branch", "-D", "kodemancer/022"); // dropped by deleting its branch: the item clears too
        Assert.Empty(NeedsYouList.Build(Read(), []));
    }

    private void Git(params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = _box.Root, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args)
            start.ArgumentList.Add(a);
        using var git = System.Diagnostics.Process.Start(start)!;
        var err = git.StandardError.ReadToEndAsync();
        git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, "git " + string.Join(' ', args) + ": " + err.Result);
    }

    [Fact]
    public async Task CheckAgain_HeldNotChecked_RunsTheCheckOnceMore_DeliversAndTheNeedsYouItemClears()
    {
        _box.Approve("021");
        ReviewerDown(true);
        await using var session = _box.Session(_ui, AppSettings);
        Assert.True(session.Start("021").IsSuccess);
        await session.Completion;
        _ui.Drain();
        Assert.Single(NeedsYouList.Build(Read(), []), i => i.Kind == WaitKind.Held);

        ReviewerDown(false);
        Assert.True(session.Start("021").IsSuccess); // what Check again starts (ProjectRuns.CheckFinalAgain)
        await session.Completion;
        _ui.Drain();

        Assert.Equal(FinalVerificationStatus.Passed, _box.State("021").Final!.Status);
        Assert.True(_box.State("021").Handoff!.IsDelivered);
        Assert.DoesNotContain(NeedsYouList.Build(Read(), []), i => i.Kind == WaitKind.Held); // its work is on main now
    }

    private bool _reviewerDown;

    /// <summary>The final check's reviewer fails (a provider error): the check cannot run, the feature is held (held_not_checked).</summary>
    private void ReviewerDown(bool down)
    {
        _reviewerDown = down;
        _box.Override = r => _reviewerDown && FakeKey.From(r) is { Role: FakeRole.Reviewer, TaskId: "final-verify" } // FinalVerification.ScratchId (internal)
            ? ScriptedTurn.FromError(new ProviderError.InvalidConfig("fake_reviewer_down")) : null;
    }

    private ProjectSnapshot Read()
    {
        var read = ProjectSnapshotReader.Read(_box.Root, new SnapshotOptions());
        Assert.True(read.IsSuccess, read.IsSuccess ? null : read.Error.ToString());
        return read.Value;
    }
}
