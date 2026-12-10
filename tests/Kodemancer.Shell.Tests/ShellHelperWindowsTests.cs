using System.Diagnostics;
using Kodemancer.Core.Permissions.Shell;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.PowerShell;
using Xunit.Abstractions;

namespace Kodemancer.Shell.Tests;

/// <summary>
/// M1-18c end to end, Windows only (CI on windows-latest; returns early with a note elsewhere): run_command → Job Object
/// runner → Kodemancer.Shell.exe → locked PowerShell 7.6 session. Exit-status rules in <c>ShellExitStatus</c>.
/// Every assertion message carries the whole tool result.
/// </summary>
public sealed class ShellHelperWindowsTests(ITestOutputHelper output)
{
    private static string Text(ToolOutput r) => r.Content.ReplaceLineEndings("\n").TrimEnd();

    private async Task<string> Ok(ShellFixture f, string command)
    {
        var r = await f.Run(command);
        output.WriteLine($"{command}\n=> {r.Content}");
        Assert.False(r.IsError, r.Content);
        return Text(r);
    }

    [Fact]
    public async Task PlanHashMismatch_IsRefusedAndNothingRuns_M1_18c()
    {
        if (ShellFixture.Skip(output))
        {
            return;
        }
        using var f = new ShellFixture();
        var r = await f.Run("Write-Output ran > ran.txt", gate: new LyingGate("Write-Output other"));
        output.WriteLine(r.Content);
        Assert.StartsWith("error: shell_plan_mismatch: ", r.Content, StringComparison.Ordinal);
        Assert.False(File.Exists(f.PathOf("ran.txt")), r.Content);
    }

    [Fact]
    public async Task Exit3_IsTheExitCode()
    {
        if (ShellFixture.Skip(output))
        {
            return;
        }
        using var f = new ShellFixture();
        Assert.Equal("exit: 3\nbefore", await Ok(f, "Write-Output before; exit 3; Write-Output after"));
    }

    [Fact]
    public async Task NativeExitCode_IsKept()
    {
        if (ShellFixture.Skip(output))
        {
            return;
        }
        using var f = new ShellFixture();
        Assert.Equal("exit: 7", await Ok(f, "cmd /c exit 7"));
    }

    [Fact]
    public async Task AndAnd_ShortCircuitsOnFailure_OrOr_RunsOnFailure()
    {
        if (ShellFixture.Skip(output))
        {
            return;
        }
        using var f = new ShellFixture();
        Assert.Equal("exit: 3", await Ok(f, "cmd /c exit 3 && Write-Output no"));
        Assert.Equal("exit: 0\nyes", await Ok(f, "cmd /c exit 3 || Write-Output yes"));
        Assert.Equal("exit: 0\nyes", await Ok(f, "cmd /c exit 0 && Write-Output yes"));
    }

    [Fact]
    public async Task Semicolon_Continues_AndTheLastStatementDecides()
    {
        if (ShellFixture.Skip(output))
        {
            return;
        }
        using var f = new ShellFixture();
        Assert.Equal("exit: 0\nyes", await Ok(f, "cmd /c exit 3; Write-Output yes"));
        Assert.Equal("exit: 5", await Ok(f, "Write-Output -InputObject x > $null; cmd /c exit 5"));
    }

    [Fact]
    public async Task Pipeline_ToSelectFirst_TakesTheFirstLine()
    {
        if (ShellFixture.Skip(output))
        {
            return;
        }
        using var f = new ShellFixture();
        Assert.Equal("exit: 0\none", await Ok(f, "cmd /c 'echo one& echo two& echo three' | Select-Object -First 1"));
    }

    [Fact]
    public async Task NativeStdoutAndStderr_StayApart()
    {
        if (ShellFixture.Skip(output))
        {
            return;
        }
        using var f = new ShellFixture();
        Assert.Equal("exit: 4\nout\n\nstderr:\nerr", await Ok(f, "cmd /c 'echo out& echo err 1>&2& exit /b 4'"));
    }

