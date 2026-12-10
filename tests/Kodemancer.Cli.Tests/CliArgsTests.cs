using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Cli.Tests;

public class CliArgsTests
{
    [Fact]
    public void Parse_EvalLoopOff_RepeatableAndValidated_M1_17()
    {
        var a = CliArgsParser.Parse(["eval", "--loop-off", "reminder", "--loop-off=late-stall"]).Value;
        Assert.Equal(["late-stall", "reminder"], a.LoopExtras.OffNames());
        Assert.Equal(Kodemancer.Core.Agents.LoopExtras.AllOn, CliArgsParser.Parse(["eval"]).Value.LoopExtras);
        var bad = CliArgsParser.Parse(["eval", "--loop-off", "same-call"]);
        Assert.False(bad.IsSuccess);
        Assert.Contains("alternation, explore-streak", bad.Error, StringComparison.Ordinal);
        Assert.False(CliArgsParser.Parse(["run", "t", "--repo", "/r", "--loop-off", "reminder"]).IsSuccess);
    }

    [Fact]
    public void Parse_RunWithEveryOption_ReadsThemAll()
    {
        var r = CliArgsParser.Parse(["run", "fix the bug", "--repo", "/r", "--tier", "deep", "--mode=full-auto", "--max-usd", "1.5", "--max-steps", "40", "--config", "c.json"]);

        var a = r.Value;
        Assert.Equal(CliCommand.Run, a.Command);
        Assert.Equal("fix the bug", a.Task);
        Assert.Equal("/r", a.Repo);
        Assert.Equal(Tier.Deep, a.Tier);
        Assert.Equal(PermissionMode.FullAuto, a.Mode);
        Assert.Equal(1.5m, a.MaxUsd);
        Assert.Equal(40, a.MaxSteps);
        Assert.Equal("c.json", a.Config);
    }

    [Fact]
    public void Parse_RunProof_IsRepeatableAndOnlyForRun()
    {
        var a = CliArgsParser.Parse(["run", "t", "--repo", ".", "--proof", "dotnet test", "--proof=npm test"]).Value;

        Assert.Equal(["dotnet test", "npm test"], a.Proof);
        Assert.Empty(CliArgsParser.Parse(["run", "t", "--repo", "."]).Value.Proof);
        Assert.False(CliArgsParser.Parse(["run", "t", "--repo", ".", "--proof", " "]).IsSuccess);
        Assert.False(CliArgsParser.Parse(["eval", "--proof", "x"]).IsSuccess);
    }

    [Fact]
    public void Parse_RunDefaults_StandardTierAndNoModeOverride()
    {
        var a = CliArgsParser.Parse(["run", "t", "--repo", "."]).Value;

        Assert.Equal(Tier.Standard, a.Tier);
        Assert.Null(a.Mode);
        Assert.Null(a.MaxUsd);
    }

    [Theory]
    [InlineData(new[] { "run", "t" }, "--repo")]
    [InlineData(new[] { "run", "--repo", "." }, "task")]
    [InlineData(new[] { "run", "t", "--repo", ".", "--tier", "huge" }, "--tier")]
    [InlineData(new[] { "run", "t", "--repo", ".", "--mode", "yolo" }, "--mode")]
    [InlineData(new[] { "run", "t", "--repo", ".", "--max-usd", "-1" }, "--max-usd")]
    [InlineData(new[] { "run", "t", "--repo", ".", "--max-steps", "x" }, "--max-steps")]
    [InlineData(new[] { "run", "t", "--repo", ".", "--scenario", "x" }, "unknown option")]
    [InlineData(new[] { "run", "t", "--repo" }, "needs a value")]
    [InlineData(new[] { "deploy" }, "unknown command")]
    [InlineData(new[] { "config" }, "config check")]
    [InlineData(new[] { "models", "extra" }, "unexpected argument")]
    public void Parse_BadInput_IsAUsageErrorNamingTheProblem(string[] args, string expected)
    {
        var r = CliArgsParser.Parse(args);

        Assert.False(r.IsSuccess);
        Assert.Contains(expected, r.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_OtherCommands_AreRecognized()
    {
        Assert.Equal(CliCommand.ConfigCheck, CliArgsParser.Parse(["config", "check", "--config", "x"]).Value.Command);
        Assert.Equal("anthropic", CliArgsParser.Parse(["models", "--provider", "anthropic"]).Value.Provider);
        var eval = CliArgsParser.Parse(["eval", "--scenario", "001", "--tier", "fast"]).Value;
        Assert.Equal(("001", Tier.Fast), (eval.Scenario, eval.Tier));
        Assert.Equal(CliCommand.Help, CliArgsParser.Parse([]).Value.Command);
        Assert.Equal(CliCommand.Help, CliArgsParser.Parse(["run", "--help"]).Value.Command);
    }

    [Fact]
    public async Task RunAsync_Help_PrintsUsageAndTheExitCodeTable()
    {
        using var box = new CliSandbox();

        var code = await CliApp.RunAsync(["--help"], box.Host(), CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Contains("kodemancer run", box.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("Exit codes:", box.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_BadArguments_ExitsTwo()
    {
        using var box = new CliSandbox();

        Assert.Equal(ExitCodes.Usage, await CliApp.RunAsync(["run"], box.Host(), CancellationToken.None));
    }

    public static TheoryData<LoopOutcome, int> Outcomes => new()
    {
        { new LoopOutcome.Final("ok"), 0 },
        { new LoopOutcome.Exhausted(new ExhaustionReason.Steps(10)), 3 },
        { new LoopOutcome.BudgetExceeded(BudgetLimitKind.Cost), 4 },
        { new LoopOutcome.ProviderFailed(new ProviderError.InvalidConfig("x")), 5 },
        { new LoopOutcome.ProtocolViolation("dup"), 5 },
        { new LoopOutcome.Cancelled(), 6 },
        { new LoopOutcome.Exhausted(new ExhaustionReason.Denials()), 7 },
        { new LoopOutcome.Exhausted(new ExhaustionReason.Repeated()), 8 },
        { new LoopOutcome.Exhausted(new ExhaustionReason.Stalled()), 8 },
        { new LoopOutcome.HostSetupNeeded(new HostSetupRequest("w", "y", "o", ["c"], HostSetupScope.User, "v")), 10 }, // Decision Log Q2
    };

    [Fact]
    public void ExitCodes_Table_DocumentsHostSetupNeeded_Q2() =>
        Assert.Contains("10  host setup needed (host_setup_needed)", ExitCodes.Table, StringComparison.Ordinal);

    [Theory]
    [MemberData(nameof(Outcomes))]
    public void ExitCodes_For_MapsEachStopReason(LoopOutcome outcome, int expected) => Assert.Equal(expected, ExitCodes.For(outcome));
}
