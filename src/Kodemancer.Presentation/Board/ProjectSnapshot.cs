using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;

namespace Kodemancer.Presentation.Board;

/// <summary>
/// M3-04: what the Board draws for one project, read from <c>.kodemancer</c> and Git. Data only: every word on screen is the
/// app's (codes, ids, numbers and the user's own titles travel here; labels do not). A file that cannot be read becomes a
/// <see cref="SpecProblem"/> in place of what it would have drawn, never an exception.
/// </summary>
/// <param name="ProjectName">The repository folder's name.</param>
/// <param name="Branch">The checked-out branch's short name; null when HEAD is detached.</param>
/// <param name="HasDeliveryFolder">False for a repository without <c>.kodemancer</c> (first run: the app's empty state).</param>
/// <param name="Active">The feature holding the project's delivery slot (M2-29), or null.</param>
/// <param name="NeedsYou">What waits for the human across the project (the navigation's count).</param>
/// <param name="Problems">Specs that could not be read at all, with their coded error; an unreadable queue file has an empty spec id.</param>
public sealed record ProjectSnapshot(
    string ProjectName,
    string? Branch,
    bool HasDeliveryFolder,
    LaneView? Active,
    IReadOnlyList<QueueItem> Queue,
    IReadOnlyList<IdeaItem> Ideas,
    IReadOnlyList<NeedsYouItem> NeedsYou,
    IReadOnlyList<SpecProblem> Problems)
{
    /// <summary>M3-24 (9): the project's one Pause is on (<c>state/project.pause.json</c>; an unreadable file counts as paused).</summary>
    public bool Paused { get; init; }

    /// <summary>
    /// M3-24 (7): features an Autonomous run parked ("Stopped, waits for you"), in spec order. They hold no slot, so they are
    /// neither <see cref="Active"/> nor in <see cref="Queue"/>; what they wait for is still in <see cref="NeedsYou"/>.
    /// </summary>
    public IReadOnlyList<ParkedFeature> Parked { get; init; } = [];

    /// <summary>M3-13: the feature completed last (slice S6's "Last delivered" line, the Delivery page); null when none is.</summary>
    public DeliveredFeature? LastDelivered { get; init; }
}

/// <summary>
/// M3-13: a completed feature as the Board's "Last delivered" line names it: its title, tasks finished, spend (null when the
/// spend log cannot be read: never a false $0.00) and the hand-off to the user's branch (null when none was saved).
/// </summary>
public sealed record DeliveredFeature(string SpecId, string Title, int Tasks, decimal? Usd, HandoffState? Handoff, DateTimeOffset? At)
{
    /// <summary>Review F-03: the feature's own base branch, as recorded at approval (not the branch checked out now); null when unknown.</summary>
    public string? BaseBranch { get; init; }
}

/// <summary>
/// M3-24 (7): a feature parked by an Autonomous run: its lane read as for the active one (delivered, total, spend and limit),
/// the engine's park record, and whether the human has answered it since (it then goes on next, <c>QueueOrder.Answered</c>).
/// </summary>
/// <param name="Wait">What the parked task waits for (NEEDS_YOU), or null for a BLOCKED task.</param>
public sealed record ParkedFeature(LaneView Lane, Core.Delivery.Autonomy.FeaturePark Park, NeedsYouKind? Wait, bool Answered);

