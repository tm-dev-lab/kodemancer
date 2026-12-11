using Kodemancer.Core.Permissions;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Fakes;
using static Kodemancer.Presentation.Tests.Shell.NeedsYouListTests;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-10: the page's view model: what is announced, what is kept across reloads, what stays after an answer. Review F-01: the
/// broker publishes the resolution before <c>Resolve</c> returns, so the item leaves the list before the answer's continuation;
/// the panel must keep its place in the page and under the lane either way.
/// </summary>
public sealed class NeedsYouViewModelTests : IDisposable
{
    private static readonly DateTimeOffset At = new(2026, 12, 10, 14, 0, 0, TimeSpan.Zero);
    private readonly ManualTimeProvider _time = new(At);
    private readonly Testing.Repos.FixtureRepo _repo = AppFixtures.Blocked();
    private readonly List<string> _arrived = [];
    private NeedsYouViewModel _vm;
    private Func<PendingApproval, ApprovalDecision, Task<ResolveResult>> _resolve;
    private int _answered;

    public NeedsYouViewModelTests()
    {
        _resolve = (_, d) => Task.FromResult(new ResolveResult(ResolveStatus.Resolved, d));
        _vm = Make();
    }

    private NeedsYouViewModel Make()
    {
        var vm = new NeedsYouViewModel(new NeedsYouServices(_time, new InlineDispatcher(), new FakeClipboard(), new FakeLauncher(),
            (r, d) => _resolve(r, d), (_, _, _, _, _, _) => null, (_, _, _, _) => null));
        vm.Arrived += _arrived.Add;
        vm.Answered += () => _answered++;
        return vm;
    }

    private ProjectView Project => new("invoicer", _repo.Root, ProjectPhase.Ready, AppFixtures.Read(_repo, AppFixtures.Options(lockAlive: false)), null);

    [Fact]
    public void Apply_FirstRead_AnnouncesNothing_ANewItemOnce_TicksNever()
    {
        var project = Project;
        _vm.Apply(project, []);
        Assert.Empty(_arrived);
        Assert.Equal((1, "stuck"), (_vm.Count, _vm.Word));
        var stuckPanel = _vm.Page.Decision;
        Assert.NotNull(stuckPanel);

        var approval = Approval("r1", At);
        _vm.Apply(project, [approval]);
        _vm.Apply(project, [approval]); // a reload: the same item
        _time.Advance(TimeSpan.FromSeconds(3)); // the wait time ticks

        Assert.Equal([NeedsYouText.Arrived(NeedsYouText.RunCommand)], _arrived);
        Assert.Equal(["cmd:r1", "wait:012/T04/rejections"], _vm.Rows.Select(r => r.Key));
        Assert.Equal(NeedsYouText.Waiting(2), _vm.Subtitle);
        Assert.Equal([WaitKind.Command, WaitKind.Stuck], _vm.NavLines.Select(l => l.Kind));
        Assert.Same(stuckPanel, _vm.Page.Decision); // the selected row stays selected; its panel (and any note) is kept
        Assert.NotNull(_vm.Lane.Approval); // the lane shows the feature's first item: the command
        Assert.Equal("waiting 0:03", _vm.Lane.Approval!.Waited);
    }

    /// <summary>Review F-01, the real order: the resolution's event reaches the list before <c>Resolve</c> returns.</summary>
    [Fact]
    public async Task Answer_ItemLeavesBeforeTheAnswerReturns_ThePanelKeepsItsPlace_ThenLeaves()
    {
        var project = Project;
        _vm.Apply(project, [Approval("r1", At)]);
        _vm.Select("cmd:r1");
        var panel = _vm.Page.Approval!;
        Assert.Same(panel, _vm.Lane.Approval);
        (object? Page, object? Lane) whileAnswering = default;
        _resolve = (_, d) =>
        {
            _vm.Apply(project, []); // PermissionResolved, posted before the continuation
            whileAnswering = (_vm.Page.Approval, _vm.Lane.Approval);
            return Task.FromResult(new ResolveResult(ResolveStatus.Resolved, d));
        };

        await panel.AllowCommand.ExecuteAsync(null);

        Assert.Same(panel, whileAnswering.Page); // kept while it is being answered
        Assert.Same(panel, whileAnswering.Lane); // the lane does not switch to the stuck task meanwhile
        Assert.Equal((1, NeedsYouText.AllowedOnce), (_answered, panel.Outcome));
        Assert.Same(panel, _vm.Page.Approval); // its outcome is on screen (Confirm)
        Assert.Same(panel, _vm.Lane.Approval);
        Assert.Equal("command", _vm.Word);
        _vm.Apply(project, []); // a reload while it lingers changes nothing
        Assert.Same(panel, _vm.Lane.Approval);

        _time.Advance(NeedsYouViewModel.ResolvedLinger);

        Assert.Null(_vm.Page.Approval);
        Assert.Null(_vm.Lane.Approval);
        Assert.Equal("wait:012/T04/rejections", _vm.Page.Key);
        Assert.Equal("wait:012/T04/rejections", _vm.Lane.Key);
    }

