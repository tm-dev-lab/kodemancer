using Kodemancer.Core.Agents;

namespace Kodemancer.Core.Delivery.Executor;

/// <summary>What the RPL-020 gate compares the result with.</summary>
/// <param name="CriteriaCount">Numbered criteria of the task.</param>
/// <param name="OpenFindings">Ids of the findings open for this attempt.</param>
/// <param name="ContestedBefore">Ids the executor already contested in an earlier attempt (one contest per finding).</param>
public sealed record ResultExpectations(int CriteriaCount, IReadOnlyList<string> OpenFindings, IReadOnlySet<string> ContestedBefore);

/// <summary>
/// RPL-020 a-c, pure: the structural gaps of a result, as short model-facing lines. (d) is dropped: the app runs the
/// proof itself (principle 9). A result that asks for scope or a decision has no gaps: it parks the task (Q9).
/// </summary>
public static class ExecutorChecks
{
    public static IReadOnlyList<string> Gaps(ExecutorResult? result, ResultExpectations expected, bool hasDiff)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (result is null)
        {
            return ["no result was submitted: call submit_result with your criteria, finding responses, warnings and summary"];
        }
        if (result.NeedsScope is not null || result.Question is not null)
        {
            return [];
        }
        var gaps = new List<string>();
        var ids = result.Criteria.Select(c => c.Id).ToHashSet();
        var missing = Enumerable.Range(1, expected.CriteriaCount).Where(n => !ids.Contains(n)).ToList();
        if (missing.Count > 0)
        {
            gaps.Add($"criteria {string.Join(", ", missing)} have no entry in submit_result (RPL-020 a)");
        }
        gaps.AddRange(result.Criteria.Where(c => c.Id < 1 || c.Id > expected.CriteriaCount).Select(c => $"criterion {c.Id} does not exist"));
        gaps.AddRange(result.Criteria.Where(c => c.Status == ClaimStatus.Met && c.Evidence.Count == 0)
            .Select(c => $"criterion {c.Id} is met but cites no file:line or test (RPL-020 a)"));
        var answered = result.FindingResponses.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        gaps.AddRange(expected.OpenFindings.Where(f => !answered.Contains(f)).Select(f => $"open finding {f} has no response (RPL-020 b)"));
        gaps.AddRange(result.FindingResponses.Where(f => !expected.OpenFindings.Contains(f.Id, StringComparer.Ordinal))
            .Select(f => $"finding {f.Id} is not an open finding"));
        gaps.AddRange(result.FindingResponses.Where(f => f.Answer == FindingAnswer.Contested && expected.ContestedBefore.Contains(f.Id))
            .Select(f => $"finding {f.Id} was already contested once: fix it, or keep the doubt in warnings (RPL-020 b)"));
        if (!hasDiff)
        {
            gaps.Add($"the branch has no change outside {DeliveryPaths.FolderName}/ (RPL-020 c)");
        }
        return gaps;
    }
}

/// <summary>The RPL-020 gate on the loop's <see cref="IFinalCheck"/> seam: the loop re-asks at most twice (LTP-010).</summary>
internal sealed class ExecutorFinalCheck(SubmitResultTool submit, ResultExpectations expected, Func<bool> hasDiff) : IFinalCheck
{
    public ValueTask<IReadOnlyList<string>> FindGapsAsync(FinalCheckInput input, CancellationToken ct) =>
        ValueTask.FromResult(ExecutorChecks.Gaps(submit.Latest, expected, submit.Latest is null || hasDiff()));
}
