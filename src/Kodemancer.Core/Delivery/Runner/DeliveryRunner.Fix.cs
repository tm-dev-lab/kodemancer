using System.Text;
using Kodemancer.Core.Delivery.Fix;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>M3-33 crash points of <see cref="DeliveryRunner.ApproveFix"/> (test seam, as <see cref="RunnerCrashPoints"/>).</summary>
public static class FixCrashPoints
{
    public const string AfterCommitted = "after_fix_committed";
    public const string AfterFilesWritten = "after_fix_files_written";
    public const string AfterStateSaved = "after_fix_state_saved";

    public static readonly IReadOnlyList<string> All = [AfterCommitted, AfterFilesWritten, AfterStateSaved];
}

public sealed partial class DeliveryRunner
{
    /// <summary>
    /// M3-33: approves the proposed fix of a feature on hold (<see cref="FixPlannerSession"/>), under the feature's run lock. The
    /// fix's tasks join the same feature, never a new one: (1) their files are committed on the feature's branch
    /// (<c>fix(&lt;spec&gt;): ...</c>, a compare-and-swap of its tip, so the tasks are part of the work's history like the plan's),
    /// (2) written into its <c>tasks/</c> folder, (3) one state save adds their states with their approval hashes (DLV-005), records
    /// the round (<see cref="SpecState.Fixes"/>), re-arms the final check (<see cref="FinalVerificationStatus.FixPlanned"/>), drops
    /// the held hand-off and reopens the feature (in progress, delivering). The next run builds the tasks like any other, then the
    /// final check runs again on every goal; only a passing one hands the work off (the base branch rule, <see cref="HeldHandoff"/>).
    /// Every step is idempotent, so approving again after a kill finishes the same round; a step done twice is never redone.
    /// A kill before the state save leaves task files with no task state: a later approval (of the same draft or of another one
    /// asked for since) removes those leftovers from <c>tasks/</c> and from the branch, so only approved tasks remain.
    /// <paramref name="shownDraft"/> is the <see cref="FixDraft.Fingerprint"/> the person approved; a draft that changed since is
    /// refused (<see cref="FixCodes.DraftChanged"/>), nothing changed.
    /// </summary>
    public Result<FixRound, DeliveryError> ApproveFix(string specId, string approvedBy, string? shownDraft = null)
    {
        // M2-29: reopening a feature takes the project's one delivery slot, so it is refused while another feature holds it
        // (another_feature_active) or a run holds the project lock (lock_held); the project lock is taken before the spec's.
        var gate = ProjectGate.Enter(_parts.Paths, specId, _parts.Options.Probe);
        if (!gate.TryGetValue(out var projectLock))
            return gate.Error;
        using var _ = projectLock;
        var locked = RunLock.Acquire(_parts.Paths.LockFile(specId), _parts.Options.Probe);
        if (!locked.TryGetValue(out var runLock))
            return locked.Error;
        using (runLock)
        {
            var store = new FixPlanStore(_parts.Paths, specId);
            var loaded = store.Load();
            if (!loaded.TryGetValue(out var plan))
                return loaded.Error;
            var state = new RunState(_parts.Store, specId, _parts.Events, _parts.TaskLog);
            if (state.Load() is { } broken)
                return broken;
            // The state was saved before a kill (only the plan's mark is left), or the round is approved and still being built.
            // Once the feature is held again after that round, its approved plan is spent: a new round must be planned.
            if (plan is { Draft: not null } && state.State.Fixes.FirstOrDefault(r => r.Round == plan.Round) is { } done
                && (!plan.Approved || state.State.Status != SpecStatus.Completed))
                return Approved(store, plan, done);
            if (plan is not { Draft: { } draft, Approved: false })
                return new DeliveryError(FixCodes.NoDraft, $"`{specId}` has no proposed fix waiting for approval");
            if (shownDraft is not null && !string.Equals(shownDraft, draft.Fingerprint(), StringComparison.Ordinal))
                return new DeliveryError(FixCodes.DraftChanged, $"the proposed fix of `{specId}` changed since it was shown; nothing was approved");
            if (plan.Round != state.State.Fixes.Count + 1)
                return new DeliveryError(FixCodes.DraftStale, $"the proposed fix of `{specId}` is for round {plan.Round}; plan the fix again");
            var feature = FixFeature.Load(_parts.Main, _parts.Paths, specId);
            if (!feature.TryGetValue(out var f))
                return feature.Error;
            var folder = $"{WritePlanFolder(specId)}/tasks";
            var files = draft.Tasks.ToDictionary(t => $"{folder}/{t.FileName}", t => Encoding.UTF8.GetBytes(t.Content), StringComparer.Ordinal);
            // Task files with no task state (in the checkout or on the branch) are an interrupted approval's: they go, unless the
            // draft writes the same path again (its bytes then replace them).
            var leftovers = Leftovers(f, folder);
            if (!leftovers.TryGetValue(out var stale))
                return leftovers.Error;
            var removed = stale.Where(path => !files.ContainsKey(path)).ToList();
            if (draft.Tasks.FirstOrDefault(t => f.TakenIds.Contains(t.TaskId, StringComparer.OrdinalIgnoreCase)) is { } taken)
                return new DeliveryError(FixCodes.DraftStale, $"task id {taken.TaskId} is already used by `{specId}`; plan the fix again");
            var docs = draft.Tasks.Select(t => TaskDocument.Parse(t.Content)).ToList();
            if (docs.Where(d => !d.IsSuccess).Select(d => d.Error).FirstOrDefault() is { } bad)
                return bad;
            if (f.Check([.. docs.Select(d => d.Value)]).Errors is [var first, ..])
                return new DeliveryError(first.Code, first.Detail);

            if (Commit(specId, files, removed, draft.Title, plan.Round) is { } notCommitted)
                return notCommitted;
            _parts.Options.CrashPoint?.Invoke(FixCrashPoints.AfterCommitted);
            if (RemoveLeftovers(specId, f.Leftovers, draft) is { } notRemoved)
                return notRemoved;
            foreach (var t in draft.Tasks)
            {
                if (WriteTask(specId, t) is { } notWritten)
                    return notWritten;
            }
            _parts.Options.CrashPoint?.Invoke(FixCrashPoints.AfterFilesWritten);

            var round = new FixRound(plan.Round, draft.Title, [.. draft.Tasks.Select(t => t.TaskId)], _parts.Options.Clock(), approvedBy);
            var s = state.State;
            var added = draft.Tasks.Select(t => new TaskState { TaskId = t.TaskId, ApprovalHash = AtomicFile.Hash(Encoding.UTF8.GetBytes(t.Content)) });
            var reopened = s with
            {
                Status = SpecStatus.InProgress,
                Delivering = true,
                Parked = null,
                Handoff = null,
                Final = s.Final! with { Status = FinalVerificationStatus.FixPlanned, At = _parts.Options.Clock() },
                Tasks = [.. s.Tasks, .. added],
                Fixes = [.. s.Fixes, round],
            };
            if (state.Replace(reopened) is { } notSaved)
                return notSaved;
            _parts.Options.CrashPoint?.Invoke(FixCrashPoints.AfterStateSaved);
            return Approved(store, plan, round);
        }
    }

