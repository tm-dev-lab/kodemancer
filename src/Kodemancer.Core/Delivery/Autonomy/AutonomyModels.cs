using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Core.Delivery.Autonomy;

/// <summary>
/// M3-24: what Autonomous mode decided alone where the other modes ask the human (BLUEPRINT §4.1, the Autonomous paragraph).
/// Each one is a "decided alone" entry of the task (state, then receipt) and counts on the card's chip.
/// </summary>
public enum DecisionKind
{
    /// <summary>(1) A command the human would have been asked about (dangerous class, outside the folder) was denied; the agent goes another way.</summary>
    CommandDenied,

    /// <summary>(2) Files outside the task's scope were accepted because the reviewer approved the change; the details list them.</summary>
    ScopeAccepted,

    /// <summary>(2) The agent asked for scope (<c>needs_scope</c>); it was told to go on, the reviewer judges the files.</summary>
    ScopeRequested,

    /// <summary>(4) The agent asked a question; the most careful answer was taken (details: question, chosen, not taken).</summary>
    QuestionAnswered,

    /// <summary>(3) The stuck task was rewritten once by the planner with the findings and got one more attempt.</summary>
    TaskRewritten,

    /// <summary>(5) The reviewer said the work weakens existing tests or checks: rejected automatically, never integrated.</summary>
    WeakenedChecksRejected,
}

/// <summary>
/// One "decided alone" entry: the kind, a stable reason code, when, and plain details (files, the redacted command, the
/// question and the options). Details are redacted when written (DLV-048): the receipt that carries them is committed.
/// </summary>
public sealed record AloneDecision(DecisionKind Kind, string Reason, DateTimeOffset At, IReadOnlyList<string> Details)
{
    /// <summary>Value equality, the detail list compared item by item (a loaded list is another instance).</summary>
    public bool Equals(AloneDecision? other) =>
        other is not null && Kind == other.Kind && Reason == other.Reason && At == other.At && Details.SequenceEqual(other.Details);

    public override int GetHashCode() => HashCode.Combine(Kind, Reason, At);

    /// <summary>A decision with every detail redacted fail-closed (DLV-048).</summary>
    public static AloneDecision Of(DecisionKind kind, string reason, DateTimeOffset at, IEnumerable<string> details) =>
        new(kind, reason, at, details.Select(d => ProofRunner.RedactOrWithhold(SecretRedactor.Redact, d)).ToList());
}

/// <summary>(7) The feature has no way out alone and waits in Needs you while the queue goes on (M3-08's hold rule, Autonomous only).</summary>
/// <param name="Code">The code the run ended with (a block code, a needs-you code such as <c>spec_budget</c> or <c>host_setup_needed</c>).</param>
public sealed record FeaturePark(string Code, string? TaskId, DateTimeOffset At);

/// <summary>
/// (3) The planner's one rewrite of a stuck task, kept in the state only (like the final-fix task, M2-18): the task file
/// keeps its approval hash (DLV-005). Id, dependencies, skills, proof and covered criteria never change; the original
/// acceptance criteria stay first, in order, so a rewrite can clarify and add but never weaken what "done" means.
/// Review F-01: a rewrite is bound to the approval it was made from (<see cref="FromHash"/>); once the human edits and approves
/// the task again, the file's text wins.
/// </summary>
public sealed record TaskRewrite(string Title, string Objective, IReadOnlyList<string> Criteria, IReadOnlyList<string> Scope, TaskTier Tier)
{
    /// <summary>The approval hash of the task file the rewrite was made from; null (never bound) applies nowhere (fail closed).</summary>
    public string? FromHash { get; init; }

    public bool Equals(TaskRewrite? other) =>
        other is not null && Title == other.Title && Objective == other.Objective && Tier == other.Tier && FromHash == other.FromHash
        && Criteria.SequenceEqual(other.Criteria) && Scope.SequenceEqual(other.Scope);

    public override int GetHashCode() => HashCode.Combine(Title, Objective, Tier, FromHash);

    /// <summary>F-01: the rewrite replaces the task only while the task is still approved, and the file still is, as it was made from.</summary>
    public bool AppliesTo(string? approvalHash, string? fileHash) =>
        FromHash is { } from && string.Equals(from, approvalHash, StringComparison.OrdinalIgnoreCase)
        && string.Equals(from, fileHash, StringComparison.OrdinalIgnoreCase);

    /// <summary>The task as the next attempt sees it.</summary>
    public TaskDocument Apply(TaskDocument original)
    {
        ArgumentNullException.ThrowIfNull(original);
        return original with { Title = Title, Objective = Objective, Criteria = Criteria, Scope = Scope, Tier = Tier };
    }

