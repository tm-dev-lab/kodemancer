using Kodemancer.Core.Agents;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Agents;

/// <summary>LTP-006..LTP-010: cancellation, pairing, errors as data, id hygiene and the final check.</summary>
public sealed class AgentLoopDispatchTests : IDisposable
{
    private readonly ScriptedTool _cmd = new("run_command", a => ToolOutput.Ok("exit: 0\n" + a.GetRawText()), readOnly: false);
    private readonly LoopHarness _h;

    public AgentLoopDispatchTests() => _h = new LoopHarness(_cmd);

    public void Dispose() => _h.Dispose();

    private static FakeToolCall Cmd(string? id, string command) => new(id, "run_command", $$"""{"command":"{{command}}"}""");

    [Fact]
    public async Task RunAsync_ParallelCalls_OneResultPerCallInOrder_LTP007()
    {
        var backend = FakeScript.Create().ToolCalls(Cmd("a", "x"), Cmd("b", "y"), Cmd("c", "z")).Text("done").Build();

        await _h.Run(backend);

        var second = backend.Requests[1].Messages;
        Assert.Equal(["a", "b", "c"], second.Skip(3).Select(m => ((ToolResultPart)m.Parts[0]).CallId));
        Assert.All(second.Skip(3), m => Assert.Equal(MessageRole.Tool, m.Role));
    }

    [Fact]
    public async Task RunAsync_UnknownToolAndInvalidJson_AreReportedAsResults_LTP008()
    {
        var backend = FakeScript.Create()
            .ToolCalls(new FakeToolCall("u", "no_such_tool", "{}"), new FakeToolCall("j", "run_command", "{not json"), new FakeToolCall("w", "read_file", "  "))
            .Text("done").Build();

        var result = await _h.Run(backend);

        Assert.IsType<LoopOutcome.Final>(result.Outcome);
        var results = LoopHarness.Results(backend.Requests[1].Messages);
        Assert.Equal("error: unknown tool `no_such_tool`", results["u"].Content);
        Assert.StartsWith("error: invalid arguments (JSON)", results["j"].Content, StringComparison.Ordinal);
        Assert.Equal("error: field `path` (string) is required", results["w"].Content); // blank arguments read as {}
        Assert.True(results["u"].IsError);
    }

