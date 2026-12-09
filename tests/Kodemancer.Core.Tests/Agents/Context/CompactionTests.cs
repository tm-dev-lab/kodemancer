using System.Text.Json;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Agents.Context;

/// <summary>LTP-022..LTP-028: estimate, micro-compaction, notes, cost, reasoning release and trim.</summary>
public sealed class CompactionTests
{
    private static readonly ContextPolicy Policy = new();

    private static ChatMessage Call(string id, string tool, object args) =>
        new(MessageRole.Assistant, [new ToolCallPart(id, tool, JsonSerializer.Serialize(args))]);

    private static ChatMessage Result(string id, string content) => ChatMessage.ToolResult(id, content);

    /// <summary>Head, then <paramref name="pairs"/> read pairs with big outputs, then one unseen pair.</summary>
    private static List<ChatMessage> History(int pairs, int bytes = 4000, string tool = "read_file")
    {
        var h = new List<ChatMessage> { ChatMessage.System("sys"), ChatMessage.User("brief") };
        for (var i = 0; i < pairs; i++)
        {
            h.Add(Call("c" + i, tool, new { path = $"f{i}.txt" }));
            h.Add(Result("c" + i, new string('x', bytes)));
        }
        h.Add(Call("last", tool, new { path = "unseen.txt" }));
        h.Add(Result("last", new string('u', bytes)));
        return h;
    }

    [Fact]
    public void Estimate_WithoutUsage_IsBytesOverFour_LTP022()
    {
        Assert.Equal(250, new TokenEstimator().Estimate(1000));
    }

    [Fact]
    public void Estimate_AnchoredOnUsage_AddsAndRemovesBytesOverFour_LTP022()
    {
        var e = new TokenEstimator();
        e.Anchor(5000, 8000);

        Assert.Equal(5000 + 250, e.Estimate(9000));
        Assert.Equal(5000 - 500, e.Estimate(6000));
    }

    [Fact]
    public void GrowthPerCall_UsesUpToFourSamplesBetweenAnchorsWithoutReshape_LTP022()
    {
        var e = new TokenEstimator();
        e.Anchor(1000, 0);
        e.Anchor(1100, 0);
        e.Reshaped();
        e.Anchor(500, 0); // after a reshape: no sample
        foreach (var t in new uint[] { 600, 700, 800, 900, 1300 })
        {
            e.Anchor(t, 0);
        }

        Assert.Equal((100 + 100 + 100 + 400) / 4.0, e.GrowthPerCall);
    }

    [Fact]
    public void Compact_KeepsRecentPerToolAndTheUnseenBatch_LTP023_LTP024()
    {
        var h = History(8);

        var plan = MicroCompactor.Compact(h, Policy, b => b / 4, 0)!;

        var results = plan.History.Where(m => m.Role == MessageRole.Tool).Select(m => ((ToolResultPart)m.Parts[0]).Content).ToList();
        Assert.All(results.Take(3), r => Assert.EndsWith(CompactionNote.OmittedSuffix, r, StringComparison.Ordinal));
        Assert.All(results.Skip(3), r => Assert.Equal(4000, r.Length)); // 5 recent + the unseen batch
        Assert.Equal(h.Count, plan.History.Count);
        Assert.Equal(3, plan.Items);
        Assert.Equal(3, plan.FirstChanged);
        Assert.Equal(h.Take(2), plan.History.Take(2));
    }

    [Fact]
    public void Compact_StopsAtTheLowWatermark_LTP023()
    {
        var h = History(12);
        var before = HistoryBytes.Of(h) / 4;

        var plan = MicroCompactor.Compact(h, Policy, b => b / 4, before - 1500)!;

        Assert.Equal(2, plan.Items); // each item removes ~1000 tokens: two reach the target
    }

    [Fact]
    public void Compact_LargeArgumentsOfSuccessfulCalls_BecomeMarkersAndStayJson_LTP023()
    {
        var big = new string('y', 3000);
        var h = new List<ChatMessage>
        {
            ChatMessage.System("s"), ChatMessage.User("b"),
            Call("ok", "write_file", new { path = "a.py", content = big, meta = new { inner = big } }), Result("ok", "wrote a.py"),
            Call("bad", "write_file", new { path = "b.py", content = big }), Result("bad", "error: disk full"),
            Call("last", "read_file", new { path = "a.py" }), Result("last", "x"),
        };

        var plan = MicroCompactor.Compact(h, Policy with { KeepRecentPerTool = 0 }, b => b / 4, 0)!;

        using var doc = JsonDocument.Parse(plan.History[2].ToolCalls[0].ArgumentsJson);
        Assert.Equal("a.py", doc.RootElement.GetProperty("path").GetString());
        Assert.StartsWith("[value omitted from history: 1 lines, 3000 bytes", doc.RootElement.GetProperty("content").GetString(), StringComparison.Ordinal);
        Assert.StartsWith("[value omitted", doc.RootElement.GetProperty("meta").GetProperty("inner").GetString(), StringComparison.Ordinal);
        Assert.Equal(h[4], plan.History[4]); // LTP-024: failed call arguments stay
        Assert.Equal("ok", plan.History[3].Parts.OfType<ToolResultPart>().Single().CallId); // pairs intact
    }

