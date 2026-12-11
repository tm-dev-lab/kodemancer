using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Runner;

public enum UnblockKind
{
    /// <summary>Reopen the task (DLV-075) on the planned tier (O2 b), with the human's note.</summary>
    Retry,

    /// <summary>Reopen with the next attempts at least one tier above the last one.</summary>
    RetryHigherTier,

    /// <summary>Reopen after the human edits the task file; the run parks it as <c>external_edit</c> until it is approved again (DLV-005).</summary>
    ReviseTask,

    /// <summary>Resume a waiting task where it parked, with the human's note (or accept a delivery that waits for them).</summary>
    Continue,

    /// <summary>M3-34: resume a scope request with its exact paths allowed for this task only (<see cref="ScopeGrants"/>).</summary>
    AllowFiles,
}

/// <summary>One code-generated way out of a block or a wait (Q12); <see cref="Id"/> is what <c>unblock --option</c> names.</summary>
public sealed record UnblockOption(string Id, UnblockKind Kind, string Label);

/// <summary>
/// Q12 (no model recovery in M2): the options come from the facts in the task state, at most 4, and each one is a typed
/// transition applied here. Pure. Abandon and skip are not offered: a skipped task never gets an integration commit, so
/// its dependents could never be released (DLV-003); dropping a spec is a spec-level action, not a task transition.
/// </summary>
public static class Unblock
{
    private static readonly UnblockOption Retry = new("retry", UnblockKind.Retry, "Retry on the planned tier, with a note");
    private static readonly UnblockOption Higher = new("retry_higher_tier", UnblockKind.RetryHigherTier, "Retry one tier up, with a note");
    private static readonly UnblockOption Revise = new("revise_task", UnblockKind.ReviseTask, "Edit the task file (objective, criteria, scope or proof), approve it again, then retry");
    private static readonly UnblockOption Continue = new("continue", UnblockKind.Continue, "Continue where the task stopped, with a note");
    private static readonly UnblockOption Accept = new("accept", UnblockKind.Continue, "Accept the reviewed work and integrate it");
    private static readonly UnblockOption AllowFiles = new(AllowFilesId, UnblockKind.AllowFiles,
        "Allow the files the task asked for, for this task only, and continue");

    /// <summary>M3-34: the option that grants a scope request's exact paths.</summary>
    public const string AllowFilesId = "allow_files";

    /// <summary>The tier of the last attempt, or the planned one.</summary>
    public static TaskTier LastTier(TaskState task, TaskTier planned) => task.AttemptLog.Count > 0 ? task.AttemptLog[^1].Tier : planned;