    [Fact]
    public async Task RunAsync_ToolNotInRoleMatrix_IsNotPermitted_LTP039()
    {
        var backend = FakeScript.Create().ToolCall("write_file", new { path = "a.txt", content = "x" }).Text("done").Build();

        await _h.Run(backend, _h.Options(AgentRole.Reviewer));

        Assert.DoesNotContain(backend.Requests[0].Tools, t => t.Name == "write_file");
        Assert.Contains("not permitted", LoopHarness.Results(backend.Requests[1].Messages).Single().Value.Content, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_h.Root, "a.txt")));
    }

    [Fact]
    public async Task RunAsync_EmptyIds_GetMonotonicSyntheticIds_LTP009()
    {
        ModelResponse[] turns =
        [
            Response(new ToolCallPart(" ", "run_command", """{"command":"a"}"""), new ToolCallPart("", "run_command", """{"command":"b"}""")),
            Response(new ToolCallPart("", "run_command", """{"command":"c"}""")),
            new(ChatMessage.Assistant("done"), StopReason.EndTurn, null),
        ];
        var backend = new RawBackend((_, i) => turns[i]);

        var result = await _h.Run(backend);

        var ids = result.History.SelectMany(m => m.ToolCalls).Select(c => c.Id).ToList();
        Assert.Equal(["km-synth-1", "km-synth-2", "km-synth-3"], ids);
        Assert.Equal(ids, LoopHarness.Results(result.History).Keys);
    }

    [Fact]
    public async Task RunAsync_DuplicateIdAgainstHistory_IsProtocolViolationBeforeAnyTool_LTP009()
    {
        var backend = FakeScript.Create().ToolCalls(Cmd("same", "a")).ToolCalls(Cmd("same", "b")).Text("done").Build();

        var result = await _h.Run(backend);

        Assert.Equal(new LoopOutcome.ProtocolViolation("duplicate_tool_call_id"), result.Outcome);
        Assert.Equal("port_error", result.Outcome.StopCode);
        Assert.Equal(1, _cmd.Calls);
    }

    [Fact]
    public async Task RunAsync_CancelledBeforeStart_MakesNoCall_LTP006()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var backend = FakeScript.Create().Text("done").Build();

        var result = await _h.Run(backend, ct: cts.Token);

        Assert.IsType<LoopOutcome.Cancelled>(result.Outcome);
        Assert.Equal(0, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_StopBetweenCalls_PairsEveryCallAndEndsCancelled_LTP006_LTP007()
    {
        using var cts = new CancellationTokenSource();
        var stopper = new ScriptedTool("submit_result", _ =>
        {
            cts.Cancel();
            return ToolOutput.Ok("answer");
        });
        using var h = new LoopHarness(stopper, _cmd);
        var backend = FakeScript.Create()
            .ToolCalls(new FakeToolCall("s", "submit_result", "{}"), Cmd("c", "never")).Text("done").Build();

        var result = await h.Run(backend, ct: cts.Token);

        Assert.IsType<LoopOutcome.Cancelled>(result.Outcome);
        var results = LoopHarness.Results(result.History);
        Assert.Equal("answer", results["s"].Content);
        Assert.Equal(LoopMessages.NotExecuted, results["c"].Content);
        Assert.Equal(0, _cmd.Calls);
    }

    [Fact]
    public async Task RunAsync_StopReleasingAnApproval_IsNotCountedAsDenial_LTP006()
    {
        using var cts = new CancellationTokenSource();
        var denied = new ScriptedTool("run_command", _ =>
        {
            cts.Cancel(); // the Stop released a pending approval, which came back as a denial
            return ToolOutput.Denied("command not permitted: denied");
        }, readOnly: false);
        using var h = new LoopHarness(denied);
        var backend = LoopHarness.Forever("run_command", new { command = "x" });

        var result = await h.Run(backend, ct: cts.Token);

        Assert.IsType<LoopOutcome.Cancelled>(result.Outcome);
        Assert.DoesNotContain(h.Events, e => e is LoopEvent.GuardNote);
    }

    [Fact]
    public async Task RunAsync_DeniedCommands_NoteOnThirdStopOnFifth_LTP018()
    {
        var n = 0;
        var denied = new ScriptedTool("run_command", _ => ToolOutput.Denied("command not permitted: n" + n++), readOnly: false);
        using var h = new LoopHarness(denied);
        var backend = new FakeModelBackend((_, i) => ScriptedTurn.FromToolCalls([new FakeToolCall(null, "run_command", $$"""{"command":"c{{i}}"}""")]));

        var result = await h.Run(backend, h.Options(AgentRole.Architect));

        Assert.Equal(new LoopOutcome.Exhausted(new ExhaustionReason.Denials()), result.Outcome);
        Assert.Equal(5, denied.Calls);
        var third = LoopHarness.Results(result.History).Values.ElementAt(2).Content;
        Assert.EndsWith("\n\n" + LoopMessages.DenialNote, third, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_RepeatedSameCall_StopsMidResponseAndSkipsTheRest_LTP007_LTP014()
    {
        var backend = FakeScript.Create()
            .ToolCalls(Cmd(null, "same"), Cmd(null, "same"), Cmd(null, "same"), Cmd(null, "same"), Cmd(null, "same"), Cmd(null, "other"))
            .Text("done").Build();

        var result = await _h.Run(backend, _h.Options(AgentRole.Architect));

        Assert.Equal(new LoopOutcome.Exhausted(new ExhaustionReason.Repeated()), result.Outcome);
        Assert.Equal("repeated", result.Outcome.StopCode);
        Assert.Equal(5, _cmd.Calls);
        var results = LoopHarness.Results(result.History).Values.ToList();
        Assert.Equal(6, results.Count);
        Assert.Equal(LoopMessages.NotExecuted, results[5].Content);
        Assert.EndsWith(LoopMessages.SameCallNote, results[2].Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_FinalCheckGaps_AsksAgainAtMostTwice_LTP010()
    {
        var checks = 0;
        var options = _h.Options() with
        {
            FinalCheck = new DelegateFinalCheck(input =>
            {
                checks++;
                return input.CommandsRun == 0 ? ["no command was run in the session"] : [];
            }),
        };
        var backend = new FakeModelBackend((_, _) => ScriptedTurn.FromText("done"));

        var result = await _h.Run(backend, options);

        Assert.Equal(3, backend.TurnsPlayed);
        Assert.Equal(2, checks);
        Assert.IsType<LoopOutcome.Final>(result.Outcome);
        Assert.Equal("Before finishing: no command was run in the session. If it does not apply, explain why.", backend.Requests[1].Messages[^1].Text);
    }

    [Fact]
    public async Task RunAsync_FinalCheckSatisfied_AcceptsAnswer_LTP010()
    {
        var options = _h.Options() with
        {
            FinalCheck = new DelegateFinalCheck(input => input.CommandsRun == 0 ? ["run the tests"] : []),
        };
        var backend = FakeScript.Create().Text("done?").ToolCall("run_command", new { command = "test" }).Text("done").Build();

        var result = await _h.Run(backend, options);

        Assert.Equal(new LoopOutcome.Final("done"), result.Outcome);
        Assert.Equal(1, result.CommandsRun);
    }

    [Fact]
    public async Task RunAsync_ReviewerFinalAnswer_SkipsFinalCheck_LTP010()
    {
        var options = _h.Options(AgentRole.Reviewer) with { FinalCheck = new DelegateFinalCheck(_ => ["gap"]) };
        var backend = FakeScript.Create().Text("{}").Build();

        var result = await _h.Run(backend, options);

        Assert.IsType<LoopOutcome.Final>(result.Outcome);
        Assert.Equal(1, backend.TurnsPlayed);
    }

    private static ModelResponse Response(params ToolCallPart[] calls) =>
        new(new ChatMessage(MessageRole.Assistant, calls), StopReason.ToolCalls, FakeScript.DefaultUsage);
}
