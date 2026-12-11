using Kodemancer.Core.Catalog;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Hosting.Delivery;
using LibGit2Sharp;

namespace Kodemancer.Hosting.Tests.Delivery;

/// <summary>
/// M3-23: the offer is read without a model call (an open project never spends, owner), and a Kodemancer project cloned
/// elsewhere gets its local state rebuilt from Git through the reconciler (DLV-001), with nothing run.
/// </summary>
public sealed class IntakeServiceTests : IDisposable
{
    private const string Config =
        """
        { "connections": [ { "id": "claude", "protocol": "anthropic" } ],
          "tiers": { "deep": { "connection": "claude", "model": "claude-sonnet-4-5" } } }
        """;

    private const string Catalog =
        """{"anthropic":{"models":{"claude-sonnet-4-5":{"tool_call":true,"cost":{"input":3,"output":15},"limit":{"context":200000,"output":8000}}}}}""";

    private static readonly Signature Sig = new("T", "t@example.invalid", DateTimeOffset.UnixEpoch);

    private readonly HostingSandbox _box = new();

    public IntakeServiceTests() => Repository.Init(_box.Repo);

    public void Dispose() => _box.Dispose();

    private static ModelCatalog Priced() => ModelCatalog.Parse(Catalog).Value;

    private void Commit(int files, string folder = "src")
    {
        using var repo = new Repository(_box.Repo);
        for (var i = 0; i < files; i++)
        {
            var rel = $"{folder}/f{i}.txt";
            Directory.CreateDirectory(Path.Combine(_box.Repo, folder));
            File.WriteAllText(Path.Combine(_box.Repo, rel), i + "\n");
            Commands.Stage(repo, rel);
        }
        repo.Commit("code", Sig, Sig);
    }

    [Fact]
    public void Read_NoAiService_StillReadsTheRepository_AndSaysWhy()
    {
        Commit(3);
        var offer = IntakeService.Read(_box.Context(), _box.Repo, () => ModelCatalog.Empty, null, null).Value;

        Assert.NotNull(offer.Binding);
        Assert.True(offer.HasCode);
        Assert.Null(offer.Health.Blocking);
        Assert.Equal(2.00m, offer.Cap);
        Assert.False(Directory.Exists(Path.Combine(_box.Repo, ".kodemancer"))); // reading the offer writes nothing
    }

    [Fact]
    public void Read_Priced_EstimatesFromTheCatalog_AndAProjectLimitLowersTheCap()
    {
        Commit(30, "api");
        Commit(25, "web");
        _box.SetKey("claude", HostingSandbox.FakeKey);
        var config = _box.WriteConfig(Config);

        var offer = IntakeService.Read(_box.Context(), _box.Repo, Priced, config, 1.50m).Value;

        Assert.Null(offer.Binding);
        Assert.Equal(("claude-sonnet-4-5", true, 1.50m, false), (offer.Model, offer.Priced, offer.Cap, offer.Large));
        Assert.Equal(0.56m, offer.Usd); // (120,000 + 55 x 100) input and 12,000 output tokens at $3 / $15
        Assert.Equal(["api", "web"], offer.Parts.Select(p => p.Folder));
    }

    [Fact]
    public void Read_NoCommits_IsTheBlockingState_WithNoSurvey()
    {
        var offer = IntakeService.Read(_box.Context(), _box.Repo, () => ModelCatalog.Empty, null, null).Value;

        Assert.Equal(GitHealthCodes.NoCommits, offer.Health.Blocking);
        Assert.False(offer.HasCode);
    }

