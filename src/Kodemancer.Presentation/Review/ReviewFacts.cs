using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Runner;

namespace Kodemancer.Presentation.Review;

/// <summary>Where a task stands for the Review page.</summary>
public enum ReviewStage
{
    /// <summary>Not tested and reviewed yet: nothing to review (the empty state).</summary>
    NotReviewed,

    /// <summary>Tested and approved, not yet added to the feature (Approved, Integrating, or another wait).</summary>
    Approved,

    /// <summary>Supervised: tested and approved, waiting for the person to accept it (NEEDS_YOU, acceptance).</summary>
    WaitingForYou,

    /// <summary>Its integration commit is on the feature's branch (principle 3: Git, never the file).</summary>
    Delivered,
}

/// <summary>Which task the Review page shows.</summary>
public sealed record ReviewTarget(string SpecId, string TaskId);

/// <summary>
/// M3-12: the facts of one task for the Review page, read from its files, its state, Git (the integration commit and the
/// receipt committed inside it, M2-13) and the spend log. Codes, ids and numbers only; the words are <see cref="ReviewText"/>'s.
/// </summary>
/// <param name="TaskNumber">The task's place in the feature (1-based) and the feature's task count ("Task 3 of 5").</param>
/// <param name="Commit">The integration commit when delivered.</param>
/// <param name="Receipt">The receipt committed with the integration commit; null before delivery, or when it is missing.</param>
/// <param name="Criteria">"Done when": the receipt's, else the task file's with the AI's cited evidence (what the receipt will hold).</param>
/// <param name="Options">Supervised: the code-generated ways out of the acceptance wait (<see cref="Unblock.OptionsFor"/>).</param>
/// <param name="Usd">The task's spend; null when the spend log could not be read (the cost is not shown, never a false $0.00).</param>
/// <param name="DiffBase">The diff's two ends: the feature's branch tip and the reviewed SHA; when delivered, null and the commit (its parent is read with the diff).</param>
public sealed record ReviewFacts(
    string SpecId,
    string FeatureTitle,
    string TaskId,
    string Title,
    int TaskNumber,
    int TaskCount,
    ReviewStage Stage,
    TaskState State,
    string? Commit,
    Receipt? Receipt,
    IReadOnlyList<CriterionCoverage> Criteria,
    IReadOnlyList<string> Proof,
    decimal? Usd,
    IReadOnlyList<UnblockOption> Options,
    string? DiffBase,
    string? DiffHead)
{
    /// <summary>The receipt of a delivered task could not be read (the proof panel says so; the code is behind Show details).</summary>
    public PresentationError? ReceiptProblem { get; init; }

    /// <summary>The SHA the app tested (the receipt's, else the state's).</summary>
    public string? TestedSha => Receipt?.TestedSha ?? State.TestedSha;

    /// <summary>The SHA the reviewer approved (the receipt's, else the state's).</summary>
    public string? ReviewedSha => Receipt is { Review.ReviewedSha: { Length: > 0 } r } ? r : State.ReviewedSha;

    /// <summary>The tries, with their tier and model (the receipt's list, else the state's).</summary>
    public IReadOnlyList<AttemptRecord> Attempts => Receipt is { Attempts.Count: > 0 } r ? r.Attempts : State.AttemptLog;

    /// <summary>The reviewer's model (the receipt's, else the state's); null when unknown.</summary>
    public string? ReviewerModel => Receipt is { Review.ReviewerModel: { Length: > 0 } m } ? m : State.ReviewerModel;

    /// <summary>M3-34: the files the person allowed for the task beyond its plan (the receipt's, else the state's).</summary>
    public IReadOnlyList<string> Granted => Receipt is { AllowedByPerson.Count: > 0 } r ? r.AllowedByPerson : ScopeGrants.Granted(State);

    /// <summary>The feature's integration commit message prefix found it: the change is in the feature for good.</summary>
    public bool IsDelivered => Stage == ReviewStage.Delivered;

    /// <summary>A plain identity of what is drawn: a reload whose signature is the same redraws nothing (M3-06 F-01).</summary>
    public string Signature => string.Join('|', Stage, State.Status, Commit, TestedSha, ReviewedSha, Attempts.Count, State.Findings.Count, Usd, Granted.Count);
}

/// <summary>The lab that made each model, for "built by … · reviewed by …"; null when the catalog does not know it.</summary>
public delegate string? LabOf(string model);
