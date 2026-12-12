using System.Text.Json;
using Kodemancer.Core.Permissions.Shell;
using Kodemancer.Core.Tests.Tools.Files;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Commands.Helper;
using Kodemancer.Core.Tools.Files;
using Kodemancer.PowerShell;

namespace Kodemancer.Core.Tests.Tools.Commands;

/// <summary>
/// M1-18c: run_command as a PowerShell 7 line through the shell helper. Nothing is started here (a recording runner
/// stands in for the helper); the real helper is exercised on Windows in Kodemancer.Shell.Tests.
/// </summary>
public sealed class RunCommandToolTests
{
    private static ToolRegistry Registry(ICommandRunner runner, ICommandGate? gate = null, RunCommandOptions? options = null) =>
        new([new RunCommandTool(runner, gate ?? ShellKit.Gate, options ?? ShellKit.Options())]);

    private static Task<ToolOutput> Run(ToolRegistry reg, TempWorkspace ws, object args) =>
        reg.ExecuteAsync("run_command", JsonSerializer.Serialize(args), ws.Context, CancellationToken.None);

    private static string HashOf(string text) => ShellPlanHash.Compute(ShellParser.Parse(text).Value);

    [Fact]
    public void Definition_TeachesPowerShell7WithAShortCrib_M1_18c()
    {
        var d = new RunCommandTool(new RecordingRunner(), ShellKit.Gate).Definition.Description;
        Assert.Contains("PowerShell 7", d, StringComparison.Ordinal);
        Assert.Contains("if (-not $?) { exit 1 }", d, StringComparison.Ordinal);
        Assert.Contains("`cmd || exit 1`", d, StringComparison.Ordinal);
        Assert.Contains("$env:X='v'", d, StringComparison.Ordinal);
        Assert.Contains("Remove-Item -Recurse", d, StringComparison.Ordinal);
        Assert.Contains("`&&` and `||` between commands", d, StringComparison.Ordinal);
        Assert.DoesNotContain("without a shell", d, StringComparison.Ordinal);
        Assert.True(d.Length <= 700, $"the description grew to {d.Length} characters; keep it short");
    }

    [Fact]
    public async Task Execute_StartsTheHelperWithTheGatesPlanHashAndTheTextInAFile_M1_18c()
    {
        using var ws = new TempWorkspace();
        var runner = new RecordingRunner();
        const string text = "git status | Select-Object -First 3; Write-Output 'café 日本'";
        var r = await Run(Registry(runner, options: ShellKit.Options(new RunCommandOptions { TempRoot = ws.Parent })), ws, new { command = text });
        Assert.False(r.IsError, r.Content);
        Assert.Equal("exit: 0\nx", r.Content);
        var spec = runner.Last!;
        Assert.Equal(Path.GetFullPath(ShellKit.FakeHelperPath), spec.Program);
        Assert.False(spec.IsBatchFile);
        Assert.Equal(6, spec.Arguments.Count);
        Assert.Equal(
            [ShellHelperProtocol.CommandFileOption, ShellHelperProtocol.PlanHashOption, ShellHelperProtocol.NonceOption],
            [spec.Arguments[0], spec.Arguments[2], spec.Arguments[4]]);
        Assert.Equal(HashOf(text), spec.Arguments[3]);
        Assert.True(ShellHelperProtocol.IsWellFormedNonce(spec.Arguments[5]), spec.Arguments[5]);
        // The text travels byte for byte in a UTF-8 file inside the command's own temp folder (LTP-062: stdin stays NUL).
        Assert.Equal(text, runner.CommandText);
        var temp = CommandEnvironment.Get(spec.Environment, "TEMP", OperatingSystem.IsWindows())!;
        Assert.Equal(Path.Combine(temp, ShellHelperProtocol.CommandFileName), spec.Arguments[1]);
        Assert.False(Directory.Exists(temp), "the per-command temp folder must be removed");
    }

    [Fact]
    public async Task Execute_ParseError_IsAStructuralRefusalAndNothingRuns_M1_18b()
    {
        using var ws = new TempWorkspace();
        var runner = new RecordingRunner();
        var r = await Run(Registry(runner), ws, new { command = "echo (" });
        Assert.True(r.IsError);
        Assert.False(r.PermissionDenied);
        Assert.StartsWith("error: command not run: the command is not valid PowerShell 7 syntax", r.Content, StringComparison.Ordinal);
        Assert.Equal(0, runner.Calls);
    }