    [Fact]
    public void Compact_ExistingNotes_AreNotCompactedAgain_LTP024()
    {
        var note = CompactionNote.For("read_file", """{"path":"a"}""", new string('x', 5000));
        var h = new List<ChatMessage>
        {
            ChatMessage.System("s"), ChatMessage.User("b"),
            Call("n", "read_file", new { path = "a" }), Result("n", note),
            Call("last", "read_file", new { path = "b" }), Result("last", "x"),
        };

        Assert.Null(MicroCompactor.Compact(h, Policy with { KeepRecentPerTool = 0, LargeItemBytes = 10 }, b => b / 4, 0));
    }

    [Fact]
    public void Note_ReadFile_IndexesRangeOrLineCount_LTP025()
    {
        Assert.Equal("read_file a.cs → lines 1 to 40 of 900" + CompactionNote.OmittedSuffix,
            CompactionNote.For("read_file", """{"path":"a.cs","start_line":1}""", "lines 1 to 40 of 900\nbody"));
        Assert.Equal("read_file a.cs → 3 lines" + CompactionNote.OmittedSuffix,
            CompactionNote.For("read_file", """{"path":"a.cs"}""", "a\nb\nc\n"));
    }

    [Fact]
    public void Note_RunCommand_SkipsHarnessLinesForTheLastLine_LTP025()
    {
        var output = "exit: 1\nFAILED test_x\nreal last line\n[ran for 200 s, near the limit of 300 s; avoid repeating it without need]";

        var note = CompactionNote.For("run_command", """{"command":"dotnet test"}""", output);

        Assert.Equal("run_command `dotnet test` → exit 1, last line: real last line" + CompactionNote.OmittedSuffix, note);
    }

    [Fact]
    public void Note_TimeoutFormat_ReadsTheTimeoutHeader_LTP025()
    {
        var output = "exit: timeout (300 s)\npartial\n" + Kodemancer.Core.Tools.Commands.CommandOutputFormatter.TimeoutGuidance;

        Assert.StartsWith("run_command `srv` → exit timeout (300 s), last line: partial", CompactionNote.For("run_command", """{"command":"srv"}""", output), StringComparison.Ordinal);
    }

    [Fact]
    public void Note_Search_CountsMatchesFilesAndLimit_LTP025()
    {
        var output = "a.cs:1: x\na.cs:9: x\nb.cs:2: x\n[limit of 3 results reached]\n[per file: a.cs: 2, b.cs: 1]";

        Assert.Equal("search `x` → 3 matches in 2 files (limit reached)" + CompactionNote.OmittedSuffix,
            CompactionNote.For("search", """{"pattern":"x"}""", output));
    }

