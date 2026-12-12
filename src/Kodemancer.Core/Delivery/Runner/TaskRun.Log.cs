using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// M3-22b: what the task log gets from memory only (the rest comes from the state diff, <see cref="TaskLogDiff"/>): each setup
/// and proof line that ran, with its exit code, duration and output tail, and a setup that did not run, with why.
/// </summary>
internal sealed partial class TaskRun
{
    /// <summary>
    /// The task's run, ending its log with how the run left it (<see cref="TaskLogTypes.RunEnd"/>): a stop that changes no state
    /// (cancelled, paused, consent withdrawn, a failed save, an unreadable base) has no other line.
    /// </summary>
    public async Task<RunReport> RunLoggedAsync()
    {
        var report = await RunAsync().ConfigureAwait(false);
        parts.TaskLog.Write(new TaskLogEntry(state.SpecId, input.Task.Id, TaskLogTypes.RunEnd,
            [("end", DeliveryEventCodes.Of(report.End)), ("code", report.Code), ("detail", LogTail.Of(report.Detail))]));
        return report;
    }

    /// <summary>The proof runner, logging each line it runs for this task as <paramref name="kind"/> (setup or proof).</summary>
    private ITaskProof ProofFor(string kind) =>
        parts.TaskLog.Enabled ? new LoggedProof(parts.Proof, parts.TaskLog, state.SpecId, Doc.Id, kind) : parts.Proof;

    /// <summary>The rewrite was refused or failed: why, and the environment facts it was given (M3-22a (4)).</summary>
    private void RewriteRefused(DeliveryError refused, IReadOnlyList<string> facts) =>
        parts.TaskLog.Write(new TaskLogEntry(state.SpecId, Doc.Id, TaskLogTypes.RewriteRefused,
            [("code", refused.Code), ("detail", LogTail.Of(refused.Detail)), ("environment_facts", facts)]));

    private void SetupSkipped(string why) =>
        parts.TaskLog.Write(new TaskLogEntry(state.SpecId, Doc.Id, TaskLogTypes.SetupSkipped,
            [("why", why), ("setup", Doc.Setup), ("inputs", Doc.SetupInputs)]));
}

/// <summary>M3-22b: logs every line a proof run ran (from its evidence, already redacted, DLV-048) and how the run ended.</summary>
internal sealed class LoggedProof(ITaskProof inner, ITaskLog log, string specId, string taskId, string kind) : ITaskProof
{
    public async Task<Result<ProofEvidence, DeliveryError>> RunAsync(IReadOnlyList<string> proof, string worktree, string testedSha,
        bool rerunAvailable, Action<ProofEntryProgress>? progress, CancellationToken ct)
    {
        var result = await inner.RunAsync(proof, worktree, testedSha, rerunAvailable, progress, ct).ConfigureAwait(false);
        if (!result.TryGetValue(out var evidence))
        {
            Write(TaskLogTypes.RunResult, ("kind", kind), ("status", "error"), ("code", result.Error.Code), ("detail", LogTail.Of(result.Error.Detail)));
            return result;
        }
        foreach (var run in evidence.Runs)
        {
            Write(TaskLogTypes.CommandRun, ("kind", kind), ("index", run.Index), ("command", run.Run.Command), ("exit_code", run.Run.ExitCode),
                ("timed_out", run.Run.TimedOut), ("duration_ms", run.Run.DurationMs), ("rerun", run.IsRerun),
                ("output_tail", LogTail.Of(run.Run.OutputTail)));
        }
        Write(TaskLogTypes.RunResult, ("kind", kind), ("status", DeliveryEventCodes.Of(evidence.Status)), ("code", evidence.Problem?.Code),
            ("detail", evidence.Problem is { } p ? LogTail.Of(p.Detail) : null), ("warnings", evidence.Warnings.Select(w => w.Code).ToList()));
        return result;
    }

    private void Write(string type, params (string Name, object? Value)[] fields) => log.Write(new TaskLogEntry(specId, taskId, type, fields));
}