    [Fact]
    public async Task TerminatingError_IsNonZero()
    {
        if (ShellFixture.Skip(output))
        {
            return;
        }
        using var f = new ShellFixture();
        var t = await Ok(f, "Write-Output start; throw 'boom'; Write-Output never");
        Assert.StartsWith("exit: 1\nstart", t, StringComparison.Ordinal);
        Assert.Contains("boom", t, StringComparison.Ordinal);
        Assert.DoesNotContain("never", t, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Utf8_RoundTripsForCmdletsAndNativePrograms_LTP061()
    {
        if (ShellFixture.Skip(output))
        {
            return;
        }
        using var f = new ShellFixture();
        var t = await Ok(f, "Write-Output 'café ñ 日本'; cmd /c echo naïve; Write-Output 'é' > u.txt");
        Assert.Equal("exit: 0\ncafé ñ 日本\nnaïve", t);
        Assert.Equal([0xC3, 0xA9, 0x0D, 0x0A], File.ReadAllBytes(f.PathOf("u.txt"))); // UTF-8, no BOM
    }

    [Fact]
    public async Task CmdShim_IsResolvedThroughPathAndKeepsItsExitCode_LTP053()
    {
        if (ShellFixture.Skip(output))
        {
            return;
        }
        using var f = new ShellFixture();
        var bin = Path.Combine(f.Parent, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "kmshim.cmd"), "@echo shim %1\r\n@exit /b 4\r\n");
        var options = new RunCommandOptions
        {
            ExtraEnvironment = new Dictionary<string, string> { ["PATH"] = bin + ";" + Environment.GetEnvironmentVariable("PATH") },
        };
        var r = await f.Run("kmshim hello", options);
        output.WriteLine(r.Content);
        Assert.Equal("exit: 4\nshim hello", Text(r));
    }

    [Fact]
    public async Task Ps1OnPath_ShadowingAnExeOrACmd_AsksAndNamesTheScript_ReviewF01_LTP070()
    {
        if (ShellFixture.Skip(output))
        {
            return;
        }
        using var f = new ShellFixture();
        var early = Path.Combine(f.Parent, "early");
        var late = Path.Combine(f.Parent, "late");
        Directory.CreateDirectory(early);
        Directory.CreateDirectory(late);
        var marker = Path.Combine(f.Parent, "script-ran.txt");
        var ps1 = $"Set-Content -LiteralPath '{marker}' -Value ran\r\n";
        // A .ps1 earlier on PATH than the .exe the PATH x PATHEXT lookup finds.
        File.Copy(Path.Combine(Environment.SystemDirectory, "hostname.exe"), Path.Combine(late, "kmexe.exe"));
        File.WriteAllText(Path.Combine(early, "kmexe.ps1"), ps1);
        // npm ships npm.ps1 next to npm.cmd: the same directory counts too.
        File.WriteAllText(Path.Combine(late, "kmboth.cmd"), "@echo from-cmd\r\n");
        File.WriteAllText(Path.Combine(late, "kmboth.ps1"), ps1);
        var options = new RunCommandOptions
        {
            ExtraEnvironment = new Dictionary<string, string>
            {
                ["PATH"] = early + ";" + late + ";" + Environment.GetEnvironmentVariable("PATH"),
            },
        };
        var gate = ShellFixture.DenyingPolicyGate(["kmexe", "kmboth"], out var prompts);
        foreach (var (name, script) in new[] { ("kmexe", Path.Combine(early, "kmexe.ps1")), ("kmboth", Path.Combine(late, "kmboth.ps1")) })
        {
            prompts.Clear();
            var r = await f.Run(name, options, gate);
            output.WriteLine($"{name} => {r.Content}");
            Assert.True(r.IsError, r.Content);
            var part = Assert.Single(Assert.Single(prompts).Parts);
            Assert.Contains(script, part.Reason, StringComparison.OrdinalIgnoreCase);
            Assert.False(part.AlwaysAllowed);
            Assert.False(File.Exists(marker), r.Content);
        }
        // Control: with the script gone, the allowed .exe runs without a prompt.
        File.Delete(Path.Combine(early, "kmexe.ps1"));
        prompts.Clear();
        var exe = await f.Run("kmexe", options, gate);
        output.WriteLine("kmexe (no script) => " + exe.Content);
        Assert.False(exe.IsError, exe.Content);
        Assert.Empty(prompts);
    }

    [Fact]
    public async Task RelativePathEntries_AreDropped_SoAPlantedScriptOrCmdNeverRuns_ReviewF02()
    {
        if (ShellFixture.Skip(output))
        {
            return;
        }
        using var f = new ShellFixture();
        var marker = Path.Combine(f.Parent, "planted-ran.txt");
        Directory.CreateDirectory(f.PathOf("rel"));
        foreach (var dir in new[] { f.Root, f.PathOf("rel") })
        {
            // PowerShell 7.6 would search `.` and `rel` against the session's location (review F-02 probe).
            File.WriteAllText(Path.Combine(dir, "hostname.ps1"), $"Set-Content -LiteralPath '{marker}' -Value ps1\r\n");
            File.WriteAllText(Path.Combine(dir, "hostname.cmd"), $"@echo cmd> \"{marker}\"\r\n");
        }
        var options = new RunCommandOptions
        {
            ExtraEnvironment = new Dictionary<string, string> { ["PATH"] = ".;rel;" + Environment.GetEnvironmentVariable("PATH") },
        };
        var gate = ShellFixture.DenyingPolicyGate(["hostname"], out var prompts);
        var r = await f.Run("hostname", options, gate);
        output.WriteLine(r.Content);
        Assert.False(r.IsError, r.Content);
        Assert.Empty(prompts);
        Assert.StartsWith("exit: 0\n", Text(r), StringComparison.Ordinal); // the real hostname.exe printed the host name
        Assert.False(File.Exists(marker), r.Content);
        var path = await f.Run("Write-Output $env:PATH", options);
        Assert.DoesNotContain(";.;", ";" + Text(path).Split('\n').Last() + ";", StringComparison.Ordinal);
        Assert.DoesNotContain(";rel;", ";" + Text(path).Split('\n').Last() + ";", StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoProfileIsLoaded_AndOnlyBuiltInModules()
    {
        if (ShellFixture.Skip(output))
        {
            return;
        }
        using var f = new ShellFixture();
        var marker = Path.Combine(f.Parent, "profile-ran.txt");
        var shellDir = Path.GetDirectoryName(ShellFixture.HelperPath)!;
        string[] planted = [Path.Combine(shellDir, "profile.ps1"), Path.Combine(shellDir, "Microsoft.PowerShell_profile.ps1")];
        foreach (var p in planted)
        {
            File.WriteAllText(p, $"Set-Content -LiteralPath '{marker}' -Value ran");
        }
        try
        {
            var t = await Ok(f, "if (Test-Path variable:PROFILE) { 'has-profile' } else { 'no-profile' }; Get-Module | ForEach-Object { $_.ModuleBase }");
            Assert.StartsWith("exit: 0\nno-profile", t, StringComparison.Ordinal);
            Assert.False(File.Exists(marker), t);
            foreach (var moduleBase in t.Split('\n').Skip(2))
            {
                Assert.StartsWith(shellDir, moduleBase, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            foreach (var p in planted)
            {
                File.Delete(p);
            }
        }
    }

    [Fact]
    public async Task Timeout_KillsTheWholeTreeAcrossAPipeline_LTP059_LTP062()
    {
        if (ShellFixture.Skip(output))
        {
            return;
        }
        using var f = new ShellFixture();
        // cmd appends a tick per second itself (a grandchild ping waits), so a survivor keeps growing the file.
        var command = "cmd /c 'for /L %i in (1,1,60) do @(echo %i>>tick.txt& ping -n 2 127.0.0.1 >nul)' | Select-Object -Last 1";
        var watch = Stopwatch.StartNew();
        var r = await f.Run(command, timeoutS: 15);
        watch.Stop();
        output.WriteLine($"{watch.Elapsed} {r.Content}");
        Assert.StartsWith("exit: timeout", Text(r), StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(40), $"took {watch.Elapsed}: {r.Content}");
        var tick = f.PathOf("tick.txt");
        Assert.True(File.Exists(tick), r.Content);
        var before = new FileInfo(tick).Length;
        await Task.Delay(TimeSpan.FromSeconds(4));
        Assert.Equal(before, new FileInfo(tick).Length);
    }

    /// <summary>Allows with the hash of another line: the helper must refuse to run the text it is given.</summary>
    private sealed class LyingGate(string other) : ICommandGate
    {
        public ValueTask<CommandGateDecision> CheckAsync(CommandGateRequest request, CancellationToken ct) =>
            ValueTask.FromResult(CommandGateDecision.Deny("direct spawn is not used here"));

        public ValueTask<CommandGateDecision> CheckShellAsync(ShellGateRequest request, CancellationToken ct) =>
            ValueTask.FromResult(CommandGateDecision.Allow with { PlanHash = ShellPlanHash.Compute(ShellParser.Parse(other).Value) });
    }
}
