using System.Security.Cryptography;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Delivery.Plan;

/// <summary>Who approves the plan (BLUEPRINT §4.1); Guided is the default. M3-37: Supervised left v1 (an old value reads as Guided).</summary>
public enum AutonomyMode
{
    Guided,
    Autonomous,
}

/// <summary>What happens to a checked plan: refused (errors), waiting for <c>approve</c>, or self-approved.</summary>
public enum ApprovalKind
{
    Refused,
    WaitForApprove,
    SelfApprove,
}

/// <summary>The autonomy decision; <see cref="Reasons"/> say why a plan waits or is refused (coded).</summary>
public sealed record PlanApprovalDecision(ApprovalKind Kind, IReadOnlyList<PlanIssue> Reasons);

/// <summary>One file committed at approval: its repository-relative path (<c>/</c>-separated) and exact bytes.</summary>
public sealed record PlanFile(string Path, byte[] Content);

/// <summary>Approval done: the integration branch, its tip, and a SHA-256 per committed file (state's approval hash).</summary>
public sealed record ApprovalOutcome(string Branch, string Tip, bool AlreadyApproved, IReadOnlyDictionary<string, string> FileHashes);

/// <summary>Stable codes of the autonomy decision and of approval.</summary>
public static class ApprovalCodes
{
    public const string GuidedWaits = "awaiting_approve";
    public const string OpenQuestion = "open_question";
    public const string ThresholdExceeded = "threshold_exceeded";
    public const string ProofNotAllowed = "proof_not_allowed";

    /// <summary>M3-22a: a setup command would not be allowed by the project's policy, so a human approves the plan first (like a proof).</summary>
    public const string SetupNotAllowed = "setup_not_allowed";
    public const string PlanHasErrors = "plan_has_errors";
    public const string SpecFolderExists = "spec_folder_exists";
    public const string BranchDiffers = "integration_branch_differs";
    public const string GitFailed = "git_failed";
}