    /// <summary>Null when the rewrite may replace <paramref name="original"/>; otherwise why not (coded <c>rewrite_invalid</c>).</summary>
    public DeliveryError? Check(TaskDocument original)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (string.IsNullOrWhiteSpace(Title) || string.IsNullOrWhiteSpace(Objective))
            return Invalid("the rewrite needs a title and an objective");
        if (Title.Any(char.IsControl))
            return Invalid("the title must be one non-empty line (it is the commit subject, DLV-063)");
        if (Criteria.Count < original.Criteria.Count || !Criteria.Take(original.Criteria.Count).SequenceEqual(original.Criteria, StringComparer.Ordinal))
            return Invalid("the rewrite must keep every acceptance criterion of the task, first and in order (it may add, never drop or change)");
        if (Criteria.Any(string.IsNullOrWhiteSpace) || Scope.Any(string.IsNullOrWhiteSpace))
            return Invalid("criteria and scope entries cannot be empty");
        if (Scope.FirstOrDefault(g => ScopeProblem(g) is not null) is { } bad)
            return Invalid($"scope `{bad}`: {ScopeProblem(bad)}");
        return null;
    }

    /// <summary>
    /// F-03: a scope glob is relative to the worktree root (the write gate anchors it there, M2-07): not rooted, no drive or
    /// UNC prefix, no <c>..</c> segment, no control character, and never naming <c>.kodemancer/</c> or <c>.git/</c> (PlanCheck).
    /// </summary>
    private static string? ScopeProblem(string glob)
    {
        if (glob.Any(char.IsControl))
            return "control characters";
        var g = glob.Replace('\\', '/');
        if (g.StartsWith('/') || g.StartsWith('~') || (g.Length >= 2 && g[1] == ':'))
            return "the glob must be relative to the project folder";
        if (g.Split('/').Any(s => s == ".."))
            return "the glob must not leave the project folder (`..`)";
        return PlanCheck.CoversReserved(g) ? "covers `.kodemancer/` or `.git/`" : null;
    }

    private static DeliveryError Invalid(string detail) => new(AutonomyCodes.RewriteInvalid, detail);
}

/// <summary>Stable codes of Autonomous mode (M3-24).</summary>
public static class AutonomyCodes
{
    /// <summary>(0) Autonomous was asked for, but no consent covers the feature.</summary>
    public const string ConsentMissing = "autonomy_consent_missing";

    /// <summary>(0) The run's spending limit is above the one the consent accepted.</summary>
    public const string LimitAboveConsent = "spend_limit_above_consent";

    /// <summary>(0) A consent needs a positive spending limit.</summary>
    public const string LimitInvalid = "spend_limit_invalid";

    /// <summary>(0) Review F-06: an Autonomous run under a spending limit needs prices for every model it may call (none needed without one).</summary>
    public const string NeedsPricedModel = "autonomy_needs_priced_model";

    /// <summary>(8) The feature's spending reached 80% of its limit.</summary>
    public const string SpendWarning = "spend_limit_80";

    /// <summary>(7) The run parked the feature in Needs you; the queue goes on.</summary>
    public const string FeatureParked = "feature_parked";

    /// <summary>(9) The project is paused; nothing starts until it is resumed.</summary>
    public const string Paused = "project_paused";

    /// <summary>Review F-03: the user switched back to Guided during an Autonomous run; it stopped at a safe point.</summary>
    public const string Withdrawn = "autonomy_withdrawn";

    public const string RewriteInvalid = "rewrite_invalid";
    public const string RewriteFailed = "rewrite_failed";

    // Reason codes of the decided-alone entries.
    public const string DangerousCommand = "dangerous_command";
    public const string ReviewerApproved = "reviewer_approved";
    public const string MostCarefulOption = "most_careful_option";
    public const string NoOptions = "no_options";
    public const string ReviewerJudgesScope = "reviewer_judges_scope";
    public const string WeakenedChecks = "weakened_checks";
}

/// <summary>
/// (4) The most careful answer to an agent's question, defined per kind of ask (no text matching):
/// <list type="bullet">
/// <item>a <c>question</c> with options: the first option, because the executor's contract asks for the most careful option first
/// (<see cref="ExecutorPrompt"/>, <see cref="SubmitResultTool"/>);</item>
/// <item>a <c>question</c> without options: no choice is invented; the agent is told no one answers and takes the path that
/// changes least within the task (the existing default of an unanswered agent, recorded);</item>
/// <item><c>needs_scope</c>: the agent goes on; files outside the scope integrate only if the reviewer approves them (point 2).</item>
/// </list>
/// </summary>
public static class CarefulAnswer
{
    public const string NoOneAnswers = "Autonomous mode: no one answers questions while this feature runs.";

    /// <summary>The decision to record and the note for the next session's brief.</summary>
    public static (AloneDecision Decision, string Note) For(ExecutorResult asked, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(asked);
        if (asked.Question is { Options.Count: > 0 } q)
        {
            var chosen = q.Options[0];
            return (AloneDecision.Of(DecisionKind.QuestionAnswered, AutonomyCodes.MostCarefulOption, at,
                    [q.Text, "chosen: " + chosen, .. q.Options.Skip(1).Select(o => "not taken: " + o)]),
                $"{NoOneAnswers} Your question \"{q.Text}\" is answered with the most careful option: {chosen}. Go on with it.");
        }
        if (asked.Question is { } open)
        {
            return (AloneDecision.Of(DecisionKind.QuestionAnswered, AutonomyCodes.NoOptions, at, [open.Text]),
                $"{NoOneAnswers} Your question \"{open.Text}\" had no options: take the path that changes the least while still meeting "
                + "the criteria, and say what you chose in warnings.");
        }
        var scope = asked.NeedsScope!;
        return (AloneDecision.Of(DecisionKind.ScopeRequested, AutonomyCodes.ReviewerJudgesScope, at, [scope.Reason, .. scope.Paths]),
            $"{NoOneAnswers} You may change the paths you asked for ({string.Join(", ", scope.Paths)}); keep them to what the task needs: "
            + "the reviewer judges every file outside the task's scope.");
    }
}
