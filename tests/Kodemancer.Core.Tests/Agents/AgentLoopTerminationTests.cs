using Kodemancer.Core.Agents;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Agents;

/// <summary>LTP-001..LTP-005: ceilings, typed outcomes, the near-limit warning and exhausted endings.</summary>
public sealed class AgentLoopTerminationTests : IDisposable
{
    private readonly LoopHarness _h = new(new ScriptedTool("run_command", a => ToolOutput.Ok("exit: 0\nok " + a.GetRawText()), readOnly: false));

    public void Dispose() => _h.Dispose();

    /// <summary>A backend that runs a different command each turn (no repetition) until <paramref name="toolTurns"/>, then answers <paramref name="final"/>.</summary>
    private static FakeModelBackend Tools(int toolTurns, string final = "done") =>
        new((_, i) => i < toolTurns
            ? ScriptedTurn.FromToolCalls([new FakeToolCall(null, "run_command", $$"""{"command":"step {{i}}"}""")])
            : ScriptedTurn.FromText(final));

    [Fact]
    public async Task RunAsync_TextAnswer_EndsFinal_LTP002()
    {
        var backend = FakeScript.Create().Text("all done").Build();

        var result = await _h.Run(backend);

        Assert.Equal(new LoopOutcome.Final("all done"), result.Outcome);
        Assert.Equal("all done", result.FinalText);
        Assert.Equal(1, result.Steps);
    }

    [Theory]
    [InlineData(AgentRole.Developer, 300)]
    [InlineData(AgentRole.Reviewer, 80)]
    [InlineData(AgentRole.Architect, 50)]
    public void EffectiveMaxSteps_RoleDefaults_LTP001_M1_17(AgentRole role, int expected)
    {
        Assert.Equal(expected, _h.Options(role).EffectiveMaxSteps);
    }

    [Theory]
    [InlineData(2, 10)]
    [InlineData(5000, 1000)]
    [InlineData(77, 77)]
    public void EffectiveMaxSteps_Configured_ClampedTo10To1000_LTP001(int configured, int expected)
    {
        Assert.Equal(expected, _h.Options(maxSteps: configured).EffectiveMaxSteps);
    }

    [Fact]
    public async Task RunAsync_ArchitectKeepsCallingTools_ExhaustsAtCeilingWithoutExtraCall_LTP001()
    {
        var backend = Tools(100);

        var result = await _h.Run(backend, _h.Options(AgentRole.Architect, 10));

        Assert.Equal(new LoopOutcome.Exhausted(new ExhaustionReason.Steps(10)), result.Outcome);
        Assert.Equal("steps_exhausted", result.Outcome.StopCode);
        Assert.Equal(10, backend.TurnsPlayed);
        Assert.Null(result.FinalText);
    }

    [Fact]
    public async Task RunAsync_NearLimit_WarnsOnceAtTheRightStep_LTP003()
    {
        var backend = Tools(100);

        await _h.Run(backend, _h.Options(AgentRole.Architect, 30));

        // max(30/10, 3) = 3: the warning follows step 27 and appears in request 28 only once.
        var warned = backend.Requests.Select(r => r.Messages.Count(m => m.Text.StartsWith("Only 3 steps left", StringComparison.Ordinal))).ToList();
        Assert.Equal(0, warned[26]);
        Assert.Equal(1, warned[27]);
        Assert.Equal(1, warned[29]);
        Assert.Single(_h.Events.OfType<LoopEvent.NearLimitWarned>());
    }

