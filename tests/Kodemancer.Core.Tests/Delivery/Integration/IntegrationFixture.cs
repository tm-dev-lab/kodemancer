using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tests.Git;
using Kodemancer.Core.Tests.Git.Worktrees;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Delivery.Integration;

/// <summary>
/// A main repository with the integration branch <c>kodemancer/S1</c> at the seed commit, task T1's worktree with one
/// committed change (<c>feature.txt</c>), an APPROVED state reviewed and tested on that tip, and a fake proof.
/// </summary>
public sealed class IntegrationFixture : IDisposable
{
    public const string Spec = "S1";
    public const string TaskId = "T1";
    public const string BaseRef = "refs/heads/kodemancer/S1";
    public const string TaskRef = "refs/heads/kodemancer-task/S1/T1";
    public const string ReceiptPath = ".kodemancer/specs/S1/receipts/T1.json";
    public static readonly IReadOnlyList<string> Proof = ["dotnet test"];

    private readonly WorktreeFixture _wt;

    public IntegrationFixture(IReadOnlyDictionary<string, string>? taskFiles = null)
    {
        _wt = new WorktreeFixture();
        Assert.True(GitRefs.AdvanceFromExpected(Main, BaseRef, GitRefs.Absent, _wt.BaseSha, "test", WorktreeFixture.Identity).IsSuccess);
        Worktree = _wt.Create(Spec, TaskId);
        TaskTip = CommitInWorktree(taskFiles ?? new Dictionary<string, string> { ["feature.txt"] = "feature\n" });
        Store = new StateStore(new DeliveryPaths(_wt.RepoPath));
        SetTask(new TaskState { TaskId = TaskId, Status = DeliveryTaskStatus.Approved, ReviewedSha = TaskTip, TestedSha = TaskTip });
    }

    public GitRepository Main => _wt.Main;

    public WorktreeLayout Layout => _wt.Layout;

    public string BaseSha => _wt.BaseSha;

    public TaskWorktree Worktree { get; }

    public string TaskTip { get; }

    public StateStore Store { get; }

    /// <summary>Calls of the fake proof: (worktree, sha, files present in the worktree).</summary>
    public List<(string Worktree, string Sha, string[] Files)> ProofCalls { get; } = [];

    /// <summary>M3-22a: the command list of each call (the setup list, then the proof list).</summary>
    public List<IReadOnlyList<string>> ProofLists { get; } = [];

    /// <summary>What the fake proof returns for a call; default a pass bound to the SHA it ran on.</summary>
    public Func<string, Result<ProofEvidence, DeliveryError>> ProofResult { get; set; } = sha => Evidence(sha, ProofStatus.Passed);

    /// <summary>Runs inside the fake proof, before it returns (to move the base or cancel mid-way).</summary>
    public Action? DuringProof { get; set; }

    public IntegrationService Service(Action<string>? crash = null) =>
        new(Main, Layout, Store, WorktreeFixture.Identity, FakeProof, new IntegrationOptions { CrashPoint = crash });

    public IntegrationRequest Request(ProofEvidence? tested = null, bool noEvidence = false) => new()
    {
        SpecId = Spec,
        TaskId = TaskId,
        Title = "Add the feature",
        Proof = Proof,
        TestedEvidence = noEvidence ? null : tested ?? Evidence(TaskTip, ProofStatus.Passed).Value,
        ReceiptPath = ReceiptPath,
        BuildReceipt = facts => Encoding.UTF8.GetBytes($"reused={facts.EvidenceReused};tested={facts.Evidence.TestedSha}"),
    };

    public static Result<ProofEvidence, DeliveryError> Evidence(string sha, ProofStatus status) => new ProofEvidence
    {
        TestedSha = sha,
        ProofHash = ProofRunner.HashProof(Proof),
        Proof = Proof,
        TestedAt = DateTimeOffset.UnixEpoch,
        Status = status,
        Runs = [new ProofEntryRun(0, new ProofRun("dotnet test", status == ProofStatus.Failed ? 1 : 0, false, 5, "out"), false, false)],
        Failure = status == ProofStatus.Failed ? FailureSignature.From(1, false, 0, "boom") : null,
        Problem = status == ProofStatus.MissingProgram ? new BlockInfo(ProofCodes.MissingProgram, BlockClass.Environmental, "no dotnet") : null,
    };

