using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>The executor seam: one session per call, on the model bound to <paramref name="tier"/> (DLV-071).</summary>
public interface ITaskExecutor
{
    /// <summary>The model the tier binds to, recorded per attempt (DLV-071, receipt).</summary>
    string ModelFor(TaskTier tier);

    /// <summary>M3-22d: the effort the tier binds with, recorded per attempt for the tries line; null when none or unknown.</summary>
    Effort? EffortFor(TaskTier tier) => null;

    /// <summary>M3-22d: the catalog's display name of the tier's model, recorded per attempt; null when unknown.</summary>
    string? ModelNameFor(TaskTier tier) => null;

    Task<ExecutorOutcome> RunAsync(ExecutorRequest request, TaskTier tier, CancellationToken ct);
}

/// <summary>The proof seam; <see cref="ProofRunner"/> implements it.</summary>
public interface ITaskProof
{
    /// <param name="progress">M3-03: told when each entry starts and finishes; never throws (the runner guards its listener).</param>
    Task<Result<ProofEvidence, DeliveryError>> RunAsync(IReadOnlyList<string> proof, string worktree, string testedSha, bool rerunAvailable,
        Action<ProofEntryProgress>? progress, CancellationToken ct);
}

/// <summary>The review seam; <see cref="ReviewerSession"/> implements it.</summary>
public interface ITaskReviewer
{
    /// <summary>M3-22j: the reviewer's model for a task built on <paramref name="executorTier"/>; null when unknown.</summary>
    string? ModelFor(Tier executorTier) => null;

    /// <summary>M3-22j: the effort the reviewer's model binds with; null when none or unknown.</summary>
    Effort? EffortFor(Tier executorTier) => null;

    /// <summary>M3-22j: the catalog's display name of the reviewer's model; null when unknown.</summary>
    string? ModelNameFor(Tier executorTier) => null;

    Task<ReviewSessionResult> RunAsync(ReviewRequest request, CancellationToken ct);
}

/// <summary>The integration seam; <see cref="IntegrationService"/> implements it (the only path to integration, DLV-066).</summary>
public interface ITaskIntegrator
{
    Task<Result<IntegrationDone, IntegrationError>> IntegrateAsync(IntegrationRequest request, CancellationToken ct);
}

/// <summary>Production executor: an <see cref="ExecutorSession"/> over the host the tier binds to.</summary>
public sealed class SessionExecutor(Func<TaskTier, ExecutorHost> hostFor) : ITaskExecutor
{
    public string ModelFor(TaskTier tier) => hostFor(tier).Model;

    public Effort? EffortFor(TaskTier tier) => hostFor(tier).Effort;

    public string? ModelNameFor(TaskTier tier) => hostFor(tier).ModelName;

    public Task<ExecutorOutcome> RunAsync(ExecutorRequest request, TaskTier tier, CancellationToken ct) =>
        new ExecutorSession(hostFor(tier)).RunAsync(request, ct);
}

/// <summary>O2 (Q13, DLV-071): when a rejection moves the next attempt up one tier.</summary>
public enum TierEscalation
{
    /// <summary>Every rejection moves the next attempt up one tier.</summary>
    EveryRejection,

    /// <summary>O2 (b), the default: from the second rejection on.</summary>
    FromSecondRejection,

    Never,
}

public static class TierPolicy
{
    /// <summary>The tier of the attempt after <paramref name="attempts"/> rejections, capped at complex, never below the human's floor.</summary>
    public static TaskTier For(TaskTier planned, int attempts, TierEscalation policy, TaskTier? floor = null)
    {
        var steps = policy switch
        {
            TierEscalation.EveryRejection => attempts,
            TierEscalation.FromSecondRejection => Math.Max(0, attempts - 1),
            _ => 0,
        };
        var tier = (TaskTier)Math.Min((int)planned + steps, (int)TaskTier.Complex);
        return floor is { } f && f > tier ? f : tier;
    }

    /// <summary>Task tier to model tier (BLUEPRINT §5): simple → Fast, normal → Standard, complex → Deep.</summary>
    public static Tier ModelTier(TaskTier tier) => tier switch
    {
        TaskTier.Simple => Tier.Fast,
        TaskTier.Normal => Tier.Standard,
        _ => Tier.Deep,
    };
}

public sealed record RunnerOptions
{
    public AutonomyMode Mode { get; init; } = AutonomyMode.Guided;

    /// <summary>O2 (b): escalation from the second rejection; a human reopen resets to the planned tier.</summary>
    public TierEscalation Escalation { get; init; } = TierEscalation.FromSecondRejection;

    /// <summary>DLV-070: rejections per task.</summary>
    public int MaxAttempts { get; init; } = 3;

    /// <summary>ch03 q6: proof runs per attempt.</summary>
    public int MaxTestCycles { get; init; } = ProofCyclePolicy.DefaultMaxCycles;

    /// <summary>RPL-022: interrupted sessions in a row before the task blocks (no endless new sessions).</summary>
    public int MaxInterruptions { get; init; } = 3;

