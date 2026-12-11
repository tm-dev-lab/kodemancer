using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Integration;

/// <summary>
/// The only path that integrates a task (DLV-066): the squash, the base proof and the ref advance happen nowhere else.
/// <para>
/// Order (each step durable before the next, DLV-004/067): (1) Git first: an integration commit already on
/// <c>kodemancer/&lt;spec&gt;</c> means a run died after the advance, so the task finishes as DONE with no second commit
/// (DLV-001); (2) side-effect-free guards: APPROVED or INTEGRATING (ch03 q1: a resumed INTEGRATING rechecks every guard),
/// <c>reviewed_sha</c> == task branch tip (else back to IN_REVIEW), clean worktree, both branches exist; (3) INTEGRATING
/// persisted; (4) the squash into an unreferenced candidate; (5) tree outside <c>.kodemancer/</c> equal to the tested tree
/// with passing evidence for the same proof list → reuse (DLV-062), else the proof reruns in a scratch worktree of the
/// candidate, and a failure discards the candidate and BLOCKS (Q15 replaces DLV-064's rollback: nothing to roll back);
/// (6) the receipt joins the candidate's tree (DLV-063, O4); (7) the ref moves only from the base tip the candidate was
/// built on (native CAS, a moved tip is <c>base_moved</c>, never a force); (8) DONE; (9) cleanup, whose failures are
/// warnings that never undo DONE (DLV-027).
/// </para>
/// Cancellation is honoured only before INTEGRATING is persisted; from then on nothing is cancelled mid-way (DLV-068).
/// The caller holds the spec's <see cref="RunLock"/>; this service does not take it.
/// </summary>
public sealed class IntegrationService : Runner.ITaskIntegrator
{
    private readonly GitRepository _main;
    private readonly WorktreeLayout _layout;
    private readonly StateStore _store;
    private readonly GitIdentity _identity;
    private readonly IntegrationProof _proof;
    private readonly IntegrationOptions _options;

    public IntegrationService(GitRepository main, WorktreeLayout layout, StateStore store, GitIdentity identity, IntegrationProof proof,
        IntegrationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(proof);
        _main = main;
        _layout = layout;
        _store = store;
        _identity = identity;
        _proof = proof;
        _options = options ?? new IntegrationOptions();
    }

    /// <summary>The scratch worktree id of a task's base proof: a hash, so any task id fits in 64 characters.</summary>
    public static string ScratchId(string taskId) =>
        "verify-" + AtomicFile.Hash(System.Text.Encoding.UTF8.GetBytes(taskId))[..12];

    public async Task<Result<IntegrationDone, IntegrationError>> IntegrateAsync(IntegrationRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (CheckRequest(request) is { } bad)
            return new IntegrationError(IntegrationCodes.InvalidRequest, bad, null);
        var loaded = _store.Load(request.SpecId);
        if (!loaded.TryGetValue(out var snapshot))
            return new IntegrationError(loaded.Error.Code, loaded.Error.Detail, null);
        var session = new Session(snapshot.State, snapshot.Hash, request.TaskId);
        if (session.Task is not { } task)
            return new IntegrationError(IntegrationCodes.TaskNotFound, $"spec '{request.SpecId}' has no task '{request.TaskId}' in its state", null);

        var baseRef = "refs/heads/" + WorktreeLayout.IntegrationBranch(request.SpecId);
        var found = GitHistory.FindIntegrationCommit(_main, baseRef, request.SpecId, request.TaskId);
        if (!found.TryGetValue(out var existing))
            return Git(found.Error, task.Status, found.Error.Code == GitCodes.NotFound ? IntegrationCodes.BaseMissing : null);
        if (existing is not null && task.Status is DeliveryTaskStatus.Approved or DeliveryTaskStatus.Integrating or DeliveryTaskStatus.Done)
            return Finish(session, request, existing, evidenceReused: false, baseEvidence: null, resumed: true, []);
        if (task.Status is not (DeliveryTaskStatus.Approved or DeliveryTaskStatus.Integrating))
            return new IntegrationError(IntegrationCodes.NotApproved,
                $"status is {task.Status}{(existing is null ? "" : " and Git already has its commit")}; integration needs APPROVED", task.Status);

        var guard = Guards(session, task, request, baseRef);
        if (!guard.TryGetValue(out var reviewedSha))
            return guard.Error;
        if (ct.IsCancellationRequested)
            return new IntegrationError(IntegrationCodes.Cancelled, "cancelled before integration started", task.Status);
        // DLV-004/067: INTEGRATING is durable before anything touches Git; from here on nothing is cancelled (DLV-068).
        if (task.Status != DeliveryTaskStatus.Integrating && Save(session, task with { Status = DeliveryTaskStatus.Integrating, Phase = TaskPhase.Integrating }, request) is { } notSaved)
            return notSaved;
        Crash(IntegrationCrashPoints.AfterIntegratingPersisted);
        return await IntegrateCandidateAsync(session, request, baseRef, reviewedSha).ConfigureAwait(false);
    }