/// <summary>The active feature's lane.</summary>
/// <param name="Delivered">Cards in <see cref="BoardColumn.Delivered"/> ("n of m delivered").</param>
/// <param name="Total">Every task of the spec, the final-fix task included once proposed (M2-18).</param>
/// <param name="Running">The lane's running line; null when the feature is neither running nor waiting.</param>
/// <param name="Problems">Task files left out, tasks DONE on disk without their commit, Git that could not be read.</param>
public sealed record LaneView(
    string SpecId,
    string Title,
    SpecStatus Status,
    FeatureActivity Activity,
    IReadOnlyList<TaskCard> Cards,
    int Delivered,
    int Total,
    RunningLine? Running,
    SpendView Spend,
    IReadOnlyList<ModelTokens> TokensPerModel,
    IReadOnlyList<SpecProblem> Problems)
{
    /// <summary>
    /// M3-24: the consent covering the feature (<c>state/project.autonomy.json</c>), or null: its own, else the project's
    /// (M3-15, Settings) unless the lane chose Guided. An unreadable consent file reads as none (fail closed: Guided), never as
    /// a problem, so the lane is still drawn.
    /// </summary>
    public Hosting.Delivery.AutonomyConsent? Consent { get; init; }

    /// <summary>
    /// M3-28: the run lock is live and held by another process (the command line's <c>deliver</c>), not by a run this app
    /// hosts; the app shows it as such and never starts a second run (M2-29).
    /// </summary>
    public bool RunElsewhere { get; init; }

    /// <summary>M3-09: the lane's models with no price (M3-27); their spend shows as $0, said plainly on the lane.</summary>
    public IReadOnlyList<UnpricedModel> Unpriced { get; init; } = [];

    /// <summary>M3-13: every planned task is delivered (the final-fix task apart): the lane links to the final check.</summary>
    public bool AtFinalCheck { get; init; }

    /// <summary>M3-22h: the final check passed and the work is not handed off yet: it is being added to the project.</summary>
    public bool FinalPassed { get; init; }

    /// <summary>M3-22h: every task is delivered and the run is on the final check itself (no task in flight).</summary>
    public bool FinalCheckRunning => AtFinalCheck && !FinalPassed && Running is { Kind: RunningKind.Running, TaskId: null };
}

/// <summary>One task on the lane.</summary>
/// <param name="Attempt">The number of the latest attempt (0 before the first).</param>
/// <param name="Rejections">Rejections counted so far (DLV-070; "3 of 3 rejected").</param>
/// <param name="Commit">The integration commit when delivered (principle 3).</param>
/// <param name="WaitingFor">The latest needs-you kind of a NEEDS_YOU task.</param>
/// <param name="BlockCode">The block's machine code of a BLOCKED task (DLV-008).</param>
public sealed record TaskCard(
    string TaskId,
    string Title,
    BoardColumn Column,
    CardBadge Badge,
    DeliveryTaskStatus Status,
    TaskPhase? Phase,
    int Attempt,
    int Rejections,
    TaskTier? Tier,
    string? Model,
    decimal Usd,
    string? Commit,
    NeedsYouKind? WaitingFor,
    string? BlockCode)
{
    /// <summary>M3-24: how many decisions Autonomous mode took alone for the task (the chip; the entries are in its state and receipt).</summary>
    public int DecidedAlone { get; init; }

    /// <summary>M3-22d: the task's place in the plan, from 1 (the card's number pill and "After task N").</summary>
    public int Number { get; init; }

    /// <summary>M3-22d: the numbers of the tasks it waits for ("After task 1"), in the file's order.</summary>
    public IReadOnlyList<int> After { get; init; } = [];

    /// <summary>M3-22d: the planner's short name for the proof; null when it wrote none (the first proof line is shown).</summary>
    public string? ProofName { get; init; }

    /// <summary>M3-22d: the task's first proof line (the fallback for <see cref="ProofName"/>).</summary>
    public string? FirstProof { get; init; }

    /// <summary>M3-22d: what Autonomous mode decided alone, in order (the "Decided alone" flyout's rows).</summary>
    public IReadOnlyList<Core.Delivery.Autonomy.AloneDecision> Decisions { get; init; } = [];

    /// <summary>M3-22d: the task's setup commands as approved with the plan (the flyout's "Ran the setup").</summary>
    public IReadOnlyList<string> Setup { get; init; } = [];

    /// <summary>M3-22d: the last run of those commands in the task's workspace; null before any.</summary>
    public Core.Delivery.Setup.SetupResult? LastSetup { get; init; }

    /// <summary>M3-22j: the last attempt's model display name, effort and start (who is working, without live events).</summary>
    public string? ModelName { get; init; }

    public Core.Models.Effort? Effort { get; init; }

    public DateTimeOffset? AttemptStartedAt { get; init; }

    /// <summary>M3-22j: the task's log folder (<c>.kodemancer/logs/&lt;spec&gt;/&lt;task&gt;</c>), which may not exist yet.</summary>
    public string? LogFolder { get; init; }
}

public enum RunningKind
{
    /// <summary>The feature's run lock is live.</summary>
    Running,