    /// <summary>
    /// M3-36: a stuck task gets one automatic retry before the person is asked (Guided and Autonomous). On by default and in
    /// every host; the tests of the M2 block mechanics turn it off to see the first block itself.
    /// </summary>
    public bool AutoRetry { get; init; } = true;

    /// <summary>Reviews without a usable verdict allowed again per attempt; never an attempt (DLV-070).</summary>
    public int MaxReviewRetries { get; init; } = 2;

    /// <summary>M2-18 (O5, DLV-095): verify the spec's global criteria once every task is DONE; off by default until M2-21 measures it.</summary>
    public bool FinalVerification { get; init; }

    /// <summary>
    /// M3-38 (the app only): true when Git has no name or email; the hand-off then waits (<see cref="HandoffCodes.IdentityMissing"/>)
    /// instead of moving the base with the DLV-084 fallback, so the person can add them first. Null: DLV-084 unchanged (the CLI).
    /// The app reads Git's settings as the form writes them (the git program), so the check and the write agree. Must not throw.
    /// </summary>
    public Func<bool>? IdentityMissing { get; init; }

    public RunBudget? TaskBudget { get; init; }

    public RunBudget? SpecBudget { get; init; }

    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.UtcNow;

    /// <summary>Test seam: called with each <see cref="RunnerCrashPoints"/> name; a test throws to simulate a kill there.</summary>
    public Action<string>? CrashPoint { get; init; }

    public IProcessProbe Probe { get; init; } = new SystemProcessProbe();

    /// <summary>
    /// Decision Log M1 Q2: refreshes this process's environment from the host (the registry on Windows) so commands see
    /// what a host setup installed; called once per run when a task has waited for host setup.
    /// </summary>
    public Action? RefreshHostEnvironment { get; init; }

    /// <summary>M3-03: the live listener (the app); a no-op by default. A listener that throws never breaks the run.</summary>
    public IDeliveryEvents Events { get; init; } = NoDeliveryEvents.Instance;

    /// <summary>M3-22b: the tasks' session logs (setup and proof lines, questions, answers, blocks); none by default.</summary>
    public ITaskLog TaskLog { get; init; } = NoTaskLog.Instance;

    /// <summary>
    /// M3-24 (3): the planner that rewrites a stuck task once in Autonomous mode; null there parks the stuck task instead. M3-36:
    /// Guided retries a stuck task once without it (the approved task is kept as it is).
    /// </summary>
    public ITaskRewriter? Rewriter { get; init; }

    /// <summary>
    /// M3-24 review F-05: whether the project is paused (the Hosting pause file); read before each executor and reviewer session, so a
    /// paused project stops at the next safe point in any mode and from any host. Null: never paused. Must not throw.
    /// </summary>
    public Func<bool>? Paused { get; init; }

    /// <summary>
    /// M3-24 review F-03: whether the user withdrew the consent of an Autonomous run (switched back to Guided); read at the same
    /// safe points as <see cref="Paused"/>, in Autonomous mode only. Null: never withdrawn. Must not throw.
    /// </summary>
    public Func<bool>? AutonomyWithdrawn { get; init; }

    /// <summary>
    /// M3-39: the AI step of "Join both" where a plain merge conflicts; null: such a join is refused (<see cref="SameFileCodes.JoinUnavailable"/>)
    /// and the question is asked again. Its spend counts against the feature's limit, checked before the call.
    /// </summary>
    public ISameFileJoiner? Joiner { get; init; }
}

/// <summary>One approved task: the parsed file, the SHA-256 of its bytes now (DLV-005) and its skills, read by the caller.</summary>
public sealed record RunTask(TaskDocument Task, string FileHash, IReadOnlyList<TaskSkill> Skills);

public enum RunEnd
{
    Completed,

    /// <summary>DLV-013: a task is BLOCKED; <c>unblock</c> resumes it.</summary>
    Blocked,

    /// <summary>A task waits for the human without counting an attempt (BLUEPRINT §4.1).</summary>
    NeedsYou,

    /// <summary>DLV-013: nothing runnable, nothing blocked: a dependency has no integration commit.</summary>
    Stalled,

    /// <summary>A retryable stop (I/O, Git, moved base, external edit of the state); the next run resumes.</summary>
    Stopped,

    Cancelled,
}

/// <summary>How a run ended, coded (DLV-008).</summary>
public sealed record RunReport(RunEnd End, string Code, string? TaskId, string Detail)
{
    /// <summary>Stalled: the tasks still waiting.</summary>
    public IReadOnlyList<string> Pending { get; init; } = [];

    /// <summary>
    /// M2-13 review F-01: NeedsYou: what the task waits for, whatever the last record's code (a failed host-setup verify
    /// still waits for host setup). Null for other ends.
    /// </summary>
    public NeedsYouKind? Wait { get; init; }

    public IReadOnlyList<DeliveryWarning> Warnings { get; init; } = [];

    /// <summary>M2-19: the hand-off to the user's branch, set when the spec completed.</summary>
    public HandoffState? Handoff { get; init; }

    /// <summary>M3-24 (7): set when an Autonomous run parked the feature in Needs you; the queue goes on with the next feature.</summary>
    public FeaturePark? Parked { get; init; }
}

