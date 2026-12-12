using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Finish;

/// <summary>One task of the feature as the final check, the delivery and the report show it.</summary>
/// <param name="Number">Its place in the feature (1-based, the plan's order); the final-fix task comes last.</param>
/// <param name="Commit">The integration commit on the feature's branch (principle 3: Git, never the file); null when not delivered.</param>
/// <param name="Usd">Its spend; null when the spend log cannot be read (never a false $0.00).</param>
/// <param name="Proof">The task's proof commands, as the plan lists them.</param>
/// <param name="Models">The AI models of its tries, in order, each once.</param>
public sealed record FinishTask(string TaskId, string Title, int Number, DeliveryTaskStatus Status, string? Commit, decimal? Usd, int Tries,
    bool IsFix, IReadOnlyList<string> Proof, IReadOnlyList<string> Models)
{
    public bool IsDelivered => Commit is not null;

    /// <summary>M3-22h: the planner's short name for the proof (the card's "Proof: the cart test"); null when it wrote none.</summary>
    public string? ProofName { get; init; }
}

/// <summary>
/// M3-13: the facts of one feature's end, read from its spec folder, its state, Git, its spend and price logs and its run lock:
/// the final check (frame 7), the delivery to the user's branch (frame 8) and the final report (gap2/FinalReport). Codes,
/// ids and numbers only; the words are <see cref="FinishText"/>'s.
/// </summary>
/// <param name="Proof">The proof list the final verification reruns, in the engine's order (every task's, each command once).</param>
/// <param name="CapUsd">The feature's spending limit (the run's cap and the consent's, the smaller); null without one.</param>
/// <param name="Running">The feature's run lock is live (the app's run or the command line's).</param>
/// <param name="Autonomous">A consent covers the feature (its own or the project's): it ran on its own.</param>
public sealed record FinishFacts(
    string SpecId,
    string Title,
    SpecStatus Status,
    IReadOnlyList<FinishTask> Tasks,
    IReadOnlyList<GlobalCriterion> Goals,
    IReadOnlyList<string> Proof,
    FinalVerificationState? Final,
    HandoffState? Handoff,
    string? BaseBranch,
    decimal? Usd,
    decimal? CapUsd,
    IReadOnlyList<UnpricedModel> Unpriced,
    DateTimeOffset? ApprovedAt,
    bool Running,
    bool Autonomous)
{
    /// <summary>Notes the reviewer raised that did not block (LOW or out of the diff), in task order, as written (redacted by the engine).</summary>
    public IReadOnlyList<string> Observations { get; init; } = [];

    /// <summary>The reviewer model of the feature's tasks (the last one recorded); null when unknown.</summary>
    public string? ReviewerModel { get; init; }

    /// <summary>When the earliest task that needed another try started that try; null when every task passed on its first.</summary>
    public DateTimeOffset? RetriedAt { get; init; }

    /// <summary>Where the user's branch was when the plan was approved (the "fast-forward from" in the details); null when unknown.</summary>
    public string? BaseSha { get; init; }

    /// <summary>How many tasks needed another try.</summary>
    public int Retried { get; init; }

    /// <summary>M3-33: the fixes the person approved for this feature after it was held, in order (their tasks are planned tasks).</summary>
    public IReadOnlyList<FixRound> Fixes { get; init; } = [];

    /// <summary>M3-39: the same-file question (asked, being applied, or delivered with it); null when none was asked.</summary>
    public SameFileQuestion? SameFile { get; init; }

    /// <summary>M3-39: the feature's file backups (the versions the person did not keep, for Restore).</summary>
    public IReadOnlyList<FileBackup> Backups { get; init; } = [];

    /// <summary>M3-33: why the feature is on hold; null unless its hand-off held it.</summary>
    public HoldFacts? Hold => HoldFacts.Of(Handoff?.Code, Final, Goals, Tasks.Count, Fixes.Count);

    /// <summary>M3-33: the tasks of the approved fixes.</summary>
    public IReadOnlySet<string> FixTaskIds => Fixes.SelectMany(r => r.TaskIds).ToHashSet(StringComparer.Ordinal);

    /// <summary>The planned tasks (the final-fix task apart).</summary>
    public IReadOnlyList<FinishTask> Planned => Tasks.Where(t => !t.IsFix).ToList();

    /// <summary>The final-fix task once it is in the feature (proposed tasks are not: it is only in <see cref="Final"/>).</summary>
    public FinishTask? FixTask => Tasks.FirstOrDefault(t => t.IsFix);

    public int DeliveredCount => Tasks.Count(t => t.IsDelivered);

    /// <summary>Every planned task is on the feature's branch and the plan has overall goals: the final check is due, running or done.</summary>
    public bool AtFinalCheck => Goals.Count > 0 && !NoFinalCheck && Planned.Count > 0 && Planned.All(t => t.IsDelivered);

    public bool IsCompleted => Status == SpecStatus.Completed;

    /// <summary>
    /// M3-13 review F-05: finished with no final check saved (no overall goals, so the engine skipped it; or a run without it,
    /// such as the command line without <c>--final-verification</c> or a feature delivered before the app ran it).
    /// </summary>
    public bool NoFinalCheck => IsCompleted && Final is null;

    /// <summary>A plain identity of what is drawn: a reload whose signature is the same redraws nothing.</summary>
    public string Signature => string.Join('|', Status, Running, Final?.Status, Final?.At, Final?.ConfirmedBy, Handoff?.Code, Handoff?.At,
        string.Join(',', Tasks.Select(t => t.TaskId + ":" + t.Status + ":" + t.Commit + ":" + t.Tries)), Usd, CapUsd, Fixes.Count,
        string.Join(',', Unpriced.Select(u => u.Connection + "/" + u.Model + (u.Partly ? "~" : string.Empty))),
        SameFile?.State.Id, SameFile?.State.Stage, SameFile?.State.AskedAgain, SameFile?.Diffs.Count,
        string.Join(',', SameFile?.State.Files.Select(f => f.Choice + ":" + f.Joined) ?? []),
        string.Join(',', Backups.Select(b => b.Id + (b.RestoredAt is null ? string.Empty : "+"))));
}

/// <summary>Stable codes of the final check's and the delivery's coded errors (shown behind "Show details", never in the sentence).</summary>
public static class FinishCodes
{
    /// <summary>The feature's spec, tasks or state could not be read.</summary>
    public const string FeatureUnreadable = "feature_unreadable";

    /// <summary>The report file could not be written.</summary>
    public const string ReportNotSaved = "report_not_saved";
}
