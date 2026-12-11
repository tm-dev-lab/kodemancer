using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Delivery.Setup;
using Kodemancer.Core.Git;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tests.Git.Worktrees;
using Kodemancer.Core.Tests.Tools.Commands;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.PowerShell;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-22a (7): the owner's run of 2026-12-11, end to end with the LLM simulation (no key, no network). Autonomous mode, a
/// repository without a manifest, <c>npm.ps1</c> beside the npm program on PATH (LTP-070), the plan approved with a setup line.
/// Before M3-22a every npm command was denied, the proof ran without dependencies and the run looped on questions; now the app
/// installs and proves, the agent's one denied command is recorded, and no question is asked or answered.
/// </summary>
public sealed class OwnerNodeRunTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 22, 0, 0, TimeSpan.Zero);

    private readonly RunnerFixture _fx = new();
    private readonly string _bin;
    private readonly Dictionary<string, string> _env;

    public OwnerNodeRunTests()
    {
        _fx.Approve("T01");
        // The OS-native shape of a Node install: the program npm resolves to, and the PowerShell script beside it.
        _bin = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "km-owner-node-" + Guid.NewGuid().ToString("N"), "nodejs")).FullName;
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

    /// <summary>The approved task: the planner's setup line reads the manifest the task itself creates.</summary>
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_OwnersNodeRunAutonomous_AppInstallsAndProvesNoQuestionLoop_M3_22a(bool agentInstalls)
    {
        // The model: writes the manifest (and ignores the dependency folder, as the brief asks), checks npm like the owner's
        // agent did (denied: npm.ps1), may run the approved setup line (allowed like a proof line, LTP-074 a), then submits.
        var script = FakeScript.Create()
            .ToolCall("write_file", new { path = "package.json", content = "{\"scripts\":{\"build\":\"tsc\"}}\n" })
            .ToolCall("write_file", new { path = ".gitignore", content = "node_modules/\n" })
            .ToolCall("run_command", new { command = "npm -v" });
        if (agentInstalls)
            script = script.ToolCall("run_command", new { command = "npm install" });
        var backend = script.ToolCall("submit_result", Met).Text("done").Build();
        var sessionCommands = new RecordingRunner();
        var appCommands = new List<(string Program, string Args, string Dir, bool Manifest)>();
        var appRunner = new FakeCommandRunner(spec =>
        {
            appCommands.Add((Path.GetFileName(spec.Program), string.Join(' ', spec.Arguments), spec.WorkingDirectory,
                File.Exists(Path.Combine(spec.WorkingDirectory, "package.json"))));
            if (spec.Arguments is ["install"]) // what a real install leaves: a lock file and the (ignored) dependency folder
            {
                File.WriteAllText(Path.Combine(spec.WorkingDirectory, "package-lock.json"), "{\"lockfileVersion\":3}\n");
                Directory.CreateDirectory(Path.Combine(spec.WorkingDirectory, "node_modules", "typescript"));
                File.WriteAllText(Path.Combine(spec.WorkingDirectory, "node_modules", "typescript", "index.js"), "\n");
            }
            return new CommandResult { Termination = CommandTermination.Exited, ExitCode = 0, Stdout = "ok\n", Limits = spec.Limits, Timeout = spec.Timeout };
        });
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
        });
        var integration = new IntegrationService(_fx.Main, _fx.Layout, _fx.Store, WorktreeFixture.Identity,
            (list, worktree, sha) => proof.RunAsync(list, worktree, sha, false, null, CancellationToken.None));
        var runner = new DeliveryRunner(_fx.Main, _fx.Layout, WorktreeFixture.Identity, executor, proof, _fx.Reviewer, integration,
            new RunnerOptions { Mode = AutonomyMode.Autonomous, Clock = () => Now });

        var report = await runner.RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T01)], CancellationToken.None);

        Assert.Equal(RunEnd.Completed, report.End);
        var integrated = _fx.IntegrationCommit("T01")!;
        // The lock file the install wrote is committed with the task (the proof tested a commit); the dependency folder is not.
        Assert.NotNull(GitTreeReader.ReadFile(_fx.Main, integrated, "package-lock.json").Value);
        Assert.Null(GitTreeReader.ReadFile(_fx.Main, integrated, "node_modules/typescript/index.js").Value);
        // The app ran the setup, then the proof, in the task's workspace with the manifest present: never through the agent.
        Assert.Collection(appCommands,
            c => Assert.Equal(("install", true), (c.Args, c.Program.StartsWith("npm", StringComparison.OrdinalIgnoreCase))),
            c => Assert.Equal("run build", c.Args)); // the program is npm (npm.cmd on Windows), spawned directly, never npm.ps1
        Assert.All(appCommands, c => Assert.True(c.Manifest));
        Assert.Equal(SetupStatus.Passed, _fx.TaskState("T01").LastSetup!.Status);
        // The session: `npm -v` was denied (the script beside the program, LTP-070) and recorded; `npm install` ran when asked.
        Assert.Equal(agentInstalls ? 1 : 0, sessionCommands.Calls);
        if (agentInstalls)
            Assert.Contains("npm install", sessionCommands.CommandText ?? "", StringComparison.Ordinal);
        var decided = _fx.TaskState("T01").DecidedAlone;
        var denied = Assert.Single(decided, d => d.Kind == DecisionKind.CommandDenied);
        Assert.Equal("npm -v", denied.Details[0]);
        // No question asked, answered or looped; one session; no rewrite.
        Assert.DoesNotContain(decided, d => d.Kind == DecisionKind.QuestionAnswered);
        Assert.Empty(_fx.TaskState("T01").NeedsYou);
        Assert.Single(_fx.TaskState("T01").AttemptLog);
        Assert.Equal(1, backend.Requests.Count(r => r.Messages.Count == 2)); // one session started
        // The brief told the agent who installs and proves, and that a denial is final in this mode.
        var brief = backend.Requests[0].Messages[1].Text;
        Assert.Contains("## Setup (the app runs these itself", brief, StringComparison.Ordinal);
        Assert.Contains("never ask for a permission, an allowlist or a policy change", brief, StringComparison.Ordinal);
    }
}

/// <summary>A command runner that answers from a function and starts nothing.</summary>
internal sealed class FakeCommandRunner(Func<CommandSpec, CommandResult> answer) : ICommandRunner
{
    public Task<CommandResult> RunAsync(CommandSpec spec, CancellationToken ct) => Task.FromResult(answer(spec));
}
