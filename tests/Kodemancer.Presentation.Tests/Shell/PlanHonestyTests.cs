using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-22c (owner run 2026-12-11): no "Planning stopped before the plan was ready" beside a plan ready to approve, and scope
/// lines that name the path and merge (gap4 NOTES, ScopeCite). The planner is a fake; nothing calls a model.
/// </summary>
public sealed class PlanHonestyTests
{
    private readonly ConversationRig _rig = new();

    private ConversationViewModel Vm => _rig.ViewModel;

    private const string Tasks = ".kodemancer/specs/015/tasks/";

    [Fact]
    public async Task Send_ChangeStoppedBesideAReadyPlan_NoStopPanelAndApproveStaysOn_M3_22c()
    {
        using var repo = AppFixtures.Planning();
        await Vm.OpenAsync(repo.Root, "015");
        _rig.Planner.Answer = _ => new PlanCallResult(PlannerEnd.Cancelled, PlannerCodes.PlannerStopped, null);

        Vm.ReplyText = "Split the mail task.";
        await Vm.SendCommand.ExecuteAsync(null);

        Assert.Null(Vm.Panel);
        Assert.False(Vm.HasPanel);
        Assert.True(Vm.CanApprove);
        Assert.Equal("The plan is on the right: 5 tasks.", Vm.PlanLine);
    }

    [Fact]
    public async Task SendAnswers_PlannedWhileTheShownSnapshotWasMidCall_NeverShowsPlanningStopped_M3_22c()
    {
        using var repo = AppFixtures.Base();
        await Vm.OpenAsync(repo.Root, "013");
        Vm.Questions[0].Options[0].IsChosen = true;
        Vm.Questions[1].Options[0].IsChosen = true;
        var panels = new List<string?>();
        Vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ConversationViewModel.Panel))
                panels.Add(Vm.Panel?.Title);
        };
        // Mid-call: the answers are saved and the planner is at work (phase Planning, no plan yet); a feed refresh reads that.
        _rig.Planner.Effect = _ =>
        {
            var state = repo.PathOf(".kodemancer/state/013.planner.json");
            var saved = File.ReadAllText(state);
            File.WriteAllText(state, saved.Replace("\"AWAITING_ANSWERS\"", "\"PLANNING\"", StringComparison.Ordinal));
            Vm.RefreshAsync().GetAwaiter().GetResult();
            File.WriteAllText(state, saved); // what the call leaves on disk is read after it ends
        };

        await Vm.SendAnswersCommand.ExecuteAsync(null);

        Assert.DoesNotContain(ConversationText.StoppedTitle, panels);
        Assert.False(Vm.HasPanel);
    }

    [Fact]
    public async Task Send_MidCallReadLandsAfterTheCallEnded_NeverShowsPlanningStopped_M3_22c()
    {
        using var gate = new ManualResetEventSlim(false);
        var armed = 0;
        var rig = new ConversationRig(settingsCap: _ =>
        {
            if (Interlocked.Exchange(ref armed, 0) == 1)
                gate.Wait(TimeSpan.FromSeconds(30)); // the mid-call read waits here, before it reads the disk
            return null;
        });
        var vm = rig.ViewModel;
        using var repo = AppFixtures.Planning();
        await vm.OpenAsync(repo.Root, "015");
        var state = repo.PathOf(".kodemancer/state/015.planner.json");
        var specDir = repo.PathOf(".kodemancer/specs/015");
        var aside = specDir + "-aside";
        var saved = File.ReadAllText(state);
        Task? late = null;
        var panels = new List<string?>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ConversationViewModel.Panel))
                panels.Add(vm.Panel?.Title);
            if (e.PropertyName == nameof(ConversationViewModel.IsThinking) && !vm.IsThinking && late is { } pending)
            {
                late = null;
                gate.Set(); // the call has ended: the mid-call read now reads the mid-call disk and lands
                pending.GetAwaiter().GetResult();
                Directory.Move(aside, specDir);
                File.WriteAllText(state, saved);
            }
        };
        rig.Planner.Effect = _ =>
        {
            // Mid-call: the planner is at work (phase Planning, no plan on disk); a feed read starts and is slow.
            File.WriteAllText(state, saved.Replace("\"CHECKED\"", "\"PLANNING\"", StringComparison.Ordinal));
            Directory.Move(specDir, aside);
            armed = 1;
            late = vm.RefreshAsync(); // started now (mid-call); its disk read waits at the gate
        };

        vm.ReplyText = "Split the mail task.";
        await vm.SendCommand.ExecuteAsync(null);

        Assert.DoesNotContain(ConversationText.StoppedTitle, panels);
        Assert.Null(vm.Panel);
        Assert.True(vm.CanApprove);
    }

    [Fact]
    public async Task Open_SameFileCitedByTwoTasks_OneLineNamingItAndBothTasks_M3_22c()
    {
        using var repo = AppFixtures.Planning();
        Cite(repo, "T01.md", "docs/statements.md");
        Cite(repo, "T04.md", "docs/statements.md");
        Cite(repo, "T04.md", "dist/");

        await Vm.OpenAsync(repo.Root, "015");

        var lines = Vm.Pane!.Warnings.Where(w => w.Code == PlanCodes.ScopeCite).Select(w => w.Text).ToList();
        var number = Vm.Pane.Tasks.Select((t, i) => (t.TaskId, i + 1)).ToDictionary(p => p.TaskId, p => p.Item2);
        Assert.Equal([$"Tasks {number["T01"]} and {number["T04"]} mention docs/statements.md, a file they are not allowed to change."], lines);
        Assert.True(Vm.CanApprove);
    }

    [Fact]
    public void ScopeCite_Wording_FollowsTheMockup()
    {
        Assert.Equal("Task 1 mentions docs/, a folder it is not allowed to change.", ConversationText.ScopeCite([1], "docs/"));
        Assert.Equal("Tasks 2 and 4 mention src/server.ts, a file they are not allowed to change.", ConversationText.ScopeCite([2, 4], "src/server.ts"));
        Assert.Equal("Tasks 1, 2 and 6 mention a.md, a file they are not allowed to change.", ConversationText.ScopeCite([1, 2, 6], "a.md"));
    }

    private static void Cite(FixtureRepo repo, string file, string path)
    {
        var full = repo.PathOf(Tasks + file);
        File.WriteAllText(full, File.ReadAllText(full).Replace("## Objective\n", "## Objective\nAlso keep " + path + " in mind. ", StringComparison.Ordinal));
    }
}
