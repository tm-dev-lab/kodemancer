using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Git;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tests.Git;

namespace Kodemancer.Core.Tests.Delivery.Plan;

public sealed class PlanApprovalTests
{
    private static readonly CommandPolicy Policy = new(allowed: ["dotnet build", "dotnet test*"]);
    private static readonly GitIdentity Id = GitIdentity.From("T", "t@example.invalid");
    private static readonly DateTimeOffset When = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static (PlanReport, TaskSet) Plan(params TaskDocument[] tasks)
    {
        var set = new TaskSet(tasks, []);
        return (PlanCheck.Run(PlanCheckTests.Spec(), set), set);
    }

    private static PlanApprovalDecision Decide(AutonomyMode mode, TaskDocument task, bool question = false, bool threshold = false,
        CommandPolicy? policy = null)
    {
        var (report, set) = Plan(task);
        return PlanApproval.Decide(mode, report, set, policy ?? Policy, question, threshold, windows: false);
    }

    [Fact]
    public void Decide_Guided_WaitsForApprove()
    {
        var d = Decide(AutonomyMode.Guided, PlanCheckTests.Task("T1"));
        Assert.Equal(ApprovalKind.WaitForApprove, d.Kind);
        Assert.Equal(ApprovalCodes.GuidedWaits, Assert.Single(d.Reasons).Code);
    }

    [Fact]
    public void Decide_AutonomousWithAllowedProofs_SelfApproves() =>
        Assert.Equal(ApprovalKind.SelfApprove, Decide(AutonomyMode.Autonomous, PlanCheckTests.Task("T1", proof: ["dotnet build", "dotnet test --no-build"])).Kind);

    [Fact]
    public void Decide_AutonomousEscalations_WaitWithEveryReason()
    {
        var d = Decide(AutonomyMode.Autonomous, PlanCheckTests.Task("T1", proof: ["make check"]), question: true, threshold: true);
        Assert.Equal(ApprovalKind.WaitForApprove, d.Kind);
        Assert.Equal([ApprovalCodes.OpenQuestion, ApprovalCodes.ThresholdExceeded, ApprovalCodes.ProofNotAllowed], d.Reasons.Select(r => r.Code));
    }

    [Fact]
    public void Decide_AutonomousWithASkillEditedOutsideAPlan_WaitsForAPerson_M3_22k()
    {
        var (report, set) = Plan(PlanCheckTests.Task("T1", proof: ["dotnet build"]));
        var edited = new PlanIssue(Core.Delivery.Skills.SkillCodes.EditedOutsidePlan, "the project skill `style` was changed outside a plan", "T1");

        var d = PlanApproval.Decide(AutonomyMode.Autonomous, report with { Warnings = [.. report.Warnings, edited] }, set, Policy, false, false, windows: false);

        Assert.Equal(ApprovalKind.WaitForApprove, d.Kind);
        Assert.Equal(edited, Assert.Single(d.Reasons));
    }

    [Fact]
    public void Decide_AutonomousImprovingASkillEditedOutsideAPlan_WaitsForAPerson()
    {
        var (report, set) = Plan(PlanCheckTests.Task("T1", proof: ["dotnet build"]));
        var improved = new PlanIssue(Core.Delivery.Skills.SkillCodes.EditedOutsidePlan,
            "the project skill `style` was written or changed outside a plan; approving this plan replaces that text", "T1");

        var d = PlanApproval.Decide(AutonomyMode.Autonomous, report with { Warnings = [improved] }, set, Policy, false, false, windows: false);

        Assert.Equal(ApprovalKind.WaitForApprove, d.Kind); // review F-01: never applied over the person's text without them
        Assert.Equal(improved, Assert.Single(d.Reasons));
    }

    [Fact]
    public void Decide_AskMode_NeverSelfApproves() =>
        Assert.Equal(ApprovalKind.WaitForApprove,
            Decide(AutonomyMode.Autonomous, PlanCheckTests.Task("T1"), policy: Policy with { Mode = PermissionMode.Ask }).Kind);

    [Fact]
    public void Decide_PlanErrors_RefuseInEveryMode()
    {
        var d = Decide(AutonomyMode.Autonomous, PlanCheckTests.Task("T1", deps: ["T9"]));
        Assert.Equal(ApprovalKind.Refused, d.Kind);
        Assert.Equal([ApprovalCodes.PlanHasErrors, PlanCodes.DependencyMissing], d.Reasons.Select(r => r.Code));
    }

    private static IReadOnlyList<PlanFile> Files(string task = "task one") =>
        PlanApproval.Files("S1", Encoding.UTF8.GetBytes("spec"), [("T1.md", Encoding.UTF8.GetBytes(task))]);

    [Fact]
    public void Approve_CreatesTheIntegrationBranchWithSpecAndTasks()
    {
        using var fx = new GitFixture();
        using var raw = fx.Init();
        var baseTip = GitFixture.Seed(raw).Sha;
        using var repo = GitRepository.Open(raw.Info.WorkingDirectory).Value;

        var outcome = PlanApproval.Approve(repo, "S1", baseTip, Files(), Id, When).Value;

        Assert.Equal("kodemancer/S1", outcome.Branch);
        Assert.False(outcome.AlreadyApproved);
        var tip = raw.Branches["kodemancer/S1"].Tip;
        Assert.Equal(outcome.Tip, tip.Sha);
        Assert.Equal(baseTip, Assert.Single(tip.Parents).Sha);
        Assert.Equal([".kodemancer/specs/S1/spec.md", ".kodemancer/specs/S1/tasks/T1.md", "a.txt"],
            GitTreeReader.Files(repo, tip.Sha).Value.Order(StringComparer.Ordinal));
        Assert.Equal(2, outcome.FileHashes.Count);
        Assert.Equal("refs/heads/main", raw.Head.CanonicalName);
    }

