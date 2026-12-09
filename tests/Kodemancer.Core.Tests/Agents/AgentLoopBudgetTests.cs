using Kodemancer.Core.Agents;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Agents;

/// <summary>Per-run budget cap (BLUEPRINT 4.1 escalation) and the provider image refusal (LTP-011).</summary>
public sealed class AgentLoopBudgetTests : IDisposable
{
    private readonly LoopHarness _h = new(new ScriptedTool("run_command", a => ToolOutput.Ok("exit: 0\n" + a.GetRawText()), readOnly: false));

    public void Dispose() => _h.Dispose();

    private static FakeModelBackend Commands() =>
        new((_, i) => ScriptedTurn.FromToolCalls([new FakeToolCall(null, "run_command", $$"""{"command":"c{{i}}"}""")]));

    private static FakeModelBackend Commands(Usage usage) =>
        new((_, i) => ScriptedTurn.FromToolCalls([new FakeToolCall(null, "run_command", $$"""{"command":"c{{i}}"}""")], usage));

    [Fact]
    public async Task RunAsync_TokenCap_StopsBeforeTheCallThatWouldPassIt()
    {
        var backend = Commands();
        var options = _h.Options() with { Budget = new RunBudget(MaxTokens: 500), MaxOutputTokens = 20 };

        var result = await _h.Run(backend, options);

        // Each call reports 120 tokens (FakeScript.DefaultUsage); the 5th (prompt + 20 reserved) would pass 500.
        Assert.Equal(new LoopOutcome.BudgetExceeded(BudgetLimitKind.Tokens), result.Outcome);
        Assert.Equal("budget", result.Outcome.StopCode);
        Assert.Equal(4, backend.TurnsPlayed);
        Assert.Equal(480, (long)result.Usage.PromptTokens + result.Usage.CompletionTokens);
        Assert.Null(result.FinalText);
    }

    [Fact]
    public async Task RunAsync_LargeCompletionWouldCrossTokenCap_StopsBeforeTheCall()
    {
        // Small prompts, large replies: the reserve (MaxOutputTokens) keeps the 2nd call from running.
        var backend = Commands(new Usage(10, 900, 0, 0, null));
        var options = _h.Options() with { Budget = new RunBudget(MaxTokens: 1_500), MaxOutputTokens = 1_000 };

        var result = await _h.Run(backend, options);

        Assert.Equal(new LoopOutcome.BudgetExceeded(BudgetLimitKind.Tokens), result.Outcome);
        Assert.Equal(1, backend.TurnsPlayed);
        Assert.True((long)result.Usage.PromptTokens + result.Usage.CompletionTokens <= 1_500);
    }

    [Fact]
    public async Task RunAsync_NoMaxOutputTokens_ReservesTheDefaultCompletion()
    {
        var backend = Commands(new Usage(10, 3_000, 0, 0, null));
        var options = _h.Options() with { Budget = new RunBudget(MaxTokens: 5_000) };

        var result = await _h.Run(backend, options);

        // 3010 spent + the next prompt + 4096 reserved would pass 5000.
        Assert.Equal(new LoopOutcome.BudgetExceeded(BudgetLimitKind.Tokens), result.Outcome);
        Assert.Equal(1, backend.TurnsPlayed);
        Assert.Equal(4_096, AgentLoopOptions.DefaultCompletionReserve);
    }

    [Fact]
    public async Task RunAsync_CostCap_StopsWithCostKindAndReportsCost()
    {
        var backend = Commands();
        var options = _h.Options() with
        {
            Budget = new RunBudget(MaxUsd: 0.05m),
            Pricer = u => new UsdCost((u.PromptTokens + u.CompletionTokens) * 0.0001m),
            MaxOutputTokens = 20,
        };

        var result = await _h.Run(backend, options);

        Assert.Equal(new LoopOutcome.BudgetExceeded(BudgetLimitKind.Cost), result.Outcome);
        Assert.True(result.Cost.Amount <= 0.05m);
        Assert.Equal(result.Cost.Amount, (result.Usage.PromptTokens + result.Usage.CompletionTokens) * 0.0001m);
    }

