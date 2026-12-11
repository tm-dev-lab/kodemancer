using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Models;
using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Tests.Git.Worktrees;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-39 test world: the person's project folder with <c>main</c> checked out (the base branch, recorded at approval), one task
/// that changes <c>README.md</c> (or any file the test names), a final check on one goal, and a fake joiner.
/// </summary>
public sealed class SameFileWorld : IDisposable
{
    public const string Readme = "README.md";
    public const string Main = "refs/heads/main";

    /// <summary>Five lines, so an edit of the first and of the last merge cleanly.</summary>
    public const string Original = "# invoicer\n\nCreate and send invoices\nTrack who has paid\nThe end\n";

    public static readonly SpecDocument Spec = new(RunnerFixture.Spec, "Export invoices as CSV", SpecStatus.InProgress, "", "", "",
        [new GlobalCriterion("G1", "It works end to end")], []);

    public RunnerFixture Fx { get; }

    public FakeJoiner Joiner { get; } = new();

    public string Start { get; }

    /// <summary>What the AI's task writes to each file (README.md by default).</summary>
    public Dictionary<string, string> AiWrites { get; } = new(StringComparer.Ordinal)
    {
        [Readme] = "# invoicer\n\nCreate and send invoices\nTrack who has paid\nThe end\nDownload all invoices as a CSV file\n",
    };

    /// <summary>Files the AI's task removes.</summary>
    public HashSet<string> AiDeletes { get; } = new(StringComparer.Ordinal);

    /// <param name="baseBranch">The person's branch; anything but <c>main</c> is created at the seed and checked out nowhere.</param>
    /// <param name="files">More files of the project at the seed.</param>
    public SameFileWorld(string baseBranch = "main", IReadOnlyDictionary<string, string>? files = null)
    {
        var seed = new Dictionary<string, string> { [Readme] = Original, ["notes.txt"] = "n\n" };
        foreach (var (path, text) in files ?? new Dictionary<string, string>())
            seed[path] = text;
        Fx = new RunnerFixture(seed);
        BaseRef = "refs/heads/" + baseBranch;
        using (var repo = new LibGit2Sharp.Repository(Fx.RepoPath))
            repo.Config.Set("core.autocrlf", false, LibGit2Sharp.ConfigurationLevel.Local);
        Fx.Approve("T1");
        Start = GitRefs.Tip(Fx.Main, RunnerFixture.BaseRef).Value!;
        var loaded = Fx.Store.Load(RunnerFixture.Spec).Value;
        if (baseBranch != "main")
            Assert.True(GitRefs.AdvanceFromExpected(Fx.Main, BaseRef, GitRefs.Absent, Start, "test", WorktreeFixture.Identity).IsSuccess);
        Assert.True(Fx.Store.Save(loaded.State! with { BaseBranch = baseBranch, BaseSha = Start }, loaded.Hash).IsSuccess);
        Fx.Executor.Script.Enqueue(Write);
    }

    public void Dispose() => Fx.Dispose();

