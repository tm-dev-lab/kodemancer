using System.Text;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Commands.Windows;

namespace Kodemancer.Core.Tests.Tools.Commands;

public sealed class CommandSupportTests
{
    private const long MiB = ResourceLimits.MiB;

    [Theory]
    [InlineData(16L * 1024, 8L * 1024, 4096)]
    [InlineData(4L * 1024, 2L * 1024, 2048)]
    [InlineData(1024L, 512L, 1024)]
    [InlineData(600L, 512L, 1024)]
    [InlineData(64L * 1024, 32L * 1024, 4096)]
    public void FromTotalRam_HalfRamFloorAndProcessClamp_LTP063(long ramMiB, long memMiB, int processes)
    {
        var l = ResourceLimits.FromTotalRam(ramMiB * MiB);
        Assert.Equal(memMiB * MiB, l.MemoryBytes);
        Assert.Equal(processes, l.MaxProcesses);
    }

    [Fact]
    public void FromTotalRam_Unknown_Uses4GiB_LTP063()
    {
        var l = ResourceLimits.FromTotalRam(null);
        Assert.Equal(4096 * MiB, l.MemoryBytes);
        Assert.Equal(4096, l.MaxProcesses);
        Assert.Equal(1000 * MiB, ResourceLimits.FromTotalRam((2001 * MiB) + 7).MemoryBytes);
    }

