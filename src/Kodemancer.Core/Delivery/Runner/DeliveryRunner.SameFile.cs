using Kodemancer.Core.Models;
using Kodemancer.Core.Git;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// M3-39 (owner, 2026-12-11): "you and the AI changed the same file". Asked at the hand-off, in every mode (Autonomous included:
/// the app never answers it), for the person's uncommitted changes where their branch is checked out and for their own commits on
/// it; answered here (<see cref="AnswerSameFile"/>), applied by the next run (<see cref="SameFileStep"/>), delivered by the hand-off.
/// </summary>
public sealed partial class DeliveryRunner
{
    /// <summary>
    /// Records the person's answer, under the run lock (compare-before-write). <paramref name="choices"/> names every asked file;
    /// Join both only where it can join. <paramref name="shown"/>, the <see cref="SameFileState.Fingerprint"/> the person saw: a
    /// question that changed since is refused (<see cref="SameFileCodes.Changed"/>), nothing recorded. The same answer twice is kept once.
    /// </summary>
    public Result<SameFileState, DeliveryError> AnswerSameFile(string specId, IReadOnlyDictionary<string, SameFileChoice> choices, string? shown)
    {
        ArgumentNullException.ThrowIfNull(choices);
        var locked = RunLock.Acquire(_parts.Paths.LockFile(specId), _parts.Options.Probe);
        if (!locked.TryGetValue(out var runLock))
            return locked.Error;
        using (runLock)
        {
            var state = new RunState(_parts.Store, specId, _parts.Events, _parts.TaskLog);
            if (state.Load() is { } broken)
                return broken;
            if (state.State.SameFile is not { } q || state.State.Handoff is not { IsSameFile: true })
                return new DeliveryError(SameFileCodes.NotAsked, $"{specId} asks nothing about a file both sides changed");
            if (shown is not null && shown != q.Fingerprint)
                return new DeliveryError(SameFileCodes.Changed, "the files changed since the question was shown; look at it again");
            if (choices.Count != q.Files.Count || q.Files.Any(f => !choices.ContainsKey(f.Path)))
                return new DeliveryError(SameFileCodes.InvalidAnswer, "an answer names every file asked about, and only those");
            if (q.Files.FirstOrDefault(f => choices[f.Path] == SameFileChoice.Join && !f.CanJoin) is { } cannot)
                return new DeliveryError(SameFileCodes.InvalidAnswer, $"{cannot.Path} cannot be joined (binary, or one side removed it): keep one version");
            var answered = q with
            {
                Stage = SameFileStage.Answered,
                AnsweredAt = _parts.Options.Clock(),
                AskedAgain = null,
                Files = q.Files.Select(f => f with { Choice = choices[f.Path] }).ToList(),
            };
            if (q.Stage == SameFileStage.Answered && q.Files.All(f => f.Choice == choices[f.Path]))
                return q;
            if (q.Stage != SameFileStage.Asked)
                return new DeliveryError(SameFileCodes.NotAsked, $"{specId} already has an answer being applied");
            return state.Replace(state.State with { SameFile = answered }) is { } notSaved ? notSaved : answered;
        }
    }

    /// <summary>
    /// Restore: puts backup <paramref name="backupId"/>'s exact bytes back in the project folder (only there: no commit, no branch),
    /// under the feature's run lock so no run writes the same file meanwhile. What the file holds now is backed up first.
    /// </summary>
    public Result<FileBackup, DeliveryError> RestoreBackup(string specId, string backupId)
    {
        var locked = RunLock.Acquire(_parts.Paths.LockFile(specId), _parts.Options.Probe);
        if (!locked.TryGetValue(out var runLock))
            return locked.Error;
        using (runLock) // each backup names the folder it belongs in (a linked worktree too: review F-04)
            return new FileBackups(_parts.Paths, specId).Restore(_parts.Main.WorkingDirectory ?? _parts.Main.OpenedPath, backupId, _parts.Options.Clock());
    }

