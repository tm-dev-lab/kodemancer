using Kodemancer.Core.Agents;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Agents.Context;

/// <summary>LTP-035..LTP-038: summary threshold, snapshot validation, rebuilt layout, breaker and the reactive summary.</summary>
public sealed class SummaryTests : IDisposable
{
    private const string Snapshot = "<analysis>draft</analysis><state_snapshot>goal: read files; next_step: finish</state_snapshot>";

    private readonly LoopHarness _h = new();

    public SummaryTests()
    {
        for (var i = 0; i < 30; i++)
        {
            _h.Write($"f{i}.txt", $"file {i}\n" + new string('x', 3000));
        }
    }

    public void Dispose() => _h.Dispose();

    private static Usage UsageFor(ModelRequest r) => new((uint)(HistoryBytes.Of(r.Messages) / 4) + 300, 20, 0, 0, null);

    private static bool IsSummaryRequest(ModelRequest r) => r.Messages[^1].Text == StateSnapshot.Request;

    /// <summary>Reads files until <paramref name="reads"/>, answering summary requests with <paramref name="summary"/>.</summary>
    private static FakeModelBackend Backend(int reads, Func<ModelRequest, ScriptedTurn> summary)
    {
        var played = 0;
        return new FakeModelBackend((r, _) =>
        {
            if (IsSummaryRequest(r))
            {
                return summary(r);
            }
            var i = played++;
            return i < reads
                ? ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", $$"""{"path":"f{{i}}.txt"}""")], UsageFor(r))
                : ScriptedTurn.FromText("done", UsageFor(r));
        });
    }

    /// <summary>No micro-compaction (huge trigger), a small summary threshold.</summary>
    private AgentLoopOptions Options(AgentRole role = AgentRole.Developer, int window = 10_000) => _h.Options(role) with
    {
        ContextWindowTokens = window, // 85% of 10 000 = 8 500 < 48 000
        Context = new ContextPolicy { CompactAtTokens = 1_000_000 },
        Reminder = new DeveloperReminder("criteria"),
    };

    [Fact]
    public void Parse_DropsAnalysisAndChecksEmptyCutAndCeiling_LTP036()
    {
        static ModelResponse R(string text, StopReason stop = StopReason.EndTurn) => new(ChatMessage.Assistant(text), stop, null);

        Assert.Equal("ok", StateSnapshot.Parse(R("<analysis>x</analysis><state_snapshot>ok</state_snapshot>")).Value);
        Assert.Equal("truncated", StateSnapshot.Parse(R("<state_snapshot>no close")).Error.Reason);
        Assert.Equal("truncated", StateSnapshot.Parse(R("<state_snapshot>ok</state_snapshot>", StopReason.MaxTokens)).Error.Reason);
        Assert.Equal("truncated", StateSnapshot.Parse(R("<state_snapshot>" + new string('a', 17_000) + "</state_snapshot>")).Error.Reason);
        Assert.Equal("empty", StateSnapshot.Parse(R("<analysis>only a draft, never closed <state_snapshot>x</state_snapshot>")).Error.Reason);
        Assert.Equal("empty", StateSnapshot.Parse(R("  ")).Error.Reason);
    }

    [Fact]
    public async Task RunAsync_SummaryFiresAtThreshold_RebuildsTheHistory_LTP035_LTP037()
    {
        _h.Write("touched.txt", "abc");
        var backend = Backend(12, _ => ScriptedTurn.FromText(Snapshot));

        var result = await _h.Run(backend, Options());

        Assert.IsType<LoopOutcome.Final>(result.Outcome);
        Assert.Contains(_h.Events, e => e is LoopEvent.Summarized { Reactive: false });
        var summaryRequest = backend.Requests.First(IsSummaryRequest);
        Assert.Empty(summaryRequest.Tools);
        var after = backend.Requests[backend.Requests.ToList().IndexOf(summaryRequest) + 1].Messages;
        Assert.Equal(LoopHarness.Opening(), after.Take(2));
        Assert.StartsWith(StateSnapshot.Intro, after[2].Text, StringComparison.Ordinal);
        Assert.Contains("goal: read files", after[2].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("draft", after[2].Text, StringComparison.Ordinal);
        Assert.Contains("- f0.txt (3007 bytes)", after[2].Text, StringComparison.Ordinal);
        Assert.EndsWith(StateSnapshot.ResumeLine, after[2].Text, StringComparison.Ordinal);
        Assert.Equal(MessageRole.Assistant, after[3].Role); // the pending pair
        Assert.Single(after[3].ToolCalls);
        Assert.Equal(MessageRole.Tool, after[4].Role);
        Assert.StartsWith("[DATA: reminder", after[^1].Text, StringComparison.Ordinal);
        Assert.Contains(_h.Events, e => e is LoopEvent.PrefixChanged { FirstChangedIndex: 2, Reason: "summary" });
    }

    [Fact]
    public async Task RunAsync_ReminderExtraOff_SummaryRebuildStillEndsWithReminder_LTP021()
    {
        _h.Write("touched.txt", "abc");
        var backend = Backend(12, _ => ScriptedTurn.FromText(Snapshot));

        await _h.Run(backend, Options() with { Extras = new LoopExtras(Reminder: false) });

        var summaryRequest = backend.Requests.First(IsSummaryRequest);
        var after = backend.Requests[backend.Requests.ToList().IndexOf(summaryRequest) + 1].Messages;
        Assert.StartsWith("[DATA: reminder", after[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void TouchedFiles_RelativeExistingPathsWithSize_LTP037()
    {
        _h.Write("a/b.txt", "12345");

        var text = StateSnapshot.TouchedFiles(["a/b.txt", "a\\b.txt", "../x", "/etc/passwd", "missing.txt", "a"], _h.Context.Sandbox);

        Assert.Equal("Files touched in this session (current size):\n- a/b.txt (5 bytes)", text);
        var many = StateSnapshot.TouchedFiles(Enumerable.Range(0, 30).Select(i => $"f{i}.txt").Concat(Enumerable.Range(0, 30).Select(i => $"f{i}.txt")), _h.Context.Sandbox);
        Assert.Equal(30, many.Split('\n').Length - 1);
    }

    [Fact]
    public async Task RunAsync_SummaryFailures_KeepHistoryAndBreakerOpensAfterThree_LTP035_LTP036()
    {
        var backend = Backend(14, _ => ScriptedTurn.FromText("<state_snapshot>never closed"));

        var result = await _h.Run(backend, Options());

        Assert.IsType<LoopOutcome.Final>(result.Outcome);
        var failures = _h.Events.OfType<LoopEvent.SummaryFailed>().ToList();
        Assert.Equal(3, failures.Count);
        Assert.All(failures, f => Assert.Equal("truncated", f.Reason));
        Assert.True(failures[2].BreakerOpen);
        Assert.Equal(3, backend.Requests.Count(IsSummaryRequest));
        Assert.DoesNotContain(_h.Events, e => e is LoopEvent.PrefixChanged);
        Assert.Equal(2 + (14 * 2) + 1, result.History.Count); // untouched history: head, 14 pairs, final answer
    }

    [Fact]
    public async Task RunAsync_SummaryLargerThanHistory_IsAFailure_LTP036()
    {
        var backend = Backend(6, _ => ScriptedTurn.FromText("<state_snapshot>" + new string('s', 15_000) + "</state_snapshot>"));

        await _h.Run(backend, Options(window: 4_000));

        Assert.Contains(_h.Events, e => e is LoopEvent.SummaryFailed { Reason: "larger" });
    }

    [Fact]
    public async Task RunAsync_SummaryProviderFailure_KeepsHistory_LTP036()
    {
        var backend = Backend(9, _ => ScriptedTurn.FromError(new ProviderError.Timeout()));

        var result = await _h.Run(backend, Options(window: 4_000));

        Assert.IsType<LoopOutcome.Final>(result.Outcome);
        Assert.Contains(_h.Events, e => e is LoopEvent.SummaryFailed { Reason: "provider" });
    }

    [Fact]
    public async Task RunAsync_Architect_HasNoSummaryPolicy_LTP035()
    {
        var backend = new FakeModelBackend((r, i) => i < 12
            ? ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", $$"""{"path":"f{{i}}.txt"}""")], UsageFor(r))
            : ScriptedTurn.FromText("done", UsageFor(r)));

        await _h.Run(backend, Options(AgentRole.Architect));

        Assert.DoesNotContain(backend.Requests, IsSummaryRequest);
    }

    [Theory]
    [InlineData(413, null, true)]
    [InlineData(400, ContextOverflow.Code, true)]
    [InlineData(422, ContextOverflow.Code, true)]
    [InlineData(400, null, false)]
    [InlineData(429, ContextOverflow.Code, false)]
    public void Is_ContextOverflow_ByStatusAndCode_LTP038(int status, string? code, bool expected)
    {
        Assert.Equal(expected, ContextOverflow.Is(new ProviderError.HttpStatus(status, ProviderCode.TryCreate(code))));
    }

    [Fact]
    public void Is_StreamErrorWithOverflowCode_LTP038()
    {
        Assert.True(ContextOverflow.Is(new ProviderError.BadResponse(BadResponseKind.ProviderError, ProviderCode.TryCreate(ContextOverflow.Code))));
    }

    [Fact]
    public async Task RunAsync_ContextOverflow_SummarizesOnceAndRetriesWithPrecompactedInput_LTP038()
    {
        var overflowed = false;
        var played = 0;
        var backend = new FakeModelBackend((r, _) =>
        {
            if (IsSummaryRequest(r))
            {
                return ScriptedTurn.FromText(Snapshot);
            }
            if (played == 4 && !overflowed)
            {
                overflowed = true;
                return ScriptedTurn.FromError(new ProviderError.HttpStatus(413));
            }
            var i = played++;
            return i < 6 ? ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", $$"""{"path":"f{{i}}.txt"}""")]) : ScriptedTurn.FromText("done");
        });

        var result = await _h.Run(backend, _h.Options());

        Assert.IsType<LoopOutcome.Final>(result.Outcome);
        Assert.Contains(_h.Events, e => e is LoopEvent.Summarized { Reactive: true });
        var summary = backend.Requests.Single(IsSummaryRequest);
        var seenResults = summary.Messages.Where(m => m.Role == MessageRole.Tool).Select(m => ((ToolResultPart)m.Parts[0]).Content).ToList();
        Assert.All(seenResults.SkipLast(1), c => Assert.True(CompactionNote.IsNote(c), c)); // old outputs became notes
    }

    [Fact]
    public async Task RunAsync_ContextOverflowAndSummaryFails_RaisesTheOriginalError_LTP038()
    {
        var backend = new FakeModelBackend((r, i) => IsSummaryRequest(r)
            ? ScriptedTurn.FromError(new ProviderError.Timeout())
            : i == 0
                ? ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", """{"path":"f0.txt"}""")])
                : ScriptedTurn.FromError(new ProviderError.HttpStatus(400, ProviderCode.TryCreate(ContextOverflow.Code))));

        var result = await _h.Run(backend, _h.Options());

        Assert.Equal(new LoopOutcome.ProviderFailed(new ProviderError.HttpStatus(400, ProviderCode.TryCreate(ContextOverflow.Code))), result.Outcome);
        Assert.Single(backend.Requests, IsSummaryRequest);
    }
}
