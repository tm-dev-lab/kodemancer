using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tests.Git.Worktrees;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// Real Git (a seeded repository with <c>kodemancer/S1</c> at the seed) and the real <see cref="IntegrationService"/>;
/// fake executor (writes and commits a file per session, like the real one's leftovers commit), proof and reviewer, each
/// scripted by a queue of behaviours with a default once the queue is empty.
/// </summary>
public sealed class RunnerFixture : IDisposable
{
    public const string Spec = "S1";
    public const string BaseRef = "refs/heads/kodemancer/S1";
    public static readonly IReadOnlyList<string> Proof = ["dotnet test"];

    private readonly WorktreeFixture _wt;

    /// <param name="files">M3-39: the seed's files (the worktree fixture's two by default).</param>
    public RunnerFixture(IReadOnlyDictionary<string, string>? files = null)
    {
        _wt = new WorktreeFixture(files);
        Assert.True(GitRefs.AdvanceFromExpected(Main, BaseRef, GitRefs.Absent, _wt.BaseSha, "test", WorktreeFixture.Identity).IsSuccess);
        Store = new StateStore(new DeliveryPaths(_wt.RepoPath));
    }

    public GitRepository Main => _wt.Main;

    public WorktreeLayout Layout => _wt.Layout;

    public string RepoPath => _wt.RepoPath;

    public DeliveryPaths Paths => new(_wt.RepoPath);

    public StateStore Store { get; }

    /// <summary>Base proofs the integration service ran on a candidate (evidence not reused).</summary>
    public int IntegrationProofRuns { get; private set; }

    /// <summary>M3-22a: the command lists the integration service ran on candidates, in order (setup, then proof).</summary>
    public List<IReadOnlyList<string>> IntegrationLists { get; } = [];

    public FakeExecutor Executor { get; } = new();

    public FakeProof ProofFake { get; } = new();

    public FakeReviewer Reviewer { get; } = new();

    public string SpendFile => new DeliveryPaths(_wt.RepoPath).SpendFile(Spec);

    public static TaskDocument Doc(string id, TaskTier tier = TaskTier.Normal, params string[] deps) =>
        new(id, "Task " + id, deps, ["**"], tier, [], Proof, [], "Do " + id, ["It works"], []);

    public static RunTask Task(TaskDocument doc, string hash = "h") => new(doc, hash, []);

    public DeliveryRunner Runner(RunnerOptions? options = null, Action<string>? integrationCrash = null, GitIdentity? identity = null)
    {
        var integration = new IntegrationService(Main, _wt.Layout, Store, WorktreeFixture.Identity,
            (proof, worktree, sha) =>
            {
                IntegrationProofRuns++;
                IntegrationLists.Add(proof);
                return System.Threading.Tasks.Task.FromResult(Evidence(sha, ProofStatus.Passed));
            }, new IntegrationOptions { CrashPoint = integrationCrash });
        return new DeliveryRunner(Main, _wt.Layout, identity ?? WorktreeFixture.Identity, Executor, ProofFake, Reviewer, integration, options);
    }

    public SpecState State() => Store.Load(Spec).Value.State!;

    public TaskState TaskState(string id) => State().Tasks.Single(t => t.TaskId == id);

    public void SetState(params TaskState[] tasks)
    {
        var current = Store.Load(Spec).Value;
        Assert.True(Store.Save(new SpecState { SpecId = Spec, Status = SpecStatus.InProgress, Tasks = tasks }, current.Hash).IsSuccess);
    }

    /// <summary>A crash point that kills the run once, at <paramref name="point"/>.</summary>
    public static Action<string> CrashOnceAt(string point)
    {
        var crashed = false;
        return p =>
        {
            if (p == point && !crashed)
            {
                crashed = true;
                throw new InvalidOperationException("killed at " + p);
            }
        };
    }

    /// <summary>
    /// M3-37: turns an APPROVED task into the acceptance wait Supervised wrote before it left v1 (NEEDS_YOU, resumed APPROVED),
    /// so the tests read a state an earlier version left on disk.
    /// </summary>
    public void ToOldAcceptanceWait(string taskId)
    {
        var loaded = Store.Load(Spec).Value;
        var state = loaded.State!;
        Assert.Equal(DeliveryTaskStatus.Approved, state.Tasks.Single(t => t.TaskId == taskId).Status);
        var tasks = state.Tasks.Select(t => t.TaskId != taskId ? t : t with
        {
            Status = DeliveryTaskStatus.NeedsYou,
            ResumeStatus = DeliveryTaskStatus.Approved,
            NeedsYou = [new NeedsYouRecord(NeedsYouKind.Acceptance, "awaiting_acceptance: Supervised: the delivery waits for the human", DateTimeOffset.UnixEpoch)],
        }).ToList();
        Assert.True(Store.Save(state with { Tasks = tasks }, loaded.Hash).IsSuccess);
    }