    public RunnerOptions Options(AutonomyMode mode = AutonomyMode.Guided) =>
        new() { FinalVerification = true, Mode = mode, Joiner = Joiner, Clock = () => new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero) };

    public Task<RunReport> Run(RunnerOptions? options = null) =>
        Fx.Runner(options ?? Options()).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(RunnerFixture.Doc("T1"))], CancellationToken.None, Spec);

    public int FinalCalls => Fx.Reviewer.Calls.Count(c => c.Task.Id == FinalVerification.ScratchId);

    public string BaseRef { get; }

    /// <summary>The person's branch's tip.</summary>
    public string? MainTip => GitRefs.Tip(Fx.Main, BaseRef).Value;

    /// <summary>The person's own commit on their branch (checked out nowhere): <paramref name="text"/> in <paramref name="relative"/>.</summary>
    /// <param name="text">The file's new text; null removes it.</param>
    public string PersonCommits(string relative, string? text)
    {
        var tip = MainTip!;
        var files = text is null ? new Dictionary<string, byte[]>() : new Dictionary<string, byte[]> { [relative] = Encoding.UTF8.GetBytes(text) };
        var commit = GitFileCommit.Create(Fx.Main, tip, files, "person's work\n", WorktreeFixture.Identity, DateTimeOffset.UnixEpoch,
            text is null ? [relative] : null).Value;
        Assert.True(GitRefs.AdvanceFromExpected(Fx.Main, BaseRef, tip, commit, "test", WorktreeFixture.Identity).IsSuccess);
        return commit;
    }

    public string FeatureTip => GitRefs.Tip(Fx.Main, RunnerFixture.BaseRef).Value!;

    /// <summary>Where the person works: the project folder, or the linked worktree <see cref="CheckOutInWorktree"/> made.</summary>
    public string Folder { get; private set; } = string.Empty;

    public string Path(string relative) => System.IO.Path.Combine(Folder.Length > 0 ? Folder : Fx.RepoPath, relative);

    /// <summary>The person's branch checked out in a linked worktree beside the project (the project folder stays on main).</summary>
    public string CheckOutInWorktree()
    {
        Folder = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Fx.RepoPath)!, "person-wt");
        using var repo = new LibGit2Sharp.Repository(Fx.RepoPath);
        repo.Worktrees.Add(BaseRef["refs/heads/".Length..], "person-wt", Folder, isLocked: false);
        using var wt = new LibGit2Sharp.Repository(Folder);
        wt.Config.Set("core.autocrlf", false, LibGit2Sharp.ConfigurationLevel.Local);
        return Folder;
    }

    public void PersonWrites(string relative, string text) => PersonWrites(relative, Encoding.UTF8.GetBytes(text));

    public void PersonWrites(string relative, byte[] bytes)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path(relative))!);
        File.WriteAllBytes(Path(relative), bytes);
    }

    public byte[] Bytes(string relative) => File.ReadAllBytes(Path(relative));

    public string Text(string relative) => File.ReadAllText(Path(relative));

    public string? Committed(string commit, string relative) =>
        GitTreeReader.ReadFile(Fx.Main, commit, relative).Value is { } b ? Encoding.UTF8.GetString(b) : null;

    public SameFileState Question => Fx.State().SameFile!;

    public FileBackups Backups => new(Fx.Paths, RunnerFixture.Spec);

    public Result<SameFileState, DeliveryError> Answer(SameFileChoice choice, string? shown = null) =>
        Fx.Runner(Options()).AnswerSameFile(RunnerFixture.Spec, Question.Files.ToDictionary(f => f.Path, _ => choice), shown ?? Question.Fingerprint);

    /// <summary>The task's session: the AI's files, committed on the task branch.</summary>
    private ExecutorOutcome Write(ExecutorRequest request)
    {
        foreach (var (path, text) in AiWrites)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.Combine(request.Worktree.Path, path))!);
            File.WriteAllText(System.IO.Path.Combine(request.Worktree.Path, path), text);
        }
        foreach (var path in AiDeletes)
            File.Delete(System.IO.Path.Combine(request.Worktree.Path, path));
        Assert.True(GitCommit.CommitLeftovers(request.Worktree.Path, "refs/heads/" + request.Worktree.Branch, "work", WorktreeFixture.Identity,
            DateTimeOffset.UnixEpoch).IsSuccess);
        return new ExecutorOutcome(ExecutorEnd.Submitted, "submitted") { Result = RunnerFixture.Result() };
    }

    /// <summary>A kill at <paramref name="point"/> the first time it is reached.</summary>
    public RunnerOptions KilledAt(string point)
    {
        var killed = false;
        return Options() with
        {
            CrashPoint = p =>
            {
                if (p == point && !killed)
                {
                    killed = true;
                    throw new InvalidOperationException("killed at " + p);
                }
            },
        };
    }

    public void FailNextFinalProof() => Fx.ProofFake.Script.Enqueue(ProofStatus.Failed);
}

/// <summary>A scripted joiner: records each request, answers with <see cref="Answer"/> (both changes, the person's first, by default).</summary>
public sealed class FakeJoiner : ISameFileJoiner
{
    public List<JoinRequest> Calls { get; } = [];

    public Func<JoinRequest, JoinOutcome> Answer { get; set; } = r => new JoinOutcome(r.Mine.TrimEnd('\n') + "\n" + r.Ai.Split('\n')[^2] + "\n", null, "joined");

    public Task<JoinOutcome> JoinAsync(JoinRequest request, CancellationToken ct)
    {
        Calls.Add(request);
        return Task.FromResult(Answer(request));
    }
}
