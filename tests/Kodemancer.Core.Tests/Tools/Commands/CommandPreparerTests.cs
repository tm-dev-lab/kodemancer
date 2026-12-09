using Kodemancer.Core.Tests.Tools.Files;
using Kodemancer.Core.Tools.Commands;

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

    private static Kodemancer.Core.Models.Result<PreparedCommand, string> Prepare(TempWorkspace ws, CommandHost host, params string[] tokens) =>
        CommandPreparer.Prepare(tokens, host, ws.Context.Sandbox.Root, ws.Context.Sandbox.Root, WindowsEnv, windows: true, WindowsFiles.Contains);

    [Fact]
    public void Prepare_PowerShellHost_IsAShellWrapper_LTP053()
    {
        using var ws = new TempWorkspace();
        var r = Prepare(ws, CommandHost.PowerShell, "npm", "test", "a;b $HOME");
        Assert.True(r.IsSuccess, r.IsSuccess ? null : r.Error);
        Assert.True(r.Value.IsShellWrapper);
        Assert.Equal(@"C:\pwsh\pwsh.exe", r.Value.Program, ignoreCase: true);
        Assert.Equal(CommandHost.PowerShell, r.Value.Host);
    }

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
    public void Prepare_PowerShellHost_RefusesQuotesCmdMetacharactersAndTrailingBackslash_LTP053_LTP054(string arg)
    {
        using var ws = new TempWorkspace();
        var r = Prepare(ws, CommandHost.PowerShell, "npm", arg);
        Assert.False(r.IsSuccess);
        Assert.Contains("PowerShell host", r.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Prepare_PowerShellHost_ProgramTokenIsCheckedToo_LTP053()
    {
        using var ws = new TempWorkspace();
        Assert.False(Prepare(ws, CommandHost.PowerShell, "npm&calc").IsSuccess);
    }

    [Fact]
    public void Prepare_DirectBatchShim_IsShellWrapperAndRefusesMetacharacters_LTP053()
    {
        using var ws = new TempWorkspace();
        var ok = Prepare(ws, CommandHost.Direct, "npm", "test");
        Assert.True(ok.Value.IsShellWrapper);
        Assert.Equal(@"C:\node\npm.cmd", ok.Value.Program, ignoreCase: true);
        Assert.False(Prepare(ws, CommandHost.Direct, "npm", "x&calc").IsSuccess);
        var node = Prepare(ws, CommandHost.Direct, "node", "x&y");
        Assert.True(node.IsSuccess);
        Assert.False(node.Value.IsShellWrapper);
    }
}
