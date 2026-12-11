using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Setup;
using Kodemancer.Core.Git;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tests.Delivery.Plan;

namespace Kodemancer.Core.Tests.Delivery.Setup;

/// <summary>
/// M3-22a (1) (owner, 2026-12-11: setup commands come approved with the plan): the task file carries them, the plan check and
/// the self-approval judge them like proof lines (LTP-074 a/b), the brief names them, and their inputs decide when they rerun.
/// </summary>
public sealed class TaskSetupTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("km-setup-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static TaskDocument WithSetup(string[] setup, string[]? inputs = null) =>
        PlanCheckTests.Task("T1") with { Setup = setup, SetupInputs = inputs ?? [] };

    [Fact]
    public void Parse_SetupAndInputs_ReadAndPartOfTheApprovedFile_M3_22a()
    {
        var text = TaskDocumentTests.ValidTask().Replace("covers: [G1]\n", "covers: [G1]\nsetup:\n  - npm ci\nsetup_inputs: [package.json, package-lock.json]\n", StringComparison.Ordinal);

        var task = TaskDocument.Parse(text).Value;

        Assert.Equal(["npm ci"], task.Setup);
        Assert.Equal(["package.json", "package-lock.json"], task.SetupInputs);
        Assert.Empty(TaskDocument.Parse(TaskDocumentTests.ValidTask()).Value.Setup);
        Assert.Equal(DeliveryCodes.EmptySetup, TaskDocument.Parse(text.Replace("  - npm ci", "  - \"\"", StringComparison.Ordinal)).Error.Code);
    }

    [Theory]
    [InlineData("npm ci && npm test", PlanCodes.ProofShellOperator)]
    [InlineData("pwsh -c npm ci", null)]
    public void SetupIssues_EntryJudgedLikeAProofEntry_M3_22a(string entry, string? code)
    {
        var issues = PlanCheck.SetupIssues(WithSetup([entry])).ToList();
        if (code is null)
            Assert.NotEmpty(issues); // inline shell code, whatever its code
        else
            Assert.Equal(code, Assert.Single(issues).Code);
        Assert.Contains("setup", issues[0].Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("*.json")]
    [InlineData("/etc/passwd")]
    [InlineData("../other/package.json")]
    [InlineData(".kodemancer/state.json")]
    [InlineData(".git/config")]
    public void SetupIssues_InputNotAPlainPathInsideTheProject_Refused_M3_22a(string input) =>
        Assert.Equal(PlanCodes.SetupInputInvalid, Assert.Single(PlanCheck.SetupIssues(WithSetup(["npm ci"], [input]))).Code);

    [Fact]
    public void SetupIssues_InputsWithoutSetup_Refused_PlainSetupAccepted_M3_22a()
    {
        Assert.Equal(PlanCodes.SetupInputsWithoutSetup, Assert.Single(PlanCheck.SetupIssues(WithSetup([], ["package.json"]))).Code);
        Assert.Empty(PlanCheck.SetupIssues(WithSetup(["npm ci"], ["package.json", "web/package-lock.json"])));
    }

    [Fact]
    public void Decide_AutonomousSetupTheGateWouldNotAllow_WaitsForTheHuman_M3_22a()
    {
        var task = WithSetup(["npm ci"]);
        var set = new TaskSet([task], []);
        var report = PlanCheck.Run(PlanCheckTests.Spec(), set);

        var waits = PlanApproval.Decide(AutonomyMode.Autonomous, report, set, new CommandPolicy(allowed: ["dotnet build"]), false, false, windows: false);
        var self = PlanApproval.Decide(AutonomyMode.Autonomous, report, set, new CommandPolicy(allowed: ["dotnet build", "npm ci"]), false, false, windows: false);

        Assert.Equal(ApprovalKind.WaitForApprove, waits.Kind);
        Assert.Equal(ApprovalCodes.SetupNotAllowed, Assert.Single(waits.Reasons).Code);
        Assert.Equal(ApprovalKind.SelfApprove, self.Kind);
    }

    [Fact]
    public void Build_SetupAndCommandsSections_AutonomousSaysDenialsAreFinal_M3_22a()
    {
        var task = WithSetup(["npm ci"], ["package-lock.json"]);

        var autonomous = ExecutorBrief.Build(new BriefInput(task, [], []) { Autonomous = true });
        var guided = ExecutorBrief.Build(new BriefInput(PlanCheckTests.Task("T1"), [], []));

        Assert.Contains("## Setup (the app runs these itself", autonomous, StringComparison.Ordinal);
        Assert.Contains("`package-lock.json`", autonomous, StringComparison.Ordinal);
        Assert.Contains("- `npm ci`", autonomous, StringComparison.Ordinal);
        Assert.Contains("never ask for a permission, an allowlist or a policy change", autonomous, StringComparison.Ordinal);
        Assert.DoesNotContain("## Setup", guided, StringComparison.Ordinal);
        Assert.Contains("## Commands\nYou may run the proof commands above", guided, StringComparison.Ordinal);
        Assert.Contains("Other commands may need the human's approval.", guided, StringComparison.Ordinal);
    }

    [Fact]
    public void InputsKey_AbsentNullEmptyListOnceChangedContentNewKey_M3_22a()
    {
        Assert.Null(TaskSetup.InputsKey(_dir, ["package.json"]));
        Assert.Equal(TaskSetup.NoInputs, TaskSetup.InputsKey(_dir, []));

        File.WriteAllText(Path.Combine(_dir, "package.json"), "{}");
        var first = TaskSetup.InputsKey(_dir, ["package.json"]);
        Assert.NotNull(first);
        Assert.Equal(first, TaskSetup.InputsKey(_dir, ["package.json"]));

        File.WriteAllText(Path.Combine(_dir, "package.json"), "{\"dependencies\":{}}");
        Assert.NotEqual(first, TaskSetup.InputsKey(_dir, ["package.json"]));
        Assert.Null(TaskSetup.InputsKey(_dir, ["../package.json"])); // never read outside the workspace
    }

    [Fact]
    public void Block_FailedSetup_EnvironmentalWithTheCommandAndTheLastLines_M3_22a()
    {
        var output = string.Join('\n', Enumerable.Range(1, 30).Select(i => "line " + i)) + "\n";
        var evidence = new ProofEvidence
        {
            TestedSha = "abc",
            ProofHash = ProofRunner.HashProof(["npm ci", "npm run build"]),
            Proof = ["npm ci", "npm run build"],
            TestedAt = DateTimeOffset.UnixEpoch,
            Status = ProofStatus.Failed,
            Runs = [new ProofEntryRun(0, new ProofRun("npm ci", 0, false, 5, "ok"), false, false), new ProofEntryRun(1, new ProofRun("npm run build", 2, false, 5, output), false, false)],
        };

        var result = TaskSetup.Of(evidence, evidence.Proof, DateTimeOffset.UnixEpoch);
        var block = TaskSetup.Block(result);

        Assert.Equal((SetupStatus.Failed, "npm run build", 2), (result.Status, result.Command, result.ExitCode));
        Assert.Equal((SetupCodes.Failed, BlockClass.Environmental), (block.Code, block.Class));
        Assert.StartsWith("the setup command `npm run build` failed (exit 2)", block.Detail, StringComparison.Ordinal);
        Assert.Contains("line 30", block.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("line 10\n", block.Detail, StringComparison.Ordinal);
    }
}
