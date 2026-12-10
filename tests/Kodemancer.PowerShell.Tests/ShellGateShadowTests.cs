using Kodemancer.Core.Permissions;
using Kodemancer.Core.Permissions.Shell;

namespace Kodemancer.PowerShell.Tests;

/// <summary>
/// Reviews F-01..F-03 (LTP-070): a bare name PowerShell resolves to a <c>&lt;name&gt;.ps1</c> on PATH. Next to the program
/// it is a script ask a proof line or run grant still covers; earlier on PATH, or with no program, it is the human's
/// once-only ask. The program's own checks always hold.
/// </summary>
public sealed class ShellGateShadowTests
{
    private static CommandPolicy Policy() =>
        new(allowed: ["git status", "dotnet build"], denied: ["curl *"]) { Mode = PermissionMode.Allowlist };

    /// <summary>
    /// A Windows fixture with <c>C:\bin\npm.cmd</c> on PATH <c>C:\early;C:\bin</c> and an <c>npm.ps1</c> at
    /// <paramref name="script"/> while <paramref name="present"/> says so.
    /// </summary>
    private static ShellGateFixture NpmFixture(string script, Func<bool>? present = null, bool native = true) =>
        new(Policy(), windows: true,
            isExecutable: p => native && p.Equals(@"C:\bin\npm.cmd", StringComparison.OrdinalIgnoreCase),
            fileExists: p => (present?.Invoke() ?? true) && p.Equals(script, StringComparison.OrdinalIgnoreCase))
        {
            PathVariable = @"C:\early;C:\bin",
        };

    [Fact]
    public async Task CheckShellAsync_Ps1NextToTheCmd_IsAScriptAskThatAProofLineCovers_ReviewF03_LTP070()
    {
        // The Node installer ships npm.ps1 beside npm.cmd: whoever can write there can plant the .cmd as well.
        using var f = NpmFixture(@"C:\bin\npm.ps1");
        Assert.False((await f.Check("npm test")).Allowed);
        var part = Assert.Single(Assert.Single(f.Prompts).Parts);
        Assert.Contains(@"`C:\bin\npm.ps1`", part.Reason, StringComparison.Ordinal);
        Assert.False(part.OnceOnly);
        Assert.False(part.AlwaysAllowed);
        f.Context = f.Context with { ProofCommands = ["npm test"] };
        Assert.True((await f.Check("npm test")).Allowed); // LTP-074 a
        Assert.Single(f.Prompts);
    }

    [Fact]
    public async Task CheckShellAsync_Ps1NextToTheCmd_ARunGrantCoversIt_ReviewF03_LTP070()
    {
        using var f = NpmFixture(@"C:\bin\npm.ps1");
        f.Answer = ApprovalDecision.Run;
        Assert.True((await f.Check("npm test")).Allowed);
        f.Answer = ApprovalDecision.Deny;
        Assert.True((await f.Check("npm test")).Allowed); // LTP-074 b
        Assert.Single(f.Prompts);
    }

    [Theory]
    [InlineData(true)] // a script in an earlier PATH directory than npm.cmd
    [InlineData(false)] // a script and no native program at all
    public async Task CheckShellAsync_Ps1BeforeTheProgram_DoesNotRideAProofLine_ReviewF01_LTP070(bool native)
    {
        var present = false;
        using var f = NpmFixture(@"C:\early\npm.ps1", () => present, native);
        f.Context = f.Context with { ProofCommands = ["npm test"] };
        if (native)
        {
            Assert.True((await f.Check("npm test")).Allowed); // the proof line, as the plan meant it (LTP-074 a)
            Assert.Empty(f.Prompts);
        }
        present = true;
        f.Answer = ApprovalDecision.Once;
        Assert.True((await f.Check("npm test")).Allowed);
        var part = Assert.Single(Assert.Single(f.Prompts).Parts);
        Assert.Contains(@"`C:\early\npm.ps1`", part.Reason, StringComparison.Ordinal);
        Assert.True(part.OnceOnly);
        Assert.False(part.AlwaysAllowed);
    }

    [Fact]
    public async Task CheckShellAsync_Ps1BeforeTheProgram_DoesNotRideARunGrant_AndGetsNone_ReviewF01_LTP070()
    {
        var present = false;
        using var f = NpmFixture(@"C:\early\npm.ps1", () => present);
        f.Answer = ApprovalDecision.Run;
        Assert.True((await f.Check("npm test")).Allowed);
        Assert.True((await f.Check("npm test")).Allowed);
        Assert.Single(f.Prompts); // the run grant covers the line (LTP-074 b)
        present = true;
        Assert.True((await f.Check("npm test")).Allowed); // "run" on a once-only ask applies as once
        Assert.Equal(2, f.Prompts.Count);
        Assert.Contains(@"`C:\early\npm.ps1`", f.Prompts[1].Reason, StringComparison.Ordinal);
        f.Answer = ApprovalDecision.Deny;
        Assert.False((await f.Check("npm test")).Allowed); // no grant was given for the script
        Assert.Equal(3, f.Prompts.Count);
    }

