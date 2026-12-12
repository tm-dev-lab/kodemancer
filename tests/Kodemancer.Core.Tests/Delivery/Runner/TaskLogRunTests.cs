using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Delivery.Setup;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tests.Git.Worktrees;
using Kodemancer.Core.Tests.Tools.Commands;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.PowerShell;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-22b: the owner's stopped run (2026-12-11, Autonomous, an empty Node repository) told by its task log alone, with the LLM
/// simulation (no key, no network). The runner's lines (<see cref="ITaskLog"/>) and the session's tool calls
/// (<see cref="LoopEvent.ToolCalled"/>) land in one list, in the order they happened, as the host's shared log file gets them.
/// </summary>
public sealed class TaskLogRunTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 22, 0, 0, TimeSpan.Zero);

    /// <summary>Key-shaped, built at runtime (never a literal secret in the source).</summary>
    private static readonly string Key = "sk-" + "test" + Guid.NewGuid().ToString("N")[..16];

    private readonly RunnerFixture _fx = new();
    private readonly string _bin;
    private readonly Dictionary<string, string> _env;
    private readonly List<TaskLogEntry> _log = [];

    public TaskLogRunTests()
    {
        _fx.Approve("T01");
        _bin = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "km-tasklog-" + Guid.NewGuid().ToString("N"), "nodejs")).FullName;
        foreach (var name in OperatingSystem.IsWindows() ? new[] { "npm.cmd", "npm.ps1", "node.exe" } : ["npm", "npm.ps1", "node"])
        {
            var file = Path.Combine(_bin, name);
            File.WriteAllText(file, "");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }
        _env = new Dictionary<string, string> { ["PATH"] = _bin, ["PATHEXT"] = ".COM;.EXE;.BAT;.CMD" };
    }

    public void Dispose()
    {
        _fx.Dispose();
        Directory.Delete(Path.GetDirectoryName(_bin)!, recursive: true);
    }

    private static readonly TaskDocument T01 = new("T01", "Base do app", [], ["**"], TaskTier.Simple, [], ["npm run build"], [],
        "Create the app's base with a build script.", ["`npm run build` passes"], [])
    {
        Setup = ["npm install"],
        SetupInputs = ["package.json"],
    };

    private static readonly object Met = new
    {
        criteria = new object[] { new { id = 1, status = "met", evidence = new[] { "package.json:1" } } },
        finding_responses = Array.Empty<object>(),
        warnings = Array.Empty<string>(),
        summary = "added package.json with a build script",
    };

    private static object Asking => new
    {
        criteria = new object[] { new { id = 1, status = "not_met", evidence = Array.Empty<string>() } },
        finding_responses = Array.Empty<object>(),
        warnings = Array.Empty<string>(),
        summary = "the build script needs a compiler",
        question = new { text = "Which compiler should the build use?", options = new[] { "Plain tsc from the project", "Change the permission policy to allow npx" } },
    };

    /// <summary>The proof's output: 60 lines, a compile error, and a key printed by a misbehaving tool on the last line.</summary>
    private static string FailingBuild => string.Join('\n', Enumerable.Range(1, 60).Select(i => $"build line {i}"))
        + "\nsrc/index.ts(1,1): error TS2304: Cannot find name 'x'.\nnpm config token=" + Key + "\n";

    private async Task<RunReport> RunOwnersSequence(ITaskRewriter? rewriter = null)
    {
        // Session 1 writes the manifest and asks; session 2 reads the manifest (its output carries a key), tries `npm -v` with a
        // key in its arguments (denied: npm.ps1, LTP-070) and submits; session 3 submits again. The proof fails both times.
        var backend = FakeScript.Create()
            .ToolCall("write_file", new { path = "package.json", content = "{\"scripts\":{\"build\":\"tsc\"}}\n" })
            .ToolCall("write_file", new { path = ".gitignore", content = "node_modules/\n" })
            .ToolCall("submit_result", Asking).Text("asked")
            .ToolCall("run_command", new { command = "Get-Content package.json" })
            .ToolCall("run_command", new { command = "npm -v --token=" + Key })
            .ToolCall("submit_result", Met).Text("done")
            .ToolCall("submit_result", Met).Text("done")
            .ToolCall("submit_result", Met).Text("done") // the retry after a rewrite: two more sessions, the proof fails again
            .ToolCall("submit_result", Met).Text("done")
            .Build();
        var sessionCommands = new RecordingRunner
        {
            Result = spec => new CommandResult
            {
                Termination = CommandTermination.Exited, ExitCode = 0, Duration = TimeSpan.FromMilliseconds(1500),
                Stdout = string.Join('\n', Enumerable.Range(1, 50).Select(i => $"line {i}")) + "\nauth " + Key + "\n",
                Limits = spec.Limits, Timeout = spec.Timeout,
            },
        };
        var appRunner = new FakeCommandRunner(spec => spec.Arguments is ["install"]
            ? new CommandResult { Termination = CommandTermination.Exited, ExitCode = 0, Stdout = "added 1 package\n", Limits = spec.Limits, Timeout = spec.Timeout }
            : new CommandResult { Termination = CommandTermination.Exited, ExitCode = 2, Stdout = FailingBuild, Limits = spec.Limits, Timeout = spec.Timeout });
        var proof = new ProofRunner(appRunner, new ProofOptions { HostEnvironment = _env, Clock = () => Now });
        var executor = new SessionExecutor(_ => new ExecutorHost
        {
            Backend = backend,
            Model = "haiku-sim",
            PolicyFor = _ => new InMemoryPolicyStore(CommandPolicy.Empty),
            Identity = WorktreeFixture.Identity,
            Shell = ShellParser.Instance,
            Runner = sessionCommands,
            Commands = ShellKit.Options(new() { HostEnvironment = _env }),
            Clock = () => Now,
            Configure = o => o with { OnEvent = e => { if (e is LoopEvent.ToolCalled c) Record(new TaskLogEntry(RunnerFixture.Spec, "T01", "tool_call", [("call", c)])); } },
        });
        var integration = new IntegrationService(_fx.Main, _fx.Layout, _fx.Store, WorktreeFixture.Identity,
            (list, worktree, sha) => proof.RunAsync(list, worktree, sha, false, null, CancellationToken.None));
        var runner = new DeliveryRunner(_fx.Main, _fx.Layout, WorktreeFixture.Identity, executor, proof, _fx.Reviewer, integration,
            new RunnerOptions
            {
                Mode = AutonomyMode.Autonomous, Clock = () => Now, AutoRetry = rewriter is not null, Rewriter = rewriter, TaskLog = new Recorder(Record),
            });
        return await runner.RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T01)], CancellationToken.None);
    }

    private void Record(TaskLogEntry e)
    {
        lock (_log)
            _log.Add(e);
    }

    private int IndexOf(Func<TaskLogEntry, bool> match, int after = -1)
    {
        var i = _log.FindIndex(after + 1, e => match(e));
        Assert.True(i > after, $"missing entry after #{after}; log: {string.Join(", ", _log.Select(e => e.Type))}");
        return i;
    }

    private static LoopEvent.ToolCalled Call(TaskLogEntry e) => (LoopEvent.ToolCalled)e["call"]!;

    private static bool IsCall(TaskLogEntry e, string tool, string outcome) =>
        e.Type == "tool_call" && Call(e) is { } c && c.Tool == tool && c.Outcome == outcome;

    [Fact]
    public async Task Run_OwnersStoppedRun_LogExplainsTheStopInOrder_M3_22b()
    {
        var report = await RunOwnersSequence();

        Assert.Equal(RunEnd.Blocked, report.End);
        // In order: the setup skipped (no manifest yet), the agent's writes, its question and the careful answer the app took,
        // the setup the app ran once the manifest existed, the command that ran (exit, duration, tail), the denied one with its
        // reason code, the failing proof line with its exit code and tail, and the block with its code.
        var skipped = IndexOf(e => e.Type == TaskLogTypes.SetupSkipped && (string?)e["why"] == TaskLogCodes.InputsMissing);
        var wrote = IndexOf(e => IsCall(e, "write_file", LoopEvent.ToolCalled.Ok), skipped);
        var answered = IndexOf(e => e.Type == TaskLogTypes.Question, wrote);
        Assert.Equal("Which compiler should the build use?", _log[answered]["question"]);
        Assert.Equal(TaskLogCodes.ByApp, _log[answered]["answered_by"]);
        Assert.Equal(AutonomyCodes.MostCarefulOption, _log[answered]["reason_code"]);
        Assert.Equal("Plain tsc from the project", _log[answered]["answer"]);
        Assert.Equal("Change the permission policy to allow npx", Assert.Single((IEnumerable<string>)_log[answered]["not_taken"]!));
        var setup = IndexOf(e => e.Type == TaskLogTypes.CommandRun && (string?)e["kind"] == TaskLogCodes.Setup, answered);
        Assert.Equal("npm install", _log[setup]["command"]);
        Assert.Equal(0, _log[setup]["exit_code"]);
        Assert.Equal("added 1 package", _log[setup]["output_tail"]);
        var setupResult = IndexOf(e => e.Type == TaskLogTypes.SetupResult, setup);
        Assert.Equal("passed", _log[setupResult]["status"]);
        var ran = IndexOf(e => IsCall(e, "run_command", LoopEvent.ToolCalled.Ok), setupResult);
        var command = Call(_log[ran]);
        Assert.Equal(0, command.Command!.ExitCode);
        Assert.Equal("exited", command.Command.Termination);
        Assert.Equal(1500, command.Command.DurationMs);
        Assert.Contains("auth [REDACTED]", command.OutputTail, StringComparison.Ordinal);
        Assert.Contains("earlier lines not kept", command.OutputTail, StringComparison.Ordinal); // bounded: the last 40 lines
        var denial = IndexOf(e => e.Type == TaskLogTypes.CommandDenied, ran);
        Assert.Equal(AutonomyCodes.DangerousCommand, _log[denial]["reason_code"]);
        var deniedCall = IndexOf(e => IsCall(e, "run_command", LoopEvent.ToolCalled.Denied), denial);
        Assert.Contains("command not permitted", Call(_log[deniedCall]).Reason, StringComparison.Ordinal);
        Assert.Equal(AutonomyCodes.DangerousCommand, Call(_log[deniedCall]).ReasonCode);
        IndexOf(e => e.Type == TaskLogTypes.SetupSkipped && (string?)e["why"] == TaskLogCodes.InputsUnchanged, deniedCall);
        var failed = IndexOf(e => e.Type == TaskLogTypes.CommandRun && (string?)e["kind"] == TaskLogCodes.Proof, deniedCall);
        Assert.Equal("npm run build", _log[failed]["command"]);
        Assert.Equal(2, _log[failed]["exit_code"]);
        Assert.Contains("error TS2304", (string)_log[failed]["output_tail"]!, StringComparison.Ordinal);
        IndexOf(e => e.Type == TaskLogTypes.RunResult && (string?)e["kind"] == TaskLogCodes.Proof && (string?)e["status"] == "failed", failed);
        var blocked = IndexOf(e => e.Type == TaskLogTypes.Blocked, failed);
        Assert.Equal(report.Code, _log[blocked]["code"]);
        var status = IndexOf(e => e.Type == TaskLogTypes.StatusChanged && (string?)e["to"] == "blocked", blocked);
        var end = IndexOf(e => e.Type == TaskLogTypes.RunEnd, status);
        Assert.Equal(("blocked", report.Code), ((string?)_log[end]["end"], (string?)_log[end]["code"]));
        // Redacted (LTP-077, DLV-048): the key in the tool's arguments and in command and proof output never reaches the log.
        Assert.DoesNotContain(Key, Texts(), StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Mask, Call(_log[deniedCall]).Arguments, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_StuckTaskRewrittenOrNot_LogsTheRewriteWithTheEnvironmentFacts_M3_22b(bool rewrites)
    {
        var rewriter = new FakeRewriter(rewrites
            ? new TaskRewrite(T01.Title, "Create the base; compile with the project's own tsc", [.. T01.Criteria, "tsc is a dev dependency"], T01.Scope, T01.Tier)
            : null);

        var report = await RunOwnersSequence(rewriter);

        Assert.Equal(RunEnd.Blocked, report.End);
        var line = _log[IndexOf(e => e.Type == (rewrites ? TaskLogTypes.TaskRewritten : TaskLogTypes.RewriteRefused))];
        var facts = (IReadOnlyList<string>)line["environment_facts"]!;
        Assert.Contains(facts, f => f.StartsWith("command denied in Autonomous mode", StringComparison.Ordinal) && f.Contains("npm -v", StringComparison.Ordinal));
        Assert.Contains(facts, f => f.StartsWith("the setup passed", StringComparison.Ordinal));
        Assert.DoesNotContain(Key, string.Join('\n', facts), StringComparison.Ordinal);
        if (rewrites)
            Assert.Contains("added criterion: tsc is a dev dependency", (IEnumerable<string>)line["details"]!);
    }

    [Fact]
    public async Task Run_QuestionAfterADenial_LogsTheQuestionUnansweredAsCommandNeeded_M3_22b()
    {
        var backend = FakeScript.Create()
            .ToolCall("run_command", new { command = "npm -v" })
            .ToolCall("submit_result", Asking).Text("asked")
            .Build();
        var executor = new SessionExecutor(_ => new ExecutorHost
        {
            Backend = backend,
            Model = "haiku-sim",
            PolicyFor = _ => new InMemoryPolicyStore(CommandPolicy.Empty),
            Identity = WorktreeFixture.Identity,
            Shell = ShellParser.Instance,
            Runner = new RecordingRunner(),
            Commands = ShellKit.Options(new() { HostEnvironment = _env }),
            Clock = () => Now,
        });
        var runner = new DeliveryRunner(_fx.Main, _fx.Layout, WorktreeFixture.Identity, executor, _fx.ProofFake, _fx.Reviewer,
            new IntegrationService(_fx.Main, _fx.Layout, _fx.Store, WorktreeFixture.Identity,
                (list, worktree, sha) => _fx.ProofFake.RunAsync(list, worktree, sha, false, null, CancellationToken.None)),
            new RunnerOptions { Mode = AutonomyMode.Autonomous, Clock = () => Now, AutoRetry = false, TaskLog = new Recorder(Record) });

        var report = await runner.RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T01)], CancellationToken.None);

        Assert.Equal(SetupCodes.CommandNeeded, report.Code);
        var denial = IndexOf(e => e.Type == TaskLogTypes.CommandDenied);
        var question = IndexOf(e => e.Type == TaskLogTypes.Question, denial);
        Assert.Equal(TaskLogCodes.ByNone, _log[question]["answered_by"]);
        Assert.Equal(SetupCodes.CommandNeeded, _log[question]["reason_code"]);
        var blocked = IndexOf(e => e.Type == TaskLogTypes.Blocked, question);
        Assert.Equal(SetupCodes.CommandNeeded, _log[blocked]["code"]);
        Assert.Equal("environmental", _log[blocked]["class"]);
    }

    [Fact]
    public async Task Run_WriterThrows_RunGoesOnAndTheLogStops_M3_22b()
    {
        var calls = 0;
        var runner = _fx.Runner(new RunnerOptions { Clock = () => Now, AutoRetry = false, TaskLog = new Recorder(_ => { calls++; throw new IOException("disk full"); }) });

        var report = await runner.RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(RunnerFixture.Doc("T01"))], CancellationToken.None);

        Assert.NotEqual(RunEnd.Stopped, report.End);
        Assert.Equal(1, calls); // turned off after the first failure, never thrown into the run
    }

    [Fact]
    public void Unblock_PersonAnswersTheQuestion_LogsTheAnswerAndWhoGaveIt_M3_22b()
    {
        var asked = new ExecutorQuestion("Keep the old format?", ["yes", "no"]);
        _fx.SetState(new TaskState
        {
            TaskId = "T01", Status = DeliveryTaskStatus.NeedsYou, ResumeStatus = DeliveryTaskStatus.InProgress, ApprovalHash = "h",
            LastResult = new ExecutorResult([], [], [], "", null, asked),
            NeedsYou = [new NeedsYouRecord(NeedsYouKind.Question, "question: Keep the old format?", Now)],
        });
        var runner = _fx.Runner(new RunnerOptions { Clock = () => Now, TaskLog = new Recorder(Record) });

        var applied = runner.Unblock(RunnerFixture.Spec, RunnerFixture.Doc("T01"), "continue", "yes, keep it");

        Assert.True(applied.IsSuccess, applied.IsSuccess ? "" : applied.Error.ToString());
        var answer = Assert.Single(_log, e => e.Type == TaskLogTypes.Question);
        Assert.Equal("Keep the old format?", answer["question"]);
        Assert.Equal(TaskLogCodes.ByPerson, answer["answered_by"]);
        Assert.Equal("yes, keep it", answer["answer"]);
        Assert.Contains(_log, e => e.Type == TaskLogTypes.StatusChanged && (string?)e["from"] == "needs_you");
    }

    private string Texts() => string.Join('\n', _log.SelectMany(e => e.Fields).Select(f => f.Value switch
    {
        LoopEvent.ToolCalled c => c.ToString(),
        IEnumerable<string> list when f.Value is not string => string.Join('\n', list),
        _ => f.Value?.ToString(),
    }));

    private sealed class FakeRewriter(TaskRewrite? rewrite) : ITaskRewriter
    {
        public Task<Result<TaskRewrite, DeliveryError>> RewriteAsync(RewriteRequest request, CancellationToken ct) =>
            Task.FromResult(rewrite is { } r
                ? Result.Ok<TaskRewrite, DeliveryError>(r)
                : Result.Fail<TaskRewrite, DeliveryError>(new DeliveryError("rewrite_failed", "the planner gave no valid rewrite")));
    }

    private sealed class Recorder(Action<TaskLogEntry> write) : ITaskLog
    {
        public void Write(TaskLogEntry entry) => write(entry);
    }
}
