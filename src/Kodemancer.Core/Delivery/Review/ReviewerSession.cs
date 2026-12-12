using Kodemancer.Core.Agents;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Git;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Delivery.Review;

/// <summary>One review of one task attempt. <paramref name="WorktreePath"/> is the task's worktree; its HEAD is the reviewed commit.</summary>
/// <param name="BaseTip">The integration branch tip; the diff is <c>BaseTip...HEAD</c>.</param>
/// <param name="ExecutorTier">The tier that executed the task; the reviewer must come from another lab (RPL-012).</param>
/// <param name="Budget">This review's cap (the runner's remaining task and spec budget); null keeps the options' cap.</param>
public sealed record ReviewRequest(
    TaskDocument Task,
    IReadOnlyList<TaskRef> OtherTasks,
    string WorktreePath,
    string BaseTip,
    ProofEvidence Evidence,
    string? ExecutorClaims,
    IReadOnlyList<Finding> KnownFindings,
    Tier ExecutorTier,
    RunBudget? Budget = null)
{
    /// <summary>M3-22k: the reviewer's skills for this task (role reviewer only), given in the facts as guidance.</summary>
    public IReadOnlyList<Executor.TaskSkill> Skills { get; init; } = [];

    /// <summary>M3-22j: told of each loop event too (after the options' listener), for the Board's current step; must not throw.</summary>
    public Action<LoopEvent>? OnLoop { get; init; }
}

public sealed record ReviewSessionOptions
{
    public int DiffBudgetBytes { get; init; } = ReviewFactsBuilder.DefaultDiffBudgetBytes;

    /// <summary>Null keeps the Reviewer default (LTP-001).</summary>
    public int? MaxSteps { get; init; }

    /// <summary>Cap for the whole review, repair and re-ask included.</summary>
    public RunBudget? Budget { get; init; }

    /// <summary>LTP-030 session id (<c>reviewer:task:attempt</c>); names the prompt cache key.</summary>
    public string? SessionId { get; init; }

    public Action<LoopEvent>? OnEvent { get; init; }
}

public enum ReviewSessionStatus
{
    /// <summary>A valid verdict; <see cref="ReviewSessionResult.Outcome"/> says what the app does with it.</summary>
    Reviewed,

    /// <summary>
    /// The reviewer approved, but evidence for a criterion still did not match the reviewed commit after the re-ask:
    /// unverified counts as not met (RPL-038), so the task is not approved. No finding is made up for the executor.
    /// </summary>
    Unverified,

    /// <summary>No valid verdict (RPL-005: never an approval) or the review could not start.</summary>
    Failed,
}

public sealed record ReviewSessionResult(
    ReviewSessionStatus Status,
    string? ReviewedSha,
    ReviewOutcome? Outcome,
    IReadOnlyList<DeliveryError> Errors,
    IReadOnlyList<int> UnverifiedCriteria,
    IReadOnlyList<CitationProblem> Citations,
    string? ReviewerModel,
    Usage Usage,
    UsdCost Cost)
{
    /// <summary>M2-18: the criteria the verdict marked not met (unverified ones included), for the final-fix task (DLV-095).</summary>
    public IReadOnlyList<int> NotMetCriteria { get; init; } = [];

    /// <summary>M2-18: the criteria the verdict marked met with valid evidence; with the unverified ones, what the final verification counts as judged.</summary>
    public IReadOnlyList<int> MetCriteria { get; init; } = [];

    /// <summary>M3-13: the verdict's criteria as the reviewer wrote them (status and evidence), for the final verification's record.</summary>
    public IReadOnlyList<CriterionVerdict> Judged { get; init; } = [];

    public bool Approved => Status == ReviewSessionStatus.Reviewed && Outcome?.EffectiveVerdict == ReviewVerdict.Approved;
}

public static class ReviewCodes
{
    public const string ProofNotPassed = "proof_not_passed";
    public const string EvidenceStale = "evidence_stale";
    public const string GitFailed = "review_git_failed";
    public const string ReviewerUnavailable = "reviewer_unavailable";
    public const string ReviewStopped = "review_stopped";

    /// <summary>The task or spec cap stopped the reviewer (BLUEPRINT §4.1): the runner parks Budget and resumes IN_REVIEW.</summary>
    public const string ReviewBudget = "review_budget";
}

