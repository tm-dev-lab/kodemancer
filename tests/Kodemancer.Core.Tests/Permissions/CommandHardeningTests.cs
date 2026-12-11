using System.Diagnostics;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Tests.Permissions;

/// <summary>M2-22: expansion caps, inline-shell wrappers missed by M2-06, and force push through a <c>+</c> refspec.</summary>
public sealed class CommandHardeningTests
{
    private static readonly CommandPolicy AllowAll = new(["*"]);

    [Theory]
    [InlineData(20)]
    [InlineData(40)]
    [InlineData(150)]
    public void Evaluate_EnvRepeatedThenTrue_DeniedTooComplexWellUnderOneSecond(int n)
    {
        var tokens = EnvChain(n);
        CommandEvaluator.Evaluate(["env", "true"], CommandPolicy.Empty, AgentRole.Developer, windows: false); // warm up
        var clock = Stopwatch.StartNew();

        var evaluation = CommandEvaluator.Evaluate(tokens, AllowAll, AgentRole.Developer, windows: false);
        var hard = CommandEvaluator.HardCheck(tokens, CommandPolicy.Empty);
        var complex = ProofEntryCheck.TooComplex(tokens);
        var wrapper = ProofEntryCheck.ShellWrapper(tokens);
        var danger = DangerClassifier.Classify(tokens, isShellWrapper: false);

        clock.Stop();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"{clock.Elapsed.TotalMilliseconds} ms");
        Assert.Equal(Verdict.Deny, evaluation.Verdict);
        Assert.Equal(CommandShape.TooComplexCode, evaluation.Code);
        Assert.Equal(CommandShape.TooComplexCode, hard?.Code);
        Assert.NotNull(complex);
        Assert.NotNull(wrapper);
        Assert.Equal(DangerKind.Excluded, danger.Kind);
    }

    [Theory]
    [InlineData("cmd /c")]
    [InlineData("wsl")]
    [InlineData("sh -c")]
    [InlineData("env")]
    public void Evaluate_NestedCodeRunnersWithManyArguments_DecidedWellUnderOneSecond(string runner)
    {
        // The worst shape under every cap: 8 runners whose code is the rest of the line, then arguments up to 4096 bytes.
        var head = string.Join(' ', Enumerable.Repeat(runner, 8)).Split(' ');
        var args = Enumerable.Repeat("a", (CommandEvaluator.MaxCommandBytes - string.Join(' ', head).Length) / 2 - 1);
        var tokens = head.Concat(args).ToList();
        CommandEvaluator.Evaluate(["env", "true"], CommandPolicy.Empty, AgentRole.Developer, windows: false); // warm up
        var clock = Stopwatch.StartNew();

        CommandEvaluator.Evaluate(tokens, AllowAll, AgentRole.Developer, windows: false);
        ProofEntryCheck.TooComplex(tokens);
        ProofEntryCheck.ShellWrapper(tokens);
        ProofEntryCheck.DeniedCommand(tokens);
        DangerClassifier.Classify(tokens, isShellWrapper: false);

        clock.Stop();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"{runner}: {clock.Elapsed.TotalMilliseconds} ms");
    }

    [Fact]
    public void Evaluate_ArgumentsJustUnderTokenCap_InspectedWellUnderOneSecond()
    {
        // Suffixes of npx + 355 arguments list about 63k tokens: the most work any caller does under the caps.
        var tokens = Enumerable.Range(0, 355).Select(i => $"f{i:D4}.t").Prepend("npx").ToList();
        CommandShape.Expand(tokens, out _, out var overCap);
        Assert.False(overCap);
        Evaluation? evaluation = null;
        void Inspect()
        {
            evaluation = CommandEvaluator.Evaluate(tokens, AllowAll, AgentRole.Developer, windows: false);
            ProofEntryCheck.ShellWrapper(tokens);
            ProofEntryCheck.DeniedCommand(tokens);
            DangerClassifier.Classify(tokens, isShellWrapper: false);
        }

        // M3-30: a shared CI runner once took 1009.7 ms on a single cold run. The bound stays one second, but on the best of
        // three runs after a warm-up of the same work: a stall of the machine is not the code, a blow-up shows in every run.
        var best = BestOf(3, Inspect);

        Assert.True(best < TimeSpan.FromSeconds(1), $"best of 3: {best.TotalMilliseconds} ms");
        Assert.Equal(Verdict.NeedsApproval, evaluation?.Verdict);
    }

    /// <summary>The shortest of <paramref name="runs"/> timed runs of <paramref name="work"/>, after one untimed warm-up run.</summary>
    private static TimeSpan BestOf(int runs, Action work)
    {
        work();
        var best = TimeSpan.MaxValue;
        for (var i = 0; i < runs; i++)
        {
            var clock = Stopwatch.StartNew();
            work();
            clock.Stop();
            if (clock.Elapsed < best)
                best = clock.Elapsed;
        }
        return best;
    }

    [Fact]
    public void Expand_WrapperChainAtCap_InspectedOverCapRefused()
    {
        // The first program plus MaxWrapperChain wrappers behind it is the most a command may chain.
        CommandShape.Expand(EnvChain(CommandShape.MaxWrapperChain + 1), out _, out var atCap);
        CommandShape.Expand(EnvChain(CommandShape.MaxWrapperChain + 2), out var opaque, out var overCap);

        Assert.False(atCap);
        Assert.True(overCap);
        Assert.False(opaque);
    }

    [Fact]
    public void Expand_InlineCodeSegmentsOverExpansionCap_Refused()
    {
        var code = string.Join(" & ", Enumerable.Repeat("echo x", CommandShape.MaxExpansions + 1));

        CommandShape.Expand(["cmd", "/c", code], out _, out var overCap);
        var evaluation = CommandEvaluator.Evaluate(["cmd", "/c", code], AllowAll, AgentRole.Developer, windows: true);

        Assert.True(overCap);
        Assert.Equal(Verdict.Deny, evaluation.Verdict);
    }

    [Fact]
    public void TooComplex_EntryOverByteLimit_Refused_LTP067()
    {
        var tokens = Enumerable.Repeat("argument", 600).Prepend("tool").ToList();

        Assert.NotNull(ProofEntryCheck.TooComplex(tokens));
        Assert.Null(ProofEntryCheck.TooComplex(["tool", "a"]));
    }

    [Theory]
    [InlineData("npx")]
    [InlineData("timeout 60 npx")]
    [InlineData("env CI=1 timeout 60 nice npx")]
    public void Expand_LongLegitimateCommandBehindWrappers_NotOverCap(string prefix)
    {
        var tokens = prefix.Split(' ').Append("eslint").Concat(Enumerable.Range(0, 300).Select(i => $"src/f{i}.ts")).ToList();

        var all = CommandShape.Expand(tokens, out _, out var overCap);

        Assert.False(overCap);
        Assert.Contains(all, c => c[0] == "eslint");
        Assert.Equal(Verdict.NeedsApproval, CommandEvaluator.Evaluate(tokens, CommandPolicy.Empty, AgentRole.Developer, windows: false).Verdict);
    }

    [Theory]
    [InlineData("env bash -c \"rm -rf /\"")]
    [InlineData("timeout 5 env nice sh -c \"echo a; rm -rf /\"")]
    [InlineData("A=1 env sudo rm -rf /")]
    public void Evaluate_WrappedDenials_StillCaught_LTP068(string command) =>
        Assert.Equal(Verdict.Deny, Evaluate(command, AllowAll).Verdict);

    [Theory]
    [InlineData("git -c \"alias.p=!echo one; echo two > f\" p")]
    [InlineData("git -c alias.x=!sh x")]
    [InlineData("git -c \"ALIAS.x= !sh\" x")]
    [InlineData("git -calias.x=!sh x")]
    [InlineData("git --config-env=alias.x=EVIL x")]
    [InlineData("git --config-env alias.x=EVIL x")]
    [InlineData("env git -c alias.x=!sh x")]
    [InlineData("GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=alias.x GIT_CONFIG_VALUE_0=!sh git x")]
    [InlineData("env GIT_CONFIG_PARAMETERS=x git x")]
    public void GitShellAlias_AliasRunningShell_RefusedInProofAndHumanOnlyInRunCommand(string command)
    {
        var tokens = Tokens(command);

        Assert.NotNull(ProofEntryCheck.ShellWrapper(tokens));
        var evaluation = CommandEvaluator.Evaluate(tokens, AllowAll, AgentRole.Developer, windows: false);
        Assert.Equal(Verdict.NeedsApproval, evaluation.Verdict);
        Assert.True(evaluation.OnceOnly);
        Assert.Equal(DangerKind.Excluded, DangerClassifier.Classify(tokens, isShellWrapper: false).Kind);
    }

    [Theory]
    [InlineData("git -c alias.st=status st")]
    [InlineData("git -c core.autocrlf=false status")]
    [InlineData("git log --grep alias.x=!y")]
    public void GitShellAlias_NoShellAlias_Null(string command) =>
        Assert.Null(CommandShape.GitShellAlias(Tokens(command)));

    [Theory]
    [InlineData("wsl ls -la")]
    [InlineData("wsl.exe make test")]
    [InlineData("wsl -d Ubuntu -u root make test")]
    [InlineData("wsl --cd /src -- make test")]
    [InlineData("wsl -e sh -c \"a; b\"")]
    [InlineData("conhost cmd /c \"a & b\"")]
    [InlineData("conhost.exe --headless cmd /c dir")]
    public void ShellWrapper_WslAndConhost_Refused(string entry) =>
        Assert.NotNull(ProofEntryCheck.ShellWrapper(Tokens(entry)));

    [Theory]
    [InlineData("wsl -e make test")]
    [InlineData("wsl --exec ./scripts/test.sh")]
    [InlineData("wsl --list")]
    public void ShellWrapper_WslExecOrNoCommand_Passes(string entry) =>
        Assert.Null(ProofEntryCheck.ShellWrapper(Tokens(entry)));

    [Theory]
    [InlineData("wsl \"rm -rf /\"")]
    [InlineData("wsl \"echo a; rm -rf /\"")]
    [InlineData("conhost cmd /c \"echo a & rm -rf /\"")]
    public void Evaluate_WslAndConhostCode_DeniedPatternInside_LTP068(string command) =>
        Assert.Equal(Verdict.Deny, Evaluate(command, AllowAll).Verdict);

    [Fact]
    public void Evaluate_ConhostAllowlisted_NeverAllow_LTP070() =>
        Assert.Equal(Verdict.NeedsApproval, Evaluate("conhost tool", new CommandPolicy(["conhost *"])).Verdict);

    [Theory]
    [InlineData("git push origin +main")]
    [InlineData("git push origin +main:main")]
    [InlineData("git push origin main +refs/heads/a:refs/heads/b")]
    [InlineData("git push +main")]
    [InlineData("env git push origin +main")]
    public void Evaluate_ForcePushThroughPlusRefspec_Denied_LTP068(string command)
    {
        Assert.Equal(Verdict.Deny, Evaluate(command, AllowAll).Verdict);
        Assert.NotNull(ProofEntryCheck.DeniedCommand(Tokens(command)));
    }

    [Theory]
    [InlineData("git push origin main")]
    [InlineData("git push origin feature:main")]
    public void Evaluate_PlainPush_NotDenied(string command) =>
        Assert.NotEqual(Verdict.Deny, Evaluate(command, AllowAll).Verdict);

    private static Evaluation Evaluate(string command, CommandPolicy policy) =>
        CommandEvaluator.Evaluate(Tokens(command), policy, AgentRole.Developer, windows: false);

    private static List<string> EnvChain(int n) => Enumerable.Repeat("env", n).Append("true").ToList();

    private static IReadOnlyList<string> Tokens(string command) => CommandTokenizer.Tokenize(command).Value;
}
