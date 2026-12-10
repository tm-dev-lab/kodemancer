using Kodemancer.Core.Git;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Git;

/// <summary>Staging when paths change shape (file, folder, link, nested repository) and where detached repos go.</summary>
public sealed class GitStagingShapeTests : IDisposable
{
    private readonly GitFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    private string RepoPath => Path.Combine(_fx.Root, "repo");

    private string Full(string relative) => Path.Combine(RepoPath, relative);

    private void Seed(params string[] files)
    {
        using var repo = _fx.Init();
        GitFixture.Seed(repo, files.ToDictionary(f => f, f => f + "\n", StringComparer.Ordinal));
    }

    private static Dictionary<string, Mode> Index(string path)
    {
        using var repo = new Repository(path);
        return repo.Index.ToDictionary(e => e.Path, e => e.Mode, StringComparer.Ordinal);
    }

    private void NestedRepo(string relative, string file)
    {
        Repository.Init(Full(relative));
        File.WriteAllText(Path.Combine(Full(relative), file), "x\n");
    }

    [Fact]
    public void StageAll_RepositoryInsideNestedRepository_DetachesEveryLevelInOneCall_DLV085()
    {
        Seed("a.txt");
        NestedRepo("gen", "app.txt");
        NestedRepo(Path.Combine("gen", "vendor"), "lib.txt");

        var r = GitStaging.StageAll(RepoPath);

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Equal(["gen/", "gen/vendor/"], r.Value.DetachedRepositories);
        Assert.Equal(["a.txt", "gen/app.txt", "gen/vendor/lib.txt"], Index(RepoPath).Keys.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(Mode.GitLink, Index(RepoPath).Values);
    }

    [Fact]
    public void StageAll_TrackedFileBecomesFolder_RemovesFileAndAddsFolderFiles()
    {
        Seed("a.txt", "utils.py");
        File.Delete(Full("utils.py"));
        Directory.CreateDirectory(Full("utils.py"));
        File.WriteAllText(Path.Combine(Full("utils.py"), "x.py"), "x\n");

        var r = GitStaging.StageAll(RepoPath);

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Equal(["a.txt", "utils.py/x.py"], Index(RepoPath).Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void StageAll_TrackedFileBecomesNestedRepository_IsDetachedAndStaged_DLV085()
    {
        Seed("a.txt", "gen");
        File.Delete(Full("gen"));
        NestedRepo("gen", "app.txt");

        var r = GitStaging.StageAll(RepoPath);

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Equal(["gen"], r.Value.DetachedRepositories);
        Assert.Equal(["a.txt", "gen/app.txt"], Index(RepoPath).Keys.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(Mode.GitLink, Index(RepoPath).Values);
    }

    [Fact]
    public void StageAll_TrackedFolderBecomesFile_RemovesItsFilesAndAddsTheFile()
    {
        Seed("a.txt", "d/one.txt", "d/two.txt");
        Directory.Delete(Full("d"), recursive: true);
        File.WriteAllText(Full("d"), "now a file\n");

        var r = GitStaging.StageAll(RepoPath);

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Equal(["a.txt", "d"], Index(RepoPath).Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void StageAll_TrackedFileBecomesLinkToFolder_StagesTheLinkNotItsTarget()
    {
        Seed("a.txt", "lnk");
        Directory.CreateDirectory(Path.Combine(_fx.Root, "outside"));
        File.WriteAllText(Path.Combine(_fx.Root, "outside", "secret.txt"), "s\n");
        File.Delete(Full("lnk"));
        Directory.CreateSymbolicLink(Full("lnk"), Path.Combine(_fx.Root, "outside"));

        var r = GitStaging.StageAll(RepoPath);

        Assert.True(r.IsSuccess, r.ToString());
        var index = Index(RepoPath);
        Assert.Equal(Mode.SymbolicLink, index["lnk"]);
        Assert.Equal(["a.txt", "lnk"], index.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void StageAll_LinkToAnotherRepository_IsStagedAsLinkAndNeverDetached_DLV085()
    {
        Seed("a.txt");
        var other = Path.Combine(_fx.Root, "other");
        Repository.Init(other);
        Directory.CreateSymbolicLink(Full("vendored"), other);

        var r = GitStaging.StageAll(RepoPath);

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Empty(r.Value.DetachedRepositories);
        Assert.Equal(Mode.SymbolicLink, Index(RepoPath)["vendored"]);
        Assert.True(Directory.Exists(Path.Combine(other, ".git")));
    }

    [Fact]
    public void Detach_MiddleFolderSwappedForALink_RefusesAndMovesNothing_DLV085()
    {
        // Status saw a/gen/ as a nested repository; then `a` was swapped for a link to a folder holding gen/.git.
        Seed("x.txt");
        var elsewhere = Path.Combine(_fx.Root, "elsewhere");
        Repository.Init(Path.Combine(elsewhere, "gen"));
        Directory.CreateSymbolicLink(Full("a"), elsewhere);
        var detachRoot = Path.Combine(RepoPath, ".git", GitStaging.DetachFolder);

        var error = GitStaging.Detach(RepoPath, "a/gen/", detachRoot, Directory.Move);

        Assert.NotNull(error);
        Assert.Equal(GitCodes.NestedRepoDetachFailed, error.Code);
        Assert.True(Directory.Exists(Path.Combine(elsewhere, "gen", ".git")));
        Assert.False(Directory.Exists(detachRoot));
    }

    [Fact]
    public void StageAll_DetachedGitGoesUnderTheGitDir_NeverIntoTheIndex()
    {
        Seed("a.txt");
        NestedRepo("gen", "app.txt");

        var r = GitStaging.StageAll(RepoPath);

        Assert.True(r.IsSuccess, r.ToString());
        Assert.True(File.Exists(Path.Combine(RepoPath, ".git", GitStaging.DetachFolder, "gen", "HEAD")));
        Assert.DoesNotContain(Index(RepoPath).Keys, k => k.Contains("HEAD", StringComparison.Ordinal));
        using var repo = GitRepository.Open(RepoPath).Value;
        Assert.DoesNotContain(GitStatus.Read(repo).Value, c => !c.Staged);
    }

    [Fact]
    public void StageAll_OnWorktree_DetachesIntoItsAdminDir()
    {
        Seed("a.txt");
        var wtPath = Path.Combine(_fx.Root, "wt");
        using (var main = new Repository(RepoPath))
        {
            main.Branches.Add("task", main.Head.Tip);
            main.Worktrees.Add("task", "wt", wtPath, false);
        }

        Repository.Init(Path.Combine(wtPath, "gen"));
        File.WriteAllText(Path.Combine(wtPath, "gen", "g.txt"), "g\n");

        var r = GitStaging.StageAll(wtPath);

        Assert.True(r.IsSuccess, r.ToString());
        Assert.True(Directory.Exists(Path.Combine(RepoPath, ".git", "worktrees", "wt", GitStaging.DetachFolder, "gen")));
    }

    [Fact]
    public void Api_MalformedArguments_AreCodedNotExceptions()
    {
        Assert.Equal(GitCodes.InvalidArgument, GitRepository.Open("a\0b").Error.Code);
        Assert.Equal(GitCodes.InvalidArgument, GitStaging.StageAll("a\0b").Error.Code);
        Assert.Throws<ArgumentNullException>(() => GitStatus.IsCleanExcept([], null!)); // a programming error, guarded
    }

    [Fact]
    public void IsCleanExcept_CaseFollowsTheFileSystem_DLV089()
    {
        GitChange[] changes = [new(GitChangeKind.Untracked, ".KODEMANCER/state/x.json", null, false)];
        Assert.Equal(OperatingSystem.IsWindows(), GitStatus.IsCleanExcept(changes, ".kodemancer"));
    }
}