/// <summary>M2-05 plan approval: the autonomy decision (§4.1) and the integration branch commit.</summary>
public static class PlanApproval
{
    /// <summary>
    /// Pure. Errors refuse in every mode. Guided waits for <c>approve</c>. Autonomous self-approves unless
    /// the planner left an open question, the caller's size or cost threshold is exceeded, or a proof entry would not be
    /// Allow under the project's command <paramref name="policy"/> (keyed by the main repository): a proof the executor
    /// would have to ask for needs a human first. M3-22a: setup commands are judged the same way. Every reason is reported, not only the first.
    /// </summary>
    public static PlanApprovalDecision Decide(AutonomyMode mode, PlanReport report, TaskSet tasks, CommandPolicy policy,
        bool openQuestion, bool thresholdExceeded, bool windows)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(policy);
        if (!report.CanApprove)
            return new(ApprovalKind.Refused, [new(ApprovalCodes.PlanHasErrors, $"the plan has {report.Errors.Count} error(s)"), .. report.Errors]);
        if (mode != AutonomyMode.Autonomous)
            return new(ApprovalKind.WaitForApprove, [new(ApprovalCodes.GuidedWaits, $"{mode} mode: the plan waits for `approve` (§4.1)")]);
        var reasons = new List<PlanIssue>();
        if (openQuestion)
            reasons.Add(new(ApprovalCodes.OpenQuestion, "the planner has an open question (§4.1)"));
        if (thresholdExceeded)
            reasons.Add(new(ApprovalCodes.ThresholdExceeded, "the plan exceeds the size or cost threshold (§4.1)"));
        foreach (var task in tasks.Tasks)
        {
            foreach (var entry in task.Proof.Where(p => !WouldAllow(p, policy, windows)))
                reasons.Add(new(ApprovalCodes.ProofNotAllowed, $"{task.Id} proof `{entry}` is not on the allowed list (§4.1)", task.Id));
            foreach (var entry in task.Setup.Where(p => !WouldAllow(p, policy, windows)))
                reasons.Add(new(ApprovalCodes.SetupNotAllowed, $"{task.Id} setup `{entry}` is not on the allowed list (§4.1)", task.Id));
        }
        // M3-22k: a reused project skill changed outside a plan is approved only by a person (it is never used silently, DLV-005).
        reasons.AddRange(report.Warnings.Where(w => w.Code == Skills.SkillCodes.EditedOutsidePlan));
        return reasons.Count == 0 ? new(ApprovalKind.SelfApprove, []) : new(ApprovalKind.WaitForApprove, reasons);
    }

    /// <summary>The executor's evaluator verdict is Allow and the mode is not Ask (where every command asks).</summary>
    public static bool WouldAllow(string entry, CommandPolicy policy, bool windows)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return policy.Mode != PermissionMode.Ask
            && CommandTokenizer.Tokenize(entry).TryGetValue(out var tokens)
            && CommandEvaluator.Evaluate(tokens, policy, AgentRole.Developer, windows).Verdict == Verdict.Allow;
    }

    /// <summary>
    /// Creates <c>kodemancer/&lt;spec&gt;</c> at a commit of <paramref name="baseTip"/> plus the spec and task files, with a
    /// "create only if absent" ref CAS. Resumable: when the branch already holds a commit with exactly that content on
    /// its parent, approval finishes idempotently (<see cref="ApprovalOutcome.AlreadyApproved"/>); any other branch tip is
    /// <c>integration_branch_differs</c>. Failures are coded results, never exceptions. The caller checked the plan.
    /// </summary>
    public static Result<ApprovalOutcome, PlanIssue> Approve(GitRepository main, string specId, string baseTip,
        IReadOnlyList<PlanFile> files, GitIdentity identity, DateTimeOffset when) =>
        Approve(main, specId, baseTip, files, identity, when, beforeAdvance: null);

    /// <summary>Test seam: <paramref name="beforeAdvance"/> runs between building the commit and the ref CAS (race tests).</summary>
    internal static Result<ApprovalOutcome, PlanIssue> Approve(GitRepository main, string specId, string baseTip,
        IReadOnlyList<PlanFile> files, GitIdentity identity, DateTimeOffset when, Action? beforeAdvance)
    {
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(files);
        if (!DeliveryIds.IsValid(specId))
            return new PlanIssue(DeliveryCodes.InvalidId, $"spec id '{specId}' is not valid (DLV-007)");
        var branch = WorktreeLayout.IntegrationBranch(specId);
        var refName = "refs/heads/" + branch;
        // N-04: Windows paths and refs compare case-insensitively, so a duplicate is one in any case.
        if (files.GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } dup)
            return new PlanIssue(GitCodes.InvalidArgument, $"the file '{dup.Key}' is listed more than once");
        var content = files.ToDictionary(f => f.Path, f => f.Content, StringComparer.Ordinal);
        var hashes = files.ToDictionary(f => f.Path, f => Convert.ToHexStringLower(SHA256.HashData(f.Content)), StringComparer.Ordinal);

        var existing = GitRefs.Tip(main, refName);
        if (!existing.TryGetValue(out var tip))
            return Fail(existing.Error);
        if (tip is null)
        {
            // N-03: a spec folder already on the base would be silently replaced; refuse instead.
            var baseFiles = GitTreeReader.Files(main, baseTip);
            if (!baseFiles.TryGetValue(out var present))
                return Fail(baseFiles.Error);
            var folder = $"{SpecFolder(specId)}/";
            if (present.Any(p => p.StartsWith(folder, StringComparison.OrdinalIgnoreCase)))
                return new PlanIssue(ApprovalCodes.SpecFolderExists, $"the base already contains `{folder}`; choose another spec id");
            var commit = GitFileCommit.Create(main, baseTip, content, $"plan({specId}): approved spec and tasks", identity, when);
            if (!commit.TryGetValue(out var sha))
                return Fail(commit.Error);
            beforeAdvance?.Invoke();
            var advanced = GitRefs.AdvanceFromExpected(main, refName, GitRefs.Absent, sha, $"kodemancer: approve {specId}", identity);
            if (advanced.IsSuccess)
                return new ApprovalOutcome(branch, sha, false, hashes);
            if (advanced.Error.Code != GitCodes.BaseMoved)
                return Fail(advanced.Error);
            // Another approval created the branch in between: judge it like a resumed one.
            existing = GitRefs.Tip(main, refName);
            if (!existing.TryGetValue(out tip) || tip is null)
                return Fail(existing.IsSuccess ? advanced.Error : existing.Error);
        }
        var same = GitFileCommit.HasParentPlusFiles(main, tip, content);
        if (!same.TryGetValue(out var isSame))
            return Fail(same.Error);
        return isSame
            ? new ApprovalOutcome(branch, tip, true, hashes)
            : new PlanIssue(ApprovalCodes.BranchDiffers, $"{branch} already exists at {tip[..8]} with other content; it is not overwritten");
    }

    /// <summary>
    /// The approval files of a spec folder: <c>spec.md</c>, every task file and (M3-22k) the approved bytes of every skill the
    /// tasks use, as repository paths. Never throws on input: <see cref="Approve"/> refuses a bad spec id or duplicate paths
    /// with a coded result (N-04); skill names are validated ids (<see cref="Skills.SkillPlan.Resolve"/>).
    /// </summary>
    public static IReadOnlyList<PlanFile> Files(string specId, byte[] spec, IEnumerable<(string FileName, byte[] Content)> taskFiles,
        IEnumerable<(string Name, byte[] Content)>? skills = null)
    {
        ArgumentNullException.ThrowIfNull(taskFiles);
        var dir = SpecFolder(specId);
        return [new($"{dir}/spec.md", spec), .. taskFiles.Select(t => new PlanFile($"{dir}/tasks/{Path.GetFileName(t.FileName)}", t.Content)),
            .. (skills ?? []).Select(s => new PlanFile(Skills.SkillPlan.CommitPath(specId, s.Name), s.Content))];
    }

    private static string SpecFolder(string specId) => $"{DeliveryPaths.FolderName}/specs/{specId}";

    private static PlanIssue Fail(GitError error) =>
        new(ApprovalCodes.GitFailed, $"{error.Code}: {error.Detail}");
}
