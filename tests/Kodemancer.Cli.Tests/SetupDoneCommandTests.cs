namespace Kodemancer.Cli.Tests;

/// <summary>Decision Log M1 Q2: <c>setup-done &lt;spec&gt; &lt;task&gt;</c> wiring (the resume itself: HostSetupResumeTests in Core).</summary>
public class SetupDoneCommandTests
{
    [Fact]
    public void Parse_SetupDone_TakesSpecAndTask()
    {
        var a = CliArgsParser.Parse(["setup-done", "S1", "T2", "--repo", "/r"]).Value;

        Assert.Equal((CliCommand.SetupDone, "S1", "T2", "/r"), (a.Command, a.SpecId, a.TaskId, a.Repo));
        Assert.False(CliArgsParser.Parse(["setup-done", "S1"]).IsSuccess);
        Assert.False(CliArgsParser.Parse(["setup-done", "S1", "T2", "--tier", "deep"]).IsSuccess);
    }

    [Fact]
    public async Task Run_NotARepository_Usage()
    {
        using var box = new CliSandbox();

        var code = await CliApp.RunAsync(["setup-done", "S1", "T1"], Host(box), CancellationToken.None);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("not a Git repository", box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_UnknownSpec_UsageWithCode()
    {
        using var box = new CliSandbox();
        LibGit2Sharp.Repository.Init(box.Root);

        var code = await CliApp.RunAsync(["setup-done", "S1", "T1"], Host(box), CancellationToken.None);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("spec_not_found", box.Err.ToString(), StringComparison.Ordinal);
    }

    private static CliHost Host(CliSandbox box) => new()
    {
        Out = box.Out, Err = box.Err, Input = new ScriptedInput(false), GetEnv = n => box.Env.GetValueOrDefault(n), CurrentDirectory = box.Root,
    };
}