public static class RunnerCodes
{
    public const string Completed = "completed";
    public const string Stalled = "stalled_dependency";
    public const string PlanInvalid = "plan_invalid";
    public const string NoRepository = "no_repository";

    /// <summary>M2-29: another spec holds the project's single delivery slot.</summary>
    public const string AnotherFeatureActive = "another_feature_active";
    public const string Cancelled = "run_cancelled";

    /// <summary>DLV-057: rejected again on the same HEAD.</summary>
    public const string StalledReview = "stalled";

    /// <summary>DLV-070: the last allowed rejection.</summary>
    public const string Rejections = "rejections";

    public const string Interrupted = "executor_interrupted";
    public const string ReviewFailed = "review_failed";
    public const string ReviewUnverified = "review_unverified";
    public const string WorktreeDirty = "worktree_dirty";
    public const string DoneWithoutCommit = "done_without_commit";
    public const string TaskBudget = "task_budget";
    public const string SpecBudget = "spec_budget";
    public const string WeakenedChecks = "weakened_checks";
    public const string NotWaiting = "not_waiting";
    public const string UnknownOption = "unknown_option";
    public const string TaskNotFound = "task_not_found";
    public const string SpecNotFound = "spec_not_found";
    public const string NotWaitingHostSetup = "not_waiting_host_setup";
    public const string HostSetupVerifyFailed = "host_setup_verify_failed";
    public const string HostSetupVerifyWithheld = "host_setup_verify_withheld";
    public const string FinalPassed = "final_verification_passed";
    public const string FinalFailed = "final_verification_failed";
    public const string FinalUnavailable = "final_verification_unavailable";

    /// <summary>M3-36: the final check could not run and tried once more by itself (a warning; the second try's verdict is the one saved).</summary>
    public const string FinalRetried = "final_verification_retried";
    public const string FinalFixProposed = "final_fix_proposed";

    /// <summary>M3-22i: the final check dropped or replaced a step of "How to try it" it could not find in the project (a warning).</summary>
    public const string TryItCorrected = "try_it_corrected";

    /// <summary>M3-36: the person's branch moved on, so it was brought into the feature's branch and the work is checked again (a warning).</summary>
    public const string BaseBroughtIn = "base_brought_in";

    /// <summary>M3-36: the person's branch moved on and changed a file the feature changed too: left for the person (M3-39), as before.</summary>
    public const string BaseSameFile = "base_same_file";
    public const string FinalFixConfirmedByMode = "final_fix_confirmed_by_mode";
}

/// <summary>Points between durable steps where a kill must be resumable (M2-12 and M2-14 enumerate them).</summary>
public static class RunnerCrashPoints
{
    public const string AfterAttemptStarted = "after_attempt_started";
    public const string AfterExecutorPersisted = "after_executor_persisted";
    public const string AfterProofPersisted = "after_proof_persisted";
    public const string AfterReviewPersisted = "after_review_persisted";

    /// <summary>M2-26: after the mode (Guided or Autonomous, M2-30) saved its confirmation of the fix task, before the fix starts (not in <see cref="All"/>).</summary>
    public const string AfterFinalFixAutoConfirmed = "after_final_fix_auto_confirmed";

    /// <summary>M3-36: after a stuck task's one automatic retry was marked tried, before the rewrite or the reopen (not in <see cref="All"/>).</summary>
    public const string AfterAutoRetryMarked = "after_auto_retry_marked";

    /// <summary>M3-36: after the final check was re-armed for a base brought in, before the feature's branch moves (not in <see cref="All"/>).</summary>
    public const string BeforeBaseBroughtIn = "before_base_brought_in";

    /// <summary>M3-36: after the feature's branch moved onto the merge with the person's branch, before the check (not in <see cref="All"/>).</summary>
    public const string AfterBaseBroughtIn = "after_base_brought_in";

    /// <summary>M3-39: the answer's backups are saved and verified, before any join or commit (not in <see cref="All"/>).</summary>
    public const string AfterSameFileBackedUp = "after_same_file_backed_up";

    /// <summary>M3-39: a joined version is stored, before the next file or the commit (not in <see cref="All"/>).</summary>
    public const string AfterSameFileJoined = "after_same_file_joined";

    /// <summary>M3-39: the feature-side commit is named in the state and the check re-armed, before the feature's branch moves (not in <see cref="All"/>).</summary>
    public const string BeforeSameFileCommitted = "before_same_file_committed";

    /// <summary>M3-39: the feature's branch moved onto the answer's commit, before the state says so (not in <see cref="All"/>).</summary>
    public const string AfterSameFileCommitted = "after_same_file_committed";

    /// <summary>M3-39: the working files the answer replaces are backed up and checked, before the delivery writes them (not in <see cref="All"/>).</summary>
    public const string BeforeSameFileWritten = "before_same_file_written";

    public static readonly IReadOnlyList<string> All = [AfterAttemptStarted, AfterExecutorPersisted, AfterProofPersisted, AfterReviewPersisted];
}