    [Fact]
    public void Approve_Resumed_FinishesIdempotently()
    {
        using var fx = new GitFixture();
        using var raw = fx.Init();
        var baseTip = GitFixture.Seed(raw).Sha;
        using var repo = GitRepository.Open(raw.Info.WorkingDirectory).Value;
        var first = PlanApproval.Approve(repo, "S1", baseTip, Files(), Id, When).Value;

        var again = PlanApproval.Approve(repo, "S1", baseTip, Files(), Id, When.AddMinutes(5)).Value;

        Assert.True(again.AlreadyApproved);
        Assert.Equal(first.Tip, again.Tip);
    }

    [Fact]
    public void Approve_BranchWithOtherContent_IsACodedRefusal()
    {
        using var fx = new GitFixture();
        using var raw = fx.Init();
        var baseTip = GitFixture.Seed(raw).Sha;
        using var repo = GitRepository.Open(raw.Info.WorkingDirectory).Value;
        var first = PlanApproval.Approve(repo, "S1", baseTip, Files(), Id, When).Value;

        var r = PlanApproval.Approve(repo, "S1", baseTip, Files("edited"), Id, When);

        Assert.Equal(ApprovalCodes.BranchDiffers, r.Error.Code);
        Assert.Equal(first.Tip, raw.Branches["kodemancer/S1"].Tip.Sha);
    }

    [Fact]
    public void Approve_BadInput_IsACodedResult()
    {
        using var fx = new GitFixture();
        using var raw = fx.Init();
        GitFixture.Seed(raw);
        using var repo = GitRepository.Open(raw.Info.WorkingDirectory).Value;
        Assert.Equal(DeliveryCodes.InvalidId, PlanApproval.Approve(repo, "bad id", GitRefs.Absent, Files(), Id, When).Error.Code);
        Assert.Equal(ApprovalCodes.GitFailed, PlanApproval.Approve(repo, "S1", "nope", Files(), Id, When).Error.Code);
    }

    [Fact]
    public void Decide_FullAutoWithoutAllowlist_NeverSelfApproves() =>
        Assert.Equal(ApprovalKind.WaitForApprove,
            Decide(AutonomyMode.Autonomous, PlanCheckTests.Task("T1"), policy: new CommandPolicy() { Mode = PermissionMode.FullAuto }).Kind);

    [Fact]
    public void Approve_LosesTheCasRace_IsJudgedLikeAResume()
    {
        using var fx = new GitFixture();
        using var raw = fx.Init();
        var baseTip = GitFixture.Seed(raw).Sha;
        using var repo = GitRepository.Open(raw.Info.WorkingDirectory).Value;
        string? winner = null;

        var same = PlanApproval.Approve(repo, "S1", baseTip, Files(), Id, When,
            beforeAdvance: () => winner = PlanApproval.Approve(repo, "S1", baseTip, Files(), Id, When.AddSeconds(1)).Value.Tip).Value;
        Assert.True(same.AlreadyApproved);
        Assert.Equal(winner, same.Tip);

        var other = PlanApproval.Approve(repo, "S2", baseTip, Files2("S2", "x"), Id, When,
            beforeAdvance: () => PlanApproval.Approve(repo, "S2", baseTip, Files2("S2", "y"), Id, When));
        Assert.Equal(ApprovalCodes.BranchDiffers, other.Error.Code);
    }

    private static IReadOnlyList<PlanFile> Files2(string spec, string task) =>
        PlanApproval.Files(spec, Encoding.UTF8.GetBytes("spec"), [("T1.md", Encoding.UTF8.GetBytes(task))]);

    [Fact]
    public void Approve_SpecFolderOnBase_IsRefusedButResumeStillWorks()
    {
        using var fx = new GitFixture();
        using var raw = fx.Init();
        var baseTip = GitFixture.Seed(raw, new Dictionary<string, string> { [".kodemancer/specs/S1/spec.md"] = "old" }).Sha;
        using var repo = GitRepository.Open(raw.Info.WorkingDirectory).Value;
        Assert.Equal(ApprovalCodes.SpecFolderExists, PlanApproval.Approve(repo, "S1", baseTip, Files(), Id, When).Error.Code);

        var first = PlanApproval.Approve(repo, "S2", baseTip, Files2("S2", "t"), Id, When).Value;
        // Resumed with a base that already holds the folder (the earlier approval's own commit): still idempotent.
        var resumed = PlanApproval.Approve(repo, "S2", first.Tip, Files2("S2", "t"), Id, When).Value;
        Assert.True(resumed.AlreadyApproved);
    }

    [Fact]
    public void Approve_DuplicatePathsOrBadSpecId_AreCodedNeverThrown()
    {
        using var fx = new GitFixture();
        using var raw = fx.Init();
        var baseTip = GitFixture.Seed(raw).Sha;
        using var repo = GitRepository.Open(raw.Info.WorkingDirectory).Value;
        var dup = PlanApproval.Files("S1", [1], [("T1.md", [2]), ("t1.md", [3])]);
        Assert.Equal(GitCodes.InvalidArgument, PlanApproval.Approve(repo, "S1", baseTip, dup, Id, When).Error.Code);
        Assert.Equal(DeliveryCodes.InvalidId, PlanApproval.Approve(repo, "../x", baseTip, PlanApproval.Files("../x", [1], []), Id, When).Error.Code);
    }
}