    /// <summary>No run is live and a task waits for the human (NEEDS_YOU).</summary>
    WaitingForYou,

    /// <summary>No run is live and a task is BLOCKED.</summary>
    Blocked,

    /// <summary>No run is live and nothing waits: the next run resumes it.</summary>
    Stopped,
}

/// <summary>The lane's running line as data; <see cref="TaskId"/> null while no task is in flight (planning the next, final verification).</summary>
public sealed record RunningLine(RunningKind Kind, string? TaskId, int Attempt, TaskTier? Tier, string? Model, TaskPhase? Phase);

/// <param name="CapUsd">The feature's spend cap when the caller knows it (a run setting, not on disk).</param>
/// <param name="Fraction">Spend over cap, not clamped; null without a cap.</param>
/// <param name="SkippedLines">Unreadable <c>spend.jsonl</c> lines (a line cut by a crash).</param>
public sealed record SpendView(decimal Usd, decimal? CapUsd, double? Fraction, long Tokens, int SkippedLines)
{
    /// <summary>
    /// M3-24 review F-02: the run's own cap (the launch's, a run setting), apart from <see cref="CapUsd"/>, the limit the run
    /// uses (the smaller of this and the consent's). A raise of the consent changes nothing while this one binds.
    /// </summary>
    public decimal? RunCapUsd { get; init; }

    /// <summary>M3-15: <see cref="RunCapUsd"/> is the project's limit from Settings, not the launch's cap (a raise is made there).</summary>
    public bool RunCapFromSettings { get; init; }
}

/// <summary>M3-15: the run's own cap for a feature (the launch's and Settings', the smaller) and whether Settings' is the one.</summary>
public sealed record RunCap(decimal? Usd, bool FromSettings)
{
    public static RunCap None { get; } = new(null, false);
}

/// <summary>Input plus output tokens of one model across the feature, ordered by model name.</summary>
public sealed record ModelTokens(string Model, long Tokens, decimal Usd);

public enum QueueStatus
{
    /// <summary>Plan approved; starts when the active feature is delivered (M2-29).</summary>
    Approved,

    /// <summary>The planner is at work or waits for answers; no plan yet.</summary>
    Planning,

    /// <summary>A plan is written and waits for approval.</summary>
    AwaitingApproval,

    /// <summary>Also active (two active specs from before M2-29); it resumes after the active one.</summary>
    Active,
}

/// <summary>A feature waiting its turn, in the persisted queue order (M3-08: <c>state/project.queue.json</c>, new features appended by spec id).</summary>
/// <param name="Title">The spec's title, or the planner's request while no spec is written yet.</param>
/// <param name="PlannerQuestions">Open questions from the planner (RPL-033).</param>
public sealed record QueueItem(int Position, string SpecId, string Title, QueueStatus Status, int TaskCount, int PlannerQuestions);

/// <summary>An idea: a spec folder with status IDEA (M3-08), a title and the date it was added as written.</summary>
public sealed record IdeaItem(string SpecId, string Title, string? Date);

/// <summary>Something that waits for the human: a NEEDS_YOU task (kind set), a BLOCKED task or a proposed final fix (code).</summary>
public sealed record NeedsYouItem(string SpecId, string? TaskId, NeedsYouKind? Kind, string Code)
{
    /// <summary>M3-10: what the Needs-you panels show about the waiting task, or about a proposed final fix (its options).</summary>
    public WaitFacts? Facts { get; init; }
}

/// <summary>
/// M3-10: the facts a Needs-you panel shows about one waiting task, read from its state and its file. Data only: the engine's
/// detail text and codes travel here; the panels put them behind "Show details".
/// </summary>
/// <param name="TaskTitle">The task's title from its file (its id when the file is not readable).</param>
/// <param name="Detail">The last wait's detail (a question's text, the scope request's "paths: reason") or the block's.</param>
/// <param name="Since">When the wait began (the needs-you record's time); null for a block, which records none.</param>
/// <param name="Planned">The task's planned tier.</param>
public sealed record WaitFacts(string TaskTitle, string? Detail, DateTimeOffset? Since, TaskTier? Planned)
{
    /// <summary>The reviewer's open findings, in order (the stuck panel leads with the first, DLV-053).</summary>
    public IReadOnlyList<Finding> OpenFindings { get; init; } = [];

