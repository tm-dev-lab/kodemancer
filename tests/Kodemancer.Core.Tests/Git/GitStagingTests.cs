using Kodemancer.Core.Git;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Git;

public sealed class GitStagingTests : IDisposable
{
    private readonly GitFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    private string RepoPath => Path.Combine(_fx.Root, "repo");

    private Repository Seeded(IReadOnlyDictionary<string, string>? files = null)
    {
        var repo = _fx.Init();
        GitFixture.Seed(repo, files);
        return repo;
    }

    private static Dictionary<string, Mode> Index(string path)
    {
        using var repo = new Repository(path);
        return repo.Index.ToDictionary(e => e.Path, e => e.Mode, StringComparer.Ordinal);
    }

    [Fact]
    public void StageAll_NewModifiedDeleted_StagesEachLiterally()
    {
        using (var repo = Seeded(new Dictionary<string, string> { ["a.txt"] = "a\n", ["gone.txt"] = "g\n" }))
        {
            GitFixture.Write(repo, "a.txt", "changed\n");
            GitFixture.Write(repo, "dir/new.txt", "n\n");
            GitFixture.Write(repo, "[ab].txt", "pathspec-looking name\n");
            File.Delete(Path.Combine(RepoPath, "gone.txt"));
        }

        var r = GitStaging.StageAll(RepoPath);

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Equal(["[ab].txt", "a.txt", "dir/new.txt", "gone.txt"], r.Value.StagedPaths.Order(StringComparer.Ordinal));
        Assert.Equal(["[ab].txt", "a.txt", "dir/new.txt"], Index(RepoPath).Keys.Order(StringComparer.Ordinal));
        using var check = GitRepository.Open(RepoPath).Value;
        Assert.All(GitStatus.Read(check).Value, c => Assert.True(c.Staged));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StageAll_NestedRepository_IsDetachedAndItsFilesStagedNoGitlink_DLV085(bool subHasCommit)
    {
        using (Seeded())
        {
        }

        var gen = Path.Combine(RepoPath, "gen");
        Repository.Init(gen);
        File.WriteAllText(Path.Combine(gen, "app.txt"), "generated\n");
        Directory.CreateDirectory(Path.Combine(gen, "lib"));
        File.WriteAllText(Path.Combine(gen, "lib", "x.txt"), "lib\n");
        if (subHasCommit)
        {
            using var sub = new Repository(gen);
            sub.Index.Add("app.txt");
            sub.Index.Write();
            sub.Commit("sub init", GitFixture.Sig, GitFixture.Sig);
        }

        var r = GitStaging.StageAll(RepoPath);

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Equal(["gen/"], r.Value.DetachedRepositories);
        Assert.False(Directory.Exists(Path.Combine(gen, ".git")));
        Assert.True(Directory.Exists(Path.Combine(RepoPath, ".git", "kodemancer-nested", "gen")));
        var index = Index(RepoPath);
        Assert.Equal(Mode.NonExecutableFile, index["gen/app.txt"]);
        Assert.Equal(Mode.NonExecutableFile, index["gen/lib/x.txt"]);
        Assert.DoesNotContain(Mode.GitLink, index.Values);
    }

    [Fact]
    public void StageAll_NestedGitIsALink_RefusesAndStagesNothing_DLV085()
    {
        using (var repo = Seeded())
            GitFixture.Write(repo, "staged-not.txt", "x\n");
        var elsewhere = Path.Combine(_fx.Root, "elsewhere");
        Repository.Init(elsewhere);
        Directory.CreateDirectory(Path.Combine(RepoPath, "gen"));
        File.WriteAllText(Path.Combine(RepoPath, "gen", "f.txt"), "f\n");
        Directory.CreateSymbolicLink(Path.Combine(RepoPath, "gen", ".git"), Path.Combine(elsewhere, ".git"));

        var r = GitStaging.StageAll(RepoPath);

        Assert.Equal(GitCodes.NestedRepoDetachFailed, r.Error.Code);
        Assert.Equal(["gen/"], r.Error.Paths);
        Assert.Equal(["a.txt"], Index(RepoPath).Keys);
        Assert.True(Directory.Exists(Path.Combine(elsewhere, ".git")));
    }

    [Fact]
    public void StageAll_StateAndLogs_NeverStagedEvenWithoutGitignore_DLV086()
    {
        using (var repo = Seeded())
        {
            GitFixture.Write(repo, ".kodemancer/state/M2.json", "{}\n");
            GitFixture.Write(repo, ".kodemancer/logs/t.jsonl", "{}\n");
            GitFixture.Write(repo, ".kodemancer/specs/M2/spec.md", "# spec\n");
        }

        var r = GitStaging.StageAll(RepoPath);

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Equal([".kodemancer/specs/M2/spec.md", "a.txt"], Index(RepoPath).Keys.Order(StringComparer.Ordinal));
    }

    /// <summary>A commit with <c>a.txt</c> and, when <paramref name="withGitlink"/>, a submodule pointer at <c>sub</c>.</summary>
    private static Commit TreeWith(Repository repo, bool withGitlink, IEnumerable<Commit> parents)
    {
        var pointer = GitFixture.Commit(repo, new Dictionary<string, string> { ["s.txt"] = "s\n" }, "elsewhere", [], refName: null);
        var td = new TreeDefinition();
        td.Add("a.txt", repo.ObjectDatabase.CreateBlob(new MemoryStream("a\n"u8.ToArray())), Mode.NonExecutableFile);
        if (withGitlink)
            td.AddGitLink("sub", pointer.Id);
        return repo.ObjectDatabase.CreateCommit(GitFixture.Sig, GitFixture.Sig, "tree", repo.ObjectDatabase.CreateTree(td), parents, false);
    }

    private byte[] IndexBytes() => File.ReadAllBytes(Path.Combine(RepoPath, ".git", "index"));

    [Fact]
    public void StageAll_ExistingSubmoduleGitlink_IsLeftUntouchedAndStatusSkipsIt_DLV085()
    {
        using (var repo = _fx.Init())
        {
            var head = TreeWith(repo, withGitlink: true, []);
            repo.Refs.Add("refs/heads/main", head.Id);
            repo.Index.Replace(head);
            repo.Index.Write();
            File.WriteAllText(Path.Combine(RepoPath, "a.txt"), "edited\n");
        }

        using (var check = GitRepository.Open(RepoPath).Value)
            Assert.Equal([new GitChange(GitChangeKind.Modified, "a.txt", null, false)], GitStatus.Read(check).Value);

        var r = GitStaging.StageAll(RepoPath);

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Equal(["a.txt"], r.Value.StagedPaths);
        Assert.Equal(Mode.GitLink, Index(RepoPath)["sub"]);
    }

    [Fact]
    public void StageAll_IndexAlreadyHoldsNewGitlink_IsForbiddenAndIndexUnchanged_DLV085()
    {
        using (var repo = _fx.Init())
        {
            var head = TreeWith(repo, withGitlink: false, []);
            repo.Refs.Add("refs/heads/main", head.Id);
            repo.Index.Replace(TreeWith(repo, withGitlink: true, []));
            repo.Index.Write();
            File.WriteAllText(Path.Combine(RepoPath, "a.txt"), "edited\n");
        }

        var before = IndexBytes();
        var r = GitStaging.StageAll(RepoPath);

        Assert.Equal(GitCodes.ForbiddenIndexEntry, r.Error.Code);
        Assert.Equal(["sub"], r.Error.Paths);
        Assert.Equal(before, IndexBytes());
    }

    [Fact]
    public void StageAll_StateFileAlreadyInIndex_IsForbiddenAndIndexUnchanged_DLV086()
    {
        using (var repo = Seeded())
        {
            GitFixture.Write(repo, ".kodemancer/state/x.json", "{}\n");
            repo.Index.Add(".kodemancer/state/x.json");
            repo.Index.Write();
            GitFixture.Write(repo, "a.txt", "edited\n");
        }

        var before = IndexBytes();
        var r = GitStaging.StageAll(RepoPath);

        Assert.Equal(GitCodes.ForbiddenIndexEntry, r.Error.Code);
        Assert.Equal([".kodemancer/state/x.json"], r.Error.Paths);
        Assert.Equal(before, IndexBytes());
    }

    [Fact]
    public void StageAll_OnLinkedWorktree_StagesDetachesAndSeesAdminIndexLock()
    {
        var wtPath = Path.Combine(_fx.Root, "wt");
        using (var main = Seeded())
        {
            main.Branches.Add("task", main.Head.Tip);
            main.Worktrees.Add("task", "wt", wtPath, false);
        }

        File.WriteAllText(Path.Combine(wtPath, "new.txt"), "n\n");
        Repository.Init(Path.Combine(wtPath, "gen"));
        File.WriteAllText(Path.Combine(wtPath, "gen", "g.txt"), "g\n");
        var adminLock = Path.Combine(RepoPath, ".git", "worktrees", "wt", "index.lock");
        File.WriteAllText(adminLock, "");

        var locked = GitStaging.StageAll(wtPath);
        File.Delete(adminLock); // the test plays M2-03, which clears a stale lock once its owner is proven dead
        var r = GitStaging.StageAll(wtPath);

        Assert.Equal(GitCodes.Locked, locked.Error.Code);
        Assert.True(r.IsSuccess, r.ToString());
        Assert.Equal(["gen/g.txt", "new.txt"], r.Value.StagedPaths.Order(StringComparer.Ordinal));
        Assert.Equal(["a.txt", "gen/g.txt", "new.txt"], Index(wtPath).Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["a.txt"], Index(RepoPath).Keys); // the main checkout's index is untouched
    }

    [Fact]
    public void StageAll_IndexLockPresent_IsGitLockedNotAnException()
    {
        using (var repo = Seeded())
            GitFixture.Write(repo, "a.txt", "changed\n");
        var lockFile = Path.Combine(RepoPath, ".git", "index.lock");
        File.WriteAllText(lockFile, "");

        var r = GitStaging.StageAll(RepoPath);

        Assert.Equal(GitCodes.Locked, r.Error.Code);
        Assert.True(File.Exists(lockFile)); // clearing stale locks is M2-03's job
    }

    [Fact]
    public void StageAll_NotARepository_IsCoded()
    {
        Directory.CreateDirectory(Path.Combine(_fx.Root, "plain"));
        Assert.Equal(GitCodes.NotARepository, GitStaging.StageAll(Path.Combine(_fx.Root, "plain")).Error.Code);
    }
}
