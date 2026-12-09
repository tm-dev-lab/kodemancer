using System.Text.Json;
using Kodemancer.Core.Tests.Tools.Files;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Commands;
using Xunit.Abstractions;

namespace Kodemancer.Core.Tests.Tools.Commands;

public sealed class RunCommandToolTests(ITestOutputHelper output)
{
    private static ToolRegistry Registry(ICommandRunner runner, ICommandGate? gate = null, RunCommandOptions? options = null) =>
        new([new RunCommandTool(runner, gate ?? AllowAllCommandGate.Instance, options)]);

    private static Task<ToolOutput> Run(ToolRegistry reg, TempWorkspace ws, object args) =>
        reg.ExecuteAsync("run_command", JsonSerializer.Serialize(args), ws.Context, CancellationToken.None);

    /// <summary>A shell-free echo for the current OS.</summary>
    private static string Echo(string text) => OperatingSystem.IsWindows() ? $"cmd /c echo {text}" : $"echo {text}";

    [Fact]
    public async Task Execute_Echo_ReturnsExitAndOutput_LTP061()
    {
        using var ws = new TempWorkspace();
        var r = await Run(Registry(CommandRunners.ForCurrentOs()), ws, new { command = Echo("hello") });
        Assert.False(r.IsError, r.Content);
        Assert.Equal("exit: 0\nhello", r.Content.ReplaceLineEndings("\n").TrimEnd());
    }

    [Fact]
    public async Task Execute_StructuralRefusals_AreErrorsAndNeverRun_LTP053_LTP054()
    {
        using var ws = new TempWorkspace();
        var runner = new RecordingRunner();
        var reg = Registry(runner);
        Assert.StartsWith("error: unclosed", (await Run(reg, ws, new { command = "echo \"x" })).Content, StringComparison.Ordinal);
        Assert.Contains("relative path", (await Run(reg, ws, new { command = "./build.sh" })).Content, StringComparison.Ordinal);
        Assert.Contains("outside the workspace", (await Run(reg, ws, new { command = "cat ../outside/secret.txt" })).Content, StringComparison.Ordinal);
        Assert.Contains("not found", (await Run(reg, ws, new { command = "no-such-program-km" })).Content, StringComparison.Ordinal);
        Assert.True((await Run(reg, ws, new { command = Echo("x"), cwd = "../outside" })).IsError);
        Assert.Equal(0, runner.Calls);
    }

    [Fact]
    public async Task Execute_GateDenies_CommandDoesNotRun()
    {
        using var ws = new TempWorkspace();
        var runner = new RecordingRunner();
        var gate = new DenyGate();
        var r = await Run(Registry(runner, gate), ws, new { command = Echo("x") });
        Assert.Equal("error: command not permitted: not on the allowlist", r.Content);
        Assert.Equal(0, runner.Calls);
        Assert.Equal(".", gate.Seen!.WorkingDirectory);
        Assert.False(gate.Seen.Command.IsShellWrapper);
    }

    [Fact]
    public async Task Execute_TimeoutIsCappedAndCwdAndTempArePassed_LTP059()
    {
        using var ws = new TempWorkspace();
        Directory.CreateDirectory(ws.PathOf("sub"));
        var runner = new RecordingRunner();
        var limits = new ResourceLimits(600 * ResourceLimits.MiB, 50);
        var reg = Registry(runner, options: new RunCommandOptions { MaxTimeout = TimeSpan.FromSeconds(30), Limits = limits, TempRoot = ws.Parent });
        var r = await Run(reg, ws, new { command = Echo("x"), cwd = "sub", timeout_s = 999 });
        Assert.False(r.IsError, r.Content);
        var spec = runner.Last!;
        Assert.Equal(TimeSpan.FromSeconds(30), spec.Timeout);
        Assert.Equal(limits, spec.Limits);
        Assert.EndsWith("sub", spec.WorkingDirectory, StringComparison.Ordinal);
        var temp = CommandEnvironment.Get(spec.Environment, "TEMP", OperatingSystem.IsWindows());
        Assert.StartsWith(ws.Parent, temp, StringComparison.Ordinal);
        Assert.True(runner.TempExistedDuringRun);
        Assert.False(Directory.Exists(temp), "the per-command temp folder must be removed");
        await Run(reg, ws, new { command = Echo("x") });
        Assert.Equal(TimeSpan.FromSeconds(30), runner.Last!.Timeout);
    }

    [Fact]
    public async Task Execute_StartFailure_IsErrorData_LTP008()
    {
        using var ws = new TempWorkspace();
        var reg = Registry(new RecordingRunner { StartError = "boom" });
        var r = await Run(reg, ws, new { command = Echo("x") });
        Assert.Equal("error: boom", r.Content);
    }

    /// <summary>Windows only (runs in CI on windows-latest): the explicit PowerShell host.</summary>
    [Fact]
    public async Task Execute_PowerShellHost_RunsCmdletWithLiteralArguments()
    {
        if (!OperatingSystem.IsWindows())
        {
            output.WriteLine("skipped: PowerShell host is exercised on Windows");
            return;
        }
        using var ws = new TempWorkspace();
        var reg = Registry(CommandRunners.ForCurrentOs(), options: new RunCommandOptions { Host = CommandHost.PowerShell });
        // `$env:` and `%VAR%` are refused by LTP-054 before any host runs; these literals would
        // expand or execute if PowerShell interpreted them, and must come back verbatim.
        var r = await Run(reg, ws, new { command = "Write-Output 'a;b $HOME' '$(Write-Output pwned)'" });
        Assert.False(r.IsError, r.Content);
        Assert.Equal("exit: 0\na;b $HOME\n$(Write-Output pwned)", r.Content.ReplaceLineEndings("\n").TrimEnd());
        var refused = await Run(reg, ws, new { command = "Write-Output $env:PATH" });
        Assert.Contains("environment variable reference", refused.Content, StringComparison.Ordinal);
    }

    private sealed class RecordingRunner : ICommandRunner
    {
        public int Calls { get; private set; }

        public CommandSpec? Last { get; private set; }

        public string? StartError { get; init; }

        public bool TempExistedDuringRun { get; private set; }

        public Task<CommandResult> RunAsync(CommandSpec spec, CancellationToken ct)
        {
            Calls++;
            Last = spec;
            TempExistedDuringRun = Directory.Exists(CommandEnvironment.Get(spec.Environment, "TEMP", OperatingSystem.IsWindows()));
            return Task.FromResult(StartError is { } e
                ? CommandResult.StartFailure(e, spec)
                : new CommandResult { Termination = CommandTermination.Exited, ExitCode = 0, Stdout = "x", Limits = spec.Limits, Timeout = spec.Timeout });
        }
    }

    private sealed class DenyGate : ICommandGate
    {
        public CommandGateRequest? Seen { get; private set; }

        public ValueTask<CommandGateDecision> CheckAsync(CommandGateRequest request, CancellationToken ct)
        {
            Seen = request;
            return ValueTask.FromResult(CommandGateDecision.Deny("not on the allowlist"));
        }
    }
}
