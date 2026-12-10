using Kodemancer.Core.Permissions;

namespace Kodemancer.PowerShell.Tests;

/// <summary>How a shell line reaches the human (M1-18b): one prompt per line, "always" per part, role limits, Full auto.</summary>
public sealed class ShellGateApprovalTests
{
    private static CommandPolicy Policy(PermissionMode mode = PermissionMode.Allowlist) =>
        new(allowed: ["git status", "dotnet build"], denied: ["curl *"]) { Mode = mode };

    [Fact]
    public async Task CheckShellAsync_SeveralPartsNeedTheHuman_OnePromptListsEachWithItsReason()
    {
        using var f = new ShellGateFixture(Policy());
        await f.Check("npm test; make; git status; Remove-Item x; $(evil)");
        var prompt = Assert.Single(f.Prompts);
        Assert.Equal(["npm test", "make", "Remove-Item x", "$(evil)"], prompt.Parts.Select(p => p.Command));
        Assert.All(prompt.Parts, p => Assert.False(string.IsNullOrWhiteSpace(p.Reason)));
        var fragment = Assert.Single(prompt.Parts, p => p.IsFragment);
        Assert.True(fragment.OnceOnly);
        Assert.Contains("subexpression", fragment.Reason, StringComparison.Ordinal);
        Assert.Contains("`make`", prompt.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckShellAsync_HumanDenies_UsesTheBlueprintMessage_LTP074()
    {
        using var f = new ShellGateFixture(Policy());
        var decision = await f.Check("npm test && git status");
        Assert.False(decision.Allowed);
        Assert.True(decision.IsDenial);
        Assert.StartsWith(ApprovalOutcome.DeniedMessage, decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckShellAsync_AlwaysSavesEachPart_NeverTheLine_LTP072()
    {
        using var f = new ShellGateFixture(Policy()) { Answer = ApprovalDecision.Always };
        Assert.True((await f.Check("npm test && dotnet pack -c Release 2>&1 > build.log")).Allowed);
        Assert.Contains("npm test", f.Store.Load().Policy.Allowed);
        Assert.Contains("dotnet pack -c Release", f.Store.Load().Policy.Allowed);
        Assert.DoesNotContain(f.Store.Load().Policy.Allowed, p => p.Contains("&&", StringComparison.Ordinal));
        // The parts now run on their own and in other lines, without a prompt (LTP-074 c).
        f.Answer = ApprovalDecision.Deny;
        Assert.True((await f.Check("dotnet pack -c Release; npm test")).Allowed);
        Assert.Single(f.Prompts);
    }

    [Fact]
    public async Task CheckShellAsync_AlwaysOnAQuotedPart_SavesOnlyTheEligibleParts()
    {
        using var f = new ShellGateFixture(Policy()) { Answer = ApprovalDecision.Always };
        Assert.True((await f.Check("npm test 'a b'; dotnet pack")).Allowed);
        // `'a b'` would read as two words once joined: that part is not saved (LTP-072), the other is.
        Assert.Equal(["git status", "dotnet build", "dotnet pack"], f.Store.Load().Policy.Allowed);
        var part = Assert.Single(f.Prompts[0].Parts, p => p.Command == "npm test a b");
        Assert.False(part.AlwaysAllowed);
        f.Answer = ApprovalDecision.Deny;
        Assert.False((await f.Check("npm test 'a b'")).Allowed);
        Assert.False((await f.Check("npm test a b")).Allowed);
        Assert.True((await f.Check("dotnet pack")).Allowed);
    }

    [Fact]
    public async Task CheckShellAsync_OnceOnlyPart_BlocksTheRunGrantButNotPartAlways()
    {
        using var f = new ShellGateFixture(Policy()) { Answer = ApprovalDecision.Always };
        Assert.True((await f.Check("dotnet pack; Get-Content ../secret.txt")).Allowed);
        Assert.Contains("dotnet pack", f.Store.Load().Policy.Allowed);
        // The same line asks again: its once-only part never becomes a grant.
        f.Answer = ApprovalDecision.Deny;
        Assert.False((await f.Check("dotnet pack; Get-Content ../secret.txt")).Allowed);
        Assert.Equal(2, f.Prompts.Count);
        Assert.Equal(["Get-Content ../secret.txt"], f.Prompts[1].Parts.Select(p => p.Command));
    }

    [Fact]
    public async Task CheckShellAsync_RunGrant_CoversTheExactLineOnly_LTP078()
    {
        using var f = new ShellGateFixture(Policy()) { Answer = ApprovalDecision.Run };
        Assert.True((await f.Check("npm test | Select-String ok")).Allowed);
        f.Answer = ApprovalDecision.Deny;
        Assert.True((await f.Check("npm   test | Select-String ok")).Allowed);
        Assert.False((await f.Check("npm test | Select-String fail")).Allowed);
        Assert.Equal(2, f.Prompts.Count);
    }

    [Fact]
    public async Task CheckShellAsync_NeverAutoAndWriterParts_AreNotOfferedAlways()
    {
        using var f = new ShellGateFixture(Policy());
        await f.Check("iex 'x'; Set-Content a.txt b; Start-Job x");
        var parts = Assert.Single(f.Prompts).Parts;
        Assert.All(parts, p => Assert.False(p.AlwaysAllowed));
        Assert.Equal("arbitrary", parts[0].AlwaysDeniedReason);
    }

    [Theory]
    [InlineData("Get-FileHash -Algorithm SHA256", true)]
    [InlineData("Get-FileHash out/x.txt", false)]
    [InlineData("Get-FileHash -Path src/a.txt", false)]
    [InlineData("Get-FileHash a.zip", false)]
    public async Task CheckShellAsync_OtherCmdletWithAPathArgument_IsNotOfferedAlways_M1_18b(string text, bool always)
    {
        using var f = new ShellGateFixture(Policy());
        await f.Check(text);
        var part = Assert.Single(Assert.Single(f.Prompts).Parts);
        Assert.Equal(always, part.AlwaysAllowed);
        Assert.False(part.OnceOnly);
    }

    [Fact]
    public async Task CheckShellAsync_ProofCommand_MatchesTheWholeLineByGrantKey_LTP074()
    {
        using var f = new ShellGateFixture(Policy(PermissionMode.Ask));
        f.Context = f.Context with { ProofCommands = ["npm test 2>&1 | Tee-Object test.log"] };
        Assert.True((await f.Check("npm  test 2>&1 | Tee-Object test.log")).Allowed);
        Assert.False((await f.Check("npm test 2>&1 | Tee-Object other.log")).Allowed);
        // A once-only part is never skipped by a proof match.
        f.Context = f.Context with { ProofCommands = ["npm test > ../out.txt"] };
        Assert.False((await f.Check("npm test > ../out.txt")).Allowed);
        // The Architect never gets proof grants.
        f.Context = f.Context with { Role = AgentRole.Architect, ProofCommands = ["git status"] };
        Assert.False((await f.Check("git status")).Allowed);
    }

    [Fact]
    public async Task CheckShellAsync_AskMode_AsksEvenForReadOnlyBuiltins()
    {
        using var f = new ShellGateFixture(Policy(PermissionMode.Ask));
        Assert.False((await f.Check("Get-Content src/a.txt")).Allowed);
        Assert.Single(f.Prompts);
    }

    [Theory]
    [InlineData("Get-ChildItem src", true, false)]
    [InlineData("Get-Content src/a.txt | Select-String a | Sort-Object", true, false)]
    [InlineData("git status", true, false)]
    [InlineData("cat src/a.txt", true, false)]
    [InlineData("git log", false, false)] // LTP-055 read-only git, not allowlisted: asks
    [InlineData("echo hi > a.txt", false, true)]
    [InlineData("git status 2> err.txt", false, true)]
    [InlineData("Remove-Item x", false, true)]
    [InlineData("Set-Content a.txt b", false, true)]
    [InlineData("cd src", false, true)]
    [InlineData("iex 'x'", false, true)]
    [InlineData("Get-FileHash x", false, true)]
    [InlineData("npm test", false, true)]
    [InlineData("Get-ChildItem $x", false, true)]
    [InlineData("git status > $null", true, false)]
    public async Task CheckShellAsync_Architect_ReadOnlyBuiltinsAndArchitectProgramsOnly_LTP055(string text, bool allowed, bool denied)
    {
        using var f = new ShellGateFixture(Policy());
        f.Context = f.Context with { Role = AgentRole.Architect };
        var decision = await f.Check(text);
        Assert.True(allowed == decision.Allowed, decision.Reason);
        Assert.Equal(denied, !decision.Allowed && f.Prompts.Count == 0);
    }

    [Fact]
    public async Task CheckShellAsync_Reviewer_CannotRunCommands_LTP039()
    {
        using var f = new ShellGateFixture(Policy());
        f.Context = f.Context with { Role = AgentRole.Reviewer };
        var decision = await f.Check("Get-ChildItem");
        Assert.False(decision.Allowed);
        Assert.Empty(f.Prompts);
    }

    [Fact]
    public async Task CheckShellAsync_FullAuto_ClearsSafeNativePartsAndAnnounces_LTP085()
    {
        using var f = new ShellGateFixture(Policy(PermissionMode.FullAuto));
        Assert.True((await f.Check("npm run build && Get-ChildItem src")).Allowed);
        Assert.Empty(f.Prompts);
        var announced = Assert.Single(f.Events.Events.OfType<CommandAutoApproved>());
        Assert.Equal("npm run build && Get-ChildItem src", announced.Command);
    }

    [Fact]
    public async Task CheckShellAsync_Allow_CarriesTheHashOfTheCheckedPlan_DenyDoesNot_M1_18c()
    {
        using var f = new ShellGateFixture(Policy(PermissionMode.FullAuto));
        const string text = "npm run build && Get-ChildItem src";
        var allowed = await f.Check(text);
        Assert.True(allowed.Allowed);
        Assert.Equal(Core.Permissions.Shell.ShellPlanHash.Compute(ShellParser.Parse(text).Value), allowed.PlanHash);
        var denied = await f.Check("curl x");
        Assert.False(denied.Allowed);
        Assert.Null(denied.PlanHash);
        var asked = await f.Check("Remove-Item x"); // the human (here: no answer) denies
        Assert.Null(asked.PlanHash);
    }

    [Theory]
    [InlineData("Remove-Item x")] // writers always ask in M1-18b
    [InlineData("iex 'x'")] // never auto (LTP-070)
    [InlineData("$(npm run build)")] // unknown fragments: never Full auto
    [InlineData("npm publish")] // LTP-081 exclusion
    [InlineData("Get-FileHash x")] // other cmdlets are not cleared by Full auto
    [InlineData("npm run build; Get-Content ../secret.txt")]
    public async Task CheckShellAsync_FullAuto_StillAsksTheHuman(string text)
    {
        using var f = new ShellGateFixture(Policy(PermissionMode.FullAuto));
        Assert.False((await f.Check(text)).Allowed);
        Assert.Single(f.Prompts);
        Assert.Empty(f.Events.Events.OfType<CommandAutoApproved>());
    }

    [Fact]
    public async Task CheckShellAsync_FullAuto_JudgeNeverSeesUnknownFragments_LTP084()
    {
        var judge = new CountingJudge();
        using var f = new ShellGateFixture(Policy(PermissionMode.FullAuto), judge: judge);
        Assert.False((await f.Check("sh -c make; $(x)")).Allowed);
        // The shell part is a doubt for the judge; the fragment is not (once-only, human).
        Assert.Equal(1, judge.Calls);
        Assert.Equal(["$(x)"], Assert.Single(f.Prompts).Parts.Select(p => p.Command));
    }

    [Fact]
    public async Task CheckShellAsync_NoParser_Refuses()
    {
        var store = new InMemoryPolicyStore(Policy());
        var events = new RecordingEventSink();
        var gate = new PolicyCommandGate(store, new ApprovalBroker(_ => store, events), events, () => new ApprovalContext("p", "r", AgentRole.Developer));
        var decision = await gate.CheckShellAsync(new("git status", ".", "/ws", new Dictionary<string, string>()), CancellationToken.None);
        Assert.False(decision.Allowed);
        Assert.False(decision.IsDenial);
    }

    [Fact]
    public async Task CheckShellAsync_TooLong_IsDenied_LTP067()
    {
        using var f = new ShellGateFixture(Policy());
        var decision = await f.Check("git status " + new string('a', 4100));
        Assert.False(decision.Allowed);
        Assert.Contains("4096", decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckShellAsync_ProjectDenyGlob_AppliesToTheWholeLine_LTP067()
    {
        using var f = new ShellGateFixture(new CommandPolicy(denied: ["*secret-token*"]));
        var decision = await f.Check("git status; Write-Output secret-token");
        Assert.False(decision.Allowed);
        Assert.True(decision.IsDenial);
        Assert.Empty(f.Prompts);
    }

    private sealed class CountingJudge : ICommandJudge
    {
        public int Calls { get; private set; }

        public Task<JudgeVerdict?> JudgeAsync(string redactedCommand, string doubt, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<JudgeVerdict?>(new JudgeVerdict(true, "fine"));
        }
    }
}