    private async Task<Result<IntegrationDone, IntegrationError>> IntegrateCandidateAsync(Session session, IntegrationRequest request,
        string baseRef, string reviewedSha)
    {
        const DeliveryTaskStatus integrating = DeliveryTaskStatus.Integrating;
        var baseTipRead = GitRefs.Tip(_main, baseRef);
        if (!baseTipRead.TryGetValue(out var baseTip) || baseTip is null)
            return baseTipRead.IsSuccess
                ? new IntegrationError(IntegrationCodes.BaseMissing, $"'{baseRef}' does not exist", integrating)
                : Git(baseTipRead.Error, integrating);
        var message = GitHistory.IntegrationPrefix(request.SpecId, request.TaskId) + request.Title;
        var squash = GitSquash.Squash(_main, baseTip, reviewedSha, message, _identity, _options.Clock());
        if (!squash.TryGetValue(out var candidate))
            return squash.Error.Code == GitCodes.Conflict
                ? Block(session, request, GitCodes.Conflict, BlockClass.Quality, squash.Error.ToString(), null)
                : Git(squash.Error, integrating);
        Crash(IntegrationCrashPoints.AfterCandidate);

        var warnings = new List<DeliveryWarning>();
        var reuse = CanReuse(session.Task!, request, reviewedSha, candidate);
        var evidence = request.TestedEvidence;
        ProofEvidence? baseEvidence = null;
        if (!reuse)
        {
            var run = await RunOnCandidateAsync(session, request, candidate, warnings).ConfigureAwait(false);
            if (!run.TryGetValue(out baseEvidence))
                return run.Error;
            evidence = baseEvidence;
        }
        Crash(IntegrationCrashPoints.AfterBaseProof);

        // DLV-063/O4: the receipt is part of the integration commit's tree; it never holds that commit's own SHA.
        var receipt = request.BuildReceipt(new IntegrationFacts(reuse, evidence!));
        var withReceipt = GitSquash.WithFile(_main, candidate, request.ReceiptPath, receipt, _identity, _options.Clock());
        if (!withReceipt.TryGetValue(out var final))
            return Git(withReceipt.Error, integrating);
        var advanced = GitRefs.AdvanceFromExpected(_main, baseRef, baseTip, final,
            $"kodemancer: integrate {request.SpecId}/{request.TaskId}", _identity);
        if (!advanced.IsSuccess)
            return Git(advanced.Error, integrating);
        Crash(IntegrationCrashPoints.AfterRefAdvanced);
        return Finish(session, request, final, reuse, baseEvidence, resumed: false, warnings);
    }

    /// <summary>DLV-066 guards; nothing is written except the IN_REVIEW return of a stale review. Returns the reviewed SHA.</summary>
    private Result<string, IntegrationError> Guards(Session session, TaskState task, IntegrationRequest request, string baseRef)
    {
        var taskRef = "refs/heads/" + WorktreeLayout.TaskBranch(request.SpecId, request.TaskId);
        var tipRead = GitRefs.Tip(_main, taskRef);
        if (!tipRead.TryGetValue(out var tip))
            return Git(tipRead.Error, task.Status);
        if (tip is null)
            return new IntegrationError(IntegrationCodes.BranchMissing, $"'{taskRef}' does not exist", task.Status);
        if (!string.Equals(task.ReviewedSha, tip, StringComparison.Ordinal))
        {
            var detail = $"reviewed_sha {Short(task.ReviewedSha)} is not the branch tip {Short(tip)}; the new commits need a review";
            return Save(session, task with { Status = DeliveryTaskStatus.InReview, Phase = TaskPhase.Reviewing }, request) is { } notSaved
                ? notSaved
                : new IntegrationError(IntegrationCodes.ReviewedShaMismatch, detail, DeliveryTaskStatus.InReview);
        }
        var worktree = _layout.TaskPath(request.SpecId, request.TaskId);
        if (TaskWorktrees.Exists(worktree) && TaskWorktrees.Dirt(worktree) is { } dirt)
            return dirt.Code == WorktreeCodes.Dirty
                ? new IntegrationError(IntegrationCodes.FinalizeDirty, dirt.ToString(), task.Status)
                : Git(dirt, task.Status);
        var baseTip = GitRefs.Tip(_main, baseRef);
        if (!baseTip.IsSuccess || baseTip.Value is null)
            return baseTip.IsSuccess
                ? new IntegrationError(IntegrationCodes.BaseMissing, $"'{baseRef}' does not exist", task.Status)
                : Git(baseTip.Error, task.Status);
        var scratch = ScratchId(request.TaskId);
        if (session.State.Tasks.Any(t => string.Equals(t.TaskId, scratch, StringComparison.OrdinalIgnoreCase)))
            return new IntegrationError(IntegrationCodes.ScratchIdTaken, $"task id '{scratch}' is reserved for base proofs", task.Status);
        return tip;
    }