    [Fact]
    public void Lower_OnlyLowersNeverRaisesOrDisables_LTP063()
    {
        var l = new ResourceLimits(2048 * MiB, 2048);
        Assert.Equal(new ResourceLimits(1024 * MiB, 2048), l.Lower(1024 * MiB, 9999));
        Assert.Equal(l, l.Lower(0, -1));
        Assert.Equal(l, l.Lower(null, null));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(-5, 2)]
    [InlineData(25 * 3600, 2)]
    [InlineData(10, 0)]
    [InlineData(10, -1)]
    public async Task RunAsync_InvalidTimeoutOrHeartbeat_IsTypedStartFailure_LTP059(int timeoutSeconds, int heartbeatSeconds)
    {
        var spec = new CommandSpec("/no/such/program", [], Path.GetTempPath(), new Dictionary<string, string> { ["PATH"] = "/usr/bin" })
        {
            Timeout = TimeSpan.FromSeconds(timeoutSeconds),
            HeartbeatInterval = TimeSpan.FromSeconds(heartbeatSeconds),
        };
        var r = await CommandRunners.ForCurrentOs().RunAsync(spec, CancellationToken.None);
        Assert.Equal(CommandTermination.StartFailed, r.Termination);
        Assert.StartsWith("invalid ", r.StartError, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_PassesAllowlistPinsAndDropsSecrets_LTP062()
    {
        var host = new Dictionary<string, string>
        {
            ["PATH"] = "/usr/bin",
            ["HOME"] = "/home/u",
            ["OPENAI_API_KEY"] = "sk-" + "test",
            ["GIT_CONFIG_PARAMETERS"] = "'core.pager=evil'",
            ["GIT_TERMINAL_PROMPT"] = "1",
            ["TMPDIR"] = "/tmp",
        };
        var env = CommandEnvironment.Build(host, "/run/tmp/x", windows: false, new Dictionary<string, string> { ["EXTRA"] = "1" });
        Assert.Equal("/usr/bin", env["PATH"]);
        Assert.Equal("/home/u", env["HOME"]);
        Assert.False(env.ContainsKey("OPENAI_API_KEY"));
        Assert.False(env.ContainsKey("GIT_CONFIG_PARAMETERS"));
        Assert.Equal("0", env["GIT_TERMINAL_PROMPT"]);
        Assert.Equal("1", env["GIT_CONFIG_NOSYSTEM"]);
        Assert.Equal("1", env["NO_COLOR"]);
        Assert.Equal("/run/tmp/x", env["TMPDIR"]);
        Assert.Equal("/run/tmp/x", env["TEMP"]);
        Assert.Equal("1", env["EXTRA"]);
    }

    [Fact]
    public void Build_InheritsUserEnvMinusSecretNames_M116MarketDecision_LTP062()
    {
        // M1-16 (overrides LTP-062's allowlist): inherit, drop names that look secret, no toolchain names in Core.
        var host = new Dictionary<string, string>
        {
            ["JAVA_HOME"] = "/opt/jdk",
            ["SOME_TOOL_HOME"] = "/opt/tool",
            ["AUTHOR_NAME"] = "ana",
            ["MY_API_KEY"] = "x",
            ["GITHUB_TOKEN"] = "x",
            ["db_password"] = "x",
            ["NPM_AUTH"] = "x",
            ["AWS_SECRET_ACCESS_KEY"] = "x",
            ["KM_PROVIDER"] = "x",
            ["GIT_CONFIG_COUNT"] = "1",
        };
        var env = CommandEnvironment.Build(host, "/t", windows: false, scrub: ["KM_PROVIDER"]);
        Assert.Equal("/opt/jdk", env["JAVA_HOME"]);
        Assert.Equal("/opt/tool", env["SOME_TOOL_HOME"]);
        Assert.Equal("ana", env["AUTHOR_NAME"]); // AUTH only as a whole word
        foreach (var gone in new[] { "MY_API_KEY", "GITHUB_TOKEN", "db_password", "NPM_AUTH", "AWS_SECRET_ACCESS_KEY", "KM_PROVIDER", "GIT_CONFIG_COUNT" })
        {
            Assert.False(env.ContainsKey(gone), gone);
        }
        // BLUEPRINT principle 8: no variable is pinned for one language or toolchain.
        Assert.DoesNotContain(env.Keys, k => k.StartsWith("PYTHON", StringComparison.Ordinal) || k.StartsWith("DOTNET_", StringComparison.Ordinal));
    }

    [Theory]
    // LTP-056: git variables that run programs (the effect of the banned --ext-diff, -c core.pager=...) ...
    [InlineData("GIT_EXTERNAL_DIFF", false)]
    [InlineData("GIT_SSH", false)]
    [InlineData("GIT_SSH_COMMAND", false)]
    [InlineData("GIT_PROXY_COMMAND", false)]
    [InlineData("GIT_EDITOR", false)]
    [InlineData("GIT_SEQUENCE_EDITOR", false)]
    [InlineData("GIT_ASKPASS", false)]
    [InlineData("GIT_EXEC_PATH", false)]
    [InlineData("GIT_CONFIG_PARAMETERS", false)]
    // ... and those that bind git to another repository than the workspace.
    [InlineData("GIT_DIR", false)]
    [InlineData("GIT_WORK_TREE", false)]
    [InlineData("GIT_INDEX_FILE", false)]
    [InlineData("GIT_OBJECT_DIRECTORY", false)]
    [InlineData("GIT_ALTERNATE_OBJECT_DIRECTORIES", false)]
    // Harmless git variables are inherited: the list is exact, not every GIT_ name.
    [InlineData("GIT_AUTHOR_NAME", true)]
    [InlineData("GIT_COMMITTER_EMAIL", true)]
    public void Build_GitProgramAndRepositoryVariables_AreDropped_LTP056(string name, bool kept)
    {
        var host = new Dictionary<string, string> { [name] = "/elsewhere/x", ["GIT_PAGER"] = "less", ["GIT_CONFIG_NOSYSTEM"] = "0" };
        var env = CommandEnvironment.Build(host, "/t", windows: false);
        Assert.Equal(kept, env.ContainsKey(name));
        // The pins still win over the host.
        Assert.Equal("cat", env["GIT_PAGER"]);
        Assert.Equal("1", env["GIT_CONFIG_NOSYSTEM"]);
    }

    [Fact]
    public void Build_Windows_PathKeepsOnlyDriveAbsoluteAndUncEntries_ReviewF02()
    {
        var host = new Dictionary<string, string> { ["Path"] = @".;C:\bin;;node_modules\.bin;\bin;\\srv\share\tools;C:rel;%X%\y;""C:\Program Files\x"";  C:\pad  " };
        var env = CommandEnvironment.Build(host, @"C:\t", windows: true);
        // Normalized (trimmed, unquoted): the child reads exactly the directories the gate searched.
        Assert.Equal(@"C:\bin;\\srv\share\tools;C:\Program Files\x;C:\pad", CommandEnvironment.Get(env, "PATH", windows: true));
        // A caller's PATH is filtered too: the rule holds whatever set it.
        var extra = CommandEnvironment.Build(host, @"C:\t", windows: true, new Dictionary<string, string> { ["PATH"] = @".;C:\a" });
        Assert.Equal(@"C:\a", CommandEnvironment.Get(extra, "PATH", windows: true));
    }

    [Fact]
    public void Build_Posix_PathKeepsOnlyAbsoluteEntries_ReviewF02()
    {
        var host = new Dictionary<string, string> { ["PATH"] = ".:/usr/bin::rel/bin: /bin " };
        Assert.Equal("/usr/bin:/bin", CommandEnvironment.Build(host, "/t", windows: false)["PATH"]);
        Assert.False(CommandEnvironment.Build(new Dictionary<string, string>(), "/t", windows: false).ContainsKey("PATH"));
    }

    [Fact]
    public void Build_Windows_NamesAreCaseInsensitive_LTP062()
    {
        var host = new Dictionary<string, string> { ["Path"] = @"C:\Windows", ["SYSTEMROOT"] = @"C:\Windows" };
        var env = CommandEnvironment.Build(host, @"C:\t", windows: true);
        Assert.Equal(@"C:\Windows", CommandEnvironment.Get(env, "PATH", windows: true));
        Assert.Equal(@"C:\Windows", CommandEnvironment.Get(env, "SystemRoot", windows: true));
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("two words", "\"two words\"")]
    [InlineData("", "\"\"")]
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [InlineData(@"C:\dir\", @"C:\dir\")]
    [InlineData(@"C:\my dir\", "\"C:\\my dir\\\\\"")]
    [InlineData(@"a\\""b", "\"a\\\\\\\\\\\"b\"")]
    public void AppendQuoted_FollowsCommandLineToArgvW_LTP053(string arg, string expected)
    {
        var sb = new StringBuilder();
        WindowsCommandLine.AppendQuoted(sb, arg);
        Assert.Equal(expected, sb.ToString());
    }

    [Fact]
    public void ForExecutable_QuotesProgramAndEachArgument_LTP053()
    {
        Assert.Equal("\"C:\\Program Files\\x.exe\" a \"b c\" \"\"",
            WindowsCommandLine.ForExecutable(@"C:\Program Files\x.exe", ["a", "b c", ""]));
    }

    [Theory]
    [InlineData("a&calc")]
    [InlineData("a|b")]
    [InlineData("%PATH%")]
    [InlineData("!x!")]
    [InlineData("\"quoted\"")]
    [InlineData("a^b")]
    [InlineData("line\nbreak")]
    public void CheckBatchArguments_CmdMetacharacters_AreRefused_LTP053(string arg)
    {
        Assert.NotNull(WindowsCommandLine.CheckBatchArguments(["ok", arg]));
    }

    [Fact]
    public void ForBatch_RunsThroughCmdWithSafeSwitches_LTP053()
    {
        Assert.Null(WindowsCommandLine.CheckBatchArguments(["test", "a b"]));
        Assert.Equal("\"C:\\W\\cmd.exe\" /d /e:ON /v:OFF /s /c \"\"C:\\n\\npm.cmd\" test \"a b\"\"",
            WindowsCommandLine.ForBatch(@"C:\W\cmd.exe", @"C:\n\npm.cmd", ["test", "a b"]));
    }

    [Fact]
    public void EnvironmentBlock_SortedNulSeparatedDoubleTerminated_LTP062()
    {
        var block = WindowsCommandLine.EnvironmentBlock(new Dictionary<string, string> { ["b"] = "2", ["A"] = "1", ["bad=name"] = "x" });
        Assert.Equal("A=1\0b=2\0\0", block);
    }
}
