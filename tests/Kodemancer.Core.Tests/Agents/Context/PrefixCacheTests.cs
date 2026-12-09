using System.Text;
using System.Text.Json;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Agents.Context;

/// <summary>
/// LTP-030 as a tested invariant: the bytes of request n+1 up to the end of request n are request n,
/// except at declared <see cref="LoopEvent.PrefixChanged"/> points, where they match up to the first
/// changed message. The tool list, model and cache key never change in a session.
/// </summary>
public sealed class PrefixCacheTests : IDisposable
{
    private readonly LoopHarness _h = new();

    public void Dispose() => _h.Dispose();

    /// <summary>Usage that tracks the request size, like a real provider (LTP-022 anchors on it).</summary>
    private static Usage UsageFor(ModelRequest r) => new((uint)(HistoryBytes.Of(r.Messages) / 4) + 300, 20, 0, 0, null);

    /// <summary>Reads distinct 3 KB files for <paramref name="reads"/> turns, then answers.</summary>
    private static FakeModelBackend Reader(int reads) => new((r, i) => i < reads
        ? ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", $$"""{"path":"f{{i}}.txt"}""")], UsageFor(r))
        : ScriptedTurn.FromText("done", UsageFor(r)));

    private void Seed(int files)
    {
        for (var i = 0; i < files; i++)
        {
            _h.Write($"f{i}.txt", $"file {i}\n" + new string('x', 3000));
        }
    }

    [Fact]
    public async Task RunAsync_EveryRequestStartsWithThePreviousExceptAtDeclaredPoints_LTP030()
    {
        Seed(40);
        var backend = Reader(40);
        var tagged = new List<(int AfterRequest, LoopEvent Event)>();
        var options = _h.Options() with
        {
            SessionId = "developer:T01:1",
            Context = new ContextPolicy { CompactAtTokens = 6_000, CompactLowWatermarkTokens = 3_000 },
            Reminder = new DeveloperReminder("1. read every file"),
            OnEvent = e => tagged.Add((backend.TurnsPlayed, e)),
        };

        var result = await _h.Run(backend, options);

        Assert.IsType<LoopOutcome.Final>(result.Outcome);
        Assert.Contains(tagged, t => t.Event is LoopEvent.Compacted);
        var requests = backend.Requests;
        var stable = 0;
        for (var k = 1; k < requests.Count; k++)
        {
            var (a, b) = (requests[k - 1], requests[k]);
            Assert.Equal(Header(a), Header(b));
            var declared = tagged.Where(t => t.AfterRequest == k).Select(t => t.Event).OfType<LoopEvent.PrefixChanged>().ToList();
            var keep = declared.Count == 0 ? a.Messages.Count : declared.Min(d => d.FirstChangedIndex);
            Assert.True(b.Messages.Count >= keep, $"request {k} shrank below its prefix");
            Assert.Equal(Bytes(a, keep), Bytes(b, keep));
            stable += declared.Count == 0 ? 1 : 0;
        }
        Assert.True(stable > requests.Count / 2, "most steps must keep the whole previous request");
    }

    [Fact]
    public async Task RunAsync_DeclaredPoints_AreTheOnlyChanges_ReminderAndWarningGoAtTheEnd_LTP030()
    {
        var backend = new FakeModelBackend((_, i) => i < 29
            ? ScriptedTurn.FromToolCalls([new FakeToolCall(null, "list_dir", $$"""{"path":"d{{i}}"}""")])
            : ScriptedTurn.FromText("done"));
        var options = _h.Options(maxSteps: 30) with { Reminder = new DeveloperReminder("criteria") };

        await _h.Run(backend, options);

        Assert.Contains(_h.Events, e => e is LoopEvent.ReminderAdded);
        Assert.Contains(_h.Events, e => e is LoopEvent.NearLimitWarned);
        Assert.DoesNotContain(_h.Events, e => e is LoopEvent.PrefixChanged); // small context: nothing reshaped
        for (var k = 1; k < backend.Requests.Count; k++)
        {
            var (a, b) = (backend.Requests[k - 1], backend.Requests[k]);
            Assert.Equal(Bytes(a, a.Messages.Count), Bytes(b, a.Messages.Count));
        }
    }

    [Fact]
    public void For_CacheKeyShape_HashesProjectAndOpening_LTP030()
    {
        var opening = LoopHarness.Opening("Task A");

        var key = PromptCacheKey.For("/repo", "developer:T01:1", opening);
        var other = PromptCacheKey.For("/repo", "developer:T01:1", LoopHarness.Opening("Task B"));
        var longKey = PromptCacheKey.For("/repo", new string('s', 80), opening);

        Assert.Matches("^km-[0-9a-f]{12}-developer:T01:1-[0-9a-f]{8}$", key);
        Assert.NotEqual(key, other);
        Assert.True(longKey.Length <= PromptCacheKey.MaxLength);
        Assert.Matches("^km-[0-9a-f]{12}-[0-9a-f]{16}-[0-9a-f]{8}$", longKey);
    }

    [Fact]
    public async Task RunAsync_RequestsCarryOneCacheKeyAndToolList_LTP030()
    {
        Seed(3);
        var backend = Reader(3);

        await _h.Run(backend, _h.Options() with { SessionId = "developer:T02:1" });

        var keys = backend.Requests.Select(r => r.CacheKey).Distinct().ToList();
        Assert.Single(keys);
        Assert.Equal(PromptCacheKey.For(_h.Context.Sandbox.Root, "developer:T02:1", LoopHarness.Opening()), keys[0]);
        Assert.Single(backend.Requests.Select(r => r.Tools).Distinct());
    }

    [Fact]
    public async Task RunAsync_CompactionWithKnownPrices_RefusedWhenItDoesNotPay_LTP026()
    {
        Seed(20);
        var warm = new FakeModelBackend((r, i) =>
        {
            var u = UsageFor(r) with { CachedTokens = UsageFor(r).PromptTokens - 100 };
            return i < 20
                ? ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", $$"""{"path":"f{{i}}.txt"}""")], u)
                : ScriptedTurn.FromText("done", u);
        });
        var options = _h.Options() with
        {
            Context = new ContextPolicy { CompactAtTokens = 6_000, CompactLowWatermarkTokens = 3_000 },
            CachePrices = new CachePrices(0.01m, 100m), // cache writes far dearer than reads: never pays
        };

        await _h.Run(warm, options);

        Assert.Contains(_h.Events, e => e is LoopEvent.CompactionRefused { Reason: "cost" });
        Assert.DoesNotContain(_h.Events, e => e is LoopEvent.Compacted);
    }

    [Fact]
    public async Task RunAsync_UnchangedReread_BecomesMarkerAndWriteInvalidatesIt_LTP029()
    {
        _h.Write("a.txt", "alpha\n");
        var backend = FakeScript.Create()
            .ToolCall("read_file", new { path = "a.txt" })
            .ToolCall("read_file", new { path = "./a.txt" })
            .ToolCall("write_file", new { path = "a.txt", content = "alpha\n" })
            .ToolCall("read_file", new { path = "a.txt" })
            .ToolCall("read_file", new { path = "a.txt", start_line = 1 })
            .Text("done").Build();

        var result = await _h.Run(backend);

        var reads = LoopHarness.Results(result.History).Values.Select(r => r.Content).ToList();
        Assert.Equal("alpha\n", reads[0]);
        Assert.Equal(RereadCache.Marker("a.txt"), reads[1]);
        Assert.Equal("alpha\n", reads[3]); // the write invalidated the entry
        Assert.StartsWith("lines 1 to 1 of 1", reads[4], StringComparison.Ordinal); // range reads are never markers
    }

    [Fact]
    public async Task RunAsync_RereadAfterTheEarlierReadWasCompacted_IsANormalRead_LTP029()
    {
        Seed(12);
        var backend = new FakeModelBackend((r, i) => i switch
        {
            < 11 => ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", $$"""{"path":"f{{i}}.txt"}""")], UsageFor(r)),
            11 => ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", """{"path":"f0.txt"}""")], UsageFor(r)),
            _ => ScriptedTurn.FromText("done", UsageFor(r)),
        });
        var options = _h.Options() with { Context = new ContextPolicy { CompactAtTokens = 3_000, CompactLowWatermarkTokens = 1_000 } };

        var result = await _h.Run(backend, options);

        Assert.Contains(_h.Events, e => e is LoopEvent.Compacted);
        Assert.StartsWith("file 0", LoopHarness.Results(result.History).Values.Last().Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_Developer_GetsReminderEvery25StepsAtTheEnd_LTP021()
    {
        var backend = new FakeModelBackend((_, i) => i < 60
            ? ScriptedTurn.FromToolCalls([new FakeToolCall(null, "list_dir", $$"""{"path":"d{{i}}"}""")])
            : ScriptedTurn.FromText("done"));
        var options = _h.Options(maxSteps: 100) with { Reminder = new DeveloperReminder(new string('c', 1000), new string('f', 500)) };

        await _h.Run(backend, options);

        var reminder = backend.Requests[25].Messages[^1];
        Assert.StartsWith("[DATA: reminder", reminder.Text, StringComparison.Ordinal);
        Assert.Contains("75 steps left", reminder.Text, StringComparison.Ordinal);
        Assert.True(Encoding.UTF8.GetByteCount(reminder.Text) < 900); // criteria cut to 400 B, findings to 200 B
        Assert.Equal([25, 50], _h.Events.OfType<LoopEvent.ReminderAdded>().Select(e => e.Step));
    }

    [Fact]
    public async Task RunAsync_Developer_GetsReminderRightAfterCompaction_LTP021()
    {
        Seed(20);
        var backend = Reader(20);
        var options = _h.Options() with
        {
            Context = new ContextPolicy { CompactAtTokens = 6_000, CompactLowWatermarkTokens = 3_000 },
            Reminder = new DeveloperReminder("criteria"),
        };

        await _h.Run(backend, options);

        Assert.NotEmpty(_h.Events.OfType<LoopEvent.ReminderAdded>());
        var compacted = _h.Events.FindIndex(e => e is LoopEvent.Compacted);
        Assert.IsType<LoopEvent.ReminderAdded>(_h.Events[compacted + 1]);
    }

    [Fact]
    public async Task RunAsync_Reviewer_NeverGetsTheReminder_LTP021()
    {
        var backend = new FakeModelBackend((_, i) => i < 30
            ? ScriptedTurn.FromToolCalls([new FakeToolCall(null, "list_dir", $$"""{"path":"d{{i}}"}""")])
            : ScriptedTurn.FromText("{}"));

        await _h.Run(backend, _h.Options(AgentRole.Reviewer) with { Reminder = new DeveloperReminder("criteria") });

        Assert.DoesNotContain(_h.Events, e => e is LoopEvent.ReminderAdded);
    }

    private static string Header(ModelRequest r) =>
        JsonSerializer.Serialize(new
        {
            r.Model, r.CacheKey, r.Effort, r.MaxOutputTokens, r.ResponseJson,
            Tools = r.Tools.Select(t => new { t.Name, t.Description, Schema = t.ParametersSchema.GetRawText() }),
        });

    /// <summary>The serialized first <paramref name="count"/> messages: what a wire body would carry for them.</summary>
    private static string Bytes(ModelRequest r, int count)
    {
        var sb = new StringBuilder();
        foreach (var m in r.Messages.Take(count))
        {
            sb.Append(m.Role).Append('|');
            foreach (var p in m.Parts)
            {
                sb.Append(p switch
                {
                    TextPart t => "T:" + t.Text,
                    ToolCallPart c => $"C:{c.Id}:{c.Name}:{c.ArgumentsJson}",
                    ToolResultPart res => $"R:{res.CallId}:{res.IsError}:{res.Content}",
                    OpaqueProviderItem o => "O:" + o.RawJson,
                    _ => p.ToString(),
                }).Append('\u0001');
            }
            sb.Append('\u0002');
        }
        return sb.ToString();
    }
}
