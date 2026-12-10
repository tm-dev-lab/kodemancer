using Kodemancer.Core.Permissions.Shell;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Commands.Helper;
using Kodemancer.PowerShell;

namespace Kodemancer.Core.Tests.Tools.Commands;

/// <summary>M1-18c: the Linux-testable parts of the shell helper contract (hash, protocol, exit status, locator).</summary>
public sealed class ShellHelperTests
{
    private static ShellPlan Plan(string text) => ShellParser.Parse(text).Value;

    [Fact]
    public void Compute_SameTextTwice_SameWellFormedHash()
    {
        var a = ShellPlanHash.Compute(Plan("git status | Select-Object -First 1 > out.txt; npm test"));
        var b = ShellPlanHash.Compute(Plan("git status | Select-Object -First 1 > out.txt; npm test"));
        Assert.Equal(a, b);
        Assert.True(ShellPlanHash.IsWellFormed(a), a);
    }

    [Theory]
    [InlineData("git status", "git  status")]
    [InlineData("git status", "git Status")]
    [InlineData("a && b", "a || b")]
    [InlineData("a; b", "a | b")]
    [InlineData("Write-Output 'x' > a.txt", "Write-Output 'x' >> a.txt")]
    [InlineData("Write-Output $x", "Write-Output $y")]
    [InlineData("rm -Recurse a", "rm -Recurse b")]
    public void Compute_AnyDifference_ChangesTheHash(string left, string right) =>
        Assert.NotEqual(ShellPlanHash.Compute(Plan(left)), ShellPlanHash.Compute(Plan(right)));

    [Fact]
    public void Compute_ArgumentFieldsCount_NotOnlyTheText()
    {
        var plan = Plan("git log -n 3");
        var part = plan.Parts.Single();
        var changed = plan with
        {
            Statements = [new ShellStatement([new ShellChainLink(ChainOperator.None, new ShellPipeline([part with { CanonicalName = "other" }]))])],
        };
        Assert.NotEqual(ShellPlanHash.Compute(plan), ShellPlanHash.Compute(changed));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("abc", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789ABCDEF", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", true)]
    public void IsWellFormed_OnlyLowercaseHex64(string? hash, bool expected) => Assert.Equal(expected, ShellPlanHash.IsWellFormed(hash));

