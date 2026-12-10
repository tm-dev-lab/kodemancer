using Kodemancer.Core.Agents;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Agents.Guard;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Agents;

/// <summary>M1-17 (market audit Q6, BLUEPRINT principle 2): each Nants-only extra switched off removes exactly its behavior.</summary>
public sealed class LoopExtrasTests : IDisposable
{
    private readonly LoopHarness _h = new();

    public void Dispose() => _h.Dispose();

    [Fact]
    public void Defaults_AllExtrasOn()
    {
        Assert.Equal(LoopExtras.AllOn, _h.Options().Extras);
        Assert.Empty(LoopExtras.AllOn.OffNames());
    }

    [Fact]
    public void Without_EachName_TurnsOffOnlyThatOne()
    {
        foreach (var name in LoopExtras.Names)
        {
            Assert.Equal([name], LoopExtras.AllOn.Without(name)!.OffNames());
        }
        Assert.Null(LoopExtras.AllOn.Without("same-call"));
    }

    private static List<IReadOnlyList<string>> Alternate(LoopGuard g)
    {
        var notes = new List<IReadOnlyList<string>>();
        for (var i = 0; i < 3; i++)
        {
            notes.Add(g.Observe("read_file", """{"path":"a"}""", "A" + i, false, i).Notes);
            notes.Add(g.Observe("str_replace", """{"path":"a","old":"x","new":"y"}""", "B" + i, false, i).Notes);
        }
        return notes;
    }

    [Fact]
    public void AlternationOff_NoAlternationNote_LTP016()
    {
        Assert.Contains(LoopMessages.AlternationNote, Alternate(new LoopGuard())[5]);
        Assert.All(Alternate(new LoopGuard(alternation: false)), n => Assert.DoesNotContain(LoopMessages.AlternationNote, n));
    }

    [Fact]
    public void ExploreStreakOff_NoExplorationNote_SameArgsStillCounted_LTP017_LTP015()
    {
        var g = new LoopGuard(exploreStreak: false);
        var verdicts = Enumerable.Range(1, 12).Select(i => g.Observe("read_file", $$"""{"path":"f{{i}}"}""", "x", false, i)).ToList();
        Assert.All(verdicts, v => Assert.Empty(v.Notes));
        // The same-args detector is not an extra: it still notes and stops.
        var same = Enumerable.Range(1, 6).Select(i => g.Observe("read_file", """{"path":"z"}""", "r" + i, false, 20 + i)).ToList();
        Assert.Contains(LoopMessages.SameArgsNote, same[3].Notes);
        Assert.Equal(new ExhaustionReason.Repeated(), same[5].Stop);
    }

    [Fact]
    public async Task LateStallOff_RunsOnToTheCeiling_LTP019()
    {
        var cmd = new ScriptedTool("run_command", _ => ToolOutput.Ok("exit: 0\nsame"), readOnly: false);
        using var h = new LoopHarness(cmd);
        var backend = new FakeModelBackend((_, i) => ScriptedTurn.FromToolCalls(
            [new FakeToolCall(null, "run_command", i < 3 ? """{"command":"x"}""" : $$"""{"command":"y{{i}}"}""")]));

        var result = await h.Run(backend, h.Options(AgentRole.Architect, 10) with { Extras = new LoopExtras(LateStall: false) });

        Assert.Equal(new LoopOutcome.Exhausted(new ExhaustionReason.Steps(10)), result.Outcome);
    }

    [Fact]
    public async Task RereadCacheOff_UnchangedRereadIsAFullRead_LTP029()
    {
        _h.Write("a.txt", "alpha\n");
        var backend = FakeScript.Create()
            .ToolCall("read_file", new { path = "a.txt" })
            .ToolCall("read_file", new { path = "a.txt" })
            .Text("done").Build();

        var result = await _h.Run(backend, _h.Options() with { Extras = new LoopExtras(RereadCache: false) });

        var reads = LoopHarness.Results(result.History).Values.Select(r => r.Content).ToList();
        Assert.Equal(["alpha\n", "alpha\n"], reads);
        Assert.DoesNotContain(RereadCache.Marker("a.txt"), reads);
    }

    [Fact]
    public async Task FinalCheckOff_AcceptsFirstAnswer_LTP010()
    {
        var checks = 0;
        var options = _h.Options() with
        {
            FinalCheck = new DelegateFinalCheck(_ =>
            {
                checks++;
                return ["gap"];
            }),
            Extras = new LoopExtras(FinalCheck: false),
        };
        var backend = new FakeModelBackend((_, _) => ScriptedTurn.FromText("done"));

        var result = await _h.Run(backend, options);

        Assert.Equal(1, backend.TurnsPlayed);
        Assert.Equal(0, checks);
        Assert.Equal(new LoopOutcome.Final("done"), result.Outcome);
    }

    [Fact]
    public async Task ReminderOff_NoReminderEvery25Steps_PostCompactionReminderStays_LTP021()
    {
        for (var i = 0; i < 30; i++)
        {
            _h.Write($"f{i}.txt", $"file {i}\n" + new string('x', 3000));
        }
        static Usage UsageFor(ModelRequest r) => new((uint)(HistoryBytes.Of(r.Messages) / 4) + 300, 20, 0, 0, null);
        var backend = new FakeModelBackend((r, i) => i < 30
            ? ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", $$"""{"path":"f{{i}}.txt"}""")], UsageFor(r))
            : ScriptedTurn.FromText("done", UsageFor(r)));
        var options = _h.Options(maxSteps: 100) with
        {
            Context = new ContextPolicy { CompactAtTokens = 6_000, CompactLowWatermarkTokens = 3_000 },
            Reminder = new DeveloperReminder("criteria"),
            Extras = new LoopExtras(Reminder: false),
        };

        await _h.Run(backend, options);

        // LTP-021 (a) is the extra: no reminder at step 25.
        Assert.DoesNotContain(_h.Events, e => e is LoopEvent.ReminderAdded { Step: 25 });
        // LTP-021 (b) is not: every reminder comes right after a compaction, and there is at least one.
        Assert.Contains(_h.Events, e => e is LoopEvent.Compacted);
        var reminders = _h.Events.Select((e, k) => (e, k)).Where(x => x.e is LoopEvent.ReminderAdded).ToList();
        Assert.NotEmpty(reminders);
        Assert.All(reminders, x => Assert.IsType<LoopEvent.Compacted>(_h.Events[x.k - 1]));
    }
}