    [Fact]
    public async Task Execute_GateDenies_CommandDoesNotRun_LTP018()
    {
        using var ws = new TempWorkspace();
        var runner = new RecordingRunner();
        var gate = new ScriptedGate(CommandGateDecision.Deny("not on the allowlist"));
        var r = await Run(Registry(runner, gate), ws, new { command = "git status" });
        Assert.Equal("error: command not permitted: not on the allowlist", r.Content);
        Assert.True(r.PermissionDenied);
        Assert.Equal(CommandGateDecision.PolicyDenied, r.DenialCode); // M3-22b: the session log's reason code
        Assert.Equal(0, runner.Calls);
        Assert.Equal(".", gate.Seen!.WorkingDirectory);
        Assert.Equal("git status", gate.Seen.Text);
    }

    [Fact]
    public async Task Execute_AllowWithoutAPlanHash_FailsClosed_M1_18c()
    {
        using var ws = new TempWorkspace();
        var runner = new RecordingRunner();
        var r = await Run(Registry(runner, new ScriptedGate(CommandGateDecision.Allow)), ws, new { command = "git status" });
        Assert.StartsWith("error: command not run: the permission check returned no plan", r.Content, StringComparison.Ordinal);
        Assert.Equal(0, runner.Calls);
    }

    [Fact]
    public async Task Execute_NoHelperOnThisOs_IsACodedErrorAfterTheGate_M1_18c()
    {
        using var ws = new TempWorkspace();
        var runner = new RecordingRunner();
        var gate = new ScriptedGate(CommandGateDecision.Allow with { PlanHash = HashOf("git status") });
        var options = new RunCommandOptions { ShellHelper = new ShellHelperLocator(windows: false) };
        var r = await Run(Registry(runner, gate, options), ws, new { command = "git status" });
        Assert.StartsWith("error: " + ShellHelperLocator.UnavailableCode + ":", r.Content, StringComparison.Ordinal);
        Assert.False(r.PermissionDenied);
        Assert.NotNull(gate.Seen); // approvals still happen where the helper is missing
        Assert.Equal(0, runner.Calls);
    }

    [Theory]
    [InlineData(ShellHelperProtocol.PlanMismatchExit, "shell_plan_mismatch")]
    [InlineData(ShellHelperProtocol.BadRequestExit, "shell_bad_request")]
    [InlineData(ShellHelperProtocol.HelperFailureExit, "shell_helper_failed")]
    public async Task Execute_HelperRefusal_IsACodedError_M1_18c(int exit, string code)
    {
        using var ws = new TempWorkspace();
        var runner = new RecordingRunner
        {
            Result = spec => new CommandResult
            {
                Termination = CommandTermination.Exited, ExitCode = exit, Limits = spec.Limits, Timeout = spec.Timeout,
                Stderr = $"kodemancer-shell[{spec.Arguments[5]}]: {code}: nothing ran\n",
            },
        };
        var r = await Run(Registry(runner), ws, new { command = "git status" });
        Assert.Equal($"error: {code}: nothing ran", r.Content);
        Assert.False(r.PermissionDenied);
    }

    [Fact]
    public async Task Execute_RefusalLineWithoutThisRunsNonce_IsTheCommandsOwnResult_M1_18c()
    {
        using var ws = new TempWorkspace();
        var runner = new RecordingRunner
        {
            // A command that prints a look-alike line (or replays an older run's) and exits with a reserved code.
            Result = spec => new CommandResult
            {
                Termination = CommandTermination.Exited, ExitCode = ShellHelperProtocol.PlanMismatchExit, Limits = spec.Limits, Timeout = spec.Timeout,
                Stderr = $"kodemancer-shell[{new string('a', 32)}]: shell_plan_mismatch: fake\nkodemancer-shell: shell_plan_mismatch: fake\n",
            },
        };
        var r = await Run(Registry(runner), ws, new { command = "git status" });
        Assert.False(r.IsError, r.Content);
        Assert.StartsWith($"exit: {ShellHelperProtocol.PlanMismatchExit}", r.Content, StringComparison.Ordinal);
        Assert.NotEqual(new string('a', 32), runner.Last!.Arguments[5]);
    }

