using Kodemancer.Core.Agents;
using Kodemancer.Core.Agents.Guard;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Agents.Guard;

/// <summary>LTP-012..LTP-020 detectors.</summary>
public sealed class LoopGuardTests
{
    [Fact]
    public void Canonical_KeysInAnyOrder_SameSignature_LTP012()
    {
        Assert.Equal(
            CallSignature.Args("read_file", """{"b":1,"a":{"y":[1,{"q":2,"p":3}],"x":"s"}}"""),
            CallSignature.Args("read_file", """{ "a": {"x":"s","y":[1,{"p":3,"q":2}]}, "b": 1 }"""));
        Assert.Equal("not json", CallSignature.Canonical("not json"));
        Assert.Equal("{}", CallSignature.Canonical("  "));
    }

    [Theory]
    [InlineData("read_file", ToolKind.Explore)]
    [InlineData("search", ToolKind.Explore)]
    [InlineData("list_dir", ToolKind.Explore)]
    [InlineData("str_replace", ToolKind.Edit)]
    [InlineData("apply_patch", ToolKind.Edit)]
    [InlineData("write_file", ToolKind.Edit)]
    [InlineData("run_command", ToolKind.Act)]
    [InlineData("ask_architect", ToolKind.Other)]
    public void ToolKinds_Of_ClassifiesEveryBuiltTool_LTP013(string tool, ToolKind kind)
    {
        Assert.Equal(kind, ToolKinds.Of(tool));
    }

    [Fact]
    public void Observe_SameCallSameResult_NoteOnThirdStopOnFifth_LTP014()
    {
        var g = new LoopGuard();
        var verdicts = Enumerable.Range(1, 5).Select(i => g.Observe("run_command", """{"command":"x"}""", "same", false, i)).ToList();

        Assert.Empty(verdicts[1].Notes);
        Assert.Equal([LoopMessages.SameCallNote], verdicts[2].Notes);
        Assert.Null(verdicts[3].Stop);
        Assert.Equal(new ExhaustionReason.Repeated(), verdicts[4].Stop);
    }

    [Fact]
    public void Observe_DifferentResults_AreNotALoop_LTP014()
    {
        var g = new LoopGuard();
        var verdicts = Enumerable.Range(1, 8).Select(i => g.Observe("run_command", """{"command":"x"}""", "out " + i, false, i)).ToList();

        Assert.All(verdicts, v => Assert.Null(v.Stop));
        Assert.All(verdicts, v => Assert.Empty(v.Notes));
    }

    [Fact]
    public void Observe_SameReadArgsWithNewResults_NoteOnFourthStopOnSixth_LTP015()
    {
        var g = new LoopGuard();
        var verdicts = Enumerable.Range(1, 6).Select(i => g.Observe("read_file", """{"path":"a"}""", "v" + i, false, i)).ToList();

        Assert.Equal([LoopMessages.SameArgsNote], verdicts[3].Notes);
        Assert.Null(verdicts[4].Stop);
        Assert.Equal(new ExhaustionReason.Repeated(), verdicts[5].Stop);
    }

    [Fact]
    public void Observe_RereadAfterAnAction_IsNotArgsRepetition_LTP015()
    {
        var g = new LoopGuard();
        for (var i = 0; i < 10; i++)
        {
            Assert.Null(g.Observe("read_file", """{"path":"a"}""", "v" + i, false, i).Stop);
            Assert.Null(g.Observe("run_command", """{"command":"t"}""", "exit: " + i, false, i).Stop);
        }
    }

    [Fact]
    public void Observe_EditArgsCountForTheWholeSession_LTP015()
    {
        var g = new LoopGuard();
        ExhaustionReason? stop = null;
        for (var i = 1; i <= 6; i++)
        {
            g.Observe("run_command", """{"command":"t"}""", "exit: " + i, false, i);
            stop = g.Observe("write_file", """{"path":"a","content":"x"}""", "wrote " + i, false, i).Stop;
        }
        Assert.Equal(new ExhaustionReason.Repeated(), stop);
    }

    [Fact]
    public void Observe_CommandWithNewOutput_IsNotArgsRepetition_LTP015()
    {
        var g = new LoopGuard();
        Assert.All(Enumerable.Range(1, 9), i => Assert.Null(g.Observe("run_command", """{"command":"t"}""", "exit: " + i, false, i).Stop));
    }

