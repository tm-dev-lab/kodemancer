using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Setup;
using Kodemancer.Core.Git.Worktrees;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// M3-22a (owner, 2026-12-11: setup commands come approved with the plan): the app prepares the task's workspace itself. The
/// approved setup commands run through the proof runner before the executor's session and before each proof, again only when
/// their input files changed (the key is kept in memory: a resumed run prepares once more, which is harmless). A failure is a
/// plain Environmental block with the real output, never a question; a missing program before the session goes to the agent
/// with the instruction to ask for a host setup (the M3-11 flow), and before the proof it blocks.
/// </summary>
internal sealed partial class TaskRun
{
    private string? _setupKey;

    /// <summary>The instruction a session gets when a setup program is missing (it may ask for a host setup).</summary>
    internal static string MissingProgramNote(SetupResult result) =>
        $"The app could not prepare the workspace: {result.Line}. If the task needs that program, call request_host_setup with what "
        + "to install, why, the commands for the user and a verify command; do not try to install it another way.";

    /// <summary>
    /// Runs the setup when it is due. Returns a report to stop the run, or a note for the session's brief (a missing program
    /// before the session), or neither.
    /// </summary>
    private async Task<(RunReport? Stop, string? Note)> PrepareAsync(bool beforeProof)
    {
        if (Doc.Setup.Count == 0)
            return (null, null);
        var worktree = _worktree!.Path;
        var key = TaskSetup.InputsKey(worktree, Doc.SetupInputs);
        if (key is null || key == _setupKey)
        {
            SetupSkipped(key is null ? TaskLogCodes.InputsMissing : TaskLogCodes.InputsUnchanged); // M3-22b
            return (null, null); // nothing to read yet (the task creates the manifest), or already prepared for these inputs
        }
        var run = await TaskSetup.RunAsync(ProofFor(TaskLogCodes.Setup), Doc.Setup, worktree, Task.BaseSha ?? "setup", _o.Clock(), ct).ConfigureAwait(false);
        if (!run.TryGetValue(out var result))
            return run.Error.Code == Proof.ProofCodes.Cancelled
                ? (Report(RunEnd.Cancelled, RunnerCodes.Cancelled, "cancelled during the setup"), null)
                : (Block(new(SetupCodes.Failed, BlockClass.Environmental, run.Error.Detail)), null);
        var t = Task with { LastSetup = result };
        switch (result.Status)
        {
            case SetupStatus.Passed:
                if (Save(t) is { } notSaved)
                    return (notSaved, null);
                _setupKey = key;
                var dirt = beforeProof ? TaskWorktrees.Dirt(worktree) : null;
                if (dirt is { Code: not WorktreeCodes.Dirty }) // the status could not be read: never prove an unknown tree
                    return (Block(new(SetupCodes.ChangedFiles, BlockClass.Environmental,
                        $"the workspace could not be checked after the setup, so the proof would not test a known commit: {dirt}")), null);
                if (dirt is not null)
                {
                    // What the setup wrote and Git does not ignore (a lock file) is committed like the session's leftovers
                    // (DLV-022), so the proof tests a commit and the reviewer sees it; only a failed commit blocks.
                    var kept = Git.GitCommit.CommitLeftovers(worktree, "refs/heads/" + _worktree.Branch,
                        $"chore({state.SpecId}): {Doc.Id} - {TaskSetup.LeftoverText}", parts.Identity, _o.Clock());
                    if (!kept.IsSuccess)
                        return (Block(new(SetupCodes.ChangedFiles, BlockClass.Environmental,
                            $"the setup changed files and they could not be committed, so the proof would not test a commit: {kept.Error}")), null);
                }
                return (null, null);
            case SetupStatus.MissingProgram when !beforeProof:
                return (Save(t), MissingProgramNote(result));
            default:
                return (Block(TaskSetup.Block(result), t with { LastFailureTail = result.OutputTail ?? t.LastFailureTail }), null);
        }
    }
}
