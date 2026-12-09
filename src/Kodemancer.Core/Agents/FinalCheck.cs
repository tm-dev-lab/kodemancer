using Kodemancer.Core.Models;

namespace Kodemancer.Core.Agents;

/// <summary>What the Developer's final check sees (LTP-010).</summary>
/// <param name="FinalText">The final answer being checked.</param>
/// <param name="CommandsRun">run_command calls that ran in the session (gap e).</param>
/// <param name="History">The conversation so far, final answer included.</param>
public sealed record FinalCheckInput(string FinalText, int CommandsRun, IReadOnlyList<ChatMessage> History);

/// <summary>
/// LTP-010 seam: a local check, with no model, run before a Developer "done" is accepted. Returns
/// the gaps (empty when none). The M2 delivery flow fills it with the criteria, diff, command and
/// finding gaps (a..g); the loop asks again at most twice and only while steps remain.
/// </summary>
public interface IFinalCheck
{
    ValueTask<IReadOnlyList<string>> FindGapsAsync(FinalCheckInput input, CancellationToken ct);
}

/// <summary>Accepts every final answer.</summary>
public sealed class NoFinalCheck : IFinalCheck
{
    public static NoFinalCheck Instance { get; } = new();

    public ValueTask<IReadOnlyList<string>> FindGapsAsync(FinalCheckInput input, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<string>>([]);
}

/// <summary>A check from a delegate (tests, simple hosts).</summary>
public sealed class DelegateFinalCheck(Func<FinalCheckInput, IReadOnlyList<string>> check) : IFinalCheck
{
    public ValueTask<IReadOnlyList<string>> FindGapsAsync(FinalCheckInput input, CancellationToken ct) =>
        ValueTask.FromResult(check(input));
}