    /// <summary>What the hand-off needs: whether to ask about the person's commits, and the answered working files whose versions are kept.</summary>
    private SameFileHandoff SameFileContext(RunState state)
    {
        var s = state.State;
        var backups = new FileBackups(_parts.Paths, s.SpecId);
        var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        var tip = GitRefs.Tip(_parts.Main, "refs/heads/" + Kodemancer.Core.Git.Worktrees.WorktreeLayout.IntegrationBranch(s.SpecId)).TryGetValue(out var t) ? t : null;
        var baseTip = s.BaseBranch is { } b && GitRefs.Tip(_parts.Main, "refs/heads/" + b).TryGetValue(out var bt) ? bt : null;
        // The answer holds only for the versions it was given for: every answered file as the answer left it on the feature's branch
        // (never a newer AI version than the one shown; a later fix of the app's that leaves those files alone keeps it) and the
        // person's branch where it was asked; else the hand-off asks again.
        var applied = s.SameFile is { Stage: SameFileStage.Applied } a && tip is not null && (a.Source == SameFileSource.Committed || baseTip == a.BaseTip)
            && SameAnswered(a, tip) ? a : null;
        if (applied is { Source: SameFileSource.Uncommitted } q)
        {
            foreach (var f in q.Files.Where(f => f.Choice is not null))
            {
                if (f.Mine is null)
                    resolved[f.Path] = SameFileFacts.Absent;
                else if (backups.Holds(f.Mine.Sha256)) // the person's version is kept and still reads back exactly
                    resolved[f.Path] = f.Mine.Sha256;
            }
        }
        var question = applied?.Id ?? FileBackups.DeliveryKey(tip);
        return new SameFileHandoff(AskCommitted: s.Final is not null)
        {
            Resolved = resolved,
            // Review F-02: shown, so the person can restore it (an ignored file, a staged copy); only the app's own files stay hidden.
            Backup = (path, folder, bytes, kind) => backups.Save(path, kind, bytes, question, shown: !SameFileFacts.AppOwned(path), _parts.Options.Clock(),
                folder).IsSuccess,
            CrashPoint = _parts.Options.CrashPoint,
        };
    }

    /// <summary>Every answered file is the same blob (or as absent) at <paramref name="tip"/> as where the answer put the feature.</summary>
    private bool SameAnswered(SameFileState q, string tip)
    {
        var answeredAt = q.Commit ?? q.Tip;
        if (tip == answeredAt)
            return true;
        foreach (var f in q.Files)
        {
            var now = GitSameFile.Read(_parts.Main, tip, f.Path);
            var then = GitSameFile.Read(_parts.Main, answeredAt, f.Path);
            if (!now.TryGetValue(out var n) || !then.TryGetValue(out var t) || n?.Blob != t?.Blob)
                return false;
        }
        return true;
    }

    /// <summary>
    /// The question as the state keeps it after <paramref name="handoff"/>: a same-file hand-off keeps an open question with the same
    /// facts (its answer too) or asks a new one; a delivery marks an applied answer delivered; any other outcome drops an unanswered one.
    /// </summary>
    private static SameFileState? QuestionAfter(SameFileState? q, HandoffState handoff)
    {
        if (handoff.IsSameFile)
        {
            var source = handoff.SameFileSource ?? SameFileSource.Uncommitted;
            var fingerprint = SameFileState.Of(source, handoff.Tip ?? "", handoff.BaseTip ?? "", handoff.SameFiles);
            if (q is { Stage: SameFileStage.Asked or SameFileStage.Answered } open && open.Fingerprint == fingerprint && open.RunIn == handoff.SameFileFolder)
                return open;
            // An answer not applied (the files changed meanwhile) asks a new question that still says why.
            return new SameFileState(fingerprint, source, handoff.Tip ?? "", handoff.BaseTip ?? "", handoff.SameFiles, SameFileStage.Asked, handoff.At)
            {
                AskedAgain = q is { Stage: SameFileStage.Asked } before ? before.AskedAgain : null,
                RunIn = handoff.SameFileFolder,
            };
        }
        if (handoff.IsDelivered && q is { Stage: SameFileStage.Applied })
            return q with { Stage = SameFileStage.Delivered };
        return q is { Stage: SameFileStage.Asked } ? null : q;
    }

    /// <summary>M3-39: an answer is applied before the final check, in the run that follows it.</summary>
    private Task<RunReport> ApplySameFileAsync(RunState state, RunReport completed, CancellationToken ct) =>
        state.State.SameFile is { Stage: SameFileStage.Answered or SameFileStage.Committing }
            ? new SameFileStep(_parts, state, ct).RunAsync(completed)
            : Task.FromResult(completed);
}
