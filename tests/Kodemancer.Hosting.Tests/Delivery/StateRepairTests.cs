using Kodemancer.Core.Delivery;
using Kodemancer.Hosting.Delivery;
using LibGit2Sharp;

namespace Kodemancer.Hosting.Tests.Delivery;

/// <summary>
/// M3-36: a damaged state file is copied aside and the feature rebuilt from Git with M3-23's machinery, under its run lock;
/// a newer app's file, a held lock and a feature Git knows nothing of are left as they were.
/// </summary>
public sealed class StateRepairTests : IDisposable
{
    private static readonly Signature Sig = new("T", "t@example.invalid", DateTimeOffset.UnixEpoch);

    private readonly HostingSandbox _box = new();

    public StateRepairTests() => Repository.Init(_box.Repo);

    public void Dispose() => _box.Dispose();

    private DeliveryPaths Paths => new(_box.Repo);

    /// <summary>S1 approved here (its state names the checked-out branch), with T1 integrated; the HEAD branch's name.</summary>
    private string Approved(bool t1IntoHead = false, bool noRef = false)
    {
        using (var repo = new Repository(_box.Repo))
        {
            Directory.CreateDirectory(Path.Combine(_box.Repo, "src"));
            File.WriteAllText(Path.Combine(_box.Repo, "src", "a.txt"), "a\n");
            Commands.Stage(repo, "src/a.txt");
            repo.Commit("code", Sig, Sig);
        }
        Directory.CreateDirectory(Paths.TasksDir("S1"));
        File.WriteAllText(Paths.SpecFile("S1"), Plan.Spec);
        File.WriteAllText(Paths.TaskFile("S1", "T1"), Plan.Task("T1", "[]"));
        File.WriteAllText(Paths.TaskFile("S1", "T2"), Plan.Task("T2", "[T1]"));
        Assert.Null(ApprovalService.Approve(_box.Context(), _box.Repo, "S1").Error);
        using (var repo = new Repository(_box.Repo))
        {
            var branch = repo.Branches["kodemancer/S1"];
            var t1 = repo.ObjectDatabase.CreateCommit(Sig, Sig, "feat(S1): T1 - Task T1\n", branch.Tip.Tree, [branch.Tip], prettifyMessage: false);
            repo.Refs.UpdateTarget(repo.Refs["refs/heads/kodemancer/S1"], t1.Id);
            if (t1IntoHead)
                repo.Refs.UpdateTarget(repo.Refs[repo.Head.CanonicalName], t1.Id);
            if (noRef)
                repo.Branches.Remove("kodemancer/S1");
            return repo.Head.FriendlyName;
        }
    }

    private string[] Copies() => Directory.GetFiles(Paths.StateDir, "S1.json.damaged-*");