    /// <summary>
    /// M3-37: a proposed final fix nobody confirmed yet, as a run stopped between the proposal and the mode's own confirmation
    /// (or Supervised, before it left v1) leaves it: the confirmation is undone and the fix task is not in the state.
    /// </summary>
    public void UnconfirmFix()
    {
        var loaded = Store.Load(Spec).Value;
        var state = loaded.State!;
        var final = state.Final!;
        Assert.Equal(FinalVerificationStatus.FixConfirmed, final.Status);
        var proposed = final with { Status = FinalVerificationStatus.FixProposed, ConfirmedBy = null, ConfirmedMode = null };
        Assert.True(Store.Save(state with { Final = proposed, Tasks = [.. state.Tasks.Where(t => t.TaskId != final.Fix!.Id)] }, loaded.Hash).IsSuccess);
    }

    /// <summary>The approval hashes M2-13 writes (the default task hash <c>h</c>); a task without one parks as an external edit.</summary>
    public void Approve(params string[] ids) => SetState([.. ids.Select(id => new TaskState { TaskId = id, ApprovalHash = "h" })]);

    public string? IntegrationCommit(string taskId) => GitHistory.FindIntegrationCommit(Main, BaseRef, Spec, taskId).Value;

    public bool WorktreeExists(string taskId) => Directory.Exists(_wt.Layout.TaskPath(Spec, taskId));

    public static Result<ProofEvidence, DeliveryError> Evidence(string sha, ProofStatus status, string output = "boom") => new ProofEvidence
    {
        TestedSha = sha,
        ProofHash = ProofRunner.HashProof(Proof),
        Proof = Proof,
        TestedAt = DateTimeOffset.UnixEpoch,
        Status = status,
        Runs = [new ProofEntryRun(0, new ProofRun("dotnet test", status == ProofStatus.Failed ? 1 : 0, false, 5, output), false, false)],
        Failure = status == ProofStatus.Failed ? FailureSignature.From(1, false, 0, output) : null,
    };

    public static ExecutorResult Result(params FindingResponse[] responses) =>
        new([new CriterionClaim(1, ClaimStatus.Met, ["work.txt:1"])], responses, [], "done", null, null);

    public void Dispose() => _wt.Dispose();
}

public sealed class FakeExecutor : ITaskExecutor
{
    private int _sessions;

    public Queue<Func<ExecutorRequest, ExecutorOutcome>> Script { get; } = new();

    public List<(ExecutorRequest Request, TaskTier Tier)> Calls { get; } = [];

    /// <summary>The model each tier binds to; by default a different one per tier (M3-36 tests bind two tiers to one model).</summary>
    public Func<TaskTier, string> Models { get; set; } = tier => "model-" + tier.ToString().ToLowerInvariant();

    public string ModelFor(TaskTier tier) => Models(tier);

    /// <summary>M3-22d: the effort and display name each tier runs with; none by default, like a host without them.</summary>
    public Func<TaskTier, Kodemancer.Core.Models.Effort?> Efforts { get; set; } = _ => null;

    public Func<TaskTier, string?> Names { get; set; } = _ => null;

    public Kodemancer.Core.Models.Effort? EffortFor(TaskTier tier) => Efforts(tier);

    public string? ModelNameFor(TaskTier tier) => Names(tier);

    public Task<ExecutorOutcome> RunAsync(ExecutorRequest request, TaskTier tier, CancellationToken ct)
    {
        Calls.Add((request, tier));
        return Task.FromResult(Script.Count > 0 ? Script.Dequeue()(request) : Work(request));
    }

    /// <summary>The default session: a new change committed on the task branch, then a submitted result.</summary>
    public ExecutorOutcome Work(ExecutorRequest request)
    {
        Commit(request);
        return new ExecutorOutcome(ExecutorEnd.Submitted, "submitted") { Result = RunnerFixture.Result() };
    }

    public void Commit(ExecutorRequest request)
    {
        File.WriteAllText(Path.Combine(request.Worktree.Path, request.Brief.Task.Id + ".txt"), $"session {++_sessions}\n");
        var sha = GitCommit.CommitLeftovers(request.Worktree.Path, "refs/heads/" + request.Worktree.Branch, "work", WorktreeFixture.Identity,
            DateTimeOffset.UnixEpoch);
        Assert.True(sha.IsSuccess, sha.ToString());
    }
}

