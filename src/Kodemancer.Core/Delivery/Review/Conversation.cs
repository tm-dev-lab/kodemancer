using Kodemancer.Core.Agents;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools;

namespace Kodemancer.Core.Delivery.Review;

/// <summary>
/// The reviewer conversation across turns. <see cref="AgentLoop"/> runs one session per instance, so each follow-up
/// (repair, evidence re-ask) is a new loop over the history so far plus one user message, with the same explicit cache
/// key and the budget that is left; usage and cost add up across turns.
/// </summary>
internal sealed class Conversation(IModelBackend backend, ToolRegistry tools, string root, AgentLoopOptions options, RunBudget? budget, IReadOnlyList<ChatMessage> opening)
{
    private IReadOnlyList<ChatMessage> _history = opening;

    public Usage Usage { get; private set; } = Usage.Zero;

    public UsdCost Cost { get; private set; } = UsdCost.Zero;

    /// <summary>The reviewer's final text, or <see cref="ReviewCodes.ReviewStopped"/> (<see cref="ReviewCodes.ReviewBudget"/> for a cap) with the loop's stop code.</summary>
    public async Task<Result<string, DeliveryError>> TurnAsync(string? message, CancellationToken ct)
    {
        var history = message is null ? _history : [.. _history, ChatMessage.User(message)];
        var loop = new AgentLoop(backend, tools, ToolContext.ForWorkspace(root), options with { Budget = Remaining() });
        var result = await loop.RunAsync(history, ct).ConfigureAwait(false);
        _history = result.History;
        Usage += result.Usage;
        Cost += result.Cost;
        // LTP-005: an exhausted Reviewer still answers with a forced verdict; any other end is no verdict at all.
        if (result.Outcome is LoopOutcome.Final or LoopOutcome.Exhausted && result.FinalText is { } text)
            return Result.Ok<string, DeliveryError>(text);
        var code = result.Outcome is LoopOutcome.BudgetExceeded ? ReviewCodes.ReviewBudget : ReviewCodes.ReviewStopped;
        return Result.Fail<string, DeliveryError>(new DeliveryError(code, $"the review ended without a verdict ({result.Outcome.StopCode})"));
    }

    private RunBudget? Remaining()
    {
        if (budget is null)
        {
            return null;
        }
        long used = (long)Usage.PromptTokens + Usage.CompletionTokens;
        return new RunBudget(
            budget.MaxTokens is { } tokens ? Math.Max(0, tokens - used) : null,
            budget.MaxUsd is { } usd ? Math.Max(0, usd - Cost.Amount) : null);
    }
}