    [Fact]
    public void Note_IsCutToLimit_FallsBackWithoutPair_AndKeepsStoredPath_LTP025()
    {
        var longCmd = new string('c', 500);
        var stored = "head\n[output cut: 10 of 99 bytes omitted here; the full output (99 bytes, 5 lines) is at .kodemancer-outputs/s/1.txt and can be read by line ranges]\ntail";

        var cut = CompactionNote.For("ask_architect", JsonSerializer.Serialize(new { question = longCmd[..60], path = longCmd }), "out");
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(cut) <= CompactionNote.MaxIndexBytes + CompactionNote.OmittedSuffix.Length);
        Assert.Equal("[old output omitted (3 bytes)]" + CompactionNote.OmittedSuffix, CompactionNote.For(null, null, "abc"));
        Assert.EndsWith(" (output omitted; the full text is at .kodemancer-outputs/s/1.txt)", CompactionNote.For("run_command", """{"command":"t"}""", "exit: 0\n" + stored), StringComparison.Ordinal);
        Assert.True(CompactionNote.IsNote(CompactionNote.For("run_command", """{"command":"t"}""", "exit: 0\n" + stored)));
    }

    [Fact]
    public void Pays_PricedCompaction_OnlyWhenItPays_LTP026()
    {
        var prices = new CachePrices(0.3m, 3.75m);

        Assert.True(CompactionCost.Pays(removed: 10_000, invalidated: 2_000, horizon: 10, prices, coldCache: false));
        Assert.False(CompactionCost.Pays(removed: 1_000, invalidated: 40_000, horizon: 3, prices, coldCache: false));
        Assert.True(CompactionCost.Pays(removed: 1, invalidated: 40_000, horizon: 0, prices, coldCache: true));
        Assert.False(CompactionCost.Pays(removed: 0, invalidated: 0, horizon: 10, prices, coldCache: true));
    }

    [Fact]
    public void Horizon_NeverExceedsPaceOrRemainingSteps_LTP026()
    {
        Assert.Equal(1, CompactionCost.Horizon(stepsRemaining: 100, callsMade: 0, estimate: 0, summaryThreshold: 48_000, growthPerCall: null));
        Assert.Equal(5, CompactionCost.Horizon(5, 50, 0, 48_000, null));
        Assert.Equal(4, CompactionCost.Horizon(100, 50, 44_000, 48_000, 1_000));
    }

    [Fact]
    public void Release_DropsReasoningAfterChangeButHoldsPendingTurn_LTP027()
    {
        var item = new OpaqueProviderItem(ProtocolFamily.AnthropicMessages, """{"type":"thinking","signature":"s"}""");
        var h = new List<ChatMessage>
        {
            ChatMessage.System("s"), ChatMessage.User("b"),
            new(MessageRole.Assistant, [item, new ToolCallPart("1", "read_file", "{}")]), Result("1", "r"),
            new(MessageRole.Assistant, [item, new ToolCallPart("2", "read_file", "{}")]), Result("2", "r"),
            new(MessageRole.Assistant, [item, new ToolCallPart("3", "read_file", "{}")]), Result("3", "r"),
        };

        var held = ReasoningRelease.Apply(h, 3);

        Assert.Single(h[2].ProviderItems); // before the change point
        Assert.Empty(h[4].ProviderItems);
        Assert.Single(h[6].ProviderItems);
        Assert.Equal(6, held);
    }

    [Fact]
    public void Release_TrailingTextTurn_LosesReasoningAtOnce_LTP027()
    {
        var item = new OpaqueProviderItem(ProtocolFamily.OpenAIResponses, """{"type":"reasoning"}""");
        var h = new List<ChatMessage> { ChatMessage.System("s"), ChatMessage.User("b"), new(MessageRole.Assistant, [item, new TextPart("done")]) };

        Assert.Null(ReasoningRelease.Apply(h, 0));
        Assert.Empty(h[2].ProviderItems);
    }

    [Fact]
    public void Trim_KeepsHeadAndRecentWithoutOrphanTools_LTP028()
    {
        var h = new List<ChatMessage> { ChatMessage.System("s1"), ChatMessage.System("s2"), ChatMessage.User("brief") };
        for (var i = 0; i < 200; i++)
        {
            h.Add(Call("c" + i, "read_file", new { path = "p" }));
            h.Add(Result("c" + i, "r"));
        }

        var (trimmed, dropped) = HistoryTrimmer.Trim(h, Policy)!.Value;

        Assert.Equal(h.Take(3), trimmed.Take(3));
        Assert.True(HistoryTrimmer.IsTrimNote(trimmed[3]));
        Assert.Equal(MessageRole.Assistant, trimmed[4].Role);
        Assert.Equal(h[^1], trimmed[^1]);
        Assert.Equal(200, trimmed.Count - 4);
        Assert.Equal(h.Count + 1 - trimmed.Count, dropped);
        Assert.Null(HistoryTrimmer.Trim(trimmed, Policy));
    }

    [Fact]
    public void Trim_CutLandingOnToolResults_MovesForward_LTP028()
    {
        var h = new List<ChatMessage> { ChatMessage.System("s"), ChatMessage.User("brief") };
        for (var i = 0; i < 110; i++)
        {
            h.Add(new ChatMessage(MessageRole.Assistant, [new ToolCallPart("a" + i, "read_file", "{}"), new ToolCallPart("b" + i, "read_file", "{}")]));
            h.Add(Result("a" + i, "r"));
            h.Add(Result("b" + i, "r"));
        }

        var (trimmed, _) = HistoryTrimmer.Trim(h, Policy)!.Value;

        Assert.Equal(MessageRole.Assistant, trimmed[3].Role);
        var calls = trimmed.SelectMany(m => m.ToolCalls).Select(c => c.Id).ToHashSet();
        Assert.All(trimmed.SelectMany(m => m.Parts.OfType<ToolResultPart>()), r => Assert.Contains(r.CallId, calls));
    }
}