    public TaskState TaskState() => Store.Load(Spec).Value.State!.Tasks.Single(t => t.TaskId == TaskId);

    public void SetTask(TaskState task)
    {
        var current = Store.Load(Spec).Value;
        var state = new SpecState { SpecId = Spec, Status = SpecStatus.InProgress, Tasks = [task] };
        Assert.True(Store.Save(state, current.Hash).IsSuccess);
    }

    /// <summary>A new commit on the integration branch (the base moving underneath), read through a fresh Repository.</summary>
    public string MoveBase(string path = "other.txt", string text = "other\n")
    {
        using var repo = new Repository(_wt.RepoPath);
        var tip = repo.Lookup<Commit>(repo.Refs[BaseRef].TargetIdentifier);
        var td = TreeDefinition.From(tip.Tree).Add(path, repo.ObjectDatabase.CreateBlob(new MemoryStream(Encoding.UTF8.GetBytes(text))), Mode.NonExecutableFile);
        var commit = repo.ObjectDatabase.CreateCommit(GitFixture.Sig, GitFixture.Sig, "base moved", repo.ObjectDatabase.CreateTree(td), [tip], false);
        repo.Refs.UpdateTarget(repo.Refs[BaseRef], commit.Id);
        return commit.Sha;
    }

    public string? Tip(string refName)
    {
        using var repo = new Repository(_wt.RepoPath);
        return repo.Refs[refName]?.TargetIdentifier;
    }

    /// <summary>Commits on the integration branch whose subject starts with the task's integration prefix.</summary>
    public List<(string Sha, string Message, string[] Parents)> IntegrationCommits()
    {
        using var repo = new Repository(_wt.RepoPath);
        var prefix = GitHistory.IntegrationPrefix(Spec, TaskId);
        return repo.Commits.QueryBy(new CommitFilter { IncludeReachableFrom = repo.Refs[BaseRef] })
            .Where(c => c.Message.StartsWith(prefix, StringComparison.Ordinal))
            .Select(c => (c.Sha, c.Message, c.Parents.Select(p => p.Sha).ToArray())).ToList();
    }

    public string? FileAt(string commit, string path)
    {
        using var repo = new Repository(_wt.RepoPath);
        return (repo.Lookup<Commit>(commit)[path]?.Target as Blob)?.GetContentText();
    }

    public string ScratchPath => Layout.TaskPath(Spec, IntegrationService.ScratchId(TaskId));

    public bool RefExists(string name) => _wt.RefExists(name);

    public static string ScratchRef => "refs/heads/" + WorktreeLayout.TaskBranch(Spec, IntegrationService.ScratchId(TaskId));

    public string AdminDir => _wt.AdminDir(Spec, TaskId);

    /// <summary>A scratch worktree left by a killed run: on <paramref name="sha"/>, with an untracked build output.</summary>
    public void LeaveStaleScratch(string sha)
    {
        var r = TaskWorktrees.CreateOrAttach(Main, Layout, Spec, IntegrationService.ScratchId(TaskId), sha, WorktreeFixture.Identity);
        Assert.True(r.IsSuccess, r.ToString());
        File.WriteAllText(Path.Combine(r.Value.Path, "build.out"), "stale");
    }

    private string CommitInWorktree(IReadOnlyDictionary<string, string> files)
    {
        using var w = new Repository(Worktree.Path);
        foreach (var (path, text) in files)
            File.WriteAllText(Path.Combine(Worktree.Path, path), text);
        Commands.Stage(w, "*");
        return w.Commit("work", GitFixture.Sig, GitFixture.Sig).Sha;
    }

    private Task<Result<ProofEvidence, DeliveryError>> FakeProof(IReadOnlyList<string> proof, string worktree, string sha)
    {
        var files = Directory.EnumerateFiles(worktree, "*.txt", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(worktree, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();
        ProofCalls.Add((worktree, sha, files));
        ProofLists.Add(proof);
        DuringProof?.Invoke();
        return Task.FromResult(ProofResult(sha));
    }

    public void Dispose() => _wt.Dispose();
}