public sealed class FakeProof : ITaskProof
{
    public Queue<ProofStatus> Script { get; } = new();

    public List<string> TestedShas { get; } = [];

    /// <summary>M3-22a: every command list run, in order (setup lists and proof lists go through the same runner).</summary>
    public List<IReadOnlyList<string>> Lists { get; } = [];

    /// <summary>Runs inside the proof with the worktree path (to leave files behind).</summary>
    public Action<string>? During { get; set; }

    public Task<Result<ProofEvidence, DeliveryError>> RunAsync(IReadOnlyList<string> proof, string worktree, string testedSha, bool rerunAvailable,
        Action<ProofEntryProgress>? progress, CancellationToken ct)
    {
        TestedShas.Add(testedSha);
        Lists.Add(proof);
        During?.Invoke(worktree);
        var status = Script.Count > 0 ? Script.Dequeue() : ProofStatus.Passed;
        // M3-03: one start and one finish per entry, like the real runner (the last entry carries the scripted outcome).
        for (var i = 0; i < proof.Count; i++)
        {
            progress?.Invoke(new ProofEntryProgress(i, false, null, null));
            var passed = i < proof.Count - 1 || status is ProofStatus.Passed or ProofStatus.PassedFlaky;
            progress?.Invoke(new ProofEntryProgress(i, false, passed ? "passed" : "failed", passed ? 0 : 1));
        }
        return Task.FromResult(RunnerFixture.Evidence(testedSha, status));
    }
}

public sealed class FakeReviewer : ITaskReviewer
{
    private int _findings;

    public Queue<Func<ReviewRequest, ReviewSessionResult>> Script { get; } = new();

    public List<ReviewRequest> Calls { get; } = [];

    public Func<ReviewRequest, ReviewSessionResult>? Default { get; set; }

    /// <summary>M3-22j: the reviewer's binding as the runner reads it before the session (none by default).</summary>
    public (string? Model, string? Name, Kodemancer.Core.Models.Effort? Effort) Binding { get; set; }

    public string? ModelFor(Kodemancer.Core.Binding.Tier executorTier) => Binding.Model;

    public string? ModelNameFor(Kodemancer.Core.Binding.Tier executorTier) => Binding.Name;

    public Kodemancer.Core.Models.Effort? EffortFor(Kodemancer.Core.Binding.Tier executorTier) => Binding.Effort;

    public Task<ReviewSessionResult> RunAsync(ReviewRequest request, CancellationToken ct)
    {
        Calls.Add(request);
        var answer = Script.Count > 0 ? Script.Dequeue() : Default ?? Approve;
        return Task.FromResult(answer(request));
    }

    public static ReviewSessionResult Approve(ReviewRequest r) => Result(ReviewSessionStatus.Reviewed, r,
        new ReviewOutcome(ReviewVerdict.Approved, [], [], r.KnownFindings.Select(f => f with { Status = FindingStatus.Resolved }).ToList(), false, []));

    public ReviewSessionResult Reject(ReviewRequest r)
    {
        var finding = new Finding($"F-{++_findings}", FindingSeverity.High, "work.txt:1", "wrong", "right", "fix it", FindingStatus.Open);
        return Result(ReviewSessionStatus.Reviewed, r, new ReviewOutcome(ReviewVerdict.ChangesRequested, [finding], [], [.. r.KnownFindings, finding], false, []));
    }

    /// <summary>An approval whose reviewer says existing checks were weakened (BLUEPRINT §4.1).</summary>
    public static ReviewSessionResult ApproveWeakened(ReviewRequest r) => Approve(r) with { Outcome = Approve(r).Outcome! with { EscalateWeakenedChecks = true } };

    public static ReviewSessionResult Unverified(ReviewRequest r) => Result(ReviewSessionStatus.Unverified, r, null, [1]);

    public static ReviewSessionResult Result(ReviewSessionStatus status, ReviewRequest r, ReviewOutcome? outcome, IReadOnlyList<int>? unverified = null) =>
        new(status, r.Evidence.TestedSha, outcome, status == ReviewSessionStatus.Reviewed ? [] : [new DeliveryError("contract_invalid", "x")],
            unverified ?? [], [], "reviewer-model", new Usage(10, 5, 0, 0, null), UsdCost.Zero);
}