    [Fact]
    public void Rebuild_ClonedWithoutState_RebuildsFromGitAndMarksWhatIsIntegrated()
    {
        Commit(1);
        var paths = new DeliveryPaths(_box.Repo);
        Directory.CreateDirectory(paths.TasksDir("S1"));
        File.WriteAllText(paths.SpecFile("S1"), Plan.Spec);
        File.WriteAllText(paths.TaskFile("S1", "T1"), Plan.Task("T1", "[]"));
        File.WriteAllText(paths.TaskFile("S1", "T2"), Plan.Task("T2", "[T1]"));
        Assert.Null(ApprovalService.Approve(_box.Context(), _box.Repo, "S1").Error);
        using (var repo = new Repository(_box.Repo))
        {
            // T1 was integrated on the other computer; the integration branch reached this clone only as origin's.
            var branch = repo.Branches["kodemancer/S1"];
            var c = repo.ObjectDatabase.CreateCommit(Sig, Sig, "feat(S1): T1 - Task T1\n", branch.Tip.Tree, [branch.Tip], prettifyMessage: false);
            repo.Refs.Add("refs/remotes/origin/kodemancer/S1", c.Id);
            repo.Branches.Remove("kodemancer/S1");
        }
        Directory.Delete(paths.StateDir, recursive: true);
        Directory.Delete(Path.Combine(paths.Root, "specs"), recursive: true);

        Assert.True(ProjectRebuild.Needed(_box.Repo));
        var report = ProjectRebuild.Run(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.Empty(report.Problems);
        Assert.Equal(new RebuiltFeature("S1", "A spec", 1, 2), Assert.Single(report.Rebuilt));
        var state = new StateStore(paths).Load("S1").Value.State!;
        Assert.Equal([DeliveryTaskStatus.Done, DeliveryTaskStatus.Todo], state.Tasks.Select(t => t.Status));
        Assert.True(state.Delivering);
        Assert.Null(state.BaseBranch); // review F-05: unknown in a clone, never guessed from the checked-out branch
        Assert.True(File.Exists(paths.TaskFile("S1", "T2")));
        using (var repo = new Repository(_box.Repo))
            Assert.NotNull(repo.Branches["kodemancer/S1"]);
        Assert.False(ProjectRebuild.Needed(_box.Repo)); // done once: the state folder exists now
        Assert.Empty(ProjectRebuild.Run(_box.Repo, DateTimeOffset.UnixEpoch).Rebuilt); // idempotent
    }

    /// <summary>An approved S1 whose two tasks are integrated on kodemancer/S1; the clone's state and spec folders removed.</summary>
    private (DeliveryPaths Paths, string Tip) IntegratedClone(bool intoHead, bool keepSpecs = false, bool remoteOnly = false, bool noRef = false,
        bool onlyT1 = false)
    {
        Commit(1);
        var paths = new DeliveryPaths(_box.Repo);
        Directory.CreateDirectory(paths.TasksDir("S1"));
        File.WriteAllText(paths.SpecFile("S1"), Plan.Spec);
        File.WriteAllText(paths.TaskFile("S1", "T1"), Plan.Task("T1", "[]"));
        File.WriteAllText(paths.TaskFile("S1", "T2"), Plan.Task("T2", "[T1]"));
        Assert.Null(ApprovalService.Approve(_box.Context(), _box.Repo, "S1").Error);
        string tip;
        using (var repo = new Repository(_box.Repo))
        {
            var branch = repo.Branches["kodemancer/S1"];
            var t1 = repo.ObjectDatabase.CreateCommit(Sig, Sig, "feat(S1): T1 - Task T1\n", branch.Tip.Tree, [branch.Tip], prettifyMessage: false);
            var t2 = onlyT1 ? t1 : repo.ObjectDatabase.CreateCommit(Sig, Sig, "feat(S1): T2 - Task T2\n", t1.Tree, [t1], prettifyMessage: false);
            repo.Refs.UpdateTarget(repo.Refs["refs/heads/kodemancer/S1"], t2.Id);
            if (intoHead)
                repo.Refs.UpdateTarget(repo.Refs[repo.Head.CanonicalName], t2.Id); // delivered: the checked-out branch holds the tip
            tip = t2.Sha;
            if (noRef)
                repo.Branches.Remove("kodemancer/S1"); // a normal clone: the integration branch was never pushed
            if (remoteOnly)
            {
                repo.Refs.Add("refs/remotes/origin/kodemancer/S1", t2.Id); // the clone has the branch only as origin's
                repo.Branches.Remove("kodemancer/S1");
            }
        }
        Directory.Delete(paths.StateDir, recursive: true);
        if (!keepSpecs)
            Directory.Delete(Path.Combine(paths.Root, "specs"), recursive: true);
        return (paths, tip);
    }

    [Fact]
    public void Rebuild_EveryTaskIntegratedAndTheTipInTheBase_IsDeliveredAndSavedCompleted_F06()
    {
        var (paths, _) = IntegratedClone(intoHead: true);

        var report = ProjectRebuild.Run(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.Equal((1, 0, 0), (report.Delivered, report.Rebuilt.Count, report.Problems.Count));
        var state = new StateStore(paths).Load("S1").Value.State!; // round 2 F-06: saved completed, never offered to run again
        Assert.Equal(SpecStatus.Completed, state.Status);
        Assert.All(state.Tasks, t => Assert.Equal(DeliveryTaskStatus.Done, t.Status));
        Assert.Null(state.BaseBranch);
        Assert.False(ProjectRebuild.Needed(_box.Repo)); // the card is shown once
    }

    [Fact]
    public void Rebuild_RemoteOnlyBranchDelivered_IsDeliveredWithNoBranchOrStateMade_F05()
    {
        var (paths, _) = IntegratedClone(intoHead: true, remoteOnly: true);

        var report = ProjectRebuild.Run(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.Equal((1, 0, 0), (report.Delivered, report.Rebuilt.Count, report.Problems.Count));
        using (var repo = new Repository(_box.Repo))
            Assert.Null(repo.Branches["kodemancer/S1"]); // no branch made for delivered work
        Assert.Equal(SpecStatus.Completed, new StateStore(paths).Load("S1").Value.State!.Status);
        Assert.False(ProjectRebuild.Needed(_box.Repo));
    }

    [Fact]
    public void Rebuild_DeliveredHistoryOnHeadWithNoIntegrationRef_IsSavedCompleted_F07()
    {
        var (paths, _) = IntegratedClone(intoHead: true, keepSpecs: true, noRef: true);
        Assert.Contains("status: DRAFT", File.ReadAllText(paths.SpecFile("S1")), StringComparison.Ordinal);
        Assert.True(ProjectRebuild.Needed(_box.Repo));

        var report = ProjectRebuild.Run(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.Equal((1, 0, 0), (report.Delivered, report.Rebuilt.Count, report.Problems.Count));
        var state = new StateStore(paths).Load("S1").Value.State!;
        Assert.Equal(SpecStatus.Completed, state.Status);
        Assert.All(state.Tasks, t => Assert.Equal(DeliveryTaskStatus.Done, t.Status));
        Assert.Null(state.BaseBranch);
        using (var repo = new Repository(_box.Repo))
            Assert.Null(repo.Branches["kodemancer/S1"]); // no branch made
        Assert.False(ProjectRebuild.Needed(_box.Repo)); // settled: not rebuilt on every open
    }

    [Fact]
    public void Rebuild_PlanOnHeadButATaskNotIntegrated_SavesNothingAndSaysSo_F07()
    {
        var (paths, _) = IntegratedClone(intoHead: true, keepSpecs: true, noRef: true, onlyT1: true);

        var report = ProjectRebuild.Run(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.Equal(0, report.Delivered);
        var problem = Assert.Single(report.Problems);
        Assert.Equal(RebuildCodes.PartlyIntegrated, problem.Code);
        Assert.Contains("T2", problem.Detail, StringComparison.Ordinal);
        Assert.Null(new StateStore(paths).Load("S1").Value.State);
    }

    [Fact]
    public void Rebuild_PlainPlanNotOnHead_StaysUnsaved_F07()
    {
        var (paths, _) = IntegratedClone(intoHead: false, keepSpecs: true, noRef: true);

        var report = ProjectRebuild.Run(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.Equal((0, 0, 0), (report.Delivered, report.Rebuilt.Count, report.Problems.Count));
        Assert.Null(new StateStore(paths).Load("S1").Value.State);
    }

    [Fact]
    public void Rebuild_EveryTaskIntegratedButNotInTheBase_IsReadyToDeliverNotDelivered_F05()
    {
        var (paths, _) = IntegratedClone(intoHead: false);

        var report = ProjectRebuild.Run(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.Equal(0, report.Delivered);
        var feature = Assert.Single(report.Rebuilt);
        Assert.True(feature.ReadyToDeliver);
        var state = new StateStore(paths).Load("S1").Value.State!;
        Assert.Equal(SpecStatus.InProgress, state.Status);
        Assert.Null(state.BaseBranch);
    }

    [Fact]
    public void Rebuild_CompletedSpecThatStillHasItsBranch_IsCountedOnce_F05()
    {
        var (paths, _) = IntegratedClone(intoHead: false, keepSpecs: true);
        File.WriteAllText(paths.SpecFile("S1"), Plan.Spec.Replace("status: DRAFT", "status: COMPLETED", StringComparison.Ordinal));

        var report = ProjectRebuild.Run(_box.Repo, DateTimeOffset.UnixEpoch);

        Assert.Equal((1, 0, 0), (report.Delivered, report.Rebuilt.Count, report.Problems.Count));
        Assert.Null(new StateStore(paths).Load("S1").Value.State);
        Assert.False(ProjectRebuild.Needed(_box.Repo));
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