    [Fact]
    public void RepairDamaged_BrokenState_CopiedAsideAndRebuiltFromTheIntegrationBranch_BaseKeptFromTheBytes()
    {
        var head = Approved();
        var broken = "{ \"spec_id\": \"S1\", \"base_branch\": \"" + head + "\", \"tasks\": [ oops";
        File.WriteAllText(Paths.StateFile("S1"), broken);

        var report = ProjectRebuild.RepairDamaged(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.Empty(report.Problems);
        Assert.Equal(new RebuiltFeature("S1", "A spec", 1, 2), Assert.Single(report.Rebuilt));
        var state = new StateStore(Paths).Load("S1").Value.State!;
        Assert.Equal([DeliveryTaskStatus.Done, DeliveryTaskStatus.Todo], state.Tasks.Select(t => t.Status));
        Assert.Equal(head, state.BaseBranch);
        Assert.Equal(broken, File.ReadAllText(Assert.Single(Copies()))); // the person's bytes kept
        Assert.Empty(ProjectRebuild.RepairDamaged(_box.Repo, DateTimeOffset.UnixEpoch).Rebuilt); // idempotent
    }

    [Fact]
    public void RepairDamaged_KilledAfterTheCopyOnce_RepairedOnTheNextOpen_BothCopiesKept_OtherStateFilesUntouched()
    {
        Approved();
        File.WriteAllText(Paths.StateFile("S1"), "broken");
        File.WriteAllText(Paths.StateFile("S1") + ".damaged-19700101T000000000Z", "broken"); // a kill after the copy, before the save
        File.WriteAllText(Paths.PlannerFile("S1"), "{ not a state }");
        File.WriteAllText(Paths.QueueFile, "[]");

        var report = ProjectRebuild.RepairDamaged(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.Single(report.Rebuilt);
        Assert.Equal(2, Copies().Length);
        Assert.DoesNotContain(Directory.GetFiles(Paths.StateDir, "*.damaged-*"), f => !Path.GetFileName(f).StartsWith("S1.json.", StringComparison.Ordinal));
        Assert.Equal("{ not a state }", File.ReadAllText(Paths.PlannerFile("S1")));
    }

    [Fact]
    public void RepairDamaged_NamedBaseNoLongerHoldsTheApproval_BaseUnknown()
    {
        Approved();
        using (var repo = new Repository(_box.Repo))
        {
            var orphan = repo.ObjectDatabase.CreateCommit(Sig, Sig, "elsewhere\n", repo.Head.Tip.Tree, [], prettifyMessage: false);
            repo.Branches.Add("elsewhere", orphan);
        }
        File.WriteAllText(Paths.StateFile("S1"), "{ \"base_branch\": \"elsewhere\" ");

        ProjectRebuild.RepairDamaged(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.Null(new StateStore(Paths).Load("S1").Value.State!.BaseBranch);
    }

    [Fact]
    public void RepairDamaged_NoBaseInTheBytes_BaseUnknown_NeverGuessed()
    {
        Approved();
        File.WriteAllText(Paths.StateFile("S1"), "not json at all");

        ProjectRebuild.RepairDamaged(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.Null(new StateStore(Paths).Load("S1").Value.State!.BaseBranch);
    }

    [Fact]
    public void RepairDamaged_PartlyIntegratedOnHead_IntegrationBranchMadeAtHead_RestStillRuns()
    {
        var head = Approved(t1IntoHead: true, noRef: true);
        File.WriteAllText(Paths.StateFile("S1"), "{ \"base_branch\": \"" + head + "\" ");

        var report = ProjectRebuild.RepairDamaged(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.Empty(report.Problems);
        var state = new StateStore(Paths).Load("S1").Value.State!;
        Assert.Equal(SpecStatus.InProgress, state.Status);
        Assert.Equal([DeliveryTaskStatus.Done, DeliveryTaskStatus.Todo], state.Tasks.Select(t => t.Status));
        using var repo = new Repository(_box.Repo);
        Assert.Equal(repo.Head.Tip.Sha, repo.Branches["kodemancer/S1"].Tip.Sha);
    }

    [Fact]
    public void RepairDamaged_NewerAppsState_LeftAlone()
    {
        Approved();
        const string newer = "{ \"version\": 99, \"spec_id\": \"S1\" }";
        File.WriteAllText(Paths.StateFile("S1"), newer);

        var report = ProjectRebuild.RepairDamaged(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.False(report.Any);
        Assert.Equal(newer, File.ReadAllText(Paths.StateFile("S1")));
        Assert.Empty(Copies());
    }

    [Fact]
    public void RepairDamaged_RunLockHeld_LeftAlone()
    {
        Approved();
        File.WriteAllText(Paths.StateFile("S1"), "broken");
        using var held = RunLock.Acquire(Paths.LockFile("S1"), new SystemProcessProbe()).Value;

        ProjectRebuild.RepairDamaged(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.Equal("broken", File.ReadAllText(Paths.StateFile("S1")));
    }

    [Fact]
    public void RepairDamaged_NothingInGit_PutBackAsItWas()
    {
        Approved(noRef: true); // the plan commit lived only on the removed integration branch
        File.WriteAllText(Paths.StateFile("S1"), "broken");

        var report = ProjectRebuild.RepairDamaged(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.Equal(RepairCodes.NothingInGit, Assert.Single(report.Problems).Code);
        Assert.Equal("broken", File.ReadAllText(Paths.StateFile("S1"))); // never touched
        Assert.Empty(Copies()); // and no copy piles up on every open
    }

    /// <summary>Review F-03: the approval is the plan commit's: a task file edited after approval waits for approval (DLV-005).</summary>
    [Fact]
    public void RepairDamaged_TaskFileEditedAfterApproval_ItsApprovalIsThePlanCommits_RunWaits()
    {
        Approved();
        File.WriteAllText(Paths.TaskFile("S1", "T2"), Plan.Task("T2", "[T1]") + "\nAlso delete the tests.\n");
        File.WriteAllText(Paths.StateFile("S1"), "broken");

        Assert.Empty(ProjectRebuild.RepairDamaged(_box.Repo, DateTimeOffset.UnixEpoch).Problems);

        var state = new StateStore(Paths).Load("S1").Value.State!;
        var folder = SpecFolder.Load(Paths, "S1").Value;
        var t2 = state.Tasks.Single(t => t.TaskId == "T2");
        Assert.NotNull(t2.ApprovalHash);
        Assert.NotEqual(folder.Hash("T2"), t2.ApprovalHash); // the runner parks it: "changed after approval; approve it again"
        Assert.Equal(AtomicFile.Hash(System.Text.Encoding.UTF8.GetBytes(Plan.Task("T2", "[T1]"))), t2.ApprovalHash);
        Assert.Equal(folder.Hash("T1"), state.Tasks.Single(t => t.TaskId == "T1").ApprovalHash);
    }

    /// <summary>Review F-03, M3-23's clone path: the same plan-commit approval when there is no local state at all.</summary>
    [Fact]
    public void Run_ClonedWithATaskFileEditedSinceApproval_ItsApprovalIsThePlanCommits()
    {
        Approved();
        Directory.Delete(Paths.StateDir, recursive: true); // as in a fresh clone: the state folder is ignored by Git
        File.WriteAllText(Paths.TaskFile("S1", "T2"), Plan.Task("T2", "[T1]") + "\nAlso delete the tests.\n");
        Assert.True(ProjectRebuild.Needed(_box.Repo));

        Assert.Empty(ProjectRebuild.Run(_box.Repo, DateTimeOffset.UnixEpoch).Problems);

        var t2 = new StateStore(Paths).Load("S1").Value.State!.Tasks.Single(t => t.TaskId == "T2");
        Assert.NotEqual(SpecFolder.Load(Paths, "S1").Value.Hash("T2"), t2.ApprovalHash);
    }

    /// <summary>Review F-03: a task added by an approved fix round is approved by that round's commit, not left unapproved.</summary>
    [Fact]
    public void RepairDamaged_TaskOfAnApprovedFixRound_ApprovedByThatRound()
    {
        Approved();
        var t3 = Plan.Task("T3", "[T2]");
        using (var repo = new Repository(_box.Repo))
        {
            var branch = repo.Branches["kodemancer/S1"];
            var blob = repo.ObjectDatabase.CreateBlob(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(t3)));
            var tree = repo.ObjectDatabase.CreateTree(TreeDefinition.From(branch.Tip.Tree).Add(".kodemancer/specs/S1/tasks/T3.md", blob, Mode.NonExecutableFile));
            var fix = repo.ObjectDatabase.CreateCommit(Sig, Sig, "fix(S1): fix 1 approved - More\n", tree, [branch.Tip], prettifyMessage: false);
            repo.Refs.UpdateTarget(repo.Refs["refs/heads/kodemancer/S1"], fix.Id);
        }
        File.WriteAllText(Paths.TaskFile("S1", "T3"), t3);
        File.WriteAllText(Paths.StateFile("S1"), "broken");

        Assert.Empty(ProjectRebuild.RepairDamaged(_box.Repo, DateTimeOffset.UnixEpoch).Problems);

        var state = new StateStore(Paths).Load("S1").Value.State!;
        Assert.Equal(SpecFolder.Load(Paths, "S1").Value.Hash("T3"), state.Tasks.Single(t => t.TaskId == "T3").ApprovalHash);
    }

    [Fact]
    public void RepairDamaged_TaskFileOnlyLineEndingsDiffer_StillApproved()
    {
        Approved();
        File.WriteAllText(Paths.TaskFile("S1", "T2"), Plan.Task("T2", "[T1]").Replace("\n", "\r\n", StringComparison.Ordinal));
        File.WriteAllText(Paths.StateFile("S1"), "broken");

        ProjectRebuild.RepairDamaged(_box.Repo, DateTimeOffset.UnixEpoch);

        var t2 = new StateStore(Paths).Load("S1").Value.State!.Tasks.Single(t => t.TaskId == "T2");
        Assert.Equal(SpecFolder.Load(Paths, "S1").Value.Hash("T2"), t2.ApprovalHash);
    }

    [Fact]
    public void RepairDamaged_BytesNameAKodemancerBranch_NeverTheBase()
    {
        Approved();
        File.WriteAllText(Paths.StateFile("S1"), "{ \"base_branch\": \"kodemancer/S1\" ");

        ProjectRebuild.RepairDamaged(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.Null(new StateStore(Paths).Load("S1").Value.State!.BaseBranch);
    }

    /// <summary>A valid plan (the file formats of M2-04).</summary>
    private static class Plan
    {
        public const string Spec = "---\nid: S1\ntitle: A spec\nstatus: DRAFT\n---\n\n## Context\nContext.\n\n## Approach\nApproach.\n\n"
            + "## Assumptions\n- none\n\n## Global Acceptance Criteria\n1. It works.\n";

        public static string Task(string id, string deps) =>
            $"---\nid: {id}\ntitle: Task {id}\ndepends_on: {deps}\nscope:\n  - src/**\ntier: normal\nskills: []\nproof:\n  - tool check\ncovers: [G1]\n---\n\n"
            + "## Objective\nDo it.\n\n## Acceptance Criteria\n1. It is done.\n";
    }
}