    [Fact]
    public void Verify_SamePlan_ReturnsIt_DifferentHashOrParseError_Refuses()
    {
        var hash = ShellPlanHash.Compute(Plan("dotnet test"));
        Assert.True(ShellHelperProtocol.Verify("dotnet test", hash, ShellParser.Instance).IsSuccess);
        var other = ShellHelperProtocol.Verify("dotnet test; rm -Recurse src", hash, ShellParser.Instance);
        Assert.False(other.IsSuccess);
        Assert.Contains("differs from the approved plan", other.Error, StringComparison.Ordinal);
        var broken = ShellHelperProtocol.Verify("echo (", hash, ShellParser.Instance);
        Assert.Contains("could not parse", broken.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseArguments_ExactShapeOnly()
    {
        var hash = new string('a', 64);
        var nonce = ShellHelperProtocol.NewNonce();
        var ok = ShellHelperProtocol.ParseArguments(ShellHelperProtocol.Arguments(@"C:\t\cmd.txt", hash, nonce));
        Assert.Equal((@"C:\t\cmd.txt", hash, nonce), ok.Value);
        Assert.False(ShellHelperProtocol.ParseArguments(["--command-file", "x"]).IsSuccess);
        Assert.False(ShellHelperProtocol.ParseArguments(["--command-file", "x", "--plan-hash", hash]).IsSuccess);
        Assert.False(ShellHelperProtocol.ParseArguments(["--plan-hash", hash, "--command-file", "x", "--nonce", nonce]).IsSuccess);
        Assert.Contains("64 lowercase hex", ShellHelperProtocol.ParseArguments(["--command-file", "x", "--plan-hash", "XYZ", "--nonce", nonce]).Error, StringComparison.Ordinal);
        Assert.Contains("32 lowercase hex", ShellHelperProtocol.ParseArguments(["--command-file", "x", "--plan-hash", hash, "--nonce", "XYZ"]).Error, StringComparison.Ordinal);
    }

    [Fact]
    public void NewNonce_IsFreshAndWellFormed_NonceOfFindsItInAMalformedArgv()
    {
        var a = ShellHelperProtocol.NewNonce();
        Assert.True(ShellHelperProtocol.IsWellFormedNonce(a));
        Assert.NotEqual(a, ShellHelperProtocol.NewNonce());
        Assert.Equal(a, ShellHelperProtocol.NonceOf(["junk", "--nonce", a]));
        Assert.Equal(string.Empty, ShellHelperProtocol.NonceOf(["--nonce", "ABC"]));
        Assert.Equal(string.Empty, ShellHelperProtocol.NonceOf([]));
    }

    [Fact]
    public void RefusalOf_NeedsTheReservedCodeAndTheMarker()
    {
        static CommandResult Exited(int code, string stderr) => new()
        {
            Termination = CommandTermination.Exited, ExitCode = code, Stderr = stderr, Limits = new ResourceLimits(ResourceLimits.MiB, 1),
        };
        var nonce = new string('0', 31) + "1";
        var line = ShellHelperProtocol.StderrLine(ShellHelperRefusal.PlanMismatch, nonce, "nothing ran");
        Assert.Equal($"kodemancer-shell[{nonce}]: shell_plan_mismatch: nothing ran", line);
        Assert.Equal((ShellHelperRefusal.PlanMismatch, "nothing ran"), ShellHelperProtocol.RefusalOf(Exited(ShellHelperProtocol.PlanMismatchExit, "warn\r\n" + line + "\r\n"), nonce));
        Assert.Null(ShellHelperProtocol.RefusalOf(Exited(ShellHelperProtocol.PlanMismatchExit, "no marker"), nonce));
        Assert.Null(ShellHelperProtocol.RefusalOf(Exited(1, line), nonce));
        // The marker of another refusal does not count.
        Assert.Null(ShellHelperProtocol.RefusalOf(Exited(ShellHelperProtocol.BadRequestExit, line), nonce));
        // Another run's nonce, or none, does not count either.
        Assert.Null(ShellHelperProtocol.RefusalOf(Exited(ShellHelperProtocol.PlanMismatchExit, line), new string('2', 32)));
        Assert.Null(ShellHelperProtocol.RefusalOf(Exited(ShellHelperProtocol.PlanMismatchExit, line), string.Empty));
        Assert.Null(ShellHelperProtocol.RefusalOf(
            Exited(ShellHelperProtocol.PlanMismatchExit, ShellHelperProtocol.StderrLine(ShellHelperRefusal.PlanMismatch, string.Empty, "x")), string.Empty));
        Assert.Equal(ShellHelperProtocol.BadRequestExit, ShellHelperProtocol.ExitCode(ShellHelperRefusal.BadRequest));
    }

    [Theory]
    [InlineData(5, false, false, 3, 5)] // exit N wins
    [InlineData(0, true, false, 3, 0)] // exit 0 even after a throw
    [InlineData(null, true, true, null, 1)] // terminating error
    [InlineData(null, false, true, 3, 0)] // `cmd /c exit 3; Write-Output hi`: the last statement succeeded
    [InlineData(null, false, false, 7, 7)] // `cmd /c exit 7`: the native code
    [InlineData(null, false, false, 0, 1)] // a failed cmdlet after a native success
    [InlineData(null, false, false, null, 1)] // a failed cmdlet, no native ran
    [InlineData(null, false, false, 3, 3)] // documented edge: `cmd /c exit 3; Get-Item missing` keeps the stale 3
    public void Final_FollowsThePowerShellRules(int? exit, bool terminating, bool ok, int? last, int expected) =>
        Assert.Equal(expected, ShellExitStatus.Final(exit, terminating, ok, last));

    [Fact]
    public void Locate_DefaultOffWindows_IsShellUnavailable()
    {
        var r = new ShellHelperLocator(windows: false).Locate();
        Assert.StartsWith("shell_unavailable: ", r.Error, StringComparison.Ordinal);
        Assert.Contains("only on Windows", r.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Locate_DefaultOnWindows_IsTheShellFolderNextToTheApp()
    {
        string? asked = null;
        var r = new ShellHelperLocator(windows: true, exists: p => (asked = p) is not null).Locate();
        Assert.Equal(ShellHelperLocator.DefaultPath(AppContext.BaseDirectory), asked);
        Assert.EndsWith(Path.Combine("shell", "Kodemancer.Shell.exe"), r.Value, StringComparison.Ordinal);
        var missing = new ShellHelperLocator(windows: true, exists: _ => false).Locate();
        Assert.StartsWith("shell_unavailable: the PowerShell 7 helper is missing", missing.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Locate_Override_IsUsedOnAnyOs()
    {
        var r = new ShellHelperLocator("/opt/km/helper", windows: false, exists: p => p == "/opt/km/helper").Locate();
        Assert.Equal(Path.GetFullPath("/opt/km/helper"), r.Value);
    }
}
