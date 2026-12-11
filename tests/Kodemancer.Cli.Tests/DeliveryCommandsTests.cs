using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Hosting.Delivery;
using LibGit2Sharp;

namespace Kodemancer.Cli.Tests;

/// <summary>M2-13: the delivery commands over a real seeded repository; no model is ever called.</summary>
public sealed partial class DeliveryCommandsTests : IDisposable
{
    private const string Spec = """
        ---
        id: S1
        title: A spec
        status: DRAFT
        ---

        ## Context
        Context.

        ## Approach
        Approach.

        ## Assumptions
        - none

        ## Global Acceptance Criteria
        1. It works.
        """;

    private static string Task(string id) => $$"""
        ---
        id: {{id}}
        title: Task {{id}}
        depends_on: []
        scope:
          - src/**
        tier: normal
        skills: []
        proof:
          - tool check
        covers: [G1]
        ---

        ## Objective
        Do it.

        ## Acceptance Criteria
        1. It is done.
        """;

    private readonly CliSandbox _box = new();

    public DeliveryCommandsTests()
    {
        Repository.Init(_box.Repo);
        using var repo = new Repository(_box.Repo);
        File.WriteAllText(Path.Combine(_box.Repo, "a.txt"), "a\n");
        Commands.Stage(repo, "a.txt");
        var sig = new Signature("T", "t@example.invalid", DateTimeOffset.UnixEpoch);
        repo.Commit("seed", sig, sig);
        var paths = new DeliveryPaths(_box.Repo);
        Directory.CreateDirectory(paths.TasksDir("S1"));
        File.WriteAllText(paths.SpecFile("S1"), Spec.ReplaceLineEndings("\n"));
        File.WriteAllText(paths.TaskFile("S1", "T1"), Task("T1").ReplaceLineEndings("\n"));
    }

    private DeliveryPaths Paths => new(_box.Repo);

    private Task<int> Cli(params string[] args) => CliApp.RunAsync([.. args, "--repo", _box.Repo], _box.Host(), CancellationToken.None);

    private SpecState State() => new StateStore(Paths).Load("S1").Value.State!;

    private void SetTask(TaskState task)
    {
        var snap = new StateStore(Paths).Load("S1").Value;
        Assert.True(new StateStore(Paths).Save(snap.State! with { Tasks = [task] }, snap.Hash).IsSuccess);
    }

    [Fact]
    public async Task Approve_ValidPlan_CommitsTheBranchAndRecordsTheTaskHash_DLV005()
    {
        Assert.Equal(0, await Cli("approve", "S1"));

        using var repo = new Repository(_box.Repo);
        Assert.NotNull(repo.Branches["kodemancer/S1"]);
        var task = Assert.Single(State().Tasks);
        Assert.Equal(AtomicFile.Hash(File.ReadAllBytes(Paths.TaskFile("S1", "T1"))), task.ApprovalHash);
        Assert.NotNull(State().Approval);
        Assert.Equal(0, await Cli("approve", "S1")); // idempotent
    }

    [Fact]
    public async Task Approve_EditedAfterExternalEditPark_RefreshesHashAndResumes()
    {
        Assert.Equal(0, await Cli("approve", "S1"));
        SetTask(State().Tasks[0] with
        {
            Status = DeliveryTaskStatus.NeedsYou,
            ResumeStatus = DeliveryTaskStatus.Todo,
            NeedsYou = [new NeedsYouRecord(NeedsYouKind.ExternalEdit, "edited", DateTimeOffset.UnixEpoch)],
        });
        File.AppendAllText(Paths.TaskFile("S1", "T1"), "2. More.\n");

        Assert.Equal(0, await Cli("approve", "S1"));

        var task = State().Tasks[0];
        Assert.Equal(DeliveryTaskStatus.Todo, task.Status);
        Assert.Equal(AtomicFile.Hash(File.ReadAllBytes(Paths.TaskFile("S1", "T1"))), task.ApprovalHash);
    }

    [Fact]
    public async Task Approve_PlanWithErrors_ExitsUsageAndWritesNothing()
    {
        File.WriteAllText(Paths.TaskFile("S1", "T1"), Task("T1").Replace("depends_on: []", "depends_on: [T9]", StringComparison.Ordinal));

        Assert.Equal(2, await Cli("approve", "S1"));

        Assert.Contains("dependency_missing", _box.Err.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(Paths.StateFile("S1")));
    }

