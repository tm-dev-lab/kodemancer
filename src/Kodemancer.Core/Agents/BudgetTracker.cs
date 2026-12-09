using Kodemancer.Core.Models;

namespace Kodemancer.Core.Agents;

/// <summary>
/// Spend of one run against its <see cref="RunBudget"/> (BLUEPRINT 4.1: "the budget cap of the task
/// would be exceeded" is an escalation). Every call counts, summary and exhausted calls included.
/// Tokens are prompt + completion. The check runs before each call with the call's estimated
/// prompt plus a completion reserve (the request's max output tokens, or
/// <see cref="AgentLoopOptions.DefaultCompletionReserve"/> when unset), so no call is made whose
/// worst-case spend would pass the cap. The reserve is priced as completion tokens for the cost cap.
/// </summary>
internal sealed class BudgetTracker(RunBudget? budget, Func<Usage, UsdCost>? pricer, int? maxOutputTokens)
{
    private readonly long _reserve = maxOutputTokens is > 0 ? maxOutputTokens.Value : AgentLoopOptions.DefaultCompletionReserve;

    public Usage Usage { get; private set; } = Usage.Zero;

    public UsdCost Cost { get; private set; } = UsdCost.Zero;

    public long Tokens => (long)Usage.PromptTokens + Usage.CompletionTokens;

    public void Add(Usage? usage)
    {
        if (usage is null)
        {
            return;
        }
        Usage += usage;
        if (pricer is not null)
        {
            Cost += pricer(usage);
        }
    }

    /// <summary>
    /// The cap that the next call (about <paramref name="estimatedPromptTokens"/> of prompt plus the
    /// completion reserve) could pass; null when its worst case stays within budget.
    /// </summary>
    public BudgetLimitKind? Check(long estimatedPromptTokens)
    {
        if (budget is null)
        {
            return null;
        }
        var prompt = Math.Max(0, estimatedPromptTokens);
        if (budget.MaxTokens is { } maxTokens && Tokens + prompt + _reserve > maxTokens)
        {
            return BudgetLimitKind.Tokens;
        }
        if (budget.MaxUsd is { } maxUsd && pricer is not null)
        {
            var worst = new Usage(Clamp(prompt), Clamp(_reserve), 0, 0, null);
            if (Cost.Amount + pricer(worst).Amount > maxUsd)
            {
                return BudgetLimitKind.Cost;
            }
        }
        return null;
    }

    private static uint Clamp(long value) => (uint)Math.Clamp(value, 0, uint.MaxValue);
}
