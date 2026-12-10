using System.Diagnostics;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Cli.Tests;

/// <summary>LTP-076: only a line typed after a prompt is shown can answer it; a buffered line is never an allow.</summary>
public class ApprovalInputTests
{
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(400);

    private static readonly string[] SetupCommands = ["installer add lib"];

    private static FakeToolCall Call(string name, object args) => new(null, name, JsonSerializer.Serialize(args));

    private static CliSandbox Box()
    {
        var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig);
        box.SetKey("claude", CliSandbox.FakeKey);
        return box;
    }

    /// <summary>Two commands that need approval, one per turn, then a final answer.</summary>
    private static FakeModelBackend TwoCommands() => new([
        ScriptedTurn.FromToolCalls([Call("run_command", new { command = "dotnet --version" })]),
        ScriptedTurn.FromToolCalls([Call("run_command", new { command = "dotnet --version" })]),
        ScriptedTurn.FromText("done"),
    ]);

    private static ToolResultPart ResultSeenBy(FakeModelBackend fake, int request) =>
        fake.Requests[request].Messages[^1].Parts.OfType<ToolResultPart>().Single();

    [Fact]
    public async Task Run_LineTypedBeforeTheFirstPrompt_DoesNotApproveIt_LTP076()
    {
        using var box = Box();
        var fake = new FakeModelBackend([
            ScriptedTurn.FromToolCalls([Call("run_command", new { command = "dotnet --version" })]),
            ScriptedTurn.FromText("done"),
        ]);
        var input = new TypedInput();
        input.Type("y"); // typed ahead, before any prompt exists

        var code = await CliApp.RunAsync(["run", "t", "--repo", box.Repo], box.Host(input, () => fake, approvalTimeout: ShortTimeout), CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Equal(1, input.Reads);
        Assert.True(ResultSeenBy(fake, 1).IsError, ResultSeenBy(fake, 1).Content);
    }

    [Fact]
    public async Task Run_StaleLineLeftFromThePreviousPrompt_DoesNotAnswerTheNextOne_LTP076()
    {
        using var box = Box();
        var fake = TwoCommands();
        // A pasted "o\no" while the first prompt waits: the first line answers it, the second must not answer
        // the second prompt (a command the user has not seen yet). The second prompt times out to Deny.
        var input = new TypedInput
        {
            OnPrompt = (n, type) =>
            {
                if (n == 1)
                {
                    type("o");
                    type("o");
                }
            },
        };

        var code = await CliApp.RunAsync(["run", "t", "--repo", box.Repo], box.Host(input, () => fake, approvalTimeout: ShortTimeout), CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Equal(2, input.Reads);
        Assert.True(CliSandbox.Ran(ResultSeenBy(fake, 1)), ResultSeenBy(fake, 1).Content);
        Assert.True(ResultSeenBy(fake, 2).IsError, ResultSeenBy(fake, 2).Content);
    }

    [Fact]
    public async Task Run_StaleAlwaysLine_IsNotPersisted_LTP076()
    {
        using var box = Box();
        var fake = TwoCommands();
        var input = new TypedInput
        {
            OnPrompt = (n, type) =>
            {
                if (n == 1)
                {
                    type("d");
                    type("a");
                }
            },
        };

        await CliApp.RunAsync(["run", "t", "--repo", box.Repo], box.Host(input, () => fake, approvalTimeout: ShortTimeout), CancellationToken.None);

        Assert.True(ResultSeenBy(fake, 1).IsError);
        Assert.True(ResultSeenBy(fake, 2).IsError);
        var projects = Path.Combine(box.Home, ".config", "kodemancer", "projects");
        Assert.All(Directory.Exists(projects) ? Directory.GetFiles(projects) : [],
            f => Assert.DoesNotContain("dotnet --version", File.ReadAllText(f), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_AnswerTypedWhileThePromptWaits_IsHonoured()
    {
        using var box = Box();
        var fake = TwoCommands();
        var input = new TypedInput { OnPrompt = (_, type) => type("o") };

        var code = await CliApp.RunAsync(["run", "t", "--repo", box.Repo], box.Host(input, () => fake, approvalTimeout: TimeSpan.FromSeconds(5)), CancellationToken.None);

        Assert.Equal(0, code);
        Assert.True(CliSandbox.Ran(ResultSeenBy(fake, 1)), ResultSeenBy(fake, 1).Content);
        Assert.True(CliSandbox.Ran(ResultSeenBy(fake, 2)), ResultSeenBy(fake, 2).Content);
    }

    [Fact]
    public async Task ReadAfterAsync_LineOlderThanTheRead_IsDropped_LTP076()
    {
        var buffer = new StampedLineBuffer();
        buffer.Add("o");
        var notBefore = Stopwatch.GetTimestamp();

        Assert.Null(await buffer.ReadAfterAsync(notBefore, TimeSpan.FromMilliseconds(100), CancellationToken.None));
    }

    [Fact]
    public async Task ReadAfterAsync_LineTypedAfterTheRead_IsReturned()
    {
        var buffer = new StampedLineBuffer();
        buffer.Add("stale");
        var notBefore = Stopwatch.GetTimestamp();
        var read = buffer.ReadAfterAsync(notBefore, TimeSpan.FromSeconds(5), CancellationToken.None);
        buffer.Add("r");

        Assert.Equal("r", await read);
    }

    [Fact]
    public void DiscardPending_DropsEveryBufferedLine()
    {
        var buffer = new StampedLineBuffer();
        buffer.Add("o");
        buffer.Add("a");

        Assert.Equal(2, buffer.DiscardPending());
        Assert.Equal(0, buffer.DiscardPending());
    }

    [Fact]
    public async Task Run_PromptWaitsWithoutTimeout_AndCtrlCDeniesIt_MarketAuditQ3()
    {
        using var box = Box();
        var fake = new FakeModelBackend([
            ScriptedTurn.FromToolCalls([Call("run_command", new { command = "dotnet --version" })]),
            ScriptedTurn.FromText("done"),
        ]);
        using var cts = new CancellationTokenSource();
        var input = new TypedInput { OnPrompt = (_, _) => cts.CancelAfter(TimeSpan.FromMilliseconds(500)) };

        var code = await CliApp.RunAsync(["run", "t", "--repo", box.Repo], box.Host(input, () => fake, waitForApprovals: true), cts.Token)
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(ExitCodes.Cancelled, code);
        Assert.Equal(1, input.Reads);
        Assert.DoesNotContain("no answer in", box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_OutOfRootArgument_ShowsReasonAndOffersOnlyOnce_MarketAuditQ7()
    {
        using var box = Box();
        var fake = new FakeModelBackend([
            ScriptedTurn.FromToolCalls([Call("run_command", new { command = "dotnet --version ../x" })]),
            ScriptedTurn.FromText("done"),
        ]);
        var input = new TypedInput { OnPrompt = (_, type) => type("r") }; // "run" is not offered: deny

        var code = await CliApp.RunAsync(["run", "t", "--repo", box.Repo, "--mode", "full-auto"], box.Host(input, () => fake), CancellationToken.None);

        Assert.Equal(0, code);
        var err = box.Err.ToString();
        Assert.Contains("asked because `dotnet --version ../x`: argument `../x` resolves outside the workspace", err, StringComparison.Ordinal);
        Assert.Contains("[o] allow once  [d] deny", err, StringComparison.Ordinal);
        Assert.DoesNotContain("[r] allow for this run", err, StringComparison.Ordinal);
        Assert.True(ResultSeenBy(fake, 1).IsError, ResultSeenBy(fake, 1).Content);
    }

    [Fact]
    public async Task Run_HostSetupRequest_PrintsItOnStdoutAndExits10_Q2()
    {
        using var box = Box();
        var fake = new FakeModelBackend([
            ScriptedTurn.FromToolCalls([Call("request_host_setup", new
            {
                what = "a system library", why = "the tests link against it", origin = "test output: lib not found", commands = SetupCommands,
                scope = "machine", verify_command = "lib --version",
            })]),
        ]);

        var code = await CliApp.RunAsync(["run", "t", "--repo", box.Repo], box.Host(null, () => fake), CancellationToken.None);

        Assert.Equal(ExitCodes.HostSetupNeeded, code);
        var text = box.Out.ToString();
        Assert.Contains("what:    a system library", text, StringComparison.Ordinal);
        Assert.Contains("why:     the tests link against it", text, StringComparison.Ordinal);
        Assert.Contains("origin:  test output: lib not found", text, StringComparison.Ordinal);
        Assert.Contains("scope:   machine", text, StringComparison.Ordinal);
        Assert.Contains("    installer add lib", text, StringComparison.Ordinal);
        Assert.Contains("verify:  lib --version", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadAfterAsync_EndOfInput_IsNull()
    {
        var buffer = new StampedLineBuffer();
        buffer.Complete();

        Assert.Null(await buffer.ReadAfterAsync(Stopwatch.GetTimestamp(), TimeSpan.FromSeconds(5), CancellationToken.None));
    }
}
