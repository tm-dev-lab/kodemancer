using Kodemancer.Core.Permissions;
using Kodemancer.Core.Permissions.Shell;

namespace Kodemancer.PowerShell.Tests;

/// <summary>
/// M3-22a (owner's run, 2026-12-11): pure-read PowerShell idioms are judged as reads (LTP-067, LTP-070 notes), conservatively:
/// a comma list of bare names only on a read-only cmdlet's non-path parameter, and an <c>if</c> only around read-only cmdlets.
/// A denied part of a line names only itself.
/// </summary>
public sealed class ShellGateReadIdiomTests
{
    private static CommandPolicy Policy(PermissionMode mode = PermissionMode.Allowlist) => new(allowed: ["git status"], denied: ["curl *"]) { Mode = mode };

    [Theory]
    [InlineData("Get-ChildItem -Force | Select-Object Name, Length | Format-Table -AutoSize | Out-String -Width 200")] // the owner's line
    [InlineData("Get-ChildItem | Select-Object -Property Name,Length")]
    [InlineData("Get-ChildItem | Select-Object -Property:Name,Length,LastWriteTime")]
    [InlineData("Get-ChildItem src | Sort-Object Length, Name | Format-Table Name, Length -AutoSize")]
    [InlineData("Get-ChildItem | Format-Table -AutoSize")]
    [InlineData("Get-Content src/a.txt | Out-String -Width 200")]
    public async Task CheckShellAsync_CommaListOfNamesOnAReadOnlyCmdlet_IsARead_M3_22a(string text)
    {
        using var f = new ShellGateFixture(Policy());
        var decision = await f.Check(text);
        Assert.True(decision.Allowed, decision.Reason);
        Assert.Empty(f.Prompts);
    }

    [Theory]
    [InlineData("Get-Content a, b")] // a list bound to a path parameter: each path would need its own check
    [InlineData("Get-ChildItem -Path src, ..")]
    [InlineData("Remove-Item a, b")] // a writer
    [InlineData("Set-Content -Path x -Value a, b")]
    [InlineData("Invoke-Expression a, b")] // never auto
    public async Task CheckShellAsync_CommaListElsewhere_AsksTheHumanOnce_M3_22a(string text)
    {
        using var f = new ShellGateFixture(Policy());
        Assert.False((await f.Check(text)).Allowed);
        Assert.Contains(Assert.Single(f.Prompts).Parts, p => p.OnceOnly);
    }

    [Theory]
    [InlineData("git log a,b")] // a native program never gets a list: PowerShell passes it in a form the gate cannot check
    [InlineData("Select-Object Name, 'Length'")] // only bare names
    [InlineData("Select-Object Name, $x")]
    [InlineData("Select-Object Name, (Get-Date)")]
    [InlineData("Select-Object a.b, c")] // not a property name
    public void Parse_OtherCommaLists_StayUnknown_M3_22a(string text)
    {
        var plan = ShellParser.Parse(text).Value;
        Assert.NotEmpty(plan.Unknowns);
    }

    [Theory]
    [InlineData("if (Test-Path src/a.txt) { Get-Content src/a.txt }")]
    [InlineData("if (Test-Path src/a.txt) { Get-Content src/a.txt } else { Get-ChildItem src }")]
    [InlineData("if (Test-Path src/a.txt) { Get-Content src/a.txt } elseif (Test-Path src) { Get-ChildItem src | Select-Object Name, Length }")]
    public async Task CheckShellAsync_IfAroundReadsOnly_IsARead_M3_22a(string text)
    {
        using var f = new ShellGateFixture(Policy());
        var decision = await f.Check(text);
        Assert.True(decision.Allowed, decision.Reason);
        Assert.Empty(f.Prompts);
        var plan = ShellParser.Parse(text).Value;
        Assert.Empty(plan.Unknowns);
        Assert.All(plan.Statements, s => Assert.Equal("if", s.ControlFlow));
    }

