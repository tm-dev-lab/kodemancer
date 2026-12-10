using Kodemancer.Core.Tests.Tools.Files;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Commands.Windows;

namespace Kodemancer.Core.Tests.Tools.Commands;

public sealed class CommandPreparerTests
{
    private static readonly HashSet<string> WindowsFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        @"C:\pwsh\pwsh.exe", @"C:\node\npm.cmd", @"C:\node\node.exe",
    };

    private static readonly Dictionary<string, string> WindowsEnv = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PATH"] = @"C:\pwsh;C:\node",
        ["PATHEXT"] = ".COM;.EXE;.BAT;.CMD",
    };

    private static Kodemancer.Core.Models.Result<PreparedCommand, string> Prepare(TempWorkspace ws, params string[] tokens) =>
        CommandPreparer.Prepare(tokens, ws.Context.Sandbox.Root, ws.Context.Sandbox.Root, WindowsEnv, windows: true, WindowsFiles.Contains);

    /// <summary>M1-18c: a batch file named in a PowerShell line (the composite gate's check, moved from the retired host).</summary>
    [Theory]
    [InlineData("x&calc")]
    [InlineData("a\" \"b")]
    [InlineData("a\" \"--output=C:\\x")]
    [InlineData("a|b")]
    [InlineData("a%b")]
    [InlineData("50%")]
    [InlineData("hi!")]
    [InlineData("a^b")]
    [InlineData("a<b")]
    [InlineData("line\rbreak")]
    [InlineData("src\\")]
    public void CheckBatchThroughPowerShell_RefusesQuotesCmdMetacharactersAndTrailingBackslash_LTP053_LTP054(string arg)
    {
        var refused = WindowsCommandLine.CheckBatchThroughPowerShell(["npm", arg]);
        Assert.NotNull(refused);
        Assert.Contains("run through PowerShell", refused, StringComparison.Ordinal);
    }

    [Fact]
    public void CheckBatchThroughPowerShell_PlainArgumentsPassAndTheProgramTokenIsChecked_LTP053()
    {
        Assert.Null(WindowsCommandLine.CheckBatchThroughPowerShell(["npm", "test", "--watch=false"]));
        Assert.NotNull(WindowsCommandLine.CheckBatchThroughPowerShell(["npm&calc"]));
    }

    [Fact]
    public void Prepare_DirectBatchShim_IsShellWrapperAndRefusesMetacharacters_LTP053()
    {
        using var ws = new TempWorkspace();
        var ok = Prepare(ws, "npm", "test");
        Assert.True(ok.Value.IsShellWrapper);
        Assert.Equal(@"C:\node\npm.cmd", ok.Value.Program, ignoreCase: true);
        Assert.False(Prepare(ws, "npm", "x&calc").IsSuccess);
        var node = Prepare(ws, "node", "x&y");
        Assert.True(node.IsSuccess);
        Assert.False(node.Value.IsShellWrapper);
    }

    /// <summary>
    /// M3-24 F-07: a plain program gets <c>$HOME</c> or <c>%USERPROFILE%</c> as literal text, but cmd.exe expands <c>%VAR%</c> and
    /// <c>!VAR!</c> in a batch file's arguments, so a .cmd/.bat target refuses them (BatBadBut, LTP-053) before any mode applies.
    /// </summary>
    [Theory]
    [InlineData("%USERPROFILE%")]
    [InlineData("!USERPROFILE!")]
    [InlineData("--out=%HOME%\\x")]
    public void Prepare_BatchTargetWithEnvironmentReference_IsRefused_F07(string arg)
    {
        using var ws = new TempWorkspace();
        Assert.False(Prepare(ws, "npm", "run", arg).IsSuccess);
        var node = Prepare(ws, "node", "x.js", "$HOME");
        Assert.True(node.IsSuccess);
        Assert.False(node.Value.IsShellWrapper);
    }
}