    private static Result<FixRound, DeliveryError> Approved(FixPlanStore store, FixPlanState plan, FixRound round) =>
        plan.Approved || store.Save(plan with { Approved = true }) is not { } notMarked ? round : notMarked;

    private static string WritePlanFolder(string specId) => $"{DeliveryPaths.FolderName}/specs/{specId}";

    /// <summary>The repository paths of task files with no task state: the checkout's, and the branch tip's.</summary>
    private Result<IReadOnlyList<string>, DeliveryError> Leftovers(FixFeature f, string folder)
    {
        var known = f.State.Tasks.Select(t => t.TaskId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = GitFileCommit.FileNames(_parts.Main, f.Tip, folder);
        if (!names.TryGetValue(out var onBranch))
            return new DeliveryError(names.Error.Code, names.Error.Detail);
        IReadOnlyList<string> paths = [.. onBranch.Where(n => n.EndsWith(".md", StringComparison.Ordinal) && !known.Contains(Path.GetFileNameWithoutExtension(n)))
            .Concat(f.Leftovers.Select(id => id + ".md")).Distinct(StringComparer.Ordinal).Select(n => $"{folder}/{n}")];
        return Result.Ok<IReadOnlyList<string>, DeliveryError>(paths);
    }

    /// <summary>Between steps 1 and 2: leftover task files go from <c>tasks/</c>, except one this draft writes with the same bytes.</summary>
    private DeliveryError? RemoveLeftovers(string specId, IReadOnlyList<string> leftovers, FixDraft draft)
    {
        foreach (var id in leftovers)
        {
            var path = _parts.Paths.TaskFile(specId, id);
            var read = AtomicFile.Read(path);
            if (!read.TryGetValue(out var now))
                return read.Error;
            if (!now.Exists || draft.Tasks.FirstOrDefault(t => string.Equals(t.TaskId, id, StringComparison.Ordinal)) is { } mine
                && now.Bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(mine.Content)))
                continue;
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new DeliveryError(DeliveryCodes.IoError, ex.Message);
            }
        }
        return null;
    }

    /// <summary>
    /// Step 1: the fix's task files on the feature's branch (leftovers removed), unless its tip already holds exactly that (a
    /// kill after the move).
    /// </summary>
    private DeliveryError? Commit(string specId, IReadOnlyDictionary<string, byte[]> files, IReadOnlyList<string> removed, string title, int round)
    {
        var refName = "refs/heads/" + WorktreeLayout.IntegrationBranch(specId);
        var tip = GitRefs.Tip(_parts.Main, refName);
        if (!tip.TryGetValue(out var sha) || sha is null)
            return new DeliveryError(Integration.IntegrationCodes.BaseMissing, $"{WorktreeLayout.IntegrationBranch(specId)} cannot be read");
        var same = GitFileCommit.Holds(_parts.Main, sha, files, removed);
        if (!same.TryGetValue(out var already))
            return new DeliveryError(same.Error.Code, same.Error.Detail);
        if (already)
            return null;
        var commit = GitFileCommit.Create(_parts.Main, sha, files, $"fix({specId}): fix {round} approved - {title.ReplaceLineEndings(" ")}", _parts.Identity,
            _parts.Options.Clock(), removed);
        if (!commit.TryGetValue(out var made))
            return new DeliveryError(commit.Error.Code, commit.Error.Detail);
        var moved = GitRefs.AdvanceFromExpected(_parts.Main, refName, sha, made, $"kodemancer: approve fix {round} of {specId}", _parts.Identity);
        return moved.IsSuccess ? null : new DeliveryError(moved.Error.Code, moved.Error.Detail);
    }

    /// <summary>Step 2: one task file, written atomically; the same bytes already there are left alone, other bytes are refused.</summary>
    private DeliveryError? WriteTask(string specId, FixTaskFile task)
    {
        var path = _parts.Paths.TaskFile(specId, task.TaskId);
        var bytes = Encoding.UTF8.GetBytes(task.Content);
        var now = AtomicFile.Read(path);
        if (!now.TryGetValue(out var current))
            return now.Error;
        if (current.Exists && current.Bytes.AsSpan().SequenceEqual(bytes))
            return null;
        if (current.Exists)
            return new DeliveryError(FixCodes.DraftStale, $"{task.FileName} already exists with other content; it is not overwritten");
        var written = AtomicFile.Write(path, bytes, null);
        return written.IsSuccess ? null : written.Error;
    }
}
