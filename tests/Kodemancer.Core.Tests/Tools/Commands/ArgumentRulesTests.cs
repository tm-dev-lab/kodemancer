using Kodemancer.Core.Tests.Tools.Files;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Tests.Tools.Commands;

public sealed class ArgumentRulesTests
{
    private static string? Check(TempWorkspace ws, bool windows, params string[] args) =>
        ArgumentRules.Check(args, ws.Context.Sandbox.Root, ws.Context.Sandbox.Root, windows);

    [Fact]
    public void Check_OrdinaryArguments_AreAccepted_LTP054()
    {
        using var ws = new TempWorkspace();
        Assert.Null(Check(ws, false, "-m", "unittest", "discover", "-s", "tests", "-t", "."));
        Assert.Null(Check(ws, false, "commit", "-m", "fix: a/b and see /etc", "--format=%H", "HEAD~1", "-", "-n5"));
        Assert.Null(Check(ws, false, "https://example.com/x", "src/../README.md", "--output=out/x.txt"));
    }

    [Theory]
    [InlineData("/etc/passwd")]
    [InlineData("../secret.txt")]
    [InlineData("src/../../x")]
    [InlineData("~")]
    [InlineData("~/.ssh/id_rsa")]
    [InlineData("--output=../x")]
    [InlineData("--output=/tmp/x")]
    [InlineData("--config/x")]
    [InlineData("--a..b=1")]
    [InlineData("-f../x")]
    [InlineData("-I/usr/include")]
    public void Check_PathsEscapingTheWorkspace_AreRefused_LTP054(string arg)
    {
        using var ws = new TempWorkspace();
        Assert.NotNull(Check(ws, false, arg));
    }

    [Fact]
    public void Inspect_OutsideRootAsksButMalformedOptionRefuses_LTP054_MarketAuditQ7()
    {
        using var ws = new TempWorkspace();
        var root = ws.Context.Sandbox.Root;
        var outside = ArgumentRules.Inspect(["../x", "/etc/passwd"], root, root, windows: false);
        Assert.Null(outside.Error);
        Assert.Contains("`../x` resolves outside the workspace", outside.OutsideRoot, StringComparison.Ordinal);
        // A later malformed token still refuses after an out-of-root one.
        var mixed = ArgumentRules.Inspect(["../x", "-f../y"], root, root, windows: false);
        Assert.Contains("short option", mixed.Error, StringComparison.Ordinal);
        Assert.Equal(new ArgumentCheck(null, null), ArgumentRules.Inspect(["src"], root, root, windows: false));
    }

    [Fact]
    public void Check_AfterDoubleDash_EveryTokenIsAPath_LTP054()
    {
        using var ws = new TempWorkspace();
        Assert.Null(Check(ws, false, "log", "--", "-weird-name"));
        Assert.NotNull(Check(ws, false, "log", "--", "../x"));
        Assert.NotNull(Check(ws, false, "log", "--", "/etc"));
        Assert.Null(Check(ws, false, "--", "--x=../y"));
    }

    [Fact]
    public void Check_SymlinkLeavingTheWorkspace_IsRefused_LTP054_LTP040()
    {
        using var ws = new TempWorkspace();
        if (!TempWorkspace.TryLink(ws.PathOf("out"), ws.Outside, directory: true))
        {
            return;
        }
        Assert.NotNull(Check(ws, false, "out/secret.txt"));
    }

    [Fact]
    public void Check_WindowsOptionsAndVariables_FollowTheWindowsNote_LTP054()
    {
        using var ws = new TempWorkspace();
        Assert.Null(Check(ws, true, "/c", "/S", "/flag:src"));
        Assert.NotNull(Check(ws, true, "/out:../x"));
        Assert.NotNull(Check(ws, true, "%USERPROFILE%\\x"));
        Assert.NotNull(Check(ws, true, "$env:TEMP"));
        Assert.NotNull(Check(ws, true, @"\\server\share"));
    }
}