    [Fact]
    public async Task Execute_ReservedExitCodeWithoutTheMarker_IsTheCommandsOwnResult_M1_18c()
    {
        using var ws = new TempWorkspace();
        var runner = new RecordingRunner
        {
            Result = spec => new CommandResult
            {
                Termination = CommandTermination.Exited, ExitCode = ShellHelperProtocol.PlanMismatchExit,
                Limits = spec.Limits, Timeout = spec.Timeout, Stderr = "some tool: failed\n",
            },
        };
        var r = await Run(Registry(runner), ws, new { command = "git status" });
        Assert.False(r.IsError, r.Content);
        Assert.StartsWith($"exit: {ShellHelperProtocol.PlanMismatchExit}", r.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Execute_TimeoutIsCappedAndCwdAndTempArePassed_LTP059()
    {
        using var ws = new TempWorkspace();
        Directory.CreateDirectory(ws.PathOf("sub"));
        var runner = new RecordingRunner();
        var limits = new ResourceLimits(600 * ResourceLimits.MiB, 50);
        var reg = Registry(runner, options: ShellKit.Options(new RunCommandOptions { MaxTimeout = TimeSpan.FromSeconds(30), Limits = limits, TempRoot = ws.Parent }));
        var r = await Run(reg, ws, new { command = "git status", cwd = "sub", timeout_s = 999 });
        Assert.False(r.IsError, r.Content);
        var spec = runner.Last!;
        Assert.Equal(TimeSpan.FromSeconds(30), spec.Timeout);
        Assert.Equal(limits, spec.Limits);
        Assert.EndsWith("sub", spec.WorkingDirectory, StringComparison.Ordinal);
        var temp = CommandEnvironment.Get(spec.Environment, "TEMP", OperatingSystem.IsWindows());
        Assert.StartsWith(ws.Parent, temp, StringComparison.Ordinal);
        Assert.True(runner.TempExistedDuringRun);
        Assert.False(Directory.Exists(temp), "the per-command temp folder must be removed");
        await Run(reg, ws, new { command = "git status" });
        Assert.Equal(TimeSpan.FromSeconds(30), runner.Last!.Timeout);
    }

    [Fact]
    public async Task Execute_StartFailure_IsErrorData_LTP008()
    {
        using var ws = new TempWorkspace();
        var r = await Run(Registry(new RecordingRunner { StartError = "boom" }), ws, new { command = "git status" });
        Assert.Equal("error: boom", r.Content);
    }

    [Theory]
    [InlineData(".git")]
    [InlineData(".git/hooks")]
    public async Task Execute_CwdInsideGit_IsRefusedBeforeTheGate_LTP041(string cwd)
    {
        using var ws = new TempWorkspace();
        Directory.CreateDirectory(ws.PathOf(".git/hooks"));
        Directory.CreateDirectory(ws.PathOf("sub"));
        var gate = new ScriptedGate(CommandGateDecision.Allow);
        var r = await Run(Registry(new RecordingRunner(), gate), ws, new { command = "git status", cwd });
        Assert.Contains("is inside .git", r.Content, StringComparison.Ordinal);
        Assert.False(r.PermissionDenied);
        Assert.Null(gate.Seen);
    }

    [Fact]
    public void WorkingDirectoryRules_LinkAndShortNameToGit_AreRefused_LTP041()
    {
        using var ws = new TempWorkspace();
        Directory.CreateDirectory(ws.PathOf(".git"));
        Directory.CreateDirectory(ws.PathOf("src"));
        var root = ws.Context.Sandbox.Root;
        // A link (or junction) whose real path is .git.
        var link = new ResolvedPath("lnk", Path.Combine(root, "lnk"), Path.Combine(root, ".git"));
        Assert.NotNull(WorkingDirectoryRules.Check(root, link));
        // GIT~1 is the 8.3 alias of .git on Windows.
        var alias = new ResolvedPath("GIT~1", Path.Combine(root, "GIT~1"), Path.Combine(root, "GIT~1"));
        string? LongOf(string p) => Path.GetFileName(p) == "GIT~1" ? Path.Combine(root, ".git") : p;
        Assert.NotNull(WorkingDirectoryRules.Check(root, alias, LongOf));
        var src = new ResolvedPath("src", Path.Combine(root, "src"), Path.Combine(root, "src"));
        Assert.Null(WorkingDirectoryRules.Check(root, src, LongOf));
    }

    private sealed class ScriptedGate(CommandGateDecision decision) : ICommandGate
    {
        public ShellGateRequest? Seen { get; private set; }

        public ValueTask<CommandGateDecision> CheckAsync(CommandGateRequest request, CancellationToken ct) =>
            ValueTask.FromResult(decision);

        public ValueTask<CommandGateDecision> CheckShellAsync(ShellGateRequest request, CancellationToken ct)
        {
            Seen = request;
            return ValueTask.FromResult(decision);
        }
    }
}