    /// <summary>Every try so far with its tier and model (behind Show details).</summary>
    public IReadOnlyList<AttemptRecord> Tries { get; init; } = [];

    /// <summary>The 1-4 ways out generated by code (Q12, <see cref="Unblock.OptionsFor"/>): Retry one tier up is absent on Deep.</summary>
    public IReadOnlyList<UnblockOption> Options { get; init; } = [];

    /// <summary>Rejections counted so far (DLV-070; "turned down 3 times").</summary>
    public int Rejections { get; init; }

    /// <summary>The block's machine code (DLV-008), or null while the task waits.</summary>
    public string? BlockCode { get; init; }

    /// <summary>The task file, for "Change the task" (opened in the user's editor).</summary>
    public string? TaskFile { get; init; }

    /// <summary>A proposed final fix: the fix task's id, which its answer names (DLV-095; the item itself has no task).</summary>
    public string? FixTaskId { get; init; }

    /// <summary>M3-13 review round 2: a held feature's base branch (the one it was kept off); null when unknown.</summary>
    public string? BaseBranch { get; init; }

    /// <summary>M3-33: why a held feature is on hold (the goals not met and what the reviewer saw); null for any other wait.</summary>
    public Finish.HoldFacts? Hold { get; init; }

    /// <summary>M3-11: the host setup the task waits for, as stored (redacted, M2-15 F-03); null for any other wait.</summary>
    public HostSetupRequest? HostSetup { get; init; }

    /// <summary>M3-11: the last time <c>setup-done</c>'s check ran and did not pass; null while it never failed.</summary>
    public DateTimeOffset? CheckFailedAt { get; init; }

    /// <summary>M3-11: what that check printed or why it could not run (the engine's redacted words).</summary>
    public string? CheckOutput { get; init; }

    /// <summary>M3-11: the attempt that waits (it resumes, nothing counted); 0 before the first attempt started.</summary>
    public int Attempt { get; init; }

    /// <summary>M3-34: the files a scope request names, as the engine stored them; empty for any other wait.</summary>
    public IReadOnlyList<string> ScopeAsked { get; init; } = [];

    /// <summary>M3-34: which of them the engine can allow (exact paths) and which it refuses (<see cref="ScopeGrants.Offer"/>).</summary>
    public GrantCheck? ScopeOffer { get; init; }

    /// <summary>M3-39: the files of a same-file question (both the person and the AI changed them), and whether Join both is offered.</summary>
    public IReadOnlyList<string> SameFiles { get; init; } = [];

    public bool SameFileCanJoin { get; init; }

    /// <summary>M3-39: the feature has a final check, so the words may say every goal is checked again.</summary>
    public bool SameFileChecks { get; init; } = true;

    /// <summary>M3-39 (frame 7): a consent covers the feature, so the question says Autonomous never answers it.</summary>
    public bool Autonomous { get; init; }

    /// <summary>M3-22d (gap4/StuckPanel): the AI's last summary, as it wrote it (redacted when stored); null before any result.</summary>
    public string? LastSummary { get; init; }

    /// <summary>M3-22d: what the app decided alone for this task (the stuck panel reads the last question and the rewrite).</summary>
    public IReadOnlyList<Core.Delivery.Autonomy.AloneDecision> Decisions { get; init; } = [];

    /// <summary>M3-22d: the end of the last failing command's output (the tests', or the setup's); null when none is kept.</summary>
    public string? FailureTail { get; init; }

    /// <summary>M3-22d: the last setup run of the task (M3-22a); null when the plan has no setup or it never ran.</summary>
    public Core.Delivery.Setup.SetupResult? LastSetup { get; init; }

    /// <summary>M3-22d: the task's log folder (<c>.kodemancer/logs/&lt;spec&gt;/&lt;task&gt;</c>), which may not exist yet.</summary>
    public string? LogFolder { get; init; }
}

/// <summary>A file or source that could not be read, with its stable code (DLV-008).</summary>
public sealed record SpecProblem(string SpecId, string? File, string Code, string Detail)
{
    /// <summary>M3-35: the feature's own title from its spec, when that was read, so the screen never names it by number.</summary>
    public string? Title { get; init; }
}
