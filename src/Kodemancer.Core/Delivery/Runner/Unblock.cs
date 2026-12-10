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
            return task.ResumeStatus == DeliveryTaskStatus.Approved
                ? [Accept, Retry]
                : task.NeedsYou is [.., { Kind: NeedsYouKind.NeedsScope or NeedsYouKind.Question }] ? [Continue, Revise] : [Continue];
        }
        if (task.Status != DeliveryTaskStatus.Blocked || task.Block is not { } block)
        {
            return [];
        }
        var higher = LastTier(task, planned) < TaskTier.Complex;
        return block.Class == BlockClass.Quality && higher ? [Retry, Higher, Revise] : [Retry, Revise];
    }

    public static Result<TaskState, DeliveryError> Apply(TaskState task, TaskTier planned, string optionId, string? note)
    {
        ArgumentNullException.ThrowIfNull(task);
        var options = OptionsFor(task, planned);
        if (options.Count == 0)
        {
            return new DeliveryError(RunnerCodes.NotWaiting, $"task '{task.TaskId}' is {task.Status}: nothing to unblock");
        }
        if (options.FirstOrDefault(o => o.Id == optionId) is not { } option)
        {
            var hint = task.HostSetup is null ? "" : " (to resume where it waits, run `setup-done` once the host setup is done)";
            return new DeliveryError(RunnerCodes.UnknownOption, $"option '{optionId}' is not one of: {string.Join(", ", options.Select(o => o.Id))}{hint}");
        }
        if (option.Kind == UnblockKind.Continue)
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
            TierFloor = option.Kind == UnblockKind.RetryHigherTier ? LastTier(task, planned) + 1 : null,
        };
    }
}
