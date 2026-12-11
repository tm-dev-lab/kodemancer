using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Intake;

namespace Kodemancer.Presentation.Finish;

/// <summary>One file of the question (gap3/SameFile 3 and 4): its name, whether Join both is offered, and its differences.</summary>
public sealed record SameFileRow(string Path, bool CanJoin, SameFileDiff? Diff)
{
    public bool HasDiff => Diff is not null;

    public string DiffHeading => SameFileText.DiffHeading(Path);

    /// <summary>"Join both keeps your new line and my new line."; empty when Join both is not offered for it.</summary>
    public string JoinKeeps => CanJoin && Diff is { } d ? SameFileText.JoinKeeps(d) : string.Empty;

    public IReadOnlyList<DiffLine> MineLines => Diff?.Mine.Lines ?? [];

    public IReadOnlyList<DiffLine> AiLines => Diff?.Ai.Lines ?? [];
}

/// <summary>A step of the answer being applied (frame 5): done, under way or still to come.</summary>
public sealed record SameFileStep(string Text, StepState State)
{
    public bool IsDone => State == StepState.Done;

    public bool IsNow => State == StepState.Now;

    public bool IsTodo => State == StepState.Todo;
}

/// <summary>A backup the person can put back (frame 6): "Your version of README.md is saved in a backup — Restore".</summary>
public sealed record BackupLine(FileBackup Backup)
{
    public string Id => Backup.Id;

    public bool Restored => Backup.RestoredAt is not null;

    public string Text => Restored ? SameFileText.Restored(Backup) : SameFileText.SavedInBackup(Backup);

    /// <summary>Narrator's name for the Restore link: "Restore your version of README.md".</summary>
    public string RestoreName => SameFileText.RestoreName(Backup);
}

/// <summary>
/// M3-39: the question's card (gap3/SameFile 1-5, 7). Asked: the sentence, the three choices (Join both only where every file can
/// be joined), the per-file choices behind details and the differences. Answered: what is being done, with its steps.
/// </summary>
public sealed record SameFileCard(
    string Id,
    bool Asked,
    string Question,
    string Which,
    string JoinHint,
    bool CanJoinAll,
    IReadOnlyList<SameFileRow> Files,
    string AskedAgain,
    string Code)
{
    public bool Many => Files.Count > 1;

    public bool HasAskedAgain => AskedAgain.Length > 0;

    /// <summary>One file with differences to show: "See the differences" under the choices (frames 1 and 2).</summary>
    public SameFileRow? Only => Files is [{ } one] ? one : null;

    public bool CanSeeDifferences => Only is { HasDiff: true };

    public string Applying { get; init; } = string.Empty;

    public string YouChose { get; init; } = string.Empty;

    public IReadOnlyList<SameFileStep> Steps { get; init; } = [];

    /// <summary>"Then I check every goal again." under "Use these choices"; empty when the feature has no final check.</summary>
    public string ThenCheck { get; init; } = SameFileText.ThenCheckAgain;
}

public static class SameFileDisplay
{
    /// <summary>The card of a question that is open (asked, or answered and not yet delivered); null otherwise.</summary>
    public static SameFileCard? Card(SameFileQuestion? question, IReadOnlyList<FileBackup> backups, FinalVerificationState? final, bool autonomous)
    {
        if (question?.State is not { Stage: not SameFileStage.Delivered } q)
            return null;
        ArgumentNullException.ThrowIfNull(backups);
        var rows = q.Files.Select(f => new SameFileRow(f.Path, f.CanJoin, question.Diffs.GetValueOrDefault(f.Path))).ToList();
        var which = (q.Files.Count == 1 ? SameFileText.WhichOne : SameFileText.WhichMany) + (autonomous ? " " + SameFileText.AutonomousNever : string.Empty);
        var canJoinAll = q.Files.All(f => f.CanJoin);
        var checks = final is not null;
        var hint = canJoinAll ? SameFileText.JoinHint(q.Files.Count, checks) : q.Files.Count == 1 ? SameFileText.CannotJoin : SameFileText.SomeCannotJoin;
        var asked = q.Stage == SameFileStage.Asked;
        var card = new SameFileCard(q.Id, asked, SameFileText.Question(q.Files.Select(f => f.Path).ToList()), which, hint, canJoinAll, rows,
            asked && q.AskedAgain is { } again ? SameFileText.AskedAgain(again) : string.Empty,
            asked && q.AskedAgain is { } code ? FinishText.Code(code) : string.Empty) { ThenCheck = SameFileText.ThenCheck(checks) };
        return asked ? card : card with { Applying = SameFileText.Applying(q, checks), YouChose = SameFileText.YouChose(q), Steps = Steps(q, backups, final) };
    }

    /// <summary>
    /// Frame 5's steps from what is saved: the backups of this answer, the joined versions, the answer on the feature's branch, and a
    /// final check made after it. The first step not done is the one under way.
    /// </summary>
    public static IReadOnlyList<SameFileStep> Steps(SameFileState q, IReadOnlyList<FileBackup> backups, FinalVerificationState? final)
    {
        ArgumentNullException.ThrowIfNull(q);
        ArgumentNullException.ThrowIfNull(backups);
        var mine = backups.Where(b => b.Question == q.Id && b.Shown).Select(b => b.Path).ToHashSet(StringComparer.Ordinal);
        var parts = new List<(string Text, bool Done)> { (SameFileText.StepSaved(q), q.Stage >= SameFileStage.Committing || q.Files.All(f => mine.Contains(f.Path))) };
        if (q.Files.Any(f => f.Choice == SameFileChoice.Join))
            parts.Add((SameFileText.StepJoining(q), q.Stage >= SameFileStage.Committing || q.Files.Where(f => f.Choice == SameFileChoice.Join).All(f => f.Joined is not null)));
        if (q.ChecksAgain && final is not null) // no final check: nothing is checked again, so no such step
            parts.Add((SameFileText.StepChecking, q.Stage >= SameFileStage.Applied && final is { Status: FinalVerificationStatus.Passed } f && f.At >= (q.AnsweredAt ?? q.At)));
        parts.Add((SameFileText.StepPutting, q.Stage == SameFileStage.Delivered));
        var now = parts.FindIndex(p => !p.Done);
        return parts.Select((p, i) => new SameFileStep(p.Text, p.Done ? StepState.Done : i == now ? StepState.Now : StepState.Todo)).ToList();
    }

    /// <summary>
    /// Frame 6: what the delivery did not keep, each with Restore (or saying it is back): the versions the person's answer did not
    /// keep, and the files it replaced without asking (an ignored file, a staged copy: review F-02) for this answer or, with no answer,
    /// for the delivery of <paramref name="tip"/>. The app's own files are never offered.
    /// </summary>
    public static IReadOnlyList<BackupLine> Restores(SameFileState? q, IReadOnlyList<FileBackup> backups, string? tip = null)
    {
        ArgumentNullException.ThrowIfNull(backups);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (q is { Stage: SameFileStage.Delivered or SameFileStage.Applied })
            keys.Add(q.Id);
        if (tip is not null)
            keys.Add(FileBackups.DeliveryKey(tip));
        return backups.Where(b => keys.Contains(b.Question) && b.Shown && b.Kind is BackupKind.Yours or BackupKind.Ai or BackupKind.Replaced or BackupKind.Staged)
            .GroupBy(b => (b.Path, b.Kind)).Select(g => new BackupLine(g.OrderBy(b => b.At).Last())).ToList();
    }
}