    /// <summary>DLV-062: reuse only a passing run of the same proof list on the reviewed SHA whose tree equals the candidate's. A Git error means rerun.</summary>
    private bool CanReuse(TaskState task, IntegrationRequest request, string reviewedSha, string candidate) =>
        request.TestedEvidence is { Passed: true, Runs.Count: > 0 } tested
        && tested.TestedSha == reviewedSha
        && task.TestedSha == reviewedSha
        && tested.ProofHash == ProofRunner.HashProof(request.Proof)
        && GitSquash.TreesEqualExceptState(_main, reviewedSha, candidate) is { IsSuccess: true, Value: true };

    /// <summary>
    /// Q15: the proof in a scratch worktree of the candidate. A stale scratch (a killed earlier run) is removed first, and the
    /// checkout must be the candidate itself. Pass → the evidence; fail → BLOCKED with the candidate discarded (it is
    /// unreferenced once the scratch branch is gone).
    /// </summary>
    private async Task<Result<ProofEvidence, IntegrationError>> RunOnCandidateAsync(Session session, IntegrationRequest request,
        string candidate, List<DeliveryWarning> warnings)
    {
        const DeliveryTaskStatus integrating = DeliveryTaskStatus.Integrating;
        var scratchId = ScratchId(request.TaskId);
        if (TaskWorktrees.RemoveScratch(_main, _layout, request.SpecId, scratchId) is { IsSuccess: false } stale)
            return Git(stale.Error, integrating);
        var created = TaskWorktrees.CreateOrAttach(_main, _layout, request.SpecId, scratchId, candidate, _identity);
        if (!created.TryGetValue(out var scratch))
            return Git(created.Error, integrating);
        Result<ProofEvidence, DeliveryError> run;
        try
        {
            var tip = GitRefs.Tip(_main, "refs/heads/" + scratch.Branch);
            if (scratch.Attached || !tip.IsSuccess || tip.Value != candidate)
                return new IntegrationError(IntegrationCodes.ScratchMismatch, $"the scratch worktree is not on candidate {Short(candidate)}", integrating);
            // M3-22a: a fresh checkout has no dependencies; the approved setup prepares it first, through the same runner.
            if (request.Setup.Count > 0 && Setup.TaskSetup.InputsKey(scratch.Path, request.SetupInputs) is not null)
            {
                var setup = await _proof(request.Setup, scratch.Path, candidate).ConfigureAwait(false);
                if (!setup.TryGetValue(out var prepared))
                    return Block(session, request, IntegrationCodes.BaseTestsNotRun, BlockClass.Environmental, setup.Error.ToString(), null);
                if (!prepared.Passed)
                {
                    var block = Setup.TaskSetup.Block(Setup.TaskSetup.Of(prepared, request.Setup, DateTimeOffset.UtcNow));
                    return Block(session, request, block.Code, BlockClass.Environmental, block.Detail, null);
                }
            }
            run = await _proof(request.Proof, scratch.Path, candidate).ConfigureAwait(false);
        }
        finally
        {
            if (TaskWorktrees.RemoveScratch(_main, _layout, request.SpecId, scratchId) is { IsSuccess: false } left)
                warnings.Add(new DeliveryWarning(IntegrationCodes.ScratchCleanupFailed, left.Error.ToString()));
        }

        if (!run.TryGetValue(out var evidence))
            return Block(session, request, IntegrationCodes.BaseTestsNotRun, BlockClass.Environmental, run.Error.ToString(), null);
        if (evidence.Passed)
            return evidence;
        return evidence.Status == ProofStatus.Failed
            ? Block(session, request, IntegrationCodes.BaseTestsFailed, BlockClass.Quality,
                $"the proof failed on the squash onto the integration branch (entry {evidence.Failure?.EntryIndex})", evidence)
            : Block(session, request, IntegrationCodes.BaseTestsNotRun, BlockClass.Environmental,
                evidence.Problem?.ToString() ?? $"the proof could not run on the candidate ({evidence.Status})", evidence);
    }