/// <summary>
/// M2-09: a thin session over the agent loop. The app fixes the reviewed SHA at start (the worktree HEAD, which must be
/// the tested SHA), reads every fact from that commit (DLV-050), resolves a reviewer of another lab through the tier
/// resolver, offers read-only tools plus <c>diff_file</c> and never <c>run_command</c> (LTP-039, O3), and lets the M2-08
/// contract decide validity: one repair (RPL-005), then one evidence re-ask (DLV-055, RPL-038). Each re-ask continues
/// the same conversation in a new loop over its history.
/// </summary>
public sealed class ReviewerSession(Func<Tier, Result<ResolvedModel, BindingError>> resolveReviewer, ReviewSessionOptions? options = null) : Runner.ITaskReviewer
{
    private readonly ReviewSessionOptions _options = options ?? new();

    public async Task<ReviewSessionResult> RunAsync(ReviewRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Evidence.Passed)
        {
            return Fail(null, new(ReviewCodes.ProofNotPassed, $"the proof is {request.Evidence.Status}; only passed work is reviewed"));
        }
        var opened = GitRepository.Open(request.WorktreePath);
        if (!opened.TryGetValue(out var repo))
        {
            return Fail(null, new(ReviewCodes.GitFailed, opened.Error.ToString()));
        }
        using (repo)
        {
            return await ReviewAsync(request, repo, ct).ConfigureAwait(false);
        }
    }

    private async Task<ReviewSessionResult> ReviewAsync(ReviewRequest request, GitRepository repo, CancellationToken ct)
    {
        var head = GitTreeReader.Head(repo);
        if (!head.TryGetValue(out var sha))
        {
            return Fail(null, new(ReviewCodes.GitFailed, head.Error.ToString()));
        }
        if (!string.Equals(sha, request.Evidence.TestedSha, StringComparison.OrdinalIgnoreCase))
        {
            return Fail(sha, new(ReviewCodes.EvidenceStale, $"HEAD {sha} is not the tested commit {request.Evidence.TestedSha}"));
        }
        var diff = GitTreeReader.ThreeDotDiff(repo, request.BaseTip, sha);
        var files = GitTreeReader.Files(repo, sha);
        if (!diff.TryGetValue(out var changes) || !files.TryGetValue(out var paths))
        {
            return Fail(sha, new(ReviewCodes.GitFailed, (diff.IsSuccess ? files.Error : diff.Error).ToString()));
        }

        var resolved = resolveReviewer(request.ExecutorTier);
        if (!resolved.TryGetValue(out var model))
        {
            return Fail(sha, new(ReviewCodes.ReviewerUnavailable, $"{resolved.Error.Code}: {resolved.Error.Subject}"));
        }
        var facts = ReviewFactsBuilder.Build(new(request.Task, request.OtherTasks, request.BaseTip, sha, changes, request.Evidence,
            request.ExecutorClaims, request.KnownFindings.Where(f => f.Status == FindingStatus.Open).ToList(), _options.DiffBudgetBytes) { Skills = request.Skills });
        List<ChatMessage> opening = [ChatMessage.System(ReviewerPrompt.Full), ChatMessage.User(facts.Text)];
        var baseOptions = new AgentLoopOptions
        {
            Role = AgentRole.Reviewer,
            Model = model.Model,
            MaxSteps = _options.MaxSteps,
            Budget = request.Budget ?? _options.Budget, // lets Apply refuse a cost cap it cannot price (pricing_unknown)
            SessionId = _options.SessionId,
            CacheKey = _options.SessionId is { } id ? PromptCacheKey.For(request.WorktreePath, id, opening) : null,
            OnEvent = LoopEvents.Both(_options.OnEvent, request.OnLoop),
        };
        var applied = model.Apply(baseOptions);
        if (!applied.TryGetValue(out var loopOptions))
        {
            return Fail(sha, new(ReviewCodes.ReviewerUnavailable, $"{applied.Error.Code}: {applied.Error.Subject}"));
        }

        var context = new ReviewContext(request.Task.Criteria, request.KnownFindings, changes.SelectMany(c => c.OldPath is null ? [c.Path] : new[] { c.Path, c.OldPath }).ToList(),
            request.Evidence.Status == ProofStatus.PassedFlaky);
        var tools = new ToolRegistry([new ReadFileTool(), new ListDirTool(), new SearchTool(), new DiffFileTool(changes)]);
        var conversation = new Conversation(model.Backend, tools, request.WorktreePath, loopOptions, request.Budget ?? _options.Budget, opening);
        var tree = new CitedTree(paths, p => GitTreeReader.LineCount(repo, sha, p));
        return await DecideAsync(conversation, context, tree, sha, model.Model, ct).ConfigureAwait(false);
    }

    private static async Task<ReviewSessionResult> DecideAsync(Conversation c, ReviewContext context, CitedTree tree, string sha, string model, CancellationToken ct)
    {
        var repairLeft = true;
        async Task<(ReviewerVerdict? Verdict, ReviewOutcome? Outcome, IReadOnlyList<DeliveryError> Errors)> AskAsync(string? message)
        {
            var text = await c.TurnAsync(message, ct).ConfigureAwait(false);
            var answer = text.TryGetValue(out var t) ? Judge(t, context) : (null, null, [text.Error]);
            if (answer.Errors.Count > 0 && repairLeft && text.IsSuccess)
            {
                repairLeft = false;
                text = await c.TurnAsync(VerdictRepair.Request(answer.Errors), ct).ConfigureAwait(false);
                answer = text.TryGetValue(out t) ? Judge(t, context) : (null, null, [text.Error]);
            }
            return answer;
        }

        ReviewSessionResult Done(ReviewSessionStatus status, ReviewOutcome? outcome, IReadOnlyList<DeliveryError> errors, EvidenceCheckResult? check,
            ReviewerVerdict? verdict = null) =>
            new(status, sha, outcome, errors, check?.InvalidCriteria ?? [], check?.Problems ?? [], model, c.Usage, c.Cost)
            {
                NotMetCriteria = verdict?.Criteria.Where(k => k.Status == CriterionStatus.NotMet || (check?.InvalidCriteria.Contains(k.Id) ?? false))
                    .Select(k => k.Id).ToList() ?? [],
                MetCriteria = verdict?.Criteria.Where(k => k.Status == CriterionStatus.Met && !(check?.InvalidCriteria.Contains(k.Id) ?? false))
                    .Select(k => k.Id).ToList() ?? [],
                Judged = verdict?.Criteria ?? [],
            };

        var first = await AskAsync(null).ConfigureAwait(false);
        if (first.Verdict is null || first.Outcome is null)
        {
            return Done(ReviewSessionStatus.Failed, null, first.Errors, null);
        }
        var check = EvidenceCheck.Check(first.Verdict, tree);
        if (check.Clean)
        {
            return Done(ReviewSessionStatus.Reviewed, first.Outcome, [], check, first.Verdict);
        }
        var second = await AskAsync(EvidenceCheck.ReAsk(check.Problems)).ConfigureAwait(false);
        if (second.Verdict is null || second.Outcome is null)
        {
            return Done(ReviewSessionStatus.Failed, null, second.Errors, check);
        }
        check = EvidenceCheck.Check(second.Verdict, tree);
        if (check.InvalidCriteria.Count == 0)
        {
            return Done(ReviewSessionStatus.Reviewed, second.Outcome, [], check, second.Verdict);
        }
        // RPL-038: still invalid = unverified = not met; the contract re-decides with those criteria not met.
        var unverified = second.Verdict with
        {
            Criteria = second.Verdict.Criteria
                .Select(k => check.InvalidCriteria.Contains(k.Id) ? k with { Status = CriterionStatus.NotMet } : k).ToList(),
        };
        var evaluated = ReviewContract.Evaluate(unverified, context);
        return evaluated.TryGetValue(out var outcome)
            ? Done(ReviewSessionStatus.Reviewed, outcome, [], check, second.Verdict)
            : Done(ReviewSessionStatus.Unverified, null, evaluated.Error, check, second.Verdict);
    }

    private static (ReviewerVerdict? Verdict, ReviewOutcome? Outcome, IReadOnlyList<DeliveryError> Errors) Judge(string text, ReviewContext context)
    {
        var parsed = VerdictParser.Parse(StripFence(text));
        if (!parsed.TryGetValue(out var verdict))
        {
            return (null, null, parsed.Error);
        }
        var evaluated = ReviewContract.Evaluate(verdict, context);
        return evaluated.TryGetValue(out var outcome) ? (verdict, outcome, []) : (null, null, evaluated.Error);
    }

    /// <summary>M2-09 decision: one surrounding Markdown code fence is removed rather than spending the single repair on it.</summary>
    internal static string StripFence(string text)
    {
        var t = text.Trim();
        if (!t.StartsWith("```", StringComparison.Ordinal) || !t.EndsWith("```", StringComparison.Ordinal) || t.Length < 6)
        {
            return t;
        }
        var firstLine = t.IndexOf('\n', StringComparison.Ordinal);
        return firstLine < 0 ? t : t[(firstLine + 1)..^3].Trim();
    }

    private static ReviewSessionResult Fail(string? sha, DeliveryError error) =>
        new(ReviewSessionStatus.Failed, sha, null, [error], [], [], null, Usage.Zero, UsdCost.Zero);
}