    [Fact]
    public async Task StatusAndUnblock_BlockedTask_ListsOptionsThenRetryReopens_Q12()
    {
        Assert.Equal(0, await Cli("approve", "S1"));
        SetTask(State().Tasks[0] with { Status = DeliveryTaskStatus.Blocked, Attempts = 3, Block = new BlockInfo(RunnerCodes.Rejections, BlockClass.Quality, "three rejections") });

        Assert.Equal(0, await Cli("status", "S1"));
        Assert.Contains("--option retry_higher_tier", _box.Out.ToString(), StringComparison.Ordinal);

        Assert.Equal(0, await Cli("unblock", "S1", "T1", "--option", "retry", "--note", "try the other parser"));
        var task = State().Tasks[0];
        Assert.Equal(DeliveryTaskStatus.Todo, task.Status);
        Assert.Equal("try the other parser", task.Note);
        Assert.Equal(2, await Cli("unblock", "S1", "T1", "--option", "retry"));
        Assert.Contains(RunnerCodes.NotWaiting, _box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Accept_OldAcceptanceWait_ResumesApprovedWithAcceptedSha()
    {
        Assert.Equal(0, await Cli("approve", "S1"));
        SetTask(State().Tasks[0] with
        {
            Status = DeliveryTaskStatus.NeedsYou,
            ResumeStatus = DeliveryTaskStatus.Approved,
            ReviewedSha = new string('a', 40),
            NeedsYou = [new NeedsYouRecord(NeedsYouKind.Acceptance, "waits", DateTimeOffset.UnixEpoch)],
        });

        Assert.Equal(0, await Cli("accept", "S1", "T1"));

        Assert.Equal(DeliveryTaskStatus.Approved, State().Tasks[0].Status);
        Assert.Equal(new string('a', 40), State().Tasks[0].AcceptedSha);
    }

    [Fact]
    public async Task ReceiptAndReport_NotIntegrated_SayNoRecordOfExecution_RPL011()
    {
        Assert.Equal(0, await Cli("approve", "S1"));

        Assert.Equal(2, await Cli("receipt", "S1", "T1"));
        Assert.Contains("no record of execution", _box.Err.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await Cli("report", "S1"));
        var report = _box.Out.ToString();
        Assert.Contains("T1: Todo; cost 0.0000 USD; no record of execution", report, StringComparison.Ordinal);
        Assert.Contains("not delivered", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StatusAndReport_FixConfirmedByGuided_NameTheMode_M2_30()
    {
        Assert.Equal(0, await Cli("approve", "S1"));
        var snap = new StateStore(Paths).Load("S1").Value;
        var final = new FinalVerificationState(FinalVerificationStatus.FixConfirmed, "G1 unmet", ["G1"], [], DateTimeOffset.UnixEpoch)
        {
            Fix = new FinalFixTask("T2", TaskTier.Normal, ["T1"], ["src/**"], ["tool check"], ["G1"]),
            ConfirmedBy = FinalFixConfirmedBy.Mode,
            ConfirmedMode = AutonomyMode.Guided,
        };
        Assert.True(new StateStore(Paths).Save(snap.State! with { Final = final }, snap.Hash).IsSuccess);

        Assert.Equal(0, await Cli("status", "S1"));
        Assert.Equal(0, await Cli("report", "S1"));

        var text = "the final-fix task T2 was confirmed automatically by Guided mode";
        var output = _box.Out.ToString();
        Assert.Equal(2, output.Split(text).Length - 1);
        Assert.DoesNotContain("Autonomous", output, StringComparison.Ordinal);
    }

    private const string AllTiers = """
        {
          "connections": [
            { "id": "claude", "protocol": "anthropic", "lab": "anthropic" },
            { "id": "openai", "protocol": "responses", "baseUrl": "https://api.openai.com/v1", "lab": "openai" }
          ],
          "tiers": {
            "deep": { "connection": "claude", "model": "claude-opus-4-1" },
            "standard": { "connection": "claude", "model": "claude-sonnet-4-5" },
            "fast": { "connection": "openai", "model": "gpt-5-mini" }
          },
          "review": { "tier": "fast", "requireDifferentLab": true }
        }
        """;

    private void Keys(string config)
    {
        _box.WriteConfig(config);
        _box.SetKey("claude", CliSandbox.FakeKey);
        _box.SetKey("openai", CliSandbox.FakeKey);
    }

    [Fact]
    public async Task Deliver_EscalationTierUnbound_RefusesBeforeAnyRun()
    {
        Keys(CliSandbox.AnthropicConfig); // standard and fast bound, deep (where a normal task escalates) is not
        Assert.Equal(0, await Cli("approve", "S1"));

        Assert.Equal(2, await Cli("deliver", "S1"));

        Assert.Contains("tier_unbound", _box.Err.ToString(), StringComparison.Ordinal);
        Assert.Equal(DeliveryTaskStatus.Todo, State().Tasks[0].Status);
    }

    [Fact]
    public async Task Deliver_TaskStillParkedForHostSetup_ExitsTenWithoutCallingAModel()
    {
        Keys(AllTiers);
        Assert.Equal(0, await Cli("approve", "S1"));
        SetTask(State().Tasks[0] with
        {
            Status = DeliveryTaskStatus.NeedsYou,
            ResumeStatus = DeliveryTaskStatus.InProgress,
            NeedsYou = [new NeedsYouRecord(NeedsYouKind.HostSetup, "host_setup_needed: install the tool", DateTimeOffset.UnixEpoch)],
        });

        var code = await CliApp.RunAsync(["deliver", "S1", "--repo", _box.Repo], _box.Host(backend: () => throw new InvalidOperationException("no model")),
            CancellationToken.None);

        Assert.True(code == 10, $"exit {code}: {_box.Err} {_box.Out}");
        Assert.Contains("NeedsYou: host_setup_needed [T1]", _box.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeliverAndSetupDone_AnotherFeatureBlocked_ExitUsageNamingIt_M229()
    {
        Keys(AllTiers);
        Assert.Equal(0, await Cli("approve", "S1"));
        Assert.True(new StateStore(Paths).Save(new SpecState
        {
            SpecId = "A", Status = SpecStatus.Blocked, Delivering = true, Tasks = [new TaskState { TaskId = "T1", Status = DeliveryTaskStatus.Blocked }],
        }, null).IsSuccess);

        var code = await CliApp.RunAsync(["deliver", "S1", "--repo", _box.Repo], _box.Host(backend: () => throw new InvalidOperationException("no model")),
            CancellationToken.None);

        Assert.True(code == 2, $"exit {code}: {_box.Err} {_box.Out}");
        Assert.Contains("another_feature_active", _box.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("'A' is active (BLOCKED)", _box.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("`kodemancer unblock A <task> --option <id>`", _box.Out.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, await Cli("setup-done", "S1", "T1"));
        Assert.Contains("another_feature_active", _box.Err.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await Cli("status", "S1"));
        Assert.Contains("active feature: A (Blocked)", _box.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task StatusAndUnblock_BlockedSpecWhileAnotherIsActive_Answered_M229()
    {
        Assert.Equal(0, await Cli("approve", "S1"));
        Assert.True(new StateStore(Paths).Save(new SpecState
        {
            SpecId = "A", Status = SpecStatus.InProgress, Tasks = [new TaskState { TaskId = "T1", Status = DeliveryTaskStatus.InProgress }],
        }, null).IsSuccess);
        SetTask(State().Tasks[0] with { Status = DeliveryTaskStatus.Blocked, Attempts = 3, Block = new BlockInfo(RunnerCodes.Rejections, BlockClass.Quality, "three rejections") });

        Assert.Equal(0, await Cli("status", "S1"));
        Assert.Contains("active feature: A (InProgress)", _box.Out.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await Cli("unblock", "S1", "T1", "--option", "retry"));
        Assert.Equal(DeliveryTaskStatus.Todo, State().Tasks[0].Status);
    }

    [Theory]
    [InlineData(RunnerCodes.HostSetupVerifyFailed)]
    [InlineData(RunnerCodes.HostSetupVerifyWithheld)]
    public async Task Deliver_TaskWaitingForHostSetupAfterVerify_ExitsTen(string code)
    {
        Keys(AllTiers);
        Assert.Equal(0, await Cli("approve", "S1"));
        SetTask(State().Tasks[0] with
        {
            Status = DeliveryTaskStatus.NeedsYou,
            ResumeStatus = DeliveryTaskStatus.InProgress,
            NeedsYou =
            [
                new NeedsYouRecord(NeedsYouKind.HostSetup, "host_setup_needed: install the tool", DateTimeOffset.UnixEpoch),
                new NeedsYouRecord(NeedsYouKind.HostSetup, code + ": `tool --version` did not pass", DateTimeOffset.UnixEpoch),
            ],
        });

        var exit = await CliApp.RunAsync(["deliver", "S1", "--repo", _box.Repo], _box.Host(backend: () => throw new InvalidOperationException("no model")),
            CancellationToken.None);

        Assert.True(exit == 10, $"exit {exit}: {_box.Err} {_box.Out}");
        Assert.Contains($"NeedsYou: {code} [T1]", _box.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deliver_ProjectPaused_RefusedWithItsCodeExitTwo_M3_24()
    {
        Keys(AllTiers);
        Assert.Equal(0, await Cli("approve", "S1"));
        Assert.Null(ProjectPause.Pause(new DeliveryPaths(_box.Repo), DateTimeOffset.UnixEpoch));

        Assert.Equal(2, await Cli("deliver", "S1"));

        Assert.Contains("error: project_paused: ", _box.Err.ToString(), StringComparison.Ordinal);
        Assert.Equal(DeliveryTaskStatus.Todo, State().Tasks[0].Status);
    }

    [Fact]
    public void For_RunReport_PausedAtASafePoint_ExitsTwo_M3_24() =>
        Assert.Equal(2, ExitCodes.For(new RunReport(RunEnd.Stopped, AutonomyCodes.Paused, "T2", "")));

    [Fact]
    public void For_RunReport_AutonomyWithdrawnAtASafePoint_ExitsTwo_ReviewF03() =>
        Assert.Equal(2, ExitCodes.For(new RunReport(RunEnd.Stopped, AutonomyCodes.Withdrawn, "T2", "")));

    [Fact]
    public void For_RunReport_WaitKindDecidesOverTheCode()
    {
        Assert.Equal(10, ExitCodes.For(new RunReport(RunEnd.NeedsYou, RunnerCodes.HostSetupVerifyFailed, "T1", "") { Wait = NeedsYouKind.HostSetup }));
        Assert.Equal(4, ExitCodes.For(new RunReport(RunEnd.NeedsYou, "task_budget_x", "T1", "") { Wait = NeedsYouKind.Budget }));
        Assert.Equal(11, ExitCodes.For(new RunReport(RunEnd.NeedsYou, "question", "T1", "") { Wait = NeedsYouKind.Question }));
    }

    [Fact]
    public async Task Approve_HandWrittenFolder_WritesTheGitIgnoreBeforeTheState()
    {
        Assert.False(File.Exists(Paths.GitIgnore));

        Assert.Equal(0, await Cli("approve", "S1"));

        Assert.True(File.Exists(Paths.GitIgnore));
        Assert.True(File.Exists(Paths.StateFile("S1")));
    }

    [Fact]
    public async Task Approve_GitIgnoreCannotBeWritten_FailsCodedAndSavesNoState()
    {
        Directory.CreateDirectory(Paths.GitIgnore); // a folder in the way: the ignore file cannot be created

        Assert.Equal(2, await Cli("approve", "S1"));

        Assert.Contains(DeliveryCodes.IoError, _box.Err.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(Paths.StateFile("S1")));
    }

    [Fact]
    public async Task Unblock_FinalFixOptionForAnotherTask_FailsCoded()
    {
        Assert.Equal(0, await Cli("approve", "S1"));

        Assert.Equal(2, await Cli("unblock", "S1", "T1", "--option", "confirm_final_fix"));

        Assert.Contains(RunnerCodes.TaskNotFound, _box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_PendingApproval_SaysHowToWidenTheAllowedList()
    {
        Assert.Equal(0, await Cli("approve", "S1"));
        SetTask(State().Tasks[0] with
        {
            Status = DeliveryTaskStatus.NeedsYou,
            ResumeStatus = DeliveryTaskStatus.InProgress,
            NeedsYou = [new NeedsYouRecord(NeedsYouKind.PendingApproval, "pending_approval: tool x", DateTimeOffset.UnixEpoch)],
        });

        Assert.Equal(0, await Cli("status", "S1"));

        Assert.Contains("allowed_commands", _box.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("--option continue", _box.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Options_RefreshHostEnvironment_ReadsTheHostSource_M215()
    {
        var source = new CountingEnvironment();
        var host = _box.Host();
        var options = DeliverCommand.Options(CliArgsParser.Parse(["deliver", "S1", "--repo", "r"]).Value, new CliHost
        {
            Out = host.Out, Err = host.Err, Input = host.Input, GetEnv = host.GetEnv, HostEnvironment = source,
        });

        options.RefreshHostEnvironment!();

        Assert.Equal(1, source.Reads);
    }

    private sealed class CountingEnvironment : IHostEnvironmentSource
    {
        public int Reads { get; private set; }

        public IReadOnlyDictionary<string, string>? Read()
        {
            Reads++;
            return new Dictionary<string, string>();
        }
    }

    [Fact]
    public async Task Status_NotApproved_ExitsUsage()
    {
        Assert.Equal(2, await Cli("status", "S1"));
        Assert.Contains("not approved", _box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deliver_NoConfig_ExitsUsageBeforeAnyWrite()
    {
        Assert.Equal(0, await Cli("approve", "S1"));

        Assert.Equal(2, await Cli("deliver", "S1"));

        Assert.Contains("no config file", _box.Err.ToString(), StringComparison.Ordinal);
        Assert.Equal(DeliveryTaskStatus.Todo, State().Tasks[0].Status);
    }

    [Theory]
    [InlineData(HandoffCodes.HeldNotProven, "the final check did not prove this feature")]
    [InlineData(HandoffCodes.HeldNotChecked, "the final check could not run")]
    public void HeldLine_HeldHandoff_SaysTheBranchWasNotChanged_M3_13(string code, string why)
    {
        var held = new HandoffState(code, "d", "git switch main && git merge --ff-only kodemancer/S1", DateTimeOffset.UnixEpoch) { RunIn = "/repo" };

        var line = DeliveryCommands.HeldLine(held);

        Assert.NotNull(line);
        Assert.StartsWith("Your branch was not changed: " + why, line, StringComparison.Ordinal);
        Assert.Contains("run the command above", line, StringComparison.Ordinal);
        if (code == HandoffCodes.HeldNotChecked) // round 2: a plain rerun without the flag keeps it held, so the flag is named
            Assert.Contains("`kodemancer deliver` again with `--final-verification`", line, StringComparison.Ordinal);
        Assert.Null(DeliveryCommands.HeldLine(held with { Code = HandoffCodes.Delivered }));
    }

    [Theory]
    [InlineData(RunEnd.Completed, "completed", 0)]
    [InlineData(RunEnd.Completed, RunnerCodes.FinalFailed, 0)]
    [InlineData(RunEnd.NeedsYou, "host_setup_needed", 10)]
    [InlineData(RunEnd.NeedsYou, RunnerCodes.SpecBudget, 4)]
    [InlineData(RunEnd.NeedsYou, RunnerCodes.FinalFixProposed, 11)]
    [InlineData(RunEnd.Blocked, RunnerCodes.Rejections, 11)]
    [InlineData(RunEnd.Stalled, RunnerCodes.Stalled, 8)]
    [InlineData(RunEnd.Cancelled, RunnerCodes.Cancelled, 6)]
    [InlineData(RunEnd.Stopped, "base_missing", 2)]
    [InlineData(RunEnd.Stopped, "io_error", 1)]
    public void For_RunReport_MapsToExitCode(RunEnd end, string code, int expected) =>
        Assert.Equal(expected, ExitCodes.For(new RunReport(end, code, null, "")));

    [Fact]
    public async Task Autonomy_OldSupervisedValue_RunsGuided_WithAPlainWarning_M3_37()
    {
        var parsed = CliArgsParser.Parse(["deliver", "S1", "--repo", "r", "--autonomy", "Supervised"]).Value;
        Assert.Equal(AutonomyMode.Guided, parsed.Autonomy);
        Assert.Equal(["Supervised mode is no longer available; this runs Guided."], parsed.Warnings);
        Assert.Equal("--autonomy must be guided or autonomous", CliArgsParser.Parse(["deliver", "S1", "--repo", "r", "--autonomy", "manual"]).Error);

        await Cli("deliver", "S1", "--autonomy", "supervised"); // not approved: it stops, but the warning comes first

        Assert.StartsWith("warning: Supervised mode is no longer available; this runs Guided.", _box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_DeliveryCommands_ReadsPositionalsSwitchesAndOptions()
    {
        var deliver = CliArgsParser.Parse(["deliver", "S1", "--repo", "r", "--final-verification", "--autonomy", "autonomous"]).Value;
        Assert.Equal("S1", deliver.SpecId);
        Assert.Contains("--final-verification", deliver.Flags);
        Assert.Equal(AutonomyMode.Autonomous, deliver.Autonomy);
        Assert.Empty(deliver.Warnings);
        Assert.False(DeliverCommand.Options(CliArgsParser.Parse(["deliver", "S1", "--repo", "r"]).Value, _box.Host()).FinalVerification);
        Assert.Equal("accept", CliArgsParser.Parse(["accept", "S1", "T1", "--repo", "r"]).Value.Option);
        Assert.False(CliArgsParser.Parse(["unblock", "S1", "T1", "--repo", "r"]).IsSuccess);
        Assert.False(CliArgsParser.Parse(["deliver", "S1", "--repo", "r", "--plan-review"]).IsSuccess);
        var plan = CliArgsParser.Parse(["plan", "S1", "add a thing", "--repo", "r", "--answer", "q1=a", "--decide"]).Value;
        Assert.Equal("add a thing", plan.Task);
        Assert.Equal(["q1=a"], plan.Answers);
    }

    public void Dispose() => _box.Dispose();
}