    /// <summary>The commit is on the integration branch: persist DONE, then clean up; cleanup problems are warnings (DLV-027).</summary>
    private Result<IntegrationDone, IntegrationError> Finish(Session session, IntegrationRequest request, string commit, bool evidenceReused, ProofEvidence? baseEvidence,
        bool resumed, List<DeliveryWarning> warnings)
    {
        var task = session.Task!;
        if (task.Status != DeliveryTaskStatus.Done
            && Save(session, task with { Status = DeliveryTaskStatus.Done, Phase = null, Block = null }, request) is { } notSaved)
            return notSaved;
        Crash(IntegrationCrashPoints.AfterDonePersisted);
        if (TaskWorktrees.Remove(_main, _layout, session.State.SpecId, task.TaskId, _options.CrashPoint) is { IsSuccess: false } cleanup)
            warnings.Add(new DeliveryWarning(cleanup.Error.Code, cleanup.Error.ToString()));
        return new IntegrationDone(commit, evidenceReused, baseEvidence, resumed, warnings);
    }

    private IntegrationError Block(Session session, IntegrationRequest request, string code, BlockClass cls, string detail, ProofEvidence? evidence)
    {
        var blocked = session.Task! with { Status = DeliveryTaskStatus.Blocked, Block = new BlockInfo(code, cls, detail) };
        return Save(session, blocked, request) is { } notSaved
            ? notSaved with { Evidence = evidence }
            : new IntegrationError(code, detail, DeliveryTaskStatus.Blocked, evidence);
    }

    /// <summary>Compare-before-write save of one task (DLV-005); a failure leaves the file's status as it was.</summary>
    private IntegrationError? Save(Session session, TaskState updated, IntegrationRequest request)
    {
        var state = session.State with { Tasks = session.State.Tasks.Select(t => t.TaskId == updated.TaskId ? updated : t).ToList() };
        var saved = _store.Save(state, session.Hash);
        if (!saved.TryGetValue(out var snapshot))
            return new IntegrationError(saved.Error.Code, saved.Error.Detail, session.Task?.Status);
        session.State = state;
        session.Hash = snapshot.Hash;
        request.Saved?.Invoke(state);
        return null;
    }

    private void Crash(string point) => _options.CrashPoint?.Invoke(point);

    private static IntegrationError Git(GitError error, DeliveryTaskStatus? statusAfter, string? code = null) =>
        new(code ?? error.Code, error.ToString(), statusAfter);

    private static string Short(string? sha) => sha is { Length: >= 8 } ? sha[..8] : sha ?? "(none)";

    private static string? CheckRequest(IntegrationRequest r)
    {
        if (!DeliveryIds.IsValid(r.SpecId) || !DeliveryIds.IsValid(r.TaskId))
            return "invalid spec or task id (DLV-007)";
        if (string.IsNullOrWhiteSpace(r.Title) || r.Title.AsSpan().IndexOfAny('\r', '\n') >= 0)
            return "the title must be one non-empty line (it is the commit subject, DLV-063)";
        if (r.Proof is null || r.BuildReceipt is null)
            return "the proof list and the receipt builder are required";
        const string folder = DeliveryPaths.FolderName + "/";
        if (r.ReceiptPath is null || !r.ReceiptPath.StartsWith(folder, StringComparison.Ordinal) || r.ReceiptPath.Length == folder.Length
            || GitStaging.ExcludedFolders.Any(f => r.ReceiptPath.StartsWith(f, StringComparison.OrdinalIgnoreCase)))
            return $"the receipt path must be under {folder} and outside state/ and logs/";
        return null;
    }

    /// <summary>The state as last read or written by this call, with the hash the next save must expect.</summary>
    private sealed class Session(SpecState? state, string? hash, string taskId)
    {
        public SpecState State { get; set; } = state ?? new SpecState { SpecId = "", Status = default, Tasks = [] };

        public string? Hash { get; set; } = hash;

        public TaskState? Task => State.Tasks.FirstOrDefault(t => t.TaskId == taskId);
    }
}
