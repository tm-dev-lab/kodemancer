using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Delivery.Setup;
using Kodemancer.Core.Git;
using Kodemancer.Core.Tests.Git.Worktrees;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-22a (2) (owner, 2026-12-11: setup commands come approved with the plan): the app runs the task's setup itself, through
/// the proof runner, before the session and before the proof, and again only when its inputs changed. A failure is a plain block.
/// </summary>
public sealed class TaskSetupRunTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyList<string> Setup = ["pkg install"];

    private readonly RunnerFixture _fx = new();

    public TaskSetupRunTests() => _fx.Approve("T1");

    public void Dispose() => _fx.Dispose();

    private static TaskDocument Doc(params string[] inputs) => RunnerFixture.Doc("T1") with { Setup = Setup, SetupInputs = inputs };

    private Task<RunReport> Run(TaskDocument doc, AutonomyMode mode = AutonomyMode.Guided) =>
        _fx.Runner(new RunnerOptions { Mode = mode, Clock = () => Now }).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(doc)], CancellationToken.None);

    /// <summary>A session that writes and commits the manifest the setup reads, then submits.</summary>
    private static ExecutorOutcome WritesManifest(ExecutorRequest request, string content)
    {
        File.WriteAllText(Path.Combine(request.Worktree.Path, "manifest.json"), content);
        Assert.True(GitCommit.CommitLeftovers(request.Worktree.Path, "refs/heads/" + request.Worktree.Branch, "manifest", WorktreeFixture.Identity,
            DateTimeOffset.UnixEpoch).IsSuccess);
        return new ExecutorOutcome(ExecutorEnd.Submitted, "submitted") { Result = RunnerFixture.Result() };
    }

    [Fact]
    public async Task Run_SetupWithoutInputs_RunsOnceBeforeTheSessionAndNotAgainBeforeTheProof_M3_22a()
    {
        var listsAtSession = -1;
        _fx.Executor.Script.Enqueue(r => { listsAtSession = _fx.ProofFake.Lists.Count; return _fx.Executor.Work(r); });

        var report = await Run(Doc());

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(1, listsAtSession);
        Assert.Equal([Setup, RunnerFixture.Proof], _fx.ProofFake.Lists);
        Assert.Equal(SetupStatus.Passed, _fx.TaskState("T1").LastSetup!.Status);
        Assert.Contains("## Setup", ExecutorBrief.Build(_fx.Executor.Calls[0].Request.Brief), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_InputAbsentUntilTheSessionWritesIt_SetupRunsBeforeTheProof_M3_22a()
    {
        var listsAtSession = -1;
        _fx.Executor.Script.Enqueue(r => { listsAtSession = _fx.ProofFake.Lists.Count; return WritesManifest(r, "{}"); });

        var report = await Run(Doc("manifest.json"));

        // The owner's empty repository: nothing to install before the first session; the app installs before the proof.
        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(0, listsAtSession);
        Assert.Equal([Setup, RunnerFixture.Proof], _fx.ProofFake.Lists);
    }

    [Fact]
    public async Task Run_SetupFails_PlainEnvironmentalBlockWithTheRealOutputNoSession_M3_22a()
    {
        _fx.ProofFake.Script.Enqueue(ProofStatus.Failed);

        var report = await Run(Doc(), AutonomyMode.Autonomous);

        Assert.Equal(RunEnd.Blocked, report.End);
        Assert.Empty(_fx.Executor.Calls);
        var t = _fx.TaskState("T1");
        Assert.Equal((SetupCodes.Failed, BlockClass.Environmental), (t.Block!.Code, t.Block.Class));
        Assert.Contains("boom", t.Block.Detail, StringComparison.Ordinal);
        Assert.Equal(SetupStatus.Failed, t.LastSetup!.Status);
        Assert.Empty(t.DecidedAlone); // no question answered alone, no rewrite
    }

    [Fact]
    public async Task Run_SetupProgramMissingBeforeTheSession_AgentToldToAskForAHostSetup_M3_22a()
    {
        _fx.ProofFake.Script.Enqueue(ProofStatus.MissingProgram);

        var report = await Run(Doc());

        Assert.Equal(RunEnd.Completed, report.End); // the fake host has it by the proof (the second setup run passes)
        Assert.Contains("request_host_setup", _fx.Executor.Calls[0].Request.Brief.Note, StringComparison.Ordinal);
        Assert.Equal([Setup, Setup, RunnerFixture.Proof], _fx.ProofFake.Lists);
    }

    [Fact]
    public async Task Run_SetupWritesAFileBeforeTheProof_CommittedThenProvenAndIntegrated_M3_22a()
    {
        _fx.Executor.Script.Enqueue(r => WritesManifest(r, "{}"));
        _fx.ProofFake.During = worktree =>
        {
            if (!File.Exists(Path.Combine(worktree, "manifest.lock")))
                File.WriteAllText(Path.Combine(worktree, "manifest.lock"), "locked\n"); // what an install writes
        };

        var report = await Run(Doc("manifest.json"));

        // The owner's case: the first install runs before the proof and writes the lock file; the app commits it (DLV-022)
        // so the proof tests a commit, instead of blocking on a dirty worktree.
        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal([Setup, RunnerFixture.Proof], _fx.ProofFake.Lists);
        var commit = _fx.IntegrationCommit("T1")!;
        Assert.NotNull(GitTreeReader.ReadFile(_fx.Main, commit, "manifest.lock").Value);
        Assert.Equal(_fx.TaskState("T1").ReviewedSha, _fx.ProofFake.TestedShas[^1]);
    }

    [Fact]
    public async Task Run_AutonomousQuestionAfterADeniedCommand_StopsWithThePlainBlockNoQuestionLoop_M3_22a()
    {
        var denied = AloneDecision.Of(DecisionKind.CommandDenied, AutonomyCodes.DangerousCommand, Now,
            ["npm -v", "`npm` runs the PowerShell script `npm.ps1` (LTP-070)"]);
        _fx.Executor.Script.Enqueue(_ => new ExecutorOutcome(ExecutorEnd.NeedsYou, "question")
        {
            NeedsYou = NeedsYouKind.Question,
            Result = RunnerFixture.Result() with { Question = new ExecutorQuestion("The policy denies npm. How to go on?", ["Release npm in the policy", "Stop"]) },
            Decisions = [denied],
        });

        var report = await Run(RunnerFixture.Doc("T1"), AutonomyMode.Autonomous);

        Assert.Equal(RunEnd.Blocked, report.End);
        Assert.Single(_fx.Executor.Calls);
        var t = _fx.TaskState("T1");
        Assert.Equal((SetupCodes.CommandNeeded, BlockClass.Environmental), (t.Block!.Code, t.Block.Class));
        Assert.Contains("`npm -v`", t.Block.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(t.DecidedAlone, d => d.Kind == DecisionKind.QuestionAnswered);
        Assert.Contains(t.DecidedAlone, d => d.Kind == DecisionKind.CommandDenied);
        Assert.Empty(t.NeedsYou);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_FinalVerification_SetupPreparesTheFinalCheckoutFirst_FailureIsUnavailableNotAFix_M3_22a(bool passes)
    {
        var spec = new SpecDocument(RunnerFixture.Spec, "Spec", SpecStatus.InProgress, "", "", "", [new GlobalCriterion("G1", "It works")], []);
        _fx.ProofFake.Script.Enqueue(ProofStatus.Passed); // the task's setup
        _fx.ProofFake.Script.Enqueue(ProofStatus.Passed); // the task's proof
        _fx.ProofFake.Script.Enqueue(passes ? ProofStatus.Passed : ProofStatus.Failed); // the final checkout's setup
        _fx.ProofFake.Script.Enqueue(passes ? ProofStatus.Passed : ProofStatus.Failed); // (an Unavailable final check is retried once)

        await _fx.Runner(new RunnerOptions { FinalVerification = true, Clock = () => Now })
            .RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(Doc())], CancellationToken.None, spec);

        var final = _fx.State().Final!;
        if (passes)
        {
            Assert.Equal([Setup, RunnerFixture.Proof, Setup, RunnerFixture.Proof], _fx.ProofFake.Lists);
            Assert.Equal(FinalVerificationStatus.Passed, final.Status);
        }
        else
        {
            Assert.Equal([Setup, RunnerFixture.Proof, Setup, Setup], _fx.ProofFake.Lists); // the final proof never ran without its setup
            Assert.Equal(FinalVerificationStatus.Unavailable, final.Status);
            Assert.Null(final.Fix);
        }
    }
}