    [Theory]
    [InlineData("if (Test-Path src/a.txt) { Remove-Item src/a.txt }")] // a writer inside
    [InlineData("if (Test-Path src/a.txt) { git status }")] // a native program inside
    [InlineData("if (Test-Path src/a.txt) { Get-Content src/a.txt > src/b.txt }")] // a redirect
    [InlineData("if (-not (Test-Path src/a.txt)) { Get-Content src/a.txt }")] // an expression condition
    [InlineData("if ($x) { Get-Content src/a.txt }")]
    [InlineData("if (Test-Path src/a.txt) { if (Test-Path src) { Get-Content src/a.txt } }")] // nested statements
    [InlineData("if (Test-Path src/a.txt) { $y = Get-Content src/a.txt }")]
    public async Task CheckShellAsync_IfAroundAnythingElse_StaysAnUnknownFragment_M3_22a(string text)
    {
        using var f = new ShellGateFixture(Policy());
        Assert.False((await f.Check(text)).Allowed);
        Assert.Contains(Assert.Single(f.Prompts).Parts, p => p.IsFragment);
    }

    [Fact]
    public async Task CheckShellAsync_IfAroundAReadOutsideTheWorkspace_AsksTheHumanOnce_M3_22a()
    {
        using var f = new ShellGateFixture(Policy());
        Assert.False((await f.Check("if (Test-Path ../secret.txt) { Get-Content ../secret.txt }")).Allowed);
        Assert.Contains(Assert.Single(f.Prompts).Parts, p => p.OnceOnly);
    }

    [Fact]
    public void Hash_ControlFlowAndLists_AreInThePlanHash_M3_22a()
    {
        var plain = ShellParser.Parse("Get-Content src/a.txt").Value;
        var guarded = plain with { Statements = [.. plain.Statements.Select(s => s with { ControlFlow = "if" })] };
        Assert.NotEqual(ShellPlanHash.Compute(plain), ShellPlanHash.Compute(guarded));
        var list = ShellParser.Parse("Select-Object Name, Length").Value;
        var arg = Assert.Single(Assert.Single(list.Parts).Arguments);
        Assert.Equal(["Name", "Length"], arg.Items!);
        Assert.Equal("Name,Length", arg.Value);
    }

    /// <summary>The owner's machine: Node from winget, <c>npm.ps1</c> beside <c>npm.cmd</c>, Autonomous (Full auto, opaque doubts run).</summary>
    private static ShellGateFixture OwnerMachine() =>
        new(Policy(PermissionMode.FullAuto), windows: true,
            isExecutable: p => p.Equals(@"C:\bin\npm.cmd", StringComparison.OrdinalIgnoreCase) || p.Equals(@"C:\bin\node.exe", StringComparison.OrdinalIgnoreCase)
                || p.Equals(@"C:\bin\git.exe", StringComparison.OrdinalIgnoreCase),
            fileExists: p => p.Equals(@"C:\bin\npm.ps1", StringComparison.OrdinalIgnoreCase), runOpaqueDoubts: true)
        {
            PathVariable = @"C:\bin",
        };

    [Fact]
    public async Task CheckShellAsync_OwnersLine_TheDeniedPartNamesOnlyItself_M3_22a()
    {
        using var f = OwnerMachine();
        var decision = await f.Check("node -v; npm -v; Get-ChildItem -Force | Select-Object Name, Length | Format-Table -AutoSize | Out-String -Width 200");
        Assert.False(decision.Allowed);
        var part = Assert.Single(Assert.Single(f.Prompts).Parts);
        Assert.Equal("npm -v", part.Command);
        Assert.Contains("Denied part: `npm -v`", decision.Reason, StringComparison.Ordinal);
        Assert.Contains("The other parts of the line are allowed", decision.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("Select-Object", decision.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("comma list", decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckShellAsync_SetupLineOnTheOwnersMachine_RunsLikeAProofLine_M3_22a_LTP074()
    {
        using var f = OwnerMachine();
        f.Context = f.Context with { ProofCommands = ["npm run build", "npm test", "npm ci"] }; // proof, then setup (ExecutorSession)
        Assert.True((await f.Check("npm ci")).Allowed);
        Assert.True((await f.Check("npm run build")).Allowed);
        Assert.Empty(f.Prompts);
        Assert.False((await f.Check("npm ci; npm -v")).Allowed); // exact lines only (LTP-073 grant key)
        Assert.False((await f.Check("npm install")).Allowed);
    }
}