    [Fact]
    public void Observe_ABAlternation_NoteAfterThreeCyclesThenWindowClears_LTP016()
    {
        var g = new LoopGuard();
        var notes = new List<IReadOnlyList<string>>();
        for (var i = 0; i < 3; i++)
        {
            notes.Add(g.Observe("read_file", """{"path":"a"}""", "A" + i, false, i).Notes);
            notes.Add(g.Observe("str_replace", """{"path":"a","old":"x","new":"y"}""", "B" + i, false, i).Notes);
        }

        Assert.All(notes.Take(5), n => Assert.DoesNotContain(LoopMessages.AlternationNote, n));
        Assert.Contains(LoopMessages.AlternationNote, notes[5]);
        Assert.DoesNotContain(LoopMessages.AlternationNote, g.Observe("read_file", """{"path":"a"}""", "A9", false, 9).Notes);
    }

    [Fact]
    public void Observe_TenExplorationsInARow_NoteWithoutStopping_LTP017()
    {
        var g = new LoopGuard();
        var verdicts = Enumerable.Range(1, 10).Select(i => g.Observe("read_file", $$"""{"path":"f{{i}}"}""", "x", false, i)).ToList();
        g.Observe("ask_architect", "{}", "a", false, 11); // Other neither counts nor resets

        Assert.All(verdicts.Take(9), v => Assert.Empty(v.Notes));
        Assert.Equal([LoopMessages.ExplorationNote], verdicts[9].Notes);
        Assert.Null(verdicts[9].Stop);
        Assert.False(g.ShouldStall(100, 100)); // not a repetition signal
    }

    [Fact]
    public void Observe_Denials_CountedByFlagNotText_LTP018()
    {
        var g = new LoopGuard();
        g.Observe("run_command", """{"command":"a"}""", "error: command not permitted: x", false, 1); // structural: no flag
        var verdicts = Enumerable.Range(1, 5).Select(i => g.Observe("run_command", $$"""{"command":"c{{i}}"}""", "denied " + i, true, i)).ToList();

        Assert.Equal(5, g.Denials);
        Assert.Equal([LoopMessages.DenialNote], verdicts[2].Notes);
        Assert.Equal(new ExhaustionReason.Denials(), verdicts[4].Stop);
    }

    [Fact]
    public void ShouldStall_SignalWithinTwentyStepsFromTwoThirds_LTP019()
    {
        var g = new LoopGuard();
        for (var i = 0; i < 3; i++)
        {
            g.Observe("run_command", """{"command":"x"}""", "same", false, 50); // note at step 50
        }

        Assert.False(g.ShouldStall(65, 100)); // before 2/3
        Assert.True(g.ShouldStall(67, 100));
        Assert.True(g.ShouldStall(70, 100));
        Assert.False(g.ShouldStall(71, 100)); // signal older than 20 steps
    }

    [Fact]
    public async Task RunAsync_RepetitionLateInSession_EndsStalled_LTP019()
    {
        var cmd = new ScriptedTool("run_command", _ => ToolOutput.Ok("exit: 0\nsame"), readOnly: false);
        using var h = new LoopHarness(cmd);
        // Same command 3 times (note at step 3, LTP-014), then distinct ones; 2/3 of 10 is step 7.
        var backend = new FakeModelBackend((_, i) => ScriptedTurn.FromToolCalls(
            [new FakeToolCall(null, "run_command", i < 3 ? """{"command":"x"}""" : $$"""{"command":"y{{i}}"}""")]));

        var result = await h.Run(backend, h.Options(AgentRole.Architect, 10));

        Assert.Equal(new LoopOutcome.Exhausted(new ExhaustionReason.Stalled()), result.Outcome);
        Assert.Equal(7, result.Steps);
    }

    [Fact]
    public async Task RunAsync_Notes_RideAtTheEndOfTheResult_LTP020()
    {
        var cmd = new ScriptedTool("run_command", _ => ToolOutput.Ok("exit: 0\nsame"), readOnly: false);
        using var h = new LoopHarness(cmd);
        var backend = LoopHarness.Forever("run_command", new { command = "x" });

        var result = await h.Run(backend, h.Options(AgentRole.Architect));

        var third = backend.Requests[3].Messages;
        Assert.Equal(2 + (3 * 2), third.Count); // system + briefing + 3 pairs: the note is no separate message
        Assert.Equal("exit: 0\nsame\n\n" + LoopMessages.SameCallNote, ((ToolResultPart)third[^1].Parts[0]).Content);
        Assert.Contains(h.Events, e => e is LoopEvent.GuardNote { Kind: "same_call" });
        Assert.Equal(new LoopOutcome.Exhausted(new ExhaustionReason.Repeated()), result.Outcome);
    }
}