    [Fact]
    public async Task CheckShellAsync_RelativePathEntry_IsNotSearched_TheGateSeesTheProgram_ReviewF02()
    {
        // The child's PATH never holds `.` (CommandEnvironment.Build); the gate skips it the same way.
        using var f = new ShellGateFixture(
            Policy(), windows: true,
            isExecutable: p => p.Equals(@"C:\bin\git.exe", StringComparison.OrdinalIgnoreCase) || p.StartsWith(@".\", StringComparison.Ordinal),
            fileExists: p => p.StartsWith(@".\", StringComparison.Ordinal) || p.StartsWith("node_modules", StringComparison.Ordinal))
        {
            PathVariable = @".;node_modules\.bin;C:\bin",
        };
        Assert.True((await f.Check("git status")).Allowed);
        Assert.Empty(f.Prompts);
    }

    [Theory]
    [InlineData("npm test ../../secret.txt")] // outside the workspace: the human, once (LTP-054)
    [InlineData("npm test $env:X")] // computed at run time: the human, once
    public async Task CheckShellAsync_Ps1NextToTheCmd_KeepsTheProgramsHumanOnlyChecks_ReviewF03(string text)
    {
        using var plain = NpmFixture(@"C:\bin\npm.ps1", () => false);
        Assert.False((await plain.Check(text)).Allowed);
        Assert.True(NpmPart(Assert.Single(plain.Prompts)).OnceOnly);
        using var f = NpmFixture(@"C:\bin\npm.ps1");
        f.Answer = ApprovalDecision.Run;
        Assert.True((await f.Check(text)).Allowed);
        var part = NpmPart(Assert.Single(f.Prompts));
        Assert.True(part.OnceOnly);
        Assert.Contains(@"`C:\bin\npm.ps1`", part.Reason, StringComparison.Ordinal);
        f.Answer = ApprovalDecision.Deny;
        Assert.False((await f.Check(text)).Allowed); // "run" on a once-only ask gave no grant
        Assert.Equal(2, f.Prompts.Count);
    }

    /// <summary>The npm part of a prompt (a computed argument also lists its fragment as a part).</summary>
    private static PendingPart NpmPart(PendingApproval prompt) =>
        Assert.Single(prompt.Parts, p => p.Command.StartsWith("npm ", StringComparison.Ordinal));

    [Fact]
    public async Task CheckShellAsync_Ps1NextToTheCmd_KeepsTheBatchRefusal_LTP053_ReviewF03()
    {
        using var f = NpmFixture(@"C:\bin\npm.ps1");
        var decision = await f.Check("npm test \"a&b\"");
        Assert.False(decision.Allowed);
        Assert.False(decision.IsDenial);
        Assert.Empty(f.Prompts);
    }

    [Fact]
    public async Task CheckShellAsync_PathExtListsPs1_AnEarlierScriptIsNotTheProgram_ReviewF01()
    {
        // With .PS1 in PATHEXT the lookup "resolves" C:\early\git.ps1; that is a script, not the program.
        using var f = new ShellGateFixture(
            Policy(), windows: true,
            isExecutable: p => p.Equals(@"C:\early\git.ps1", StringComparison.OrdinalIgnoreCase) || p.Equals(@"C:\bin\git.exe", StringComparison.OrdinalIgnoreCase),
            fileExists: p => p.Equals(@"C:\early\git.ps1", StringComparison.OrdinalIgnoreCase));
        f.Context = f.Context with { ProofCommands = ["git status"] };
        var env = new Dictionary<string, string> { ["PATH"] = @"C:\early;C:\bin", ["PATHEXT"] = ".EXE;.PS1" };
        var request = new ShellGateRequest("git status", ".", f.Root, env) { IsExecutable = f.IsExecutable, FileExists = f.FileExists };
        Assert.False((await f.Gate.CheckShellAsync(request, CancellationToken.None)).Allowed);
        var part = Assert.Single(Assert.Single(f.Prompts).Parts);
        Assert.True(part.OnceOnly);
        Assert.Contains(@"`C:\early\git.ps1`", part.Reason, StringComparison.Ordinal);
    }
}