    [Fact]
    public async Task RunAsync_CostCap_PricesTheReserveAsCompletion()
    {
        // Completion is ten times the prompt price: 100 reserved tokens alone cost the whole cap.
        var backend = Commands();
        var options = _h.Options() with
        {
            Budget = new RunBudget(MaxUsd: 0.1m),
            Pricer = u => new UsdCost(u.PromptTokens * 0.0001m + u.CompletionTokens * 0.001m),
            MaxOutputTokens = 100,
        };

        var result = await _h.Run(backend, options);

        Assert.Equal(new LoopOutcome.BudgetExceeded(BudgetLimitKind.Cost), result.Outcome);
        Assert.Equal(0, backend.TurnsPlayed);
    }

    [Fact]
    public void Constructor_MaxUsdWithoutPricer_Throws()
    {
        var options = _h.Options() with { Budget = new RunBudget(MaxUsd: 1m) };

        Assert.Throws<ArgumentException>(() => _h.Loop(Commands(), options));
    }

    [Fact]
    public async Task RunAsync_DeveloperBudgetGoneAtExhaustedSummary_EndsBudgetExceeded()
    {
        var backend = Commands();
        var options = _h.Options(maxSteps: 10) with { Budget = new RunBudget(MaxTokens: 1_250), MaxOutputTokens = 20 };

        var result = await _h.Run(backend, options);

        // BLUEPRINT 4.1: the same escalation as the Reviewer, never a fallback summary.
        Assert.Equal(new LoopOutcome.BudgetExceeded(BudgetLimitKind.Tokens), result.Outcome);
        Assert.Equal(10, backend.TurnsPlayed);
        Assert.Null(result.FinalText);
    }

    [Fact]
    public async Task RunAsync_ImagesRefused_StrippedAndRetriedOnce_LTP011()
    {
        var opening = new List<ChatMessage>
        {
            ChatMessage.System("s"),
            new(MessageRole.User, [new TextPart("look at this"), ImagePart.FromBytes([1, 2, 3], "image/png")]),
        };
        var backend = new FakeModelBackend((r, _) => r.Messages.Any(m => m.Parts.Any(p => p is ImagePart))
            ? ScriptedTurn.FromError(new ProviderError.HttpStatus(400))
            : ScriptedTurn.FromText("done"));

        var result = await _h.Loop(backend).RunAsync(opening, CancellationToken.None);

        Assert.IsType<LoopOutcome.Final>(result.Outcome);
        Assert.Equal(2, backend.TurnsPlayed);
        Assert.Equal("look at this" + LoopMessages.ImagesUnavailable, backend.Requests[1].Messages[1].Text);
        Assert.Single(_h.Events.OfType<LoopEvent.ImagesRefused>());
    }

    [Fact]
    public async Task RunAsync_ImageRefusal_RetriedOnlyOncePerRequest_LTP011()
    {
        var opening = new List<ChatMessage> { ChatMessage.System("s"), new(MessageRole.User, [ImagePart.FromBytes([1], "image/png")]) };
        var backend = new FakeModelBackend((_, _) => ScriptedTurn.FromError(new ProviderError.HttpStatus(400)));

        var result = await _h.Loop(backend).RunAsync(opening, CancellationToken.None);

        Assert.Equal(new LoopOutcome.ProviderFailed(new ProviderError.HttpStatus(400)), result.Outcome);
        Assert.Equal(2, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_RateLimitWithImages_DoesNotStrip_LTP011()
    {
        var opening = new List<ChatMessage> { ChatMessage.System("s"), new(MessageRole.User, [ImagePart.FromBytes([1], "image/png")]) };
        var backend = new FakeModelBackend((_, _) => ScriptedTurn.FromError(new ProviderError.HttpStatus(429)));

        var result = await _h.Loop(backend).RunAsync(opening, CancellationToken.None);

        Assert.Equal(1, backend.TurnsPlayed);
        Assert.Contains(result.History, m => m.Parts.Any(p => p is ImagePart));
        Assert.DoesNotContain(_h.Events, e => e is LoopEvent.ImagesRefused);
    }
}