    [Fact]
    public async Task RunAsync_NearLimit_DeveloperAsksSummaryOthersAskFormat_LTP003()
    {
        var dev = Tools(100);
        var rev = new FakeModelBackend((_, i) => ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", $$"""{"path":"f{{i}}"}""")]));

        await _h.Run(dev, _h.Options(AgentRole.Developer, 10));
        await _h.Run(rev, _h.Options(AgentRole.Reviewer, 10));

        Assert.Contains(dev.Requests[^1].Messages, m => m.Text.Contains("write your final summary now", StringComparison.Ordinal));
        Assert.Contains(rev.Requests[^1].Messages, m => m.Text.Contains("Reply now in the requested format", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_DeveloperExhausted_AsksFinalSummaryWithoutTools_LTP004()
    {
        var backend = new FakeModelBackend((r, i) => r.Tools.Count == 0
            ? ScriptedTurn.FromText("Did A; missing B.\n## Criteria\n1. met")
            : ScriptedTurn.FromToolCalls([new FakeToolCall(null, "run_command", $$"""{"command":"step {{i}}"}""")]));

        var result = await _h.Run(backend, _h.Options(AgentRole.Developer, 10));

        Assert.Equal(new LoopOutcome.Exhausted(new ExhaustionReason.Steps(10)), result.Outcome);
        Assert.Equal(11, backend.TurnsPlayed);
        var last = backend.Requests[^1];
        Assert.Empty(last.Tools);
        Assert.Contains("step limit of 10 reached", last.Messages[^1].Text, StringComparison.Ordinal);
        Assert.Contains("Criteria section", last.Messages[^1].Text, StringComparison.Ordinal);
        Assert.StartsWith("Did A", result.FinalText, StringComparison.Ordinal);
        Assert.Equal(10, result.Steps);
    }

    [Fact]
    public async Task RunAsync_DeveloperExhaustedFinalCallFails_UsesFixedSummary_LTP004()
    {
        var backend = new FakeModelBackend((r, i) => r.Tools.Count == 0
            ? ScriptedTurn.FromError(new ProviderError.Timeout())
            : ScriptedTurn.FromToolCalls([new FakeToolCall(null, "run_command", $$"""{"command":"step {{i}}"}""")]));

        var result = await _h.Run(backend, _h.Options(AgentRole.Developer, 10));

        Assert.IsType<LoopOutcome.Exhausted>(result.Outcome);
        Assert.Equal(LoopMessages.FallbackSummary, result.FinalText);
    }

    [Fact]
    public async Task RunAsync_ReviewerExhausted_AsksForcedJsonVerdict_LTP005()
    {
        var backend = new FakeModelBackend((r, i) => r.ResponseJson
            ? ScriptedTurn.FromText("""{"verdict":"CHANGES_REQUESTED"}""")
            : ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", $$"""{"path":"f{{i}}"}""")]));

        var result = await _h.Run(backend, _h.Options(AgentRole.Reviewer, 10));

        Assert.Equal(new LoopOutcome.Exhausted(new ExhaustionReason.Steps(10)), result.Outcome);
        var last = backend.Requests[^1];
        Assert.True(last.ResponseJson);
        Assert.Empty(last.Tools);
        Assert.Contains(LoopMessages.UnverifiedStepLimit, last.Messages[^1].Text, StringComparison.Ordinal);
        Assert.Equal("""{"verdict":"CHANGES_REQUESTED"}""", result.FinalText);
    }

    [Fact]
    public async Task RunAsync_ReviewerExhaustedHistoryCallFails_RetriesWithBaseMessagesOnly_LTP005()
    {
        var backend = new FakeModelBackend((r, i) => !r.ResponseJson
            ? ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", $$"""{"path":"f{{i}}"}""")])
            : r.Messages.Any(m => m.ToolCalls.Count > 0)
                ? ScriptedTurn.FromError(new ProviderError.HttpStatus(400))
                : ScriptedTurn.FromText("""{"verdict":"APPROVED"}"""));

        var result = await _h.Run(backend, _h.Options(AgentRole.Reviewer, 10));

        Assert.Equal("""{"verdict":"APPROVED"}""", result.FinalText);
        var retry = backend.Requests[^1];
        Assert.Equal(3, retry.Messages.Count); // system + briefing + the verdict request
        Assert.Equal(12, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_ReviewerExhaustedBothCallsFail_IsProviderError_LTP005()
    {
        var backend = new FakeModelBackend((r, i) => r.ResponseJson
            ? ScriptedTurn.FromError(new ProviderError.HttpStatus(400))
            : ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", $$"""{"path":"f{{i}}"}""")]));

        var result = await _h.Run(backend, _h.Options(AgentRole.Reviewer, 10));

        Assert.Equal(new LoopOutcome.ProviderFailed(new ProviderError.HttpStatus(400)), result.Outcome);
        Assert.Equal(12, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_ReviewerStoppedDuringFirstVerdictCall_MakesNoSecondRequest_LTP005()
    {
        using var cts = new CancellationTokenSource();
        var backend = new FakeModelBackend((r, i) =>
        {
            if (!r.ResponseJson)
            {
                return ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", $$"""{"path":"f{{i}}"}""")]);
            }
            cts.Cancel();
            return ScriptedTurn.FromError(new ProviderError.Timeout());
        });

        var result = await _h.Run(backend, _h.Options(AgentRole.Reviewer, 10), cts.Token);

        Assert.IsType<LoopOutcome.Cancelled>(result.Outcome);
        Assert.Equal(11, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_DeveloperStoppedDuringExhaustedSummary_EndsCancelled_LTP006()
    {
        using var cts = new CancellationTokenSource();
        var backend = new FakeModelBackend((r, i) =>
        {
            if (r.Tools.Count > 0)
            {
                return ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", $$"""{"path":"f{{i}}"}""")]);
            }
            cts.Cancel();
            return ScriptedTurn.FromError(new ProviderError.Timeout());
        });

        var result = await _h.Run(backend, _h.Options(AgentRole.Developer, 10), cts.Token);

        Assert.IsType<LoopOutcome.Cancelled>(result.Outcome);
        Assert.Null(result.FinalText);
        Assert.Equal(11, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_ProviderFailure_EndsProviderFailed()
    {
        var backend = FakeScript.Create().Error(new ProviderError.Timeout()).Build();

        var result = await _h.Run(backend);

        Assert.Equal("provider_error", result.Outcome.StopCode);
        Assert.Equal(0, result.Steps);
    }

    [Fact]
    public void StopCodes_AllOutcomes_AreDistinct_LTP002()
    {
        LoopOutcome[] outcomes =
        [
            new LoopOutcome.Final("x"), new LoopOutcome.Exhausted(new ExhaustionReason.Steps(1)),
            new LoopOutcome.Exhausted(new ExhaustionReason.Repeated()), new LoopOutcome.Exhausted(new ExhaustionReason.Stalled()),
            new LoopOutcome.Exhausted(new ExhaustionReason.Denials()), new LoopOutcome.Cancelled(),
            new LoopOutcome.BudgetExceeded(BudgetLimitKind.Tokens), new LoopOutcome.ProviderFailed(new ProviderError.Timeout()),
            new LoopOutcome.ProtocolViolation("duplicate_tool_call_id"),
        ];

        Assert.Equal(outcomes.Length, outcomes.Select(o => o.StopCode).Distinct().Count());
    }
}