    /// <summary>
    /// M3-18 (found by the app exit eval): the linger's timer fires a millisecond before the clock says the outcome has lingered
    /// long enough, as a system timer counting whole milliseconds can. Nothing else is posted after it, yet the lane must still
    /// move on to the next item.
    /// </summary>
    [Fact]
    public async Task Answer_LingerTimerFiresEarly_TheLaneStillMovesOnToTheNextItem()
    {
        var early = new EarlyTimers(_time);
        var vm = new NeedsYouViewModel(new NeedsYouServices(early, new InlineDispatcher(), new FakeClipboard(), new FakeLauncher(),
            (r, d) => _resolve(r, d), (_, _, _, _, _, _) => null, (_, _, _, _) => null));
        var project = Project;
        vm.Apply(project, [Approval("r1", At)]);
        var panel = vm.Lane.Approval!;
        await panel.AllowCommand.ExecuteAsync(null);
        vm.Apply(project, []); // the command left the broker; the stuck task is next on the lane

        _time.Advance(NeedsYouViewModel.ResolvedLinger); // the first timer fired 1 ms early: still lingering by the clock
        _time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Null(vm.Lane.Approval);
        Assert.Equal("wait:012/T04/rejections", vm.Lane.Key);
        vm.Dispose();
    }

    /// <summary>The manual clock, with every timer due one millisecond before it was asked to be.</summary>
    private sealed class EarlyTimers(ManualTimeProvider inner) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            inner.CreateTimer(callback, state, dueTime > TimeSpan.FromMilliseconds(1) ? dueTime - TimeSpan.FromMilliseconds(1) : dueTime, period);
    }

    /// <summary>The other order: the answer returns first, the item leaves on the next read.</summary>
    [Fact]
    public async Task Answer_ItemLeavesAfterTheAnswer_TheOutcomeLingers_ThenTheListMovesOn()
    {
        var project = Project;
        _vm.Apply(project, [Approval("r1", At)]);
        _vm.Select("cmd:r1");
        var panel = _vm.Page.Approval!;

        await panel.AllowCommand.ExecuteAsync(null);
        _vm.Apply(project, []);

        Assert.Same(panel, _vm.Page.Approval);
        Assert.Same(panel, _vm.Lane.Approval);
        _time.Advance(NeedsYouViewModel.ResolvedLinger);
        Assert.Null(_vm.Page.Approval);
        Assert.Equal("wait:012/T04/rejections", _vm.Page.Key);
    }

    [Fact]
    public async Task Answer_OnlyItem_PageIsNotEmptyWhileTheOutcomeShows()
    {
        var project = Project with { Snapshot = Project.Snapshot! with { NeedsYou = [], Queue = [] } }; // nothing else waits or asks
        _vm.Apply(project, [Approval("r1", At)]);
        var panel = _vm.Page.Approval!;
        _resolve = (_, d) =>
        {
            _vm.Apply(project, []);
            return Task.FromResult(new ResolveResult(ResolveStatus.Resolved, d));
        };

        await panel.AllowCommand.ExecuteAsync(null);

        Assert.Equal((false, "command", 0), (_vm.IsEmpty, _vm.Word, _vm.Count));
        _time.Advance(NeedsYouViewModel.ResolvedLinger);
        Assert.Equal((true, "empty"), (_vm.IsEmpty, _vm.Word));
    }

    [Fact]
    public async Task Answer_Fails_AfterTheItemLeft_TheProblemShowsAMoment_ThenThePanelLeaves()
    {
        var project = Project;
        _vm.Apply(project, [Approval("r1", At)]);
        _vm.Select("cmd:r1");
        var panel = _vm.Page.Approval!;
        _resolve = (_, _) =>
        {
            _vm.Apply(project, []);
            throw new InvalidOperationException("the session is gone");
        };

        await panel.AllowCommand.ExecuteAsync(null);

        Assert.Equal((0, NeedsYouText.ApprovalFailed, false), (_answered, panel.ProblemText, panel.IsBusy));
        Assert.Same(panel, _vm.Page.Approval);
        _time.Advance(NeedsYouViewModel.ResolvedLinger);
        Assert.Null(_vm.Page.Approval); // nothing holds it any more
    }

    [Fact]
    public void Apply_AnItemThatLeftAndCameBack_IsAnnouncedAgain_AFailedReadForgetsNothing()
    {
        var project = Project;
        _vm.Apply(project, []);
        _vm.Apply(project, [Approval("r1", At)]);
        _vm.Apply(project with { Phase = ProjectPhase.Opening, Snapshot = null }, [Approval("r1", At)]); // no read: nothing forgotten
        _vm.Apply(project, [Approval("r1", At)]);
        Assert.Single(_arrived);

        _vm.Apply(project, []);
        _vm.Apply(project, [Approval("r1", At)]);

        Assert.Equal(2, _arrived.Count);
    }

    [Fact]
    public async Task Dispose_ALingerRebuildPostedBefore_RunsAfter_ChangesNothing()
    {
        using var ui = new Session.QueuedDispatcher();
        var vm = new NeedsYouViewModel(new NeedsYouServices(_time, ui, new FakeClipboard(), new FakeLauncher(),
            (_, d) => Task.FromResult(new ResolveResult(ResolveStatus.Resolved, d)), (_, _, _, _, _, _) => null, (_, _, _, _) => null));
        var project = Project;
        vm.Apply(project, [Approval("r1", At)]);
        vm.Select("cmd:r1");
        var panel = vm.Page.Approval!;
        await panel.AllowCommand.ExecuteAsync(null);
        vm.Apply(project, []);
        _time.Advance(NeedsYouViewModel.ResolvedLinger); // the linger's rebuild is posted, not yet run

        vm.Dispose();
        ui.Drain();

        Assert.Same(panel, vm.Page.Approval); // the window closed: nothing rebuilt
    }

    [Fact]
    public void Apply_NoProject_IsEmpty_AndTheFirstReadOfTheNextAnnouncesNothing()
    {
        _vm.Apply(null, []);
        Assert.Equal(("empty", true, 0), (_vm.Word, _vm.IsEmpty, _vm.Count));

        _vm.Apply(Project, [Approval("r1", At)]);

        Assert.Empty(_arrived);
    }

    public void Dispose()
    {
        _vm.Dispose();
        _repo.Dispose();
    }
}