    public static IReadOnlyList<UnblockOption> OptionsFor(TaskState task, TaskTier planned)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.Status == DeliveryTaskStatus.NeedsYou && task.HostSetup is not null)
        {
            // Decision Log M1 Q2: only setup-done resumes the same attempt (no `continue`). M2-15 review F-01: a verify that
            // can never pass must not trap the task, so the human can still reopen it (counted, their choice).
            return [Retry, Revise];
        }
        if (task.Status == DeliveryTaskStatus.NeedsYou)
        {
            // M3-36: weakened checks are never accepted; an old wait on them is only redone (the run does it by itself).
            if (task.NeedsYou is [.., { Kind: NeedsYouKind.WeakenedChecks }])
                return [Retry];
            return task.ResumeStatus == DeliveryTaskStatus.Approved
                ? [Accept, Retry]
                : task.NeedsYou is [.., { Kind: NeedsYouKind.NeedsScope }] && ScopeGrants.Offer(task).Grantable.Count > 0 ? [AllowFiles, Continue, Revise]
                : task.NeedsYou is [.., { Kind: NeedsYouKind.NeedsScope or NeedsYouKind.Question }] ? [Continue, Revise] : [Continue];
        }
        if (task.Status != DeliveryTaskStatus.Blocked || task.Block is not { } block)
        {
            return [];
        }
        var higher = LastTier(task, planned) < TaskTier.Complex;
        return block.Class == BlockClass.Quality && higher ? [Retry, Higher, Revise] : [Retry, Revise];
    }

    /// <param name="at">When the answer was given (M3-34: recorded with a grant); the current time when omitted.</param>
    /// <param name="shown">M3-34 review F-01: for <c>allow_files</c>, the paths the person was shown; a different request now is refused.</param>
    public static Result<TaskState, DeliveryError> Apply(TaskState task, TaskTier planned, string optionId, string? note, DateTimeOffset? at = null,
        IReadOnlyList<string>? shown = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        var options = OptionsFor(task, planned);
        if (options.Count == 0)
        {
            return new DeliveryError(RunnerCodes.NotWaiting, $"task '{task.TaskId}' is {task.Status}: nothing to unblock");
        }
        if (optionId == AllowFilesId && ScopeGrants.Requested(task).Count > 0 && ScopeGrants.Unchanged(task, shown) is { } changed)
        {
            return changed; // the person decided on other files than the ones saved now: grant nothing
        }
        if (optionId == AllowFilesId && options.All(o => o.Id != AllowFilesId) && ScopeGrants.Requested(task).Count > 0)
        {
            // M3-34: a scope wait whose every path is refused (outside, protected, a pattern): say so with its own code.
            return new DeliveryError(ScopeGrants.NothingToGrant, $"task '{task.TaskId}' asked for nothing that can be allowed: "
                + string.Join(", ", ScopeGrants.Offer(task).Refused.Select(r => $"{r.Path} ({r.Code})")));
        }
        if (options.FirstOrDefault(o => o.Id == optionId) is not { } option)
        {
            var hint = task.HostSetup is null ? "" : " (to resume where it waits, run `setup-done` once the host setup is done)";
            return new DeliveryError(RunnerCodes.UnknownOption, $"option '{optionId}' is not one of: {string.Join(", ", options.Select(o => o.Id))}{hint}");
        }
        if (option.Kind == UnblockKind.AllowFiles)
        {
            // M3-34: only what the check allows is granted (exact paths, this task); the grant and the resume are one save.
            // A refused path is named in the note, so the AI leaves it alone instead of asking for it again.
            var offer = ScopeGrants.Offer(task);
            task = task with { ScopeGrants = [.. task.ScopeGrants, new ScopeGrant(offer.Grantable, at ?? DateTimeOffset.UtcNow)] };
            note = ScopeGrants.RefusedNote(offer, note);
        }
        if (option.Kind is UnblockKind.Continue or UnblockKind.AllowFiles)
        {
            var resume = task.ResumeStatus ?? DeliveryTaskStatus.InProgress;
            return task with
            {
                Status = resume,
                ResumeStatus = null,
                Note = note,
                Interruptions = 0,
                AcceptedSha = resume == DeliveryTaskStatus.Approved ? task.ReviewedSha : task.AcceptedSha,
            };
        }
        // DLV-075: reopen keeps the branch, the findings and the history (and the failure signature, DLV-036); attempts
        // start again, so they can never pass the maximum (DLV-070).
        return task with
        {
            Status = DeliveryTaskStatus.Todo,
            Phase = null, // M3-03: back to Ready until the next attempt starts
            Attempts = 0,
            RejectedShas = [],
            Block = null,
            ResumeStatus = null,
            TestedSha = null,
            ReviewedSha = null,
            AcceptedSha = null,
            TestCycles = 0,
            RerunUsed = false,
            Interruptions = 0,
            ReviewRetries = 0,
            Note = note,
            HostSetup = null, // M2-15 review F-01: a reopened task no longer waits for its host setup
            Rewrite = null, // M3-24 review F-01: the human's reopen goes back to the approved file's text
            AutoRetried = false, // M3-36: after the person's answer, a task stuck again gets its one automatic retry again
            TierFloor = option.Kind == UnblockKind.RetryHigherTier ? LastTier(task, planned) + 1 : null,
        };
    }
}
